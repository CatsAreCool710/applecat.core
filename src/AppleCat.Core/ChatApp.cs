// AppleCat.Core, what AppleCat does on every system
// Copyright (C) 2026 Jeremiah Ticket
//
// This program is free software: you can redistribute it and/or modify it under
// the terms of the GNU General Public License as published by the Free Software
// Foundation, either version 3 of the License, or (at your option) any later
// version.
//
// This program is distributed in the hope that it will be useful, but WITHOUT ANY
// WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS FOR A
// PARTICULAR PURPOSE. See the GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License along with
// this program. If not, see <https://www.gnu.org/licenses/>.
//
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Security.Cryptography;
using AppleCat.Core.Extensions;
using AppleCat.Irc.Net;
using AppleCat.Irc.Protocol;
using AppleCat.Irc.Session;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AppleCat.Core;

/// <summary>A certificate that nobody vouches for, for the user to decide about.</summary>
public sealed record CertificateQuestion(ChatNetwork Network, CertificateRefusedException Certificate);

/// <summary>Where the user was and what was written when they asked to go somewhere.</summary>
public sealed class AskedFrom
{
    private readonly ChatApp _app;
    private readonly Conversation? _from;
    private readonly string? _written;

    internal AskedFrom(ChatApp app) => (_app, _from, _written) = (app, app.Current, app.Written?.Invoke());

    /// <summary>Opening this conversation now won't take the user away from what they are writing.</summary>
    public bool CanGo(Conversation target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return !target.IsClosed && (_app.Current == target.Talk || (_app.Current == _from && !_app.HasDialog
            && (_written is null ? _app.MayOpen() : _app.Written?.Invoke() == _written)));
    }
}

/// <summary>
/// The whole program apart from its window: networks, conversations, what is open, what is said.
/// Everything here is used from one thread, the window's.
/// </summary>
public sealed partial class ChatApp : ObservableObject, IAsyncDisposable
{
    private readonly SettingsStore? _store;
    private readonly TextLog _log = new();
    private (string Text, long At)? _logProblem;
    private long? _saveAt;
    private readonly SoundGate _gate;
    /// <summary>What was open before, the newest first, with each buffer once. The open one isn't in it.</summary>
    private readonly List<Conversation> _used = [];

    /// <summary>More than anybody goes back through.</summary>
    private const int MostUsed = 100;
    private List<Conversation>? _queries;

    /// <summary>Those that were there at the last time, to find new ones.</summary>
    private HashSet<Conversation> _queriesKnown = [];

    /// <summary>Where the user was when they began to go through them, and where that took them.</summary>
    private Conversation? _queriesFrom;
    private Conversation? _queriesAt;

    /// <summary>Where the user is about to go back to.</summary>
    private Conversation? _backTo;

    public ChatApp(
        Settings settings, SettingsStore? store, ISecretStore secrets, ISecurePromiseStore promises,
        HistoryStore history, ISpeaker speaker, TimeProvider? clock = null, bool hasOwnStatus = false)
    {
        HasOwnStatus = hasOwnStatus;
        Settings = settings;
        _forgot = HistoryLimits.Of(settings.Preferences);
        settings.AgreedLimits ??= _forgot;
        _store = store;
        Secrets = secrets;
        Promises = promises;
        History = history;
        History.Reads = text => Finding.Read(text);
        Clock = clock ?? TimeProvider.System;
        StartedAt = Clock.GetTimestamp();
        _startedOn = Clock.GetUtcNow();
        Wording = new Wording(() => Preferences);
        Hearing = new Hearing(this);
        Announcer = new Announcer(this, speaker);
        DropPassingChannels(settings);
        FindSecrets();
        DefaultAliases.Offer(settings);
        foreach (var network in settings.Networks)
        {
            Networks.Add(new ChatNetwork(this, network));
        }

        _gate = new SoundGate(() => Preferences, Clock);
        _current = (Networks.FirstOrDefault(n => n.IsShown && (!n.IsWholeBouncer || n.Preferences.ShowsBouncers)) ?? Networks.FirstOrDefault(n => n.IsShown))?.Server;
        PlaceWindows();
        Splits = new Splits(this);
        Splits.Changed += LookAtList;
        LookAtList();
    }

    /// <summary>Channels that were joined only for the time that AppleCat ran aren't there at the next start, unless it goes on from before.</summary>
    private void DropPassingChannels(Settings settings)
    {
        foreach (var network in settings.Networks)
        {
            foreach (var channel in network.Channels.ToList())
            {
                if (channel.Keeping == ChannelKeeping.Chosen)
                {
                    // It was left for that time, and not for good.
                    channel.IsLeft = false;
                }
                else if (channel.Keeping == ChannelKeeping.ForNow && settings.GoesOn)
                {
                    channel.WasJoined = false;
                }
                else if (channel.Keeping == ChannelKeeping.ForNow)
                {
                    network.Channels.Remove(channel);
                    if (channel.HasKey)
                    {
                        Secrets.Keep(Core.Secrets.ChannelKey(network.Id, channel.Name), null);
                    }
                }
            }
        }

        settings.GoesOn = false;
    }

    /// <summary>To be called before leaving when AppleCat starts again right away, or goes on in another place, so that it goes back to all channels.</summary>
    public void WillGoOn() => Settings.GoesOn = true;

    /// <summary>When this began, as a timestamp of the clock.</summary>
    internal long StartedAt { get; }

    internal DateTimeOffset StartedOn => _startedOn;

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string About, Func<string> Read, object? Owner)> _variables = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The variables that the program and scripts added, in order of their names.</summary>
    public IReadOnlyList<Variable> AddedVariables => [.. _variables.OrderBy(v => v.Key, StringComparer.Ordinal).Select(v => new Variable(v.Key, v.Value.About))];

    /// <summary>
    /// Adds a variable of the program, such as $song, or changes it. Threads of connections read it,
    /// for CTCP replies. Its name has letters only, two or more, and can't be one of AppleCat's.
    /// Those of scripts and plugins are in a space of their own: see <see cref="Extensions.Extension.VariableSpace"/>.
    /// </summary>
    public void AddVariable(string name, string about, Func<string> read)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name.Length < 2 || !name.All(char.IsAsciiLetter) || Variables.All.Any(v => v.Name == name))
        {
            throw new ArgumentException($"${name} can't be the name of a new variable. Use two letters or more, and not one that AppleCat has.");
        }

        _variables[name] = (about, read, null);
    }

    internal void AddVariable(string space, string name, string about, Func<string> read, object owner)
    {
        if (!IsVariablePart(name))
        {
            throw new ArgumentException($"${space}.{name} can't be the name of a variable. After the dot come letters and digits, a letter first.");
        }

        // The first one keeps it, so that the other going away doesn't take it along.
        name = $"{space}.{name}";
        if (_variables.TryGetValue(name, out var there) && there.Owner is not null && there.Owner != owner)
        {
            throw new ArgumentException($"${name} is a variable of another script or plugin already.");
        }

        _variables[name] = (about, read, owner);
    }

    /// <summary>Whether it can stand before or after the dot of a variable.</summary>
    internal static bool IsVariablePart(string name) => name.Length > 0 && char.IsAsciiLetter(name[0]) && name.All(char.IsAsciiLetterOrDigit);

    internal bool HasVariable(string name) => _variables.ContainsKey(name);

    public void RemoveVariable(string name) => _variables.TryRemove(name, out _);

    /// <summary>Every variable there is, AppleCat's own first.</summary>
    public IReadOnlyList<Variable> AllVariables => [.. Variables.All, .. AddedVariables];

    private sealed class UserAct
    {
        public bool IsGoingOn { get; set; } = true;
    }

    private readonly AsyncLocal<UserAct?> _act = new();

    /// <summary>
    /// Whether what happens now is what the user just did, not something that a script, a timer or
    /// the program does by itself.
    /// </summary>
    internal bool IsUserActing => _act.Value?.IsGoingOn == true;

    /// <summary>Does what the user asked for. A connection or timer that starts then goes on without counting as the user.</summary>
    internal async Task<T> AsUserAsync<T>(Func<Task<T>> what)
    {
        var act = new UserAct();
        _act.Value = act;
        try
        {
            return await what();
        }
        finally
        {
            act.IsGoingOn = false;
        }
    }

    /// <summary>A command that is being done.</summary>
    private sealed class CommandAct(CommandCall? call, bool isHushed)
    {
        public CommandCall? Call { get; } = call;

        public bool IsHushed { get; set; } = isHushed;

        public int Thread { get; } = Environment.CurrentManagedThreadId;

        public bool IsGoingOn { get; set; } = true;
    }

    private readonly AsyncLocal<CommandAct?> _command = new();

    /// <summary>
    /// A dialog has the keyboard. What is answered there isn't about the command that opened it. A
    /// program with dialogs that are opened by commands sets it.
    /// </summary>
    public bool HasDialog { get; set; }

    /// <summary>The command that is being done, for its answer. None for what goes on after it, or in a dialog that it opened.</summary>
    internal CommandCall? CommandNow => !HasDialog && _command.Value is { IsGoingOn: true } act && act.Thread == Environment.CurrentManagedThreadId ? act.Call : null;

    /// <summary>Does a command, so that what it answers is shown where it was typed.</summary>
    internal Task<bool> DoAsync(CommandCall call, Func<CommandCall, Task<bool>> run) => ActAsync(new CommandAct(call, IsHushed), () => run(call));

    /// <summary>Does a command without showing or speaking what it says, as one with a ^ in front.</summary>
    internal Task<bool> HushAsync(Func<Task<bool>> run) => ActAsync(new CommandAct(null, isHushed: true), run);

    /// <summary>What is going on is done for a command that the user wants to hear nothing of.</summary>
    internal bool IsHushed => _command.Value is { IsHushed: true, IsGoingOn: true } act && act.Thread == Environment.CurrentManagedThreadId;

    /// <summary>What went wrong is told anyway.</summary>
    internal void Unhush() => _command.Value?.IsHushed = false;

    private async Task<bool> ActAsync(CommandAct act, Func<Task<bool>> run)
    {
        _command.Value = act;
        try
        {
            return await run();
        }
        finally
        {
            act.IsGoingOn = false;
        }
    }

    /// <summary>
    /// Fills in the variables of a text and says it in a conversation, as an action when it starts
    /// with /me. What is in [brackets] is left out when a variable in it is empty. Only the user
    /// gets it when asked for, and where there is nobody to say it to.
    /// </summary>
    public Task<bool> TellAsync(Conversation where, string text, bool isOnlyForUser = false) => TellAsync(where, text, isOnlyForUser, space: null);

    internal async Task<bool> TellAsync(Conversation where, string text, bool isOnlyForUser, string? space)
    {
        ArgumentNullException.ThrowIfNull(where);
        await Extensions.PrepareAsync(text, space);
        var (said, isAction) = Variables.Compose(text, where.Network, where, space);
        if (!isOnlyForUser && where.IsTalk)
        {
            return await where.Network.SayAsync(where, said, isAction ? MessageKind.Action : MessageKind.Message);
        }

        Reply(where, isAction ? $"{where.Network.Nick} {said}" : said);
        return true;
    }

    /// <summary>What it is comes from outside, such as the title of a song, so it never breaks a message in two.</summary>
    internal string? AddedVariable(string name) => _variables.TryGetValue(name, out var found) ? ChatNetwork.OneLine(found.Read()) : null;

    public static string Version { get; } = ProgramVersion.Of(typeof(ChatApp).Assembly);

    public Settings Settings { get; }

    public Preferences Preferences => Settings.Preferences;

    public ISecretStore Secrets { get; }

    /// <summary>Networks through one bouncer connect one after the other.</summary>
    internal ConnectionTurns Turns { get; } = new();

    public ISecurePromiseStore Promises { get; }

    public HistoryStore History { get; }

    public TimeProvider Clock { get; }

    /// <summary>The one that connections go by.</summary>
    internal TimeProvider? ConnectionClock { get; set; }

    public Wording Wording { get; }

    public Announcer Announcer { get; }

    public ObservableCollection<ChatNetwork> Networks { get; } = [];

    private Conversation? _current;

    /// <summary>
    /// The conversation that is open. For a buffer of the user's with channels in it, that is the
    /// one of them that the user types to, and <see cref="Conversation.Buffer"/> is what they see.
    /// </summary>
    public Conversation? Current
    {
        get => _current;
        set
        {
            var next = value?.Talk;
            if (_current != next)
            {
                OnPropertyChanging(nameof(Current));
                var before = _current;
                _current = next;
                OnCurrentChanged(before, next);
                OnPropertyChanged(nameof(Current));
            }
        }
    }

    /// <summary>The window is in front.</summary>
    [ObservableProperty]
    private bool _isActive;

    /// <summary>The user is reading further up, so nothing there may move.</summary>
    public Func<Conversation, bool> IsBeingReadAbove { get; set; } = _ => false;

    /// <summary>
    /// Whether a channel may open when joining it succeeds. Not while the user is writing: the
    /// rest of the message would go to the new channel.
    /// </summary>
    public Func<bool> MayOpen
    {
        get => HasDialog ? static () => false : field;
        set;
    } = () => true;

    /// <summary>What is in the open message box, to notice when the user begins to write.</summary>
    public Func<string>? Written { get; set; }

    /// <summary>Remember where a request began, before it has to wait.</summary>
    public AskedFrom Ask() => new(this);

    /// <summary>Whether the last message is on screen. The terminal can be showing older messages.</summary>
    public Func<bool> IsEndShown { get; set; } = () => true;

    /// <summary>Lets the window answer keys between many events.</summary>
    public Func<Task> Pause { get; set; } = () => Task.CompletedTask;

    public bool ShowsRawLines { get; private set; }

    /// <summary>What the interface can do by itself, for commands. Null when it has nothing of the sort.</summary>
    public IClientActions? Client { get; set; }

    /// <summary>What kind of program this is. Only scripts and plugins for it are offered and loaded.</summary>
    public ClientKind Kind { get; set; }

    /// <summary>
    /// The terminal has its own way to look and speak, though its settings are those of the desktop
    /// too. Called once, before anything uses the settings, when the program knows all it has.
    /// </summary>
    public void KeepTerminalSettings() => _ofTerminal ??= TerminalPreferences.Use(Preferences, SystemSettings);

    private TerminalPreferences? _ofTerminal;

    /// <summary>Whether this program can show something of the sort now.</summary>
    public bool Can(ClientAbility ability) => Client?.Can(ability) == true;

    /// <summary>Titles and pictures of links.</summary>
    public LinkPreviews LinkPreviews { get => field ??= new LinkPreviews(this); internal set; }

    /// <summary>The pictures of people and networks.</summary>
    public Avatars Avatars => field ??= new Avatars(this);

    /// <summary>Whether the system uses dark colors, as far as the program can tell. Only what the user sees depends on it.</summary>
    public bool IsSystemDark
    {
        get;
        set
        {
            field = value;
            if (ColorThemes.FollowSystem(Preferences, DataFolder, value))
            {
                ApplyPreferences();
            }
        }
    }

    public Uploads Uploads => field ??= new Uploads(this);

    internal bool SavesSettings => _store is not null;

    /// <summary>Mentions, links, and going from one message with some words to the next.</summary>
    public Finding Finding => field ??= new Finding(this);

    public Bookmarks Bookmarks => field ??= new Bookmarks(this);

    /// <summary>What goes out at a time.</summary>
    public LaterMessages Later => field ??= new LaterMessages(this);

    public Layouts Layouts => field ??= new Layouts(this);

    /// <summary>The conversations that are beside each other in the window.</summary>
    public Splits Splits { get; }

    /// <summary>The order of the list of conversations.</summary>
    public ListOrder ListOrder => field ??= new ListOrder(this);

    public FileTransfers Files => field ??= new FileTransfers(this);

    /// <summary>
    /// Settings that only this system has, made with <see cref="Options.OfSystem"/>. The program
    /// gives them once, when it starts.
    /// </summary>
    public ImmutableArray<NamedSetting<Preferences>> SystemSettings { get; set; } = [];

    /// <summary>What /debug shows.</summary>
    internal Debugging Debugging { get; } = new();

    /// <summary>What became of what was to be heard. The program reports what it couldn't speak or play.</summary>
    public Hearing Hearing { get; }

    internal RawLog RawLog => field ??= new RawLog(this);

    /// <summary>What /exec started.</summary>
    internal ExecPrograms Programs => field ??= new ExecPrograms(this);

    public DirectChats DirectChats => field ??= new DirectChats(this);

    /// <summary>Commands that run again and again, until AppleCat closes. <see cref="StartTimer"/> and <see cref="StopTimer"/> change them.</summary>
    public List<CommandTimer> Timers { get; } = [];

    /// <summary>A timer was started, has run or has ended, so a list of them needs to be made again.</summary>
    public event Action? TimersChanged;

    public event Action<Alert>? Alerted;

    /// <summary>Text is waiting for the box that shows this very conversation.</summary>
    public event Action<Conversation>? TextWaiting;

    internal void Given(Conversation where) => TextWaiting?.Invoke(where);

    /// <summary>A sound to play now.</summary>
    public event Action<SoundEvent>? Sounded;

    /// <summary>A sound to play now as a theme has it that isn't in use. One that isn't among the files is AppleCat's own.</summary>
    public event Action<SoundEvent, IReadOnlyDictionary<SoundEvent, string>>? SoundTried;

    /// <summary>A script or plugin plays a sound file. The text says what it is, for those who don't hear it.</summary>
    public event Action<string, string>? FileSounded;

    public event Action<ChatNetwork, WhoisEvent>? WhoisArrived;

    public event Action<ChatNetwork>? ChannelsListed;

    /// <summary>Someone who isn't known wrote, or was accepted or refused.</summary>
    public event Action? RequestsChanged;

    internal void TellRequests() => Notify(RequestsChanged, static listener => listener());

    public event Action<ChatNetwork, RawLineEvent>? RawLine;

    public event Action<CertificateQuestion>? CertificateAsked;

    /// <summary>A command asked for a window, with what was typed after it.</summary>
    public event Action<WindowRequest, Conversation, string>? WindowAsked;

    /// <summary>A command went to a line of the open conversation, to show it and read it.</summary>
    public event Action<Conversation, ChatLine>? LineAsked;

    /// <summary>The folder for text logs when the user chose none.</summary>
    public string UsualLogFolder { get; init; } = Path.Combine(Path.GetTempPath(), "AppleCat logs");

    /// <summary>Where this program looks after bouncers, for sentences such as "open Bouncer in the menu, or type /bouncer". Empty when only commands do.</summary>
    public string BouncerPlace { get; init; } = "";

    /// <summary>Where AppleCat keeps its things, and scripts and plugins are.</summary>
    public string DataFolder
    {
        get;
        init
        {
            field = value;

            // Which text files AppleCat wrote is kept there, so that it never deletes any other.
            _log.ListPath = string.IsNullOrEmpty(value) ? null : Path.Combine(value, "own-logs.txt");
        }
    } = Path.Combine(Path.GetTempPath(), "AppleCat");

    public DoNotDisturb Quiet => field ??= new DoNotDisturb(this);

    /// <summary>Who was away when AppleCat was closed.</summary>
    internal AwayKept AwayKept => field ??= new AwayKept(this);

    internal AutoAway AutoAway => field ??= new AutoAway(this);

    internal AwayTogether AwayTogether => field ??= new AwayTogether(this);

    /// <summary>To be told when the user locks or unlocks the computer, on systems that say so.</summary>
    public void ComputerLocked(bool isLocked) => AutoAway.Locked(isLocked);

    /// <summary>The scripts and plugins on AppleCat's site.</summary>
    public Catalog Catalog => field ??= new Catalog(this);

    /// <summary>The program lets AppleCat ask its site for updates by itself, if the user wants that too.</summary>
    public bool MayCheckForUpdates { get; init; }

    private readonly DateTimeOffset _startedOn;

    /// <summary>Whether it is time to look for updates again, going by when that was done last and what the user wants.</summary>
    public bool IsTimeToCheck(DateTimeOffset last, UpdateCheck wanted) => MayCheckForUpdates && wanted switch
    {
        UpdateCheck.AtStart => last < _startedOn || last > Clock.GetUtcNow(),
        UpdateCheck.Daily => last > Clock.GetUtcNow() || Clock.GetUtcNow() - last >= TimeSpan.FromDays(1),
        UpdateCheck.Weekly => last > Clock.GetUtcNow() || Clock.GetUtcNow() - last >= TimeSpan.FromDays(7),
        _ => false,
    };

    /// <summary>What reaches AppleCat's site, in place of the usual way.</summary>
    internal HttpMessageHandler? WebHandler { get; init; }

    /// <summary>
    /// Set when this is only for trying out a script: the port of the pretend server on this computer, which is all that can be
    /// connected to. There are no websites and no programs then, and only the script's own files.
    /// </summary>
    internal int? TrialPort { get; init; }

    internal bool IsTrial => TrialPort is not null;

    /// <summary>What AppleCat gets for itself from the web goes through this, and so through the proxy of the settings if there is one.</summary>
    public HttpMessageHandler Web => WebHandler ?? (field ??= new SocketsHttpHandler { Proxy = new WebThroughSettings(this) });

    /// <summary>The site for long texts, or null.</summary>
    internal PasteSite? PasteSite => PasteSite.Of(Preferences, Secrets.Find(Core.Secrets.PasteKey));

    /// <summary>Keeps the password of the settings' proxy, or none if it is empty.</summary>
    public void KeepProxyPassword(string password)
    {
        ArgumentNullException.ThrowIfNull(password);
        Secrets.Keep(Core.Secrets.UsualProxy, password.Length == 0 ? null : password);
        foreach (var network in Networks)
        {
            network.RefreshSettings();
        }
    }

    /// <summary>The proxy of the settings, for whatever has none of its own.</summary>
    internal ProxySettings? Proxy => !Preferences.UsesProxy ? null : new ProxySettings
    {
        Kind = Preferences.ProxyKind,
        Host = Preferences.ProxyHost.Trim(),
        Port = Preferences.ProxyPort,
        UserName = Preferences.ProxyUser.Trim() is { Length: > 0 } user ? user : null,
        Password = Secrets.Find(Core.Secrets.UsualProxy),
    };

    /// <summary>The scripts and plugins.</summary>
    public ExtensionList Extensions => field ??= new ExtensionList(this);

    public string LogFolder => Preferences.LogFolder.Length > 0 && !IsTrial ? Preferences.LogFolder : UsualLogFolder;

    /// <summary>A mistake in AppleCat that was got over, to log.</summary>
    public event Action<Exception>? Failed;

    /// <summary>Settings that change how lines read or look changed.</summary>
    public event Action? PreferencesChanged;

    /// <summary>The colors that the user gave a network or people on it may have changed.</summary>
    public event Action<ChatNetwork>? ColorsChanged;

    internal void TellColors(ChatNetwork network) => ColorsChanged?.Invoke(network);

    // ---- Networks.

    public async Task StartAsync()
    {
        await History.ReadyAsync();
        await OpenPasswordsAsync();
        if (_store is not null && await Task.Run(ErrorLog.TakeUnsaved))
        {
            TellProblem("The last changes to your settings weren't saved");
        }

        if (Settings.IsRunning)
        {
            TellProblem("AppleCat didn't close properly last time");
        }

        if (_store?.SkippedText is { } skipped)
        {
            TellProblem(skipped);
        }

        if (_store?.HasUnreadableIgnoreTimes == true)
        {
            TellProblem("AppleCat couldn't read when some ignore entries end. They no longer apply");
        }

        if (History.Repaired is { } repaired)
        {
            TellProblem(repaired);
        }

        Settings.IsRunning = true;
        await CheckDateAsync();
        await ForgetOldAsync();
        SaveSoon();
        foreach (var network in Networks.ToList())
        {
            network.ForgetLeftSecrets();
        }

        TellCopiedCommands();
        await ReopenAsync();
        if (!LeavesExtensions)
        {
            Extensions.Start();
        }

        foreach (var network in Networks.Where(n => !StaysOffline && n.Config.ConnectAtStart && Preferences.ConnectsAtStart && !n.Config.Servers.IsEmpty).ToList())
        {
            _ = network.ConnectAsync();
        }
    }

    /// <summary>Says a problem, and shows it with the network.</summary>
    internal void TellProblem(string text)
    {
        Announcer.Problem(text);
        Networks.FirstOrDefault(n => n.IsListed)?.Tell(null, LineKind.Error, Levels.ClientError, text, isSaid: false);
    }

    /// <summary>Says something that nobody asked for just now, and shows it with the network.</summary>
    public void Inform(string text)
    {
        Announcer.Hint(text);
        Networks.FirstOrDefault(n => n.IsListed)?.Tell(null, LineKind.Info, Levels.ClientNotice, text, isSaid: false);
    }

    /// <summary>Opens what was open when AppleCat closed, if that is still there.</summary>
    private async Task ReopenAsync()
    {
        var (network, name) = (Settings.Window.OpenNetwork, Settings.Window.OpenName);
        var before = Current;
        var last = network.Length == 0 ? Windows.FirstOrDefault(w => name.Length > 0 && w.Name == name)
            : Networks.FirstOrDefault(n => n.Config.Id == network && n.IsListed) is not { } its ? null : name.Length == 0 ? its.Server : its.Find(name);
        if (last is not null)
        {
            await last.Loading;

            // Unless the user was quicker.
            if (Current == before && MayOpen())
            {
                Current = last;
            }
        }
    }

    /// <summary>Loads what was said since the line that the user was at, so that they can go back to it.</summary>
    private async Task LoadPlaceAsync(Conversation where)
    {
        await where.Loading;
        while (where.IsTalk && where.Place is null && where.Config?.PlaceTime is not null && !where.HasAllStored
            && where.Lines.Count < Preferences.ScrollbackLines)
        {
            if (await where.Network.LoadStoredAsync(where) < 0)
            {
                break;
            }
        }
    }

    /// <summary>The nick that is used already, to start others with. Empty when there is none yet.</summary>
    public string UsualNick => Preferences.UsualNick is { Length: > 0 } usual ? usual : Networks.Select(n => n.Config.Nick).FirstOrDefault(n => n.Length > 0) ?? "";

    /// <summary>Changes the nick for the next connection wherever it was the usual one. Gives how many networks changed.</summary>
    public int ChangeUsualNick(string old, string nick)
    {
        ArgumentNullException.ThrowIfNull(nick);
        if (old == nick)
        {
            return 0;
        }

        if (Preferences.UsualNick.Length > 0)
        {
            Preferences.UsualNick = nick;
            SaveSoon();
        }

        var same = Networks.Where(n => n.Config.Nick == old).ToList();
        foreach (var network in same)
        {
            var changed = network.Config.Copy();
            changed.Nick = nick;
            ChangeNetwork(network, changed);
        }

        return same.Count;
    }

    /// <summary>Uses a nick on every network that has none yet, so that it is asked for only once.</summary>
    public void UseNick(string nick)
    {
        foreach (var network in Networks.Where(n => n.Config.Nick.Length == 0))
        {
            network.Config.Nick = network.Nick = nick;
        }

        SaveSoon();
    }

    /// <summary>Adds a network to the list. It isn't connected to yet.</summary>
    public ChatNetwork AddNetwork(NetworkConfig config)
    {
        var network = new ChatNetwork(this, config);
        Settings.Networks.Add(config);
        Networks.Add(network);
        PlaceWindows();
        LookAtList();
        SaveSoon();
        return network;
    }

    /// <summary>The networks as the user wants them listed: all, or only those in use.</summary>
    public IReadOnlyList<ChatNetwork> ListedNetworks => [.. Networks.Where(n => !Preferences.ListsOnlyUsedNetworks || !CommonNetworks.IsUnused(n))];

    /// <summary>Moves a network past so many of those that are listed, down or up when negative. Any that aren't listed don't count.</summary>
    public bool MoveListedNetwork(ChatNetwork network, int by)
    {
        var listed = ListedNetworks.ToList();
        var from = listed.IndexOf(network);
        return from < 0 ? MoveNetwork(network, by)
            : MoveNetwork(network, Networks.IndexOf(listed[Math.Clamp(from + by, 0, listed.Count - 1)]) - Networks.IndexOf(network));
    }

    /// <summary>Moves a network so many places down in the list, or up when negative. False at the end of it.</summary>
    public bool MoveNetwork(ChatNetwork network, int by)
    {
        var from = Networks.IndexOf(network);
        var to = Math.Clamp(from + by, 0, Networks.Count - 1);
        if (from < 0 || from == to)
        {
            return false;
        }

        Networks.Move(from, to);
        Settings.Networks.Remove(network.Config);
        Settings.Networks.Insert(to, network.Config);
        SaveSoon();
        return true;
    }

    /// <summary>Gives a network changed settings. Its passwords are kept elsewhere, and stay.</summary>
    public void ChangeNetwork(ChatNetwork network, NetworkConfig config)
    {
        var at = Settings.Networks.IndexOf(network.Config);
        network.Reconfigure(config);
        if (at >= 0)
        {
            Settings.Networks[at] = config;
        }

        SaveSoon();
    }

    internal string LogPath(Conversation conversation) =>
        LogStyle.Of(Preferences, LogFolder, conversation.LogName).PathOf(conversation.Network.Title, conversation.Name, Clock.GetUtcNow());

    internal void Log(ChatNetwork network, string conversation, StoredLine line, string? name) =>
        _log.Add(LogStyle.Of(Preferences, LogFolder, name), network.Title, conversation, line);

    /// <summary>Writes a line to the logs beside the usual ones that take it.</summary>
    internal void LogExtra(ChatNetwork network, string conversation, Levels level, StoredLine line)
    {
        foreach (var text in Preferences.ExtraLogs)
        {
            if (ExtraLog.Read(text, out _) is { } log && log.Takes(network, conversation, level))
            {
                _log.Add(LogStyle.Of(Preferences, LogFolder, log.Name), network.Title, conversation, line);
            }
        }
    }

    private bool GoTo(Conversation where, ChatLine line, AskedFrom? asked, bool isBeginning = false)
    {
        if (where.IsClosed)
        {
            return false;
        }

        if (asked is not null && !asked.CanGo(where))
        {
            if (!isBeginning)
            {
                where.Search = (where.Search?.At == line ? where.Search.Value.Text : line.PlainText, line);
                where.Found = new FoundWords(new SearchWords(), where.Network.Names, line);
            }

            News(Current ?? where, isBeginning ? $"The beginning of {where.Title} is loaded" : $"Found in {where.Title}. /goto {where.Name} goes there");
            return false;
        }

        Current = where;
        return true;
    }

    internal void GoToLine(Conversation conversation, ChatLine line, AskedFrom? asked = null, bool isBeginning = false)
    {
        if (!GoTo(conversation, line, asked, isBeginning))
        {
            return;
        }

        if (LineAsked is null)
        {
            Announcer.Answer(line.Listed, line);
        }

        LineAsked?.Invoke(conversation, line);
    }

    private static IEnumerable<string> SecretsOf(ChatNetwork network)
    {
        var id = network.Config.Id;
        return new[]
        {
            Core.Secrets.Account(id), Core.Secrets.Server(id), Core.Secrets.Bouncer(id),
            Core.Secrets.Proxy(id), Core.Secrets.Certificate(id), Core.Secrets.Commands(id),
            Core.Secrets.OtrKey(id),
        }
        .Concat(network.Config.Channels.SelectMany(c => new[] { Core.Secrets.ChannelKey(id, c.Name), Core.Secrets.ChannelCommand(id, c.Name) }))
        .Concat(network.Config.Servers.Skip(1).Select(s => NetworkEdits.PasswordName(network.Config, s)))
        .Concat(network.Fish.Names.Select(n => Core.Secrets.FishKey(id, n)));
    }

    /// <summary>
    /// What to ask before a network is removed, and whether it has history here that can go too.
    /// One that never connected has nothing to ask about.
    /// </summary>
    public async Task<(string Question, bool HasHistory)> AskBeforeRemovingAsync(ChatNetwork network)
    {
        ArgumentNullException.ThrowIfNull(network);
        var hasSecrets = SecretsOf(network).Any(s => Secrets.Find(s) is { Length: > 0 });
        var question = $"Remove {network.Title}{(hasSecrets ? " and its saved passwords" : "")}?";
        try
        {
            return (question, (await History.ReadListAsync()).Any(s => s.NetworkId == network.Config.Id));
        }
        catch (HistoryException e)
        {
            return ($"{question} Its history can't be read and will be kept: {e.Message}", false);
        }
    }

    /// <summary>Forgets a network, with its passwords. Gives the reply if its history couldn't be deleted, or null when all went well.</summary>
    public async Task<string?> RemoveNetworkAsync(ChatNetwork network, bool forgetsHistory)
    {
        foreach (var conversation in network.Conversations)
        {
            Splits.Close(conversation);
        }

        // A window of the user's stays, and works with another network.
        if (Current is { Kind: not ConversationKind.Window } current && current.Network == network)
        {
            Current = (Preferences.AfterClosing == AfterClosing.Last ? LastUsed(c => c.Network != network && !HasOwnWindow(c)) : null)
                ?? ((Networks.FirstOrDefault(n => n != network && n.IsListed) ?? Networks.FirstOrDefault(n => n != network && n.IsShown)) is { } next ? next.UsualPlace() ?? next.Server : null);
        }

        _used.RemoveAll(c => c.Network == network && c.Kind != ConversationKind.Window);
        ForgetClosed(network);
        Networks.Remove(network);
        Settings.Networks.Remove(network.Config);
        Later.Forget(network);
        AutoAway.Forget(network);
        AwayTogether.Forget(network);
        Quiet.Forget(network);
        network.KnowOnBouncer(network.Config.BouncerNetworkId, network.Config.BouncerNetwork);
        LookAtList();
        foreach (var window in Settings.Windows.Where(w => w.Network == network.Config.Id))
        {
            window.Network = "";
        }

        PlaceWindows();
        var id = network.Config.Id;
        foreach (var secret in SecretsOf(network))
        {
            Secrets.Keep(secret, null);
        }

        SaveSoon();
        await network.Otr.EndAllAsync();
        await Files.StopAllAsync(network);
        DirectChats.StopAll(network);
        await network.DisconnectAsync();
        await network.DisposeAsync();
        if (forgetsHistory && await History.ForgetAsync(id, null) is null)
        {
            return $"Removed {network.Title}. Its history couldn't be deleted: {History.Problem ?? "The history is closed"}. Use /deletehistory -network removed with the name of a buffer to try again";
        }

        return null;
    }

    /// <summary>
    /// A network of ours that goes through the same bouncer as another. One that is in the list already
    /// isn't added again but goes through the bouncer from now on, with its history and settings.
    /// </summary>
    public ChatNetwork AddBouncerNetwork(ChatNetwork bouncer, BouncerNetwork network)
    {
        ArgumentNullException.ThrowIfNull(bouncer);
        ArgumentNullException.ThrowIfNull(network);
        if (NetworkEdits.FindBouncerNetwork(this, bouncer, network) is { } known)
        {
            return known;
        }

        if (NetworkEdits.FindDirect(this, network) is { } direct)
        {
            NetworkEdits.PutOnBouncer(direct, bouncer, network);
            return direct;
        }

        var config = SameBouncer(bouncer.Config);
        (config.Name, config.BouncerNetwork, config.BouncerNetworkId) = (network.Name, network.Name, network.Id);
        Secrets.Keep(Core.Secrets.Bouncer(config.Id), Secrets.Find(Core.Secrets.Bouncer(bouncer.Config.Id)));
        Secrets.Keep(Core.Secrets.Proxy(config.Id), Secrets.Find(Core.Secrets.Proxy(bouncer.Config.Id)));
        Secrets.Keep(Core.Secrets.Certificate(config.Id), Secrets.Find(Core.Secrets.Certificate(bouncer.Config.Id)));
        return AddNetwork(config);
    }

    public void ShowRawLines(bool shows)
    {
        ShowsRawLines = shows;
        UpdateRawLines();
    }

    /// <summary>Lines are reported when a window shows them or a script listens to them.</summary>
    internal void UpdateRawLines()
    {
        foreach (var network in Networks)
        {
            network.ReportRawLines(NeedsRawLines);
        }
    }

    internal bool NeedsRawLines => ShowsRawLines || RawLog.Path is not null || Extensions.WantsRawLines;

    /// <summary>Asks the networks that are connected for something that a script or plugin just wanted.</summary>
    internal void AskCapability(string name)
    {
        foreach (var network in Networks.Where(n => n.IsConnected && n.OfferedCapabilities.ContainsKey(name) && !n.Capabilities.Contains(name)
            && !n.Config.UnwantedCapabilities.Contains(name, StringComparer.OrdinalIgnoreCase)))
        {
            _ = network.SendAsync(irc => irc.RequestCapabilitiesAsync([name]));
        }
    }

    /// <summary>Scripts and plugins don't see encrypted conversations.</summary>
    internal bool HidesFromScripts => !Preferences.ScriptsReadEncrypted;

    /// <summary>While something is filled in that mustn't have what is being typed.</summary>
    internal bool HidesInput { get; set; }

    /// <summary>Why nothing is heard of a hidden command, in words for /debug speech.</summary>
    internal const string Hushed = "it belongs to a command that a script or a ^ before it hides";

    /// <summary>A script stopped the event that is being worked on: what it changes still counts, but it isn't told.</summary>
    internal bool IsQuiet { get; set; }

    /// <summary>How many letters of a font of fixed width fit in a line of the message list, for what is shown in columns.</summary>
    public int ListWidth { get; set; } = 80;

    /// <summary>How fast lines go out. Tests on a server of their own don't have to wait.</summary>
    internal Irc.Net.SendPace Pace { get; init; } = Irc.Net.SendPace.Usual;

    // ---- Moving around.

    /// <summary>The windows that the user made for lines of some levels.</summary>
    public ObservableCollection<Conversation> Windows { get; } = [];

    /// <summary>The buffers in the list, in order. For the channels and chats inside them too, use <see cref="AllConversations"/>.</summary>
    public IEnumerable<Conversation> Conversations => Windows.Where(w => w.Window!.IsStatus)
        .Concat(Networks.Where(n => n.IsShown).SelectMany(n => n.Conversations)).Concat(Windows.Where(w => !w.Window!.IsStatus)).Where(c => c.IsListed);

    /// <summary>The conversations by number: those with a number of their own there, and the others in the places between.</summary>
    public IReadOnlyList<Conversation?> Numbered
    {
        get
        {
            var all = Conversations.ToList();
            var pinned = new Dictionary<int, Conversation>();
            foreach (var conversation in all.Where(c => c.Number > 0))
            {
                pinned.TryAdd(conversation.Number, conversation);
            }

            var rest = new Queue<Conversation>(all.Where(c => !pinned.ContainsValue(c)));
            var numbered = new List<Conversation?>();
            while (rest.Count > 0 || pinned.Count > 0)
            {
                numbered.Add(pinned.Remove(numbered.Count + 1, out var fixedOne) ? fixedOne : rest.TryDequeue(out var next) ? next : null);
            }

            return numbered;
        }
    }

    /// <summary>The buffers by the numbers that the program shows, when those are other ones than <see cref="Numbered"/>.</summary>
    public Func<IReadOnlyList<Conversation?>>? Numbering { get; set; }

    /// <summary>The buffers by the numbers that the user sees, for commands that take one.</summary>
    internal IReadOnlyList<Conversation?> ByNumber => Numbering?.Invoke() ?? Numbered;

    /// <summary>The conversation that was open before this one.</summary>
    public Conversation? Previous => LastUsed(_ => true);

    /// <summary>The same, for a program that goes there now. Going there is heard as going back.</summary>
    public Conversation? GoingBack() => _backTo = Previous;

    /// <summary>
    /// The private chat with the newest message. Asked again while the user is still there, the one
    /// before it, and so on. After the last one it is where the user was before the first, so
    /// with one private chat it goes there and back. Closing one doesn't end that, and one that
    /// opens meanwhile comes next. Going elsewhere in between does end it.
    /// </summary>
    public Conversation? NextQuery()
    {
        static DateTimeOffset Newest(Conversation c) => c.Lines.LastOrDefault(l => l.IsChat)?.Time ?? DateTimeOffset.MinValue;
        var all = AllConversations.ToList();
        var chats = all.Where(c => c.IsPrivate).OrderByDescending(Newest).ToList();
        if (chats.Count == 0)
        {
            _queries = null;
            return null;
        }

        if (_queries is null || Current is null || Current != _queriesAt)
        {
            _queriesFrom = Current;
            _queries = [.. chats];
        }
        else
        {
            _queries.InsertRange(0, chats.Where(c => !_queriesKnown.Contains(c)));
        }

        _queriesKnown = [.. chats];
        _queries.RemoveAll(c => c == Current || c == _queriesFrom || !chats.Contains(c));
        if (_queries.Count > 0)
        {
            _queriesAt = _queries[0];
            _queries.RemoveAt(0);
            return _queriesAt;
        }

        // All were seen, or there is only this one.
        _queries = null;
        return _backTo = _queriesFrom is { } from && from != Current && all.Contains(from) ? from
            : LastUsed(c => !c.IsPrivate) ?? Previous ?? (Current is { } only ? only.Network.UsualPlace() : null);
    }

    // ---- Windows and where lines go.

    /// <summary>Makes a window for lines of some levels. Null when there is one by that name, or no network yet.</summary>
    public Conversation? AddWindow(string name, Levels levels, ChatNetwork? network = null)
    {
        if (Networks.Count == 0 || Windows.Any(w => w.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        Settings.Windows.Add(new WindowConfig { Name = name, Levels = levels, Network = network?.Config.Id ?? "" });
        PlaceWindows();
        SaveSoon();
        return Windows[^1];
    }

    public void CloseWindow(Conversation window)
    {
        if (window.Window?.IsStatus == true)
        {
            CloseStatus(window);
        }
        else if (window.Window is { } config)
        {
            // What it held gets its own place again.
            Closed(new(window.Network, window.Name, window.Kind) { Window = config, Places = [.. config.Places] });
            config.Places.Clear();
            SoundClosed();
            LookAtList();
            Closing(window);
            Settings.Windows.Remove(config);
            Windows.Remove(window);
            SaveSoon();
        }
    }

    public bool RenameWindow(Conversation window, string name)
    {
        if (window.Window is not { IsStatus: false } config || Windows.Any(w => w != window && w.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        // From now on it is the user's own.
        config.IsFromTalk = false;
        config.Name = window.Name = name;
        SaveSoon();
        return true;
    }

    /// <summary>Lets a window take lines from one network only, or from every one with null.</summary>
    public void BindWindow(Conversation window, ChatNetwork? network)
    {
        if (window.Window is { } config)
        {
            config.Network = network?.Config.Id ?? "";
            window.Network = network ?? window.Network;
            SaveSoon();
        }
    }

    /// <summary>Gives a conversation a number. Whatever had it takes the next free place.</summary>
    public void SetNumber(Conversation conversation, int number)
    {
        foreach (var other in Conversations.Where(c => c.Number == number))
        {
            other.Number = 0;
        }

        conversation.Number = number;
        SaveSoon();
    }

    /// <summary>Makes the windows that are in the settings, and gives each a network that exists.</summary>
    private void PlaceWindows()
    {
        if (Networks.Count == 0)
        {
            foreach (var window in Windows.ToList())
            {
                if (Current == window)
                {
                    Current = null;
                }

                Windows.Remove(window);
            }

            return;
        }

        foreach (var config in Settings.Windows.Where(w => !w.IsStatus || !HasOwnStatus))
        {
            var bound = Networks.FirstOrDefault(n => n.Config.Id == config.Network);
            if (Windows.FirstOrDefault(w => w.Window == config) is not { } window)
            {
                Windows.Add(new Conversation(bound ?? Networks.FirstOrDefault(n => n.IsShown) ?? Networks[0], config.Name, ConversationKind.Window, config) { IsIn = true, OpenedAt = Clock.GetUtcNow() });
            }
            else if (!Networks.Contains(window.Network))
            {
                window.Network = bound ?? Networks[0];
            }
        }
    }

    /// <summary>
    /// Where a line goes, by this rule: first its own channel or chat, unless levels go first and
    /// that doesn't have the level. Then whatever has the level: windows before the rest, and those
    /// of this network before those of all. Then its own after all, then the network, and when the
    /// network was told not to take it, what is open.
    /// </summary>
    internal Conversation Route(ChatNetwork network, Conversation? own, Levels level, Conversation? usual = null)
    {
        bool Has(Conversation c) => (c.Levels & level & Levels.All) != Levels.None;
        if (own is not null && (!Preferences.ChecksLevelFirst || Has(own)))
        {
            return own;
        }

        // Nothing else is asked for every line, so this stays cheap while no window has levels.
        var found = Windows
            .Where(w => Has(w) && (w.Window!.Network.Length == 0 || w.Window.Network == network.Config.Id))
            .OrderBy(w => w.Window!.Network.Length == 0)
            .FirstOrDefault()
            ?? network.Conversations.FirstOrDefault(c => c.IsTalk && Has(c));
        return found ?? own ?? usual ?? (Has(network.Server) || Current is null ? network.Server : Current);
    }

    /// <summary>
    /// The conversation a line belongs to, wherever it is shown. Its network when that
    /// conversation isn't open.
    /// </summary>
    public static Conversation HomeOf(Conversation shown, ChatLine line) =>
        line.Source is { } source ? source.Network.Find(source.Conversation) ?? source.Network.Server : shown;

    /// <summary>Whether a message of the user's own didn't go out, or nobody can tell.</summary>
    public static bool CanSendAgain(ChatLine line) => line is { IsOwn: true, SendState: SendState.Failed or SendState.Unknown };

    /// <summary>Sends one again as what it was, to where it belongs.</summary>
    public static Task<bool> SendAgainAsync(Conversation shown, ChatLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var home = HomeOf(shown, line);
        return home.Network.SayAsync(home, line.Text, line.Kind switch { LineKind.Action => MessageKind.Action, LineKind.Notice => MessageKind.Notice, _ => MessageKind.Message });
    }

    /// <summary>Where a reply to a line goes. Null when it can't be answered.</summary>
    public static Conversation? ReplyPlace(Conversation shown, ChatLine line) =>
        HomeOf(shown, line) is { IsTalk: true } home ? home
        : line.Source is { Conversation.Length: > 0 } source && !source.Network.Rules.IsChannel(source.Conversation)
            ? source.Network.OpenChat(source.Conversation) : null;

    /// <summary>The conversation so many places away, going round at the ends.</summary>
    public Conversation? Neighbor(int step)
    {
        var all = Conversations.ToList();
        if (all.Count == 0)
        {
            return null;
        }

        var at = Current is null ? 0 : all.IndexOf(Current.Buffer);
        return all[(((at + step) % all.Count) + all.Count) % all.Count];
    }

    /// <summary>The next or previous network in the list, at the conversation that was open there last.</summary>
    public Conversation? NeighborNetwork(int step)
    {
        var all = Networks.Where(n => n.IsListed).ToList();
        if (all.Count == 0 || (all.Count == 1 && Current?.Network == all[0]))
        {
            return null;
        }

        var at = Current is null ? 0 : all.IndexOf(Current.Network);
        var to = all[(((at + step) % all.Count) + all.Count) % all.Count];
        return to.LastOpen is { } last && Conversations.Contains(last.Buffer) ? last : to.UsualPlace() ?? to.Server;
    }

    /// <summary>The next conversation with something unread, or the one before: mentions and private messages first.</summary>
    public Conversation? NextWithActivity(bool isBack = false)
    {
        var all = Conversations.ToList();
        if (isBack)
        {
            all.Reverse();
        }

        var at = Current is null ? 0 : all.IndexOf(Current.Buffer) + 1;
        var ordered = all.Skip(at).Concat(all.Take(at)).Where(c => c != Current?.Buffer).ToList();
        return ordered.Find(c => c.Mentions > 0) ?? ordered.Find(c => c.Unread > 0);
    }

    /// <summary>Conversations whose name has what was typed: those that start with it first.</summary>
    public IReadOnlyList<Conversation> Search(string text)
    {
        text = text.Trim();
        static string Bare(Conversation c) => !c.IsTalk ? c.Title : c.Name.TrimStart('#', '&', '+', '!');
        return [.. AllConversations
            .Where(c => Bare(c).Contains(text.TrimStart('#'), StringComparison.CurrentCultureIgnoreCase))
            .OrderBy(c => Bare(c).StartsWith(text.TrimStart('#'), StringComparison.CurrentCultureIgnoreCase) ? 0 : 1)];
    }

    /// <summary>
    /// Opens the conversation that a found message is in, with everything from there on, and gives
    /// the message. Null when the conversation or the message is gone.
    /// </summary>
    public async Task<ChatLine?> OpenAsync(FoundLine found) => (await OpenAsync(found, Ask()))?.Line;

    /// <summary>Where a message was found, and whether the user could still go there after the wait.</summary>
    public async Task<(Conversation Where, ChatLine Line, bool Went)?> OpenAsync(FoundLine found, AskedFrom asked)
    {
        ArgumentNullException.ThrowIfNull(asked);
        if (Networks.FirstOrDefault(n => n.Config.Id == found.NetworkId) is not { } network)
        {
            return null;
        }

        var where = network.Find(found.Conversation);
        if (where is null)
        {
            // A channel that we are no longer in can still be read.
            where = network.Rules.IsChannel(found.Conversation) ? network.OpenLeft(found.Conversation) : network.OpenChat(found.Conversation);
        }

        await where.Loading;
        using var whole = where.StayWhole();
        ChatLine? Look() => found.Line.MessageId is { } id ? where.Find(id)
            : where.Lines.FirstOrDefault(l => l.IsChat && l.Time.ToUnixTimeMilliseconds() == found.Line.Time.ToUnixTimeMilliseconds()
                && l.Sender == found.Line.Sender && l.Text == found.Line.Text);
        var line = Look();
        for (var i = 0; line is null && !where.HasAllStored; i++)
        {
            if (i == 1)
            {
                Announcer.Speak("Loading older messages");
            }

            if (await network.LoadStoredAsync(where, 1000) < 0)
            {
                return null;
            }

            line = Look();
        }

        if (line is null && where.IsTalk && network.IsConnected)
        {
            // What only the bouncer or the server has, as when it was searched there.
            await network.LoadBackToAsync(where, found.Line.Time);
            line = Look();
        }

        return line is null || where.IsClosed ? null : (where, line, GoTo(where, line, asked));
    }

    public bool IsReading(Conversation conversation) => IsActive && IsAt(conversation);

    /// <summary>New messages are in sight. Those behind a dialog are spoken but still unread.</summary>
    public bool Sees(Conversation conversation) => IsReading(conversation) && !HasDialog && IsEndShown();

    /// <summary>The last dialog closed, or the end of the buffer came into view.</summary>
    public void LookedAgain()
    {
        if (Current is { } here && Sees(here))
        {
            here.Buffer.MarkAllRead();
        }
    }

    internal void JoinedChannel(Conversation conversation)
    {
        ShareJoined(conversation);

        // Only one the user just asked for, not all of them after connecting.
        if (_joining is { } wanted && wanted.Network == conversation.Network && wanted.Network.Names.Equals(wanted.Channel, conversation.Name))
        {
            _joining = null;
            if (conversation.Network.Preferences.GoesToJoined && wanted.Asked.CanGo(conversation))
            {
                _isOpeningOrClosing = true;
                Current = conversation;
                _isOpeningOrClosing = false;
                _entered = conversation;
                Announcer.Entered(conversation, "You joined", isResult: true);
            }
            else
            {
                Announcer.Did($"Joined {conversation.Name}");
            }
        }
        else
        {
            Announcer.JoinedToo(conversation);
        }
    }

    /// <summary>A private chat has opened without the user asking for it. Goes there, if they want that and aren't writing.</summary>
    internal void ChatOpened(Conversation chat)
    {
        if (!chat.Network.Preferences.GoesToNewChats || Current == chat || !MayOpen())
        {
            return;
        }

        // This chat is already the first one seen on the way back.
        _queriesFrom = Current;
        _queriesAt = chat;
        _queriesKnown = [chat];
        _queries = [];

        // The message has a sound of its own.
        _isOpeningOrClosing = true;
        Current = chat;
        _isOpeningOrClosing = false;
        Announcer.Entered(chat, $"Private chat with {chat.SpokenTitle}", isResult: true);
    }

    /// <summary>The channel that the user just joined, until it is known who is there.</summary>
    private Conversation? _entered;

    /// <summary>Who is in a channel is known now. One just joined is told about, once.</summary>
    internal void KnowsPeople(Conversation conversation)
    {
        if (_entered == conversation)
        {
            _entered = null;
            Announcer.Entered(conversation, Wording.Count(conversation.People.Count, "user", "users")
                + (conversation.Network.Preferences.SpeaksTopicOnJoin && conversation.Topic is { Length: > 0 } topic ? $". Topic: {topic}" : ""));
            if (conversation.Network.Preferences.SpeaksTopicOnJoin && conversation.TopicSetBy.Length > 0)
            {
                Announcer.Entered(conversation, conversation.TopicSetBy);
            }
        }
    }

    private (ChatNetwork Network, string Channel, AskedFrom Asked)? _joining;

    /// <summary>What was sent from the message box anywhere, oldest first.</summary>
    private readonly List<string> _sent = [];

    /// <summary>What the Up key goes back to in a conversation.</summary>
    public IReadOnlyList<string> SentFrom(Conversation conversation)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        return Preferences.KeepsSentApart ? conversation.Sent : _sent;
    }

    /// <summary>Keeps what was sent for the Up key, unless it has a password in it.</summary>
    public void WasSent(Conversation conversation, string text)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        Remember(conversation, text, !Commands.HasSecret(this, conversation, text));
    }

    /// <summary>
    /// A text didn't get to the server or the paste site, and something else is in the message box by
    /// now. The Up key brings it back.
    /// </summary>
    public void KeepUnsent(Conversation conversation, string text)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        Remember(conversation, text, isKept: true);

        // After what went wrong, which is still being said.
        const string Told = "Your long text is kept. The Up key brings it back";
        conversation.Add(conversation.Network.NewLine(LineKind.Info, Levels.ClientCrap, Told, conversation.Network.Present));
        Trim(conversation);
        Announcer.Say(Told);
    }

    private void Remember(Conversation conversation, string text, bool isKept)
    {
        foreach (var list in new[] { conversation.Sent, _sent })
        {
            list.Remove(text);
            if (isKept)
            {
                list.Add(text);
            }

            if (list.Count > 100)
            {
                list.RemoveAt(0);
            }
        }
    }

    /// <summary>The server sent us from one channel to another.</summary>
    internal void JoinsInstead(ChatNetwork network, string channel, string to)
    {
        if (_joining is { } wanted && wanted.Network == network && network.Names.Equals(wanted.Channel, channel))
        {
            _joining = (network, to, wanted.Asked);
        }

        var at = _joiningInto.FindIndex(j => j.Network == network && network.Names.Equals(j.Channel, channel));
        if (at >= 0)
        {
            _joiningInto[at] = (network, to, _joiningInto[at].With);
        }
    }

    internal void JoinFailed(ChatNetwork network, string channel)
    {
        _joiningInto.RemoveAll(j => j.Network == network && network.Names.Equals(j.Channel, channel));
        if (_joining is { } wanted && wanted.Network == network && network.Names.Equals(wanted.Channel, channel))
        {
            _joining = null;
        }
    }

    /// <summary>Joins channels together and opens the last one asked for.</summary>
    internal Task JoinTogetherAsync(ChatNetwork network, ChannelToJoin[] channels)
    {
        _joining = (network, channels[^1].Name, CommandNow?.Asked ?? Ask());
        return network.JoinAsync(channels);
    }

    /// <summary>Joins a channel, and opens it when we are in.</summary>
    public async Task JoinAsync(ChatNetwork network, string channel, string? key = null)
    {
        var asked = CommandNow?.Asked ?? Ask();
        if (channel.Length > 0 && !network.Rules.IsChannel(channel))
        {
            channel = "#" + channel;
        }

        if (network.Find(channel) is { IsIn: true } known)
        {
            Current = known;
            return;
        }

        _joining = (network, channel, asked);
        await network.JoinAsync(channel, key);
    }

    /// <summary>Connects to a network, and joins a channel there, which opens when we are in.</summary>
    public Task ConnectToJoinAsync(ChatNetwork network, string channel, string? key = null)
    {
        _joining = (network, channel, CommandNow?.Asked ?? Ask());
        network.JoinOnConnecting(channel, key);
        return network.ConnectAsync();
    }

    /// <summary>
    /// The buffers to go back to, for the menu of the program's icon: those used last, the newest
    /// first, and then those with something unread and the others as they are in the list. Without
    /// the open one and without servers.
    /// </summary>
    public IReadOnlyList<Conversation> RecentBuffers(int most)
    {
        var there = Conversations.Where(c => c.Kind != ConversationKind.Server).ToList();
        var known = there.Select(c => c.Buffer).ToHashSet();
        return [.. _used.Where(c => c.Kind != ConversationKind.Server && known.Contains(c.Buffer)).Concat(there.OrderByDescending(c => c.Unread > 0))
            .Select(c => c.Buffer).Where(c => c != Current?.Buffer).Distinct().Take(most)];
    }

    /// <summary>The one that was open last of those that are still there and fit, apart from the open one.</summary>
    private Conversation? LastUsed(Func<Conversation, bool> fits)
    {
        if (_used.Count == 0)
        {
            return null;
        }

        var there = Conversations.ToHashSet();
        return _used.Find(c => c.Buffer != Current?.Buffer && there.Contains(c.Buffer) && fits(c));
    }

    internal void Closing(Conversation conversation)
    {
        _isOpeningOrClosing = true;
        Leaving(conversation);
        _isOpeningOrClosing = false;
        _used.Remove(conversation);
        if (_queriesAt == conversation)
        {
            // Going through the private chats goes on from where closing one leads.
            _queriesAt = Current;
        }
    }

    private void Leaving(Conversation conversation)
    {
        Splits.Close(conversation);
        if (Current == conversation && conversation.IsPart)
        {
            var buffer = conversation.Buffer;
            conversation.IsClosing = true;
            LookAtParts();
            Current = buffer;
        }
        else if (Current == conversation)
        {
            // Rather one in the same window than one that has its own.
            if (Preferences.AfterClosing == AfterClosing.Last && LastUsed(c => !HasOwnWindow(c)) is { } last)
            {
                Current = last;
                return;
            }

            var all = Conversations.Where(c => c == conversation || !HasOwnWindow(c)).ToList();
            var at = all.IndexOf(conversation);
            all.RemoveAt(at);
            Current = at < all.Count && all[at].Network == conversation.Network ? all[at]
                : at > 0 ? all[at - 1] : conversation.Kind == ConversationKind.Server || conversation.Kind == ConversationKind.Window ? all.FirstOrDefault() : conversation.Network.UsualPlace(conversation) ?? all.FirstOrDefault() ?? conversation.Network.Server;
        }
    }

    /// <summary>Remembers what is open, by the name it has now.</summary>
    private void RememberOpen()
    {
        if (Current is { } open && !HasOwnWindow(open))
        {
            (Settings.Window.OpenNetwork, Settings.Window.OpenName) = NamesOf(open);
        }
    }

    internal static (string Network, string Name) NamesOf(Conversation conversation) => conversation.Kind == ConversationKind.Window
        ? ("", conversation.Name) : (conversation.Network.Config.Id, conversation.Kind == ConversationKind.Server ? "" : conversation.Name);

    /// <summary>How many places of closed windows are kept.</summary>
    private const int MostPlaces = 100;

    /// <summary>Puts a conversation that has a window of its own back among the others. False when it has none.</summary>
    internal bool TakeOwnWindow(Conversation conversation)
    {
        if (PlaceOf(conversation) is not { IsOpen: true } place)
        {
            return false;
        }

        TakeOwnWindow(place);
        return true;
    }

    private WindowPlace? PlaceOf(Conversation conversation)
    {
        conversation = conversation.Buffer;
        var (network, name) = NamesOf(conversation);
        return Settings.OwnWindows.Find(p => p.OpenNetwork == network && conversation.Network.Names.Equals(p.OpenName, name));
    }

    /// <summary>The conversation is in a window of its own, and not in the one with all the others.</summary>
    public bool HasOwnWindow(Conversation conversation)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        return Settings.OwnWindows.Count > 0 && PlaceOf(conversation) is { IsOpen: true };
    }

    /// <summary>Gives a conversation a window of its own, and says where that was the last time.</summary>
    public WindowPlace GiveOwnWindow(Conversation conversation)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        conversation = conversation.Buffer;
        if (PlaceOf(conversation) is not { } place)
        {
            var (network, name) = NamesOf(conversation);
            place = new WindowPlace { OpenNetwork = network, OpenName = name, Width = 800, Height = 600 };
            Settings.OwnWindows.Add(place);
            if (Settings.OwnWindows.Count > MostPlaces && Settings.OwnWindows.FindIndex(p => !p.IsOpen && p != place) is >= 0 and var oldest)
            {
                Settings.OwnWindows.RemoveAt(oldest);
            }
        }

        place.IsOpen = true;
        LookAtList();
        Splits.Leave(conversation);
        SaveSometime();
        return place;
    }

    /// <summary>The conversation of a window of its own has another name now, such as a new nick.</summary>
    public void Rename(WindowPlace place, Conversation conversation)
    {
        ArgumentNullException.ThrowIfNull(place);
        ArgumentNullException.ThrowIfNull(conversation);
        if (PlaceOf(conversation) is { } other && other != place)
        {
            Settings.OwnWindows.Remove(other);
        }

        (place.OpenNetwork, place.OpenName) = NamesOf(conversation);
        SaveSometime();
    }

    /// <summary>A window of its own was closed. Where it was is kept for the next time.</summary>
    public void TakeOwnWindow(WindowPlace place)
    {
        ArgumentNullException.ThrowIfNull(place);
        place.IsOpen = false;
        LookAtList();
        SaveSometime();
    }

    private void OnCurrentChanged(Conversation? oldValue, Conversation? newValue)
    {
        var isSameBuffer = oldValue is not null && newValue is not null && oldValue.Buffer == newValue.Buffer;
        newValue?.Buffer.TalkIs(newValue);
        var isBeside = !isSameBuffer && Splits.Of(oldValue) is not null && Splits.Of(newValue) is not null;
        Splits.Follow(newValue?.Buffer);
        if (newValue is { Kind: not ConversationKind.Window })
        {
            newValue.Network.IsShown = true;
            newValue.Network.LastOpen = newValue;
        }

        LookAtList();

        if (newValue is not null)
        {
            RememberOpen();
            SaveSometime();
            _ = newValue.Network.WatchAsync(LoadPlaceAsync(newValue));
        }

        if (!isSameBuffer)
        {
            Leave(oldValue);
            if (oldValue is not null && newValue is not null)
            {
                SoundOpened(newValue.Buffer, isBeside);
            }
        }
        else if (oldValue != newValue && !_isOpeningOrClosing)
        {
            // Typing goes to another channel of the same buffer.
            _backTo = null;
            OwnSound(SoundEvent.SwitchedItem);
        }

        if (oldValue is not null)
        {
            Finding.Unmark(oldValue);
            if (!isSameBuffer)
            {
                _used.RemoveAll(c => c.Buffer == oldValue.Buffer || c.Buffer == newValue?.Buffer);
                _used.Insert(0, oldValue);
                if (_used.Count > MostUsed)
                {
                    _used.RemoveAt(MostUsed);
                }
            }
        }

        Announcer.Forget(newValue);
        Extensions.OnSwitched(newValue);
        LookedAgain();

        if (isSameBuffer && newValue!.IsPart)
        {
            Announcer.Speak($"To {newValue.TalkName}");
        }
    }

    /// <summary>What was unread there is where the next that is unread begins anew.</summary>
    private static void Leave(Conversation? conversation)
    {
        foreach (var one in conversation?.Buffer.Parts.Prepend(conversation.Buffer) ?? [])
        {
            one.ForgetFirstUnread();
        }
    }

    /// <summary>When the user went to another program.</summary>
    private long? _leftAt;

    partial void OnIsActiveChanged(bool value)
    {
        if (value)
        {
            // Before the open one counts as read.
            var missed = Preferences.CatchUpMinutes > 0 && _leftAt is { } left && Clock.GetElapsedTime(left) >= TimeSpan.FromMinutes(Preferences.CatchUpMinutes) ? Missed.Text(this) : null;
            _leftAt = null;
            Announcer.Forget(Current);
            LookedAgain();
            if (missed is not null)
            {
                Announcer.Speak(missed);
            }
        }
        else
        {
            _leftAt = Clock.GetTimestamp();
            Leave(Current);
        }
    }

    // ---- What happened.

    internal void Arrived(Conversation where, ChatLine line, bool isAlert = true)
    {
        var isSpoken = Announcer.Message(where, line);
        LinkPreviews.Arrived(where, line);
        var isPrivate = (line.Level & (Levels.Msgs | Levels.DccMsgs)) != Levels.None;
        if (isAlert && !(isPrivate && LineRedactor.IsKnownService(line.Sender)))
        {
            if ((line.IsMention || isPrivate) && !line.IsOwn && !where.IsMuted)
            {
                (_remindedAt, _reminded) = (Clock.GetTimestamp(), 0);
            }

            // One who wants no notice of mentions still wants those of what they are in.
            Alert(line.IsMention && where.Network.Preferences.NotifiesMentions ? AlertKind.Mention : isPrivate ? AlertKind.PrivateMessage : AlertKind.Message, where, line, isSpoken);
        }
    }

    /// <summary>Why the program has no use for a sound right now, such as while the user sits at another computer, or null when it has.</summary>
    public Func<SoundEvent, string?>? HoldsSound { get; set; }

    /// <summary>Plays the sound for something, if it is on, wanted here and not one too many.</summary>
    /// <param name="isChosen">The user wants it in this place, whatever the profile says.</param>
    /// <param name="isWithAnother">It goes with one that played just now, so it isn't one too many.</param>
    /// <param name="isPreview">The user asked to hear it now, so do not disturb doesn't matter.</param>
    /// <returns>Whether it played.</returns>
    internal bool Sound(SoundEvent sound, Conversation? where, TimeSpan age = default, string? from = null, bool isPrivate = false, bool isChosen = false, bool isWithAnother = false, bool isPreview = false)
    {
        var whyNot = WhySilent(sound, where, from, isPrivate, isChosen || isPreview, isPreview)
            ?? (isWithAnother || _gate.Lets(sound, age) ? null : TooMany)
            ?? HoldsSound?.Invoke(sound)
            ?? (Extensions.OnSound(sound) ? null : "a script or plugin stopped it");
        Debugging.Sounded(Sounds.Of(sound).File, whyNot);
        if (whyNot is not null)
        {
            // Nobody misses one that is off as AppleCat comes.
            if ((Sounds.Of(sound).IsUsuallyOn || Sounds.IsOn(Preferences, sound)) && !(sound == SoundEvent.Typing && where is { HasTypingSound: false }))
            {
                Hearing.NotSounded(where, Sounds.Of(sound).File, whyNot);
            }
        }
        else
        {
            if (sound is SoundEvent.SendFailed or SoundEvent.ConnectFailed or SoundEvent.DccFailed or SoundEvent.IdentifyFailed)
            {
                _failedAt = Clock.GetTimestamp();
            }

            Notify(Sounded, listener => listener(sound));
        }

        return whyNot is null;
    }

    private const string TooMany = "too many sounds at once, or it is about something old";

    /// <summary>When something that went wrong was heard last.</summary>
    private long? _failedAt;

    private readonly Dictionary<SoundEvent, long> _ownAt = [];

    /// <summary>The user goes to another buffer because one opens or closes, which has a sound of its own.</summary>
    private bool _isOpeningOrClosing;

    /// <summary>Plays the sound for what the user did in the program itself: copied something, or came to the first or last message.</summary>
    /// <remarks>A key that is held down does it many times a second, which would be a buzz. So the same one is heard four times a second at most.</remarks>
    public void OwnSound(SoundEvent sound) => OwnSound(sound, sound);

    /// <param name="pace">The sound whose pace it shares.</param>
    private void OwnSound(SoundEvent sound, SoundEvent pace)
    {
        if (!_ownAt.TryGetValue(pace, out var at) || Clock.GetElapsedTime(at) >= TimeSpan.FromMilliseconds(250))
        {
            _ownAt[pace] = Clock.GetTimestamp();
            Sound(sound, null);
        }
    }

    /// <summary>A command of the user's didn't work. What went wrong can have been heard already.</summary>
    internal void CommandFailed()
    {
        if (_failedAt is not { } at || Clock.GetElapsedTime(at) > TimeSpan.FromSeconds(1))
        {
            Sound(SoundEvent.CommandFailed, null);
        }
    }

    /// <summary>The user closed a buffer. Several at once are heard once.</summary>
    internal void SoundClosed() => OwnSound(SoundEvent.BufferClosed);

    /// <summary>Tells one that the user just opened from one that was there.</summary>
    /// <param name="isBeside">It was there already, in another split than the one that the user was at.</param>
    private void SoundOpened(Conversation buffer, bool isBeside)
    {
        var isBack = buffer == _backTo;
        _backTo = null;
        if (_isOpeningOrClosing)
        {
            return;
        }

        var isNew = !buffer.WasShown && Clock.GetUtcNow() - buffer.OpenedAt < TimeSpan.FromSeconds(2)
            && (buffer.Kind == ConversationKind.Window || (buffer.Kind is ConversationKind.Chat or ConversationKind.Direct && !buffer.Lines.Any(l => l.IsChat)));
        buffer.WasShown = true;
        if (isNew)
        {
            OwnSound(SoundEvent.BufferOpened);
            return;
        }

        // The first that is on, from what says most to the one for any buffer.
        var kind = SoundOfGoingTo(buffer);
        SoundEvent[] fitting = isBack ? [SoundEvent.SwitchedBack]
            : [.. isBeside ? [SoundEvent.SwitchedSplit] : Array.Empty<SoundEvent>(), kind, .. kind == SoundEvent.SwitchedEncrypted ? [SoundEvent.SwitchedPrivate] : Array.Empty<SoundEvent>()];
        OwnSound(fitting.FirstOrDefault(s => Sounds.IsOn(Preferences, s), SoundEvent.Switched), SoundEvent.Switched);
    }

    /// <summary>By what is in it: one channel or chat in a buffer of the user's own sounds as it does elsewhere.</summary>
    private static SoundEvent SoundOfGoingTo(Conversation buffer) => buffer switch
    {
        { IsStatus: true } => SoundEvent.SwitchedStatus,
        { Parts.Count: > 1 } => SoundEvent.SwitchedShared,
        { Kind: ConversationKind.Window, Parts: [var only] } => SoundOfGoingTo(only),
        { IsPrivate: true, IsEncrypted: true } => SoundEvent.SwitchedEncrypted,
        { IsPrivate: true } => SoundEvent.SwitchedPrivate,
        { Kind: ConversationKind.Channel } => SoundEvent.SwitchedChannel,
        _ => SoundEvent.SwitchedWindow,
    };

    /// <summary>Plays a sound for the user to hear it, whatever is turned off.</summary>
    /// <param name="files">Those of a theme to try, or null for the sounds in use.</param>
    internal void Hear(SoundEvent sound, IReadOnlyDictionary<SoundEvent, string>? files = null)
    {
        if (files is null)
        {
            Notify(Sounded, listener => listener(sound));
        }
        else
        {
            Notify(SoundTried, listener => listener(sound, files));
        }
    }

    /// <summary>Which run of /soundtheme play goes on, or 0 for none.</summary>
    internal long SoundsToHear { get; set; }

    /// <summary>What the user turned off that a sound needs, or null when nothing holds it back.</summary>
    private string? WhySilent(SoundEvent sound, Conversation? where, string? from, bool isPrivate, bool isChosen, bool isPreview)
    {
        var isAboutUs = isPreview || (!isChosen && sound is SoundEvent.Connected or SoundEvent.Disconnected or SoundEvent.ConnectFailed or SoundEvent.IdentifyFailed or SoundEvent.SendFailed);
        return !Preferences.PlaysSounds ? "sounds are off"
            : !isChosen && !Sounds.IsOn(Preferences, sound) ? "it is off in the sound profile"
            : where is { MutesSounds: true } ? $"sounds are off in {where.Title}"
            : where is { IsMuted: true } ? $"{where.Title} is muted"
            : !isAboutUs && Quiet.SystemMutesSounds ? "the system is quiet"
            : !isAboutUs && Quiet.Holds(from, isPrivate) ? "do not disturb is on"
            : !IsActive && !IsLeaving && !Preferences.PlaysSoundsInBackground ? "AppleCat is in the background"
            : !IsActive && sound == SoundEvent.Typing && !(where?.PlaysTypingInBackground ?? Preferences.PlaysTypingInBackground) ? "typing has no sound in the background"
            : sound == SoundEvent.Typing && where is not null ? where.HasTypingSound ? IsQuiet ? "a script stopped the event" : null : $"typing has no sound from {where.Title} now"
            : where is not null && Sounds.Of(sound).HasPlace && !IsHeard(where) ? $"{where.Title} isn't open"
            : IsQuiet ? "a script stopped the event" : null;
    }

    /// <summary>
    /// Plays the sound that the user chose for a person, where one for a message would be. It is chosen,
    /// so the profile doesn't matter. False when they have none.
    /// </summary>
    internal bool PersonSound(IrcSource who, Conversation where, bool isPrivate, bool isWithAnother = false)
    {
        var nick = who.Name;
        if (PersonSounds.For(Preferences.SoundsOfPeople, who, where, isPrivate) is not { } its)
        {
            return false;
        }

        // One who is wanted everywhere plays as if it were about no conversation.
        var isAnywhere = Preferences.PersonSoundsEverywhere || IsHeard(where);
        if ((where.IsMuted ? "the buffer is muted" : !isAnywhere ? "its buffer isn't open"
            : where.MutesSounds && !Preferences.PersonSoundsWhereMuted ? "sounds are off for its buffer" : null) is { } why)
        {
            Hearing.NotSounded(where, its.Sound, why);
            return true;
        }

        if (PersonSounds.Named(its.Sound) is { } known)
        {
            Sound(known, null, default, nick, isPrivate, isChosen: true, isWithAnother);
        }
        else if (PersonSounds.FileOf(DataFolder, its.Sound) is not { } file)
        {
            if (_lostSounds.Add(its.Sound))
            {
                News(where, $"The sound of {its.Who} is gone: {its.Sound}. /personsound {its.Who} choose finds another");
            }

            return false;
        }
        else if ((Quiet.Holds(nick, isPrivate) ? "do not disturb is on"
            : isWithAnother || _gate.Lets(isPrivate ? SoundEvent.Private : SoundEvent.Message) ? null : TooMany) is { } held)
        {
            Hearing.NotSounded(where, its.Sound, held);
        }
        else
        {
            // Many at once are held back like the sound that it is in the place of.
            SoundFile(file, nick);
        }

        return true;
    }

    /// <summary>Sounds that the user was told are missing.</summary>
    private readonly HashSet<string> _lostSounds = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Plays a sound for the user to hear which it is, one of AppleCat's or a file.</summary>
    internal void TryPersonSound(string sound, string about)
    {
        _lostSounds.Remove(sound);
        if (PersonSounds.Named(sound) is { } known)
        {
            Sound(known, null, isPreview: true);
        }
        else if (PersonSounds.FileOf(DataFolder, sound) is { } file)
        {
            SoundFile(file, about, isPreview: true);
        }
    }

    /// <summary>The links in a line, as the user wants them. Only what people say has e-mail addresses: in other lines it is where someone is from.</summary>
    public ImmutableArray<Link> LinksOf(ChatLine line, ServerRules rules)
    {
        ArgumentNullException.ThrowIfNull(line);
        return Links.Find(line.ShownPlainText, rules, line.IsChat && Preferences.LinksMail);
    }

    /// <summary>
    /// Why a link may be fake, or null. What opens a link uses <see cref="OpeningOf"/>, which has more to
    /// ask about.
    /// </summary>
    public LinkWarning? WarningAbout(string target) => Preferences.GuardsLinks ? LinkGuard.Check(target, Preferences.TrustedSites, Preferences.UnwantedSites) : null;

    /// <summary>What to add after "Copied" when a link in the text may be fake: nothing for most.</summary>
    public string CopyNotice(string text) => Preferences.GuardsLinks && LinkGuard.CheckText(text, Preferences.TrustedSites, Preferences.UnwantedSites) is { } warning ? ". " + warning.Notice : "";

    /// <summary>Shows the picture of a message in a window. Returns why it couldn't, or null.</summary>
    public async Task<string?> ShowPictureAsync(Conversation where, ChatLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (!Can(ClientAbility.Pictures))
        {
            return "This program can't show pictures";
        }

        if (line.Preview is not { Image.IsEmpty: false })
        {
            if (LinkPreviews.LinkIn(line) is null)
            {
                return "There is no picture in this message";
            }

            // The site can take its time.
            Announcer.Speak("Getting the picture");
        }

        return await LinkPreviews.PictureOfAsync(where, line) is not { } picture ? "No picture found. Only PNG, JPEG, GIF and WebP are shown"
            : Client?.ShowPicture(picture) == true ? null : "This program can't show pictures";
    }

    /// <summary>Plays the file of a script or plugin, under the same settings as AppleCat's own sounds. False when it stays silent.</summary>
    internal bool SoundFile(string path, string about, bool isPreview = false)
    {
        if ((!Preferences.PlaysSounds ? "sounds are off" : !IsActive && !Preferences.PlaysSoundsInBackground ? "AppleCat is in the background"
            : IsQuiet ? "a script stopped the event" : !isPreview && Quiet.SystemMutesSounds ? "the system is quiet" : null) is { } why)
        {
            Hearing.NotSounded(null, Path.GetFileName(path), why);
            return false;
        }

        Notify(FileSounded, listener => listener(path, about));
        return true;
    }

    /// <summary>The messages and events of a conversation have their sounds.</summary>
    internal bool IsHeard(Conversation where) => !where.IsMuted && (IsAt(where) || Preferences.SoundPlace == SoundPlace.All);

    internal void Trim(Conversation conversation)
    {
        if (conversation.Lines.Count > Preferences.ScrollbackLines && !conversation.IsStayingWhole && !IsBeingReadAbove(conversation.Buffer))
        {
            conversation.Trim();
        }
    }

    internal void TellRaw(ChatNetwork network, RawLineEvent line) => RawLine?.Invoke(network, line);

    /// <summary>Whom servers should hold back has changed.</summary>
    internal void SilenceAll()
    {
        foreach (var network in Networks)
        {
            network.Silence();
        }
    }

    internal void TellWhois(ChatNetwork network, WhoisEvent whois) => WhoisArrived?.Invoke(network, whois);

    internal void TellListed(ChatNetwork network) => Notify(ChannelsListed, listener => listener(network));

    /// <summary>Asks whether to trust it, when that would help. Otherwise the line about the connection says what is wrong.</summary>
    internal void AskAboutCertificate(ChatNetwork network, CertificateRefusedException certificate)
    {
        if (certificate is { CanBeAccepted: true, Fingerprint.Length: > 0 })
        {
            CertificateAsked?.Invoke(new CertificateQuestion(network, certificate));
        }
    }

    /// <summary>Shows a list in a window, or writes its rows into the open conversation where there are none.</summary>
    public void ShowList(ListContent list)
    {
        ArgumentNullException.ThrowIfNull(list);
        if (Client?.ShowList(list) == true)
        {
            return;
        }

        if ((Current ?? Networks.FirstOrDefault()?.Server) is { } here)
        {
            string[] lines = list.Rows.Count == 0 ? [list.Empty] : [.. list.Rows.Select(r => r.Text)];
            Write(here, [$"{list.Title}:", .. lines]);
        }
    }

    /// <summary>Shows a window with texts and buttons, or writes its texts into the open conversation where there are none.</summary>
    public void ShowScreen(ScreenContent screen)
    {
        ArgumentNullException.ThrowIfNull(screen);
        if (Client?.ShowScreen(screen) != true && (Current ?? Networks.FirstOrDefault()?.Server) is { } here)
        {
            Write(here, [screen.Title, .. screen.Parts.SelectMany(p => p.Whole.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))]);
        }
    }

    /// <summary>Shows a text in Markdown as a page, or as lines in the open conversation where there are no windows.</summary>
    public void ShowPage(string title, string markdown)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        if (Client?.ShowPage(title, markdown) != true && (Current ?? Networks.FirstOrDefault()?.Server) is { } here)
        {
            Write(here, [title, .. markdown.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)]);
        }
    }

    /// <summary>
    /// Shows lines that only the user sees, and reads them as one, as they stand. More of the same
    /// can wait for its turn, so that it doesn't cut off what came before.
    /// </summary>
    public void Write(Conversation here, IEnumerable<string> texts, bool isSpoken = true, bool interrupts = true)
    {
        ArgumentNullException.ThrowIfNull(here);
        ArgumentNullException.ThrowIfNull(texts);
        if (IsHushed)
        {
            if (isSpoken)
            {
                Hearing.NotSpoken(here, texts.FirstOrDefault() ?? "", Hushed);
            }

            return;
        }

        List<string> said = [];
        foreach (var text in texts)
        {
            var line = here.Network.NewLine(LineKind.Info, Levels.ClientCrap, text, here.Network.Present);
            here.Add(line);
            said.Add(Wording.Answered(line));
        }

        Trim(here);
        if (isSpoken && said.Count > 0)
        {
            Action<string> say = interrupts ? Announcer.Speak : Announcer.Hint;
            say(Wording.Sentences(said));
        }
    }

    /// <summary>The same for something that the user may not have asked for, which is as quiet as the rest.</summary>
    internal void News(Conversation where, string text, bool isSpoken = true)
    {
        if (IsHushed)
        {
            Hearing.NotSpoken(where, text, Hushed);
            return;
        }

        var line = where.Network.NewLine(LineKind.Info, Levels.ClientCrap, text, where.Network.Present);
        where.Add(line);
        Trim(where);
        if (isSpoken)
        {
            Announcer.Did(Wording.Answered(line));
        }
    }

    /// <summary>
    /// Answers a command with one line in the message list, which can be read again there, and speaks
    /// it as it stands. One that was just added is only spoken. What is spoken can be more than the
    /// line has, such as everything that was listed before it.
    /// </summary>
    internal void Reply(Conversation where, string text, string? spoken = null)
    {
        if (IsHushed)
        {
            Hearing.NotSpoken(where, text, Hushed);
            return;
        }

        var line = where.Lines.TakeLast(3).FirstOrDefault(l => l.Text == text && Clock.GetUtcNow() - (l.ArrivedAt ?? l.Time) < TimeSpan.FromSeconds(2));
        if (line is null)
        {
            line = where.Network.NewLine(LineKind.Info, Levels.ClientCrap, text, where.Network.Present);
            line.IsCopyOfSecret = where.HasSecrets;
            where.Add(line);
            Trim(where);
        }

        Announcer.AnswerAs(text, spoken ?? Wording.Answered(line));
    }

    internal void AskWindow(WindowRequest request, Conversation conversation, string text)
    {
        // What is said while a window is open isn't the answer to the command that opened it.
        var act = _command.Value;
        _command.Value = null;
        try
        {
            WindowAsked?.Invoke(request, conversation, text);
        }
        finally
        {
            _command.Value = act;
        }
    }

    private readonly HashSet<(Type Kind, string Message)> _listenerProblems = [];

    /// <summary>One window that can't play a sound or show a notice mustn't stop the others or the work itself.</summary>
    internal void Notify<T>(T? listeners, Action<T> call, bool reports = true) where T : Delegate
    {
        foreach (var listener in Delegate.EnumerateInvocationList(listeners))
        {
            try
            {
                call(listener);
            }
#pragma warning disable CA1031 // A program can fail in its own ways.
            catch (Exception e)
#pragma warning restore CA1031
            {
                if (_listenerProblems.Add((e.GetType(), e.Message)))
                {
                    if (reports)
                    {
                        Report(e);
                    }
                    else
                    {
                        ErrorLog.Write(e);
                    }
                }
            }
        }
    }

    internal void Report(Exception e) => Notify(Failed, listener => listener(e), reports: false);

    // ---- Saving, and time.

    /// <summary>Call once a second or so.</summary>
    public void Tick()
    {
        foreach (var network in Networks.ToList())
        {
            network.Tick();
        }

        Quiet.Tick();
        foreach (var conversation in Networks.SelectMany(n => n.Conversations).Concat(Windows).ToList())
        {
            conversation.EndMute();
        }

        AutoAway.Tick();
        CloseOldChats();
        CheckZone();
        var now = Clock.GetUtcNow();
        if (Preferences.Ignored.Exists(i => IgnoredLines.Parse(i).Until <= now))
        {
            Preferences.Ignored = IgnoredLines.Current(Preferences.Ignored, now);
            SaveSoon();
        }

        Hearing.Tick();
        Announcer.Tick();
        Remind();
        TellTest();
        RunTimers();
        Later.Tick();
        Extensions.Tick();
        Extensions.Reload();
        Catalog.Tick();
        Uploads.Tick();
        Files.Tick();
        if (_log.TakeProblem() is { } problem && IsNews(problem, ref _logProblem))
        {
            Announcer.Problem("The text log can't be written: " + problem);
        }

        if (_log.TakeRecovery())
        {
            _logProblem = null;
            Announcer.Problem("The waiting lines are in the text log now");
        }

        if (History.TakeProblem() is { } trouble && IsNews(trouble, ref _historyProblem))
        {
            Announcer.Problem(trouble);
        }

        if ((_hasAskedForPasswords || Secrets is not MovableSecrets) && Secrets.Problem is { } lost && lost != _secretProblem)
        {
            _secretProblem = lost;
            Announcer.Problem(lost);
        }

        if (Clock.GetElapsedTime(_forgotAt) > TimeSpan.FromHours(6) || (_waitingForTime && Clock.GetElapsedTime(StartedAt) >= TimeSpan.FromDays(1)))
        {
            _ = ForgetOldAsync();
        }

        if ((_saveAt is { } at && Clock.GetElapsedTime(at) > TimeSpan.FromSeconds(2))
            || (_saveSometimeAt is { } since && Clock.GetElapsedTime(since) > TimeSpan.FromMinutes(1)))
        {
            _ = SaveAsync();
        }
    }

    /// <summary>Runs a command every so often. One by the same name makes way for it.</summary>
    public void StartTimer(string name, string text, TimeSpan every, int times, Conversation where)
    {
        Timers.RemoveAll(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        Timers.Add(new CommandTimer { Name = name, Text = text, Every = every, Left = times, Where = where, At = Clock.GetTimestamp(), IsOfScript = IsScriptActing });
        TimersChanged?.Invoke();
    }

    /// <summary>Stops a timer, or says that there is none by that name any more.</summary>
    public bool StopTimer(string name)
    {
        var isStopped = Timers.RemoveAll(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) > 0;
        if (isStopped)
        {
            TimersChanged?.Invoke();
        }

        return isStopped;
    }

    /// <summary>Stops all timers.</summary>
    public void StopTimers()
    {
        Timers.Clear();
        TimersChanged?.Invoke();
    }

    private long? _zoneCheckedAt;
    private string _zone = TimeZoneInfo.Local.Id;

    /// <summary>Someone who travels gets the times of where they are: .NET asks for the zone only once.</summary>
    private void CheckZone()
    {
        if (_zoneCheckedAt is { } at && Clock.GetElapsedTime(at) < TimeSpan.FromMinutes(1))
        {
            return;
        }

        _zoneCheckedAt = Clock.GetTimestamp();
        TimeZoneInfo.ClearCachedData();
        if (TimeZoneInfo.Local.Id == _zone)
        {
            return;
        }

        _zone = TimeZoneInfo.Local.Id;
        foreach (var conversation in Networks.SelectMany(n => n.Conversations).Concat(Windows))
        {
            conversation.RefreshDays();
            foreach (var line in conversation.Lines)
            {
                line.Changed();
            }
        }
    }

    private void RunTimers()
    {
        // A command can start and stop timers itself.
        foreach (var timer in Timers.Where(t => Clock.GetElapsedTime(t.At) >= t.Every).ToList())
        {
            if (!Timers.Contains(timer))
            {
                continue;
            }

            var network = timer.Where.Network;
            if (!Networks.Contains(network))
            {
                // Nothing that it does could go anywhere.
                StopTimer(timer.Name);
                continue;
            }

            var where = timer.Where;
            if (where.Kind == ConversationKind.Window)
            {
                if (!Windows.Contains(where))
                {
                    StopTimer(timer.Name);
                    Announcer.Did($"Timer {timer.Name} stopped because {where.Name} was closed");
                    continue;
                }
            }
            else if (!network.Conversations.Contains(where))
            {
                // Use the server just this time. The buffer may open again later.
                where = network.Find(where.Name) ?? network.Server;
                if (where != network.Server)
                {
                    timer.Where = where;
                }
            }

            timer.At = Clock.GetTimestamp();
            if (timer.Left > 0 && --timer.Left == 0)
            {
                Timers.Remove(timer);
            }

            TimersChanged?.Invoke();
            _ = timer.IsOfScript ? AsScriptAsync(() => Commands.DoAsync(this, where, timer.Text)) : Commands.DoAsync(this, where, timer.Text);
        }
    }

    /// <summary>Saves the settings in a moment, together with whatever else changes until then.</summary>
    public void SaveSoon() => _saveAt ??= Clock.GetTimestamp();

    /// <summary>Saves within a minute, for what changes all the time and is no great loss.</summary>
    internal void SaveSometime() => _saveSometimeAt ??= Clock.GetTimestamp();

    private long? _saveSometimeAt;
    private (string Text, long At)? _historyProblem;
    private (string Text, long At)? _savingProblem;

    /// <summary>What keeps going wrong is said again after a while: messages are being lost.</summary>
    private bool IsNews(string problem, ref (string Text, long At)? told)
    {
        if (told is { } before && before.Text == problem && Clock.GetElapsedTime(before.At) < TimeSpan.FromMinutes(10))
        {
            return false;
        }

        told = (problem, Clock.GetTimestamp());
        return true;
    }

    private string? _secretProblem;

    /// <summary>Only for a system sign-out that cannot wait for another turn of the main loop.</summary>
    public void SaveNow() => Save(static (store, settings) =>
    {
        store.Save(settings);
        return Task.CompletedTask;
    }).GetAwaiter().GetResult();

    /// <summary>Saves the settings while the window goes on, however slow the disk is.</summary>
    private Task<string?> SaveAsync() => Save(static (store, settings) => store.SaveAsync(settings));

    /// <summary>Saves while the window goes on. Returns the problem for the caller to tell, or null.</summary>
    public Task<string?> SaveNowAsync() => Save(static (store, settings) => store.SaveAsync(settings), tells: false);

    private async Task<string?> Save(Func<SettingsStore, Settings, Task> save, bool tells = true)
    {
        _saveAt = _saveSometimeAt = null;
        RememberOpen();
        Settings.Splits = Splits.Save();
        foreach (var network in Networks)
        {
            network.Remember();
        }

        try
        {
            if (_store is not null)
            {
                var settings = WithoutSecrets();
                Uploads.KeepDrafts(settings);
                await save(_store, settings);
                _savingProblem = null;
            }

            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
        {
            // A virus scanner can be in the way for a moment.
            _saveSometimeAt ??= Clock.GetTimestamp();
            if (tells && IsNews(e.Message, ref _savingProblem))
            {
                Report(e);
                Announcer.Problem("Settings couldn't be saved: " + e.Message);
            }

            return e.Message;
        }
    }

    /// <summary>
    /// The settings for their file, which anyone can read. What is sent on connecting, and commands
    /// of the user's own, go where the passwords are when they have any in them.
    /// </summary>
    internal Settings WithoutSecrets()
    {
        var safe = Settings.Copy();
        _ofTerminal?.Separate(safe.Preferences);
        foreach (var network in safe.Networks)
        {
            var isSecret = network.CommandsOnConnect.Exists(Commands.HasSecret);
            KeepSecret(Core.Secrets.Commands(network.Id), isSecret ? string.Join('\n', network.CommandsOnConnect) : null);
            network.CommandsOnConnect = isSecret ? [] : network.CommandsOnConnect;
        }

        var hidden = safe.Aliases.Where(a => Commands.HasSecret(a.Value)).ToDictionary(a => a.Key, a => a.Value);
        KeepSecret(Core.Secrets.Aliases, hidden.Count == 0 ? null : string.Join('\n', hidden.Select(a => $"{a.Key} {a.Value}")));
        foreach (var name in hidden.Keys)
        {
            safe.Aliases.Remove(name);
        }

        var keys = safe.Preferences.CommandKeys.Where(k => Commands.HasSecret(k.Value)).ToDictionary(k => k.Key, k => k.Value);
        KeepSecret(Core.Secrets.CommandKeys, keys.Count == 0 ? null : string.Join('\n', keys.Select(k => $"{k.Key}\t{k.Value}")));
        foreach (var name in keys.Keys)
        {
            safe.Preferences.CommandKeys.Remove(name);
        }

        return safe;
    }

    private void KeepSecret(string name, string? value)
    {
        if (Secrets.Find(name) != value)
        {
            Secrets.Keep(name, value);
        }
    }

    private void FindSecrets()
    {
        foreach (var network in Settings.Networks)
        {
            if (Secrets.Find(Core.Secrets.Commands(network.Id)) is { } commands)
            {
                network.CommandsOnConnect = [.. commands.Split('\n')];
            }
        }

        foreach (var alias in (Secrets.Find(Core.Secrets.Aliases) ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var (name, body) = CommandCall.Split(alias);
            Settings.Aliases.TryAdd(name, body);
        }

        foreach (var key in (Secrets.Find(Core.Secrets.CommandKeys) ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var (chord, command) = key.Split('\t', 2) is [var keys, var typed] ? (keys, typed) : CommandCall.Split(key);
            if (chord.EndsWith(',') && !key.Contains('\t', StringComparison.Ordinal))
            {
                // Before there was a tab between them, only the first of two keys was taken for the shortcut.
                var (second, rest) = CommandCall.Split(command);
                (chord, command) = ($"{chord} {second}", rest);
            }

            Preferences.CommandKeys.TryAdd(chord, command);
        }
    }

    /// <summary>Uses changed preferences everywhere.</summary>
    public void ApplyPreferences()
    {
        if (Client is null || Can(ClientAbility.Windows))
        {
            ColorThemes.FollowSystem(Preferences, DataFolder, IsSystemDark);
        }

        SilenceAll();
        foreach (var conversation in Networks.SelectMany(n => n.Conversations).Concat(Windows))
        {
            if (conversation.Lines.Count > 0 && conversation.Lines[0].Kind == LineKind.Day != Preferences.ShowsDays)
            {
                conversation.RefreshDays();
            }

            conversation.RefreshGroups();
            conversation.OrderPeople();
            conversation.TellTyping();
            foreach (var line in conversation.Lines)
            {
                line.Changed();
            }
        }

        if (_forgot != HistoryLimits.Of(Preferences))
        {
            _ = CheckLimitsAsync();
        }

        foreach (var network in Networks)
        {
            network.ForgetPreferences();
        }

        LookAtList();
        PreferencesChanged?.Invoke();
        SaveSoon();
    }

    /// <summary>Closes private chats in which nothing happened for as long as the user set.</summary>
    private void CloseOldChats()
    {
        if (Preferences.ChatsCloseAfter <= 0)
        {
            return;
        }

        var before = Clock.GetUtcNow() - TimeSpan.FromMinutes(Preferences.ChatsCloseAfter);
        foreach (var chat in Networks.SelectMany(n => n.Conversations).Where(c => c is { Kind: ConversationKind.Chat, IsPinned: false, IsProtected: false, Unread: 0, Draft.Length: 0, Waiting.Count: 0 }
            && c != Current && !c.IsPart && !HasOwnWindow(c) && Splits.Of(c) is null && c.OpenedAt < before && !(c.Lines.LastOrDefault()?.Time > c.Network.ServerTime.AddMinutes(-Preferences.ChatsCloseAfter))).ToList())
        {
            _ = chat.Network.CloseAsync(chat, isByUser: false);
        }
    }

    /// <summary>How long to wait for each save and for servers to say goodbye.</summary>
    public TimeSpan LeavingLimit { get; set; } = TimeSpan.FromSeconds(7);

    /// <summary>
    /// Puts what was said on the disk when AppleCat is about to crash. Nothing can be kept after
    /// this. Any thread may call it, as the one that all else runs on may be the one that failed.
    /// </summary>
    public void Rescue(TimeSpan limit) => Task.WaitAll([History.DisposeAsync().AsTask(), _log.DisposeAsync().AsTask()], limit);

    /// <summary>AppleCat is ending.</summary>
    internal bool IsLeaving { get; private set; }

    /// <summary>Leaves every network and saves everything.</summary>
    public async ValueTask DisposeAsync()
    {
        // Once for all networks, and at once: the program can be gone before a server answers.
        IsLeaving = true;
        if (Networks.Any(n => n.IsConnected))
        {
            Finish(() => Sound(SoundEvent.Disconnected, null));
        }

        // Give the extensions one second for all the quit messages together, before they go away.
        var quits = new Dictionary<ChatNetwork, (long? Ready, string Text)>();
        await FinishAsync(() => Task.WhenAll(Networks.Where(n => n.IsConnected).ToList().Select(async n =>
        {
            var ready = n.ReadyAt;
            quits[n] = (ready, await n.QuitMessageAsync());
        })));

        Finish(Extensions.UnloadAll);
        Finish(Catalog.Dispose);
        await FinishAsync(() => Files.StopAllAsync());
        Finish(() => DirectChats.StopAll());
        Finish(Programs.CloseAll);
        SoundsToHear = 0;
        Finish(RawLog.Dispose);
        await FinishAsync(() => SaveAsync().WaitAsync(LeavingLimit));

        await FinishAsync(() => LeaveAllAsync().WaitAsync(LeavingLimit));
        Finish(() => StopImportingLog());
        Settings.IsRunning = false;
        await FinishAsync(LastSaveAsync);
        try
        {
            await History.DisposeAsync();
        }
        finally
        {
            await _log.DisposeAsync();
        }

        // However one step goes wrong, what was said still has to get to the disk.
#pragma warning disable CA1031
        void Finish(Action action)
        {
            try
            {
                action();
            }
            catch (Exception e)
            {
                Report(e);
            }
        }

        async Task FinishAsync(Func<Task> action)
        {
            try
            {
                await action();
            }
            catch (Exception e)
            {
                Report(e);
            }
        }
#pragma warning restore CA1031

        async Task LastSaveAsync()
        {
            string? problem;
            try
            {
                problem = await SaveNowAsync().WaitAsync(LeavingLimit);
            }
            catch (TimeoutException e)
            {
                problem = e.Message;
            }

            if (problem is not null)
            {
                await Task.Run(() => ErrorLog.Unsaved(problem)).WaitAsync(LeavingLimit);
            }
        }

        async Task LeaveAllAsync()
        {
            await AwayKept.SaveAsync();
            await Task.WhenAll(Networks.Select(async n =>
            {
                await n.Otr.EndAllAsync();
                await n.DisconnectAsync(n.IsConnected && quits.TryGetValue(n, out var quit) && n.ReadyAt == quit.Ready ? quit.Text : "");
            }));
            foreach (var network in Networks)
            {
                await network.DisposeAsync();
            }
        }
    }
}
