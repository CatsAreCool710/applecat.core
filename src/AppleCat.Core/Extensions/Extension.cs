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
using AppleCat.Irc.Net;
using AppleCat.Irc.Session;

namespace AppleCat.Core.Extensions;

/// <summary>
/// A plugin: a public class with a constructor that takes nothing, in a library of its own in the
/// plugins folder. It runs with all the rights that AppleCat has. If it is <see cref="IDisposable"/>
/// too, it is disposed of when it is unloaded.
/// </summary>
public interface IPlugin
{
    /// <summary>Called once, when it is loaded. What is added here is gone again after unloading.</summary>
    void Start(Extension applecat);
}

/// <summary>What the user chose for a script or plugin.</summary>
public sealed class ExtensionConfig
{
    /// <summary>It is loaded when AppleCat starts.</summary>
    public bool IsOn { get; set; }

    /// <summary>The settings it added, where they aren't as usual.</summary>
    public Dictionary<string, string> Values { get; set; } = [];

    /// <summary>Where its files came from, when AppleCat installed them.</summary>
    public ExtensionOrigin? Origin { get; set; }

    /// <summary>The names under which its actions have keys that the user chose, as of when it was last unloaded.</summary>
    public List<string>? Shortcuts { get; set; }

    /// <summary>When it was removed, while its data is still here.</summary>
    public DateTimeOffset? RemovedAt { get; set; }

    /// <summary>What it was, since a name alone doesn't tell.</summary>
    public bool? WasPlugin { get; set; }
}

/// <summary>A command of a script or plugin, with what Tab offers for the word after those typed so far.</summary>
public sealed record ExtensionCommand(Command Command, Func<Conversation, IReadOnlyList<string>, IEnumerable<string>?>? Complete)
{
    /// <summary>What can be typed, each with what it does, for /help.</summary>
    public ImmutableArray<(string Text, string About)> Forms { get; init; } = [];
}

/// <summary>
/// One script or plugin, and everything that it added to AppleCat. All of it runs on the thread of
/// the interface, so nothing here may take long. For everything else there is <see cref="App"/>.
/// </summary>
public sealed partial class Extension
{
    private readonly ExtensionList _all;
    private readonly List<Action> _unloading = [];
    private readonly List<ExtensionSetting> _settings = [];
    private readonly List<(ExtensionSetting Setting, Func<Conversation, bool>? IsFor)> _conversationSettings = [];
    private ExtensionConfig? _config;
    private int _lastTimer;

    internal Extension(ExtensionList all, string name, bool isPlugin, string dataFolder)
    {
        _all = all;
        Name = name;
        Title = name;
        IsPlugin = isPlugin;
        DataFolder = dataFolder;
    }

    public string Name { get; }

    public bool IsPlugin { get; }

    public ChatApp App => _all.App;

    /// <summary>A folder of its own to keep things in. It may have to be made first.</summary>
    public string DataFolder { get; }

    public ExtensionConfig Config => _all.ConfigOf(Name);

    internal List<Hook<Func<ChatNetwork, IrcEvent, IrcEvent?>>> Events { get; } = [];

    internal List<Hook<Func<Conversation, string, string?>>> Typed { get; } = [];

    internal List<Hook<Func<Conversation, string, string?>>> Sending { get; } = [];

    internal List<Hook<Func<string, string?>>> Spoken { get; } = [];

    internal List<Hook<Func<SoundEvent, bool>>> Sounds { get; } = [];

    internal List<Hook<Action<Conversation, ChatLine>>> Lines { get; } = [];

    internal List<Hook<Action<Conversation?>>> Switched { get; } = [];

    internal List<Hook<Func<Conversation, string, string, IReadOnlyList<string>, IReadOnlyList<string>>>> Completing { get; } = [];

    internal List<Hook<Func<Conversation, ChatLine, Treatment>>> Showing { get; } = [];

    internal List<Hook<Action<FileTransfer>>> Files { get; } = [];

    internal List<Hook<Func<ChatNetwork, CancellationToken, Task<FreshSecrets?>>>> Connecting { get; } = [];
    internal List<Hook<Func<IReadOnlySet<string>, Task>>> Preparing { get; } = [];

    internal HashSet<string> Capabilities { get; } = new(StringComparer.OrdinalIgnoreCase);

    internal List<Hook<Action<string, Conversation?>>> SettingChanged { get; } = [];

    internal List<ExtensionCommand> OwnCommands { get; } = [];

    /// <summary>The commands it added.</summary>
    public IReadOnlyList<ExtensionCommand> Commands => OwnCommands;

    internal List<ClientAction> Actions { get; } = [];

    internal List<NamedSetting<Preferences>> Settings { get; } = [];

    internal List<ExtensionTimer> Timers { get; } = [];

    /// <summary>It listens to every line, so networks have to report them.</summary>
    internal bool WantsRawLines { get; set; }

    internal bool IsUnloaded { get; private set; }

    /// <summary>The names of the events that a script listens to.</summary>
    internal List<string> ListensTo { get; } = [];

    /// <summary>What a script uses outside AppleCat: what its text names, and whatever else it turned out to use.</summary>
    internal SortedSet<string> Uses { get; } = [];

    internal void CheckLoaded()
    {
        if (IsUnloaded)
        {
            throw new InvalidOperationException($"{Name} is unloaded");
        }
    }

    private void Listen<T>(List<Hook<T>> hooks, T handler, int priority)
    {
        CheckLoaded();
        hooks.Add(new(handler, priority));
    }

    // ---- Listening. A higher priority goes first.

    /// <summary>
    /// Sees everything that happens before AppleCat does. Give back the event, changed or not, or
    /// null to stop it: a message is then as if it never came, and of anything else, such as
    /// someone leaving, nothing is shown, spoken or played.
    /// </summary>
    public void OnEvent<T>(Func<ChatNetwork, T, IrcEvent?> handler, int priority = 0) where T : IrcEvent =>
        Listen(Events, (network, e) => e is T one ? handler(network, one) : e, priority);

    /// <summary>What the user typed, before it is done or sent. Give back the text, changed or not, or null to stop it.</summary>
    public void OnTyped(Func<Conversation, string, string?> handler, int priority = 0) => Listen(Typed, handler, priority);

    /// <summary>A message on its way out, whether it was typed or comes from a command.</summary>
    public void OnSending(Func<Conversation, string, string?> handler, int priority = 0) => Listen(Sending, handler, priority);

    /// <summary>What is about to be spoken.</summary>
    public void OnSpoken(Func<string, string?> handler, int priority = 0) => Listen(Spoken, handler, priority);

    /// <summary>A sound that is about to play. False stops it.</summary>
    public void OnSound(Func<SoundEvent, bool> handler, int priority = 0) => Listen(Sounds, handler, priority);

    /// <summary>A new line in a conversation. Those from the history don't count.</summary>
    public void OnLine(Action<Conversation, ChatLine> handler, int priority = 0) => Listen(Lines, handler, priority);

    /// <summary>Another conversation was opened.</summary>
    public void OnSwitched(Action<Conversation?> handler, int priority = 0) => Listen(Switched, handler, priority);

    /// <summary>What Tab offers. Given are the text before the word, the word, and the choices, likeliest first.</summary>
    public void OnComplete(Func<Conversation, string, string, IReadOnlyList<string>, IReadOnlyList<string>> handler, int priority = 0) =>
        Listen(Completing, handler, priority);

    public void OnUnload(Action handler)
    {
        CheckLoaded();
        _unloading.Add(handler);
    }

    /// <summary>
    /// Asked for a password each time before a network connects, also by itself, for a server whose
    /// passwords don't last. Give null for a network that isn't yours: then the next one is asked, and at
    /// last the password in the network's settings goes. What you give is used once and kept nowhere.
    /// When it fails, AppleCat says why and tries again later, except after a
    /// <see cref="Irc.Net.SignInNeededException"/>. It isn't asked for networks behind a bouncer.
    /// </summary>
    public void OnConnecting(Func<ChatNetwork, CancellationToken, Task<FreshSecrets?>> handler, int priority = 0)
    {
        ArgumentNullException.ThrowIfNull(handler);
        Connecting.Add(new(handler, priority));
        _all.UpdateConnecting();
    }

    /// <summary>
    /// Called with the names of your variables, such as track, before a text with them is filled in: one
    /// of the user's, for a key, an alias or a message. For values that take time to look up, so that
    /// nothing waits while they are. After ten seconds the text is filled in with what there is. It
    /// isn't called for what your extension says itself.
    /// </summary>
    public void OnVariablesWanted(Func<IReadOnlySet<string>, Task> handler, int priority = 0) => Listen(Preparing, handler, priority);

    internal bool HasVariable(string name) => _variables.Contains($"{VariableSpace}.{name}");

    /// <summary>
    /// Has AppleCat use an extension of the server that it doesn't know, wherever one is offered by that
    /// name. What it brings is in the <see cref="IrcEvent.Tags"/> of events, and in <see cref="ServerReplyEvent"/>.
    /// </summary>
    public void WantCapability(string name)
    {
        CheckLoaded();
        if (string.IsNullOrWhiteSpace(name) || name.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) || name[0] is '-' or ':')
        {
            throw new ArgumentException($"{name} can't be the name of a server's extension", nameof(name));
        }

        Capabilities.Add(name);
        _all.UpdateConnecting();
        App.AskCapability(name);
    }

    /// <summary>Runs a command of this extension, or one of AppleCat's when it has none by that name.</summary>
    public Task<bool> RunOwnAsync(Conversation where, string name, string rest) =>
        Core.Commands.RunOwnAsync(App, where, name, rest, this);

    // ---- Adding.

    /// <summary>Adds a command, which goes before one of AppleCat's with the same name. Inside it, that name means AppleCat's.</summary>
    public void AddCommand(
        string name, string usage, string about, Func<CommandCall, Task<bool>> run, Func<Conversation, IReadOnlyList<string>, IEnumerable<string>?>? complete = null) => AddCommand(name, usage, about, run, complete, []);

    /// <summary>The same with each thing that can be typed and what it does, such as "/trivia stop" and "ends the quiz", which /help lists.</summary>
    public void AddCommand(
        string name, string usage, string about, Func<CommandCall, Task<bool>> run, Func<Conversation, IReadOnlyList<string>, IEnumerable<string>?>? complete, ImmutableArray<(string Text, string About)> forms)
    {
        CheckName(name);
        OwnCommands.RemoveAll(c => c.Command.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        OwnCommands.Add(new(new Command(name, usage, about, WithKey(name, WithSpace(run))), WithKey(name, complete)) { Forms = forms });
        _all.Change();
    }

    /// <summary>Adds something to the menus, with keys if it has any. The user can change those.</summary>
    public void AddAction(string name, string title, string keys, Action run)
    {
        ArgumentNullException.ThrowIfNull(run);
        AddAction(name, title, keys, ActionPlace.Tools, _ => run());
    }

    /// <summary>
    /// The same in the menu of messages, nicks or conversations, with what the menu was opened on. By
    /// its keys and as a command it is about the open conversation, and in a private chat about that nick.
    /// </summary>
    public void AddAction(string name, string title, string keys, ActionPlace place, Action<ActionTarget> run)
    {
        AddAction(new ExtensionAction(name, title, run) { Keys = keys, Place = place });
    }

    /// <summary>The same with everything there is: a menu within the menu, a check mark, and when it is there.</summary>
    public void AddAction(ExtensionAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        CheckName(action.Name);
        Actions.RemoveAll(a => a.Name.Equals(action.Name, StringComparison.OrdinalIgnoreCase));
        // Asked here, so that it holds for menus, keys and commands alike. One of the menu bar isn't about the buffer.
        bool IsHidden(ActionTarget target) => action.Place is ActionPlace.Message or ActionPlace.Nick or ActionPlace.Conversation
            && target.Conversation is { } where && where.Network.IsHiddenFromScripts(where.Name);
        bool RunOn(ActionTarget target) => !IsHidden(target) && Guard(() =>
        {
            action.Run(target);
            return true;
        }, false);
        Func<ActionTarget, bool>? Asking(Func<ActionTarget, bool>? ask) => ask is null ? null : target => !IsHidden(target) && Guard(() => ask(target), false);
        var isFor = Asking(action.IsFor ?? (_ => true));
        Actions.Add(new ClientAction(action.Name, action.Title, action.Keys, () => new ActionTarget(App.Current, App.Current is { Kind: ConversationKind.Chat } chat ? chat.Name : "") is var here
            && isFor?.Invoke(here) != false && RunOn(here))
        {
            Place = action.Place,
            Group = action.Group,
            RunOn = RunOn,
            IsOn = Asking(action.IsOn),
            IsFor = isFor,
        });
        _all.Change();
    }

    /// <summary>Takes something out of the menus again.</summary>
    public void RemoveAction(string name)
    {
        if (Actions.RemoveAll(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) > 0)
        {
            _all.Change();
        }
    }

    /// <summary>What the page with its settings is called. Its name, unless it gives another.</summary>
    public string Title { get; set; }

    /// <summary>Opens the settings at its page.</summary>
    public void OpenSettings()
    {
        if ((App.Current ?? App.Networks.FirstOrDefault()?.Server) is { } here)
        {
            App.AskWindow(WindowRequest.Settings, here, Title);
        }
    }

    private readonly Queue<long> _played = [];

    /// <summary>The largest picture that a script or plugin can show, in bytes.</summary>
    private const int BiggestPicture = 20 * 1024 * 1024;

    /// <summary>Where a file of this one is: in its own folder, or among those that came in its package.</summary>
    public string FileOf(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var own = Path.GetFullPath(path, Path.GetFullPath(DataFolder));
        var packed = Path.GetFullPath(path, Path.GetFullPath(Path.Combine(IsPlugin ? _all.PluginFolder : _all.ScriptFolder, Name)));
        return !File.Exists(own) && File.Exists(packed) ? packed : own;
    }

    /// <summary>
    /// Plays a sound file, at the user's volume and under the user's settings for sounds. Not more than
    /// five in ten seconds. False when it stays silent.
    /// </summary>
    /// <param name="about">What it means, shown for those who don't hear it.</param>
    public bool Play(string path, string about = "")
    {
        var file = FileOf(path);
        if (!File.Exists(file))
        {
            throw new FileNotFoundException($"There is no file {path}");
        }

        while (_played.Count > 0 && App.Clock.GetElapsedTime(_played.Peek()) > TimeSpan.FromSeconds(10))
        {
            _played.Dequeue();
        }

        if (_played.Count >= 5 || !App.SoundFile(file, about.Length > 0 ? about : Name))
        {
            return false;
        }

        _played.Enqueue(App.Clock.GetTimestamp());
        return true;
    }

    /// <summary>Reads a picture from the web, a file or a data: address.</summary>
    public Task<ReadOnlyMemory<byte>> PictureAsync(string source) => PictureAsync(source, Proxy, LocalAddress);

    private async Task<ReadOnlyMemory<byte>> PictureAsync(string source, ProxySettings? proxy, System.Net.IPAddress? from)
    {
        ArgumentException.ThrowIfNullOrEmpty(source);
        if (source.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return source.IndexOf(";base64,", StringComparison.OrdinalIgnoreCase) is > 0 and var at ? Convert.FromBase64String(source[(at + 8)..])
                : throw new ArgumentException("A picture's data: address has to be base64");
        }

        if (Uri.TryCreate(source, UriKind.Absolute, out var place) && place.Scheme is "https" or "http")
        {
            var found = await App.LinkPreviews.GetAsync(place, proxy, from);
            return found.IsEmpty ? throw new InvalidDataException($"There is no picture at {source}") : found;
        }

        var file = new FileInfo(FileOf(source));
        return !file.Exists ? throw new FileNotFoundException($"There is no file {source}")
            : file.Length > BiggestPicture ? throw new InvalidDataException($"{source} is too large for a picture")
            : await File.ReadAllBytesAsync(file.FullName);
    }

    /// <summary>Shows a picture in a window of its own. Where there are no pictures, a line tells what is in it, with its link.</summary>
    /// <param name="text">What is in it, for those who don't see it.</param>
    /// <returns>False when it wasn't shown as a picture.</returns>
    public async Task<bool> ShowPictureAsync(string title, string source, string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        ArgumentNullException.ThrowIfNull(source);
        if (!App.Can(ClientAbility.Pictures))
        {
            // Nothing is asked for that nobody would see.
            if (Here is { } here)
            {
                App.Write(here, [$"{title}, picture: {text}{(source.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? " " + source : "")}"]);
            }

            return false;
        }

        var image = await PictureAsync(source);
        return !IsUnloaded && App.Client?.ShowPicture(new(title, text, image)) == true;
    }

    /// <summary>Prints a line with a picture under it. The line is there at once, and the picture as soon as it has come.</summary>
    /// <param name="about">What is in the picture, which is read with the line.</param>
    public async Task PrintPictureAsync(Conversation where, string text, string source, string about, Levels level = Levels.ClientCrap)
    {
        ArgumentNullException.ThrowIfNull(where);
        ArgumentException.ThrowIfNullOrWhiteSpace(about);
        var preview = new LinkPreview("", "", PictureText: about);
        var line = where.Network.Print(where, LineKind.Info, level, text, preview);
        if (!App.Can(ClientAbility.Pictures))
        {
            return;
        }

        var image = await PictureAsync(source, where.Network.Proxy ?? Proxy, where.Network.LocalAddress ?? LocalAddress);
        if (!line.IsDeleted)
        {
            App.LinkPreviews.Keep(line, preview with { Image = image });
        }
    }

    /// <summary>
    /// What /help tells about it, besides its commands, settings and variables, which it knows. A line
    /// such as "- `/np auto`: announces each track" is an example, "See: alias" names other help, and
    /// "## /np" or "## format" begins what is only about that command or setting.
    /// </summary>
    public string Help { get; set; } = "";

    /// <summary>The settings that buffers have from it, in that order.</summary>
    internal IEnumerable<ExtensionSetting> ConversationSettings => _conversationSettings.Select(s => s.Setting);

    /// <summary>The settings it added, in that order.</summary>
    public IReadOnlyList<ExtensionSetting> OwnSettings => _settings;

    /// <summary>Adds a setting, for the settings window and /set. Returns how to read it.</summary>
    public Func<string> AddSetting(ExtensionSetting setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        CheckName(setting.Name);
        if (setting.Kind == ExtensionSettingKind.Choice && setting.Choices.IsEmpty || setting.Take(setting.Usual).Problem is not null)
        {
            throw new ArgumentException($"The setting {setting.Name} can't be \"{setting.Usual}\"");
        }

        var full = $"{Name}.{setting.Name}";
        _settings.RemoveAll(s => s.Name == setting.Name);
        _settings.Add(setting);
        _config ??= Config;
        Settings.RemoveAll(s => s.Name == full);
        var isSwitch = setting.Kind == ExtensionSettingKind.Switch;
        Settings.Add(new(full, setting.Label, isSwitch ? ["on", "off"] : setting.Choices,

            // The usual ones are asked for with a fresh set of preferences.
            p => !ReferenceEquals(p, App.Preferences) ? setting.Kind == ExtensionSettingKind.Lines ? ExtensionSetting.OnOneLine(setting.Usual) : setting.Usual
                : setting.Kind == ExtensionSettingKind.Lines ? ExtensionSetting.OnOneLine(Read(setting))
                : setting.Kind != ExtensionSettingKind.Secret ? Read(setting) : Read(setting).Length > 0 ? "(hidden)" : "",
            (_, value) => Change(setting, isSwitch && value.Equals("toggle", StringComparison.OrdinalIgnoreCase) ? Read(setting) == "on" ? "off" : "on" : setting.Typed(value)))
        {
            Entries = setting.Kind == ExtensionSettingKind.Lines ? _ => ExtensionSetting.LinesOf(Read(setting)) : null,
            Keep = setting.Kind == ExtensionSettingKind.Lines ? (_, all) => Change(setting, string.Join('\n', all)) : null,
            IsSwitch = isSwitch,
            IsSecret = setting.Kind == ExtensionSettingKind.Secret,
            IsFixed = true,
            Range = setting.Range,
            Owner = (this, setting),
        });
        return () => Read(setting);
    }

    /// <summary>Adds a setting that is a text, or one of some choices.</summary>
    public Func<string> AddSetting(string name, string label, string usual, params string[] choices) => AddSetting(new ExtensionSetting(name, label, usual)
    {
        Kind = choices is ["on", "off"] ? ExtensionSettingKind.Switch : choices.Length > 0 ? ExtensionSettingKind.Choice : ExtensionSettingKind.Text,
        Choices = [.. choices],
    });

    /// <summary>What a setting is now. One that was kept by an older version, and isn't right any more, is as usual.</summary>
    /// <remarks>Any thread may ask, as those of connections do when a variable depends on a setting.</remarks>
    public string Read(ExtensionSetting setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        if (setting.Kind == ExtensionSettingKind.Secret)
        {
            return App.Secrets.Find(SecretName(setting.Name)) ?? "";
        }

        return (_config ??= Config).Values.TryGetValue(setting.Name, out var value) && setting.Take(value).Problem is null ? value : setting.Usual;
    }

    /// <summary>What a secret of this extension is kept as. It gets no others.</summary>
    internal string SecretName(string name) => $"script/{Name}/{name}";

    /// <summary>What is wrong with a value for a setting, or null.</summary>
    public string? WhyNot(ExtensionSetting setting, string value)
    {
        ArgumentNullException.ThrowIfNull(setting);
        return Guard(() => setting.Take(value).Problem, null) is { } problem ? $"{setting.Label}: {problem}" : null;
    }

    /// <summary>Changes a setting and keeps it. Returns what is wrong, or null.</summary>
    public string? Change(ExtensionSetting setting, string value)
    {
        if (WhyNot(setting, value) is { } problem)
        {
            return problem;
        }

        value = setting.Take(value).Value;
        if (setting.Kind == ExtensionSettingKind.Secret)
        {
            App.Secrets.Keep(SecretName(setting.Name), value);
            TellChanged(setting, null);
            return null;
        }

        var before = Read(setting);

        // A new list, because another thread may be reading the old one.
        var values = new Dictionary<string, string>(Config.Values);
        if (value == setting.Usual)
        {
            values.Remove(setting.Name);
        }
        else
        {
            values[setting.Name] = value;
        }

        Config.Values = values;
        App.SaveSoon();
        if (before != value)
        {
            TellChanged(setting, null);
        }

        return null;
    }

    /// <summary>
    /// Adds a setting that each channel and private chat has for itself. It is in the conversation's own
    /// settings, and /set changes it for the open one. Returns how to read it.
    /// </summary>
    /// <param name="isFor">Which conversations have it, or null for all channels and private chats.</param>
    public Func<Conversation, string> AddConversationSetting(ExtensionSetting setting, Func<Conversation, bool>? isFor = null)
    {
        ArgumentNullException.ThrowIfNull(setting);
        CheckName(setting.Name);
        if (setting.Kind == ExtensionSettingKind.Secret || (setting.Kind == ExtensionSettingKind.Choice && setting.Choices.IsEmpty) || setting.Take(setting.Usual).Problem is not null)
        {
            throw new ArgumentException($"The setting {setting.Name} can't be \"{setting.Usual}\", or can't be for a buffer");
        }

        var full = Full(setting);
        _conversationSettings.RemoveAll(s => s.Setting.Name == setting.Name);
        _conversationSettings.Add((setting, isFor));
        Settings.RemoveAll(s => s.Name == full);
        var isSwitch = setting.Kind == ExtensionSettingKind.Switch;
        Settings.Add(new(full, setting.Label + " (in the open buffer)", isSwitch ? ["on", "off"] : setting.Choices,
            p => (ReferenceEquals(p, App.Preferences) && App.Current is { } here ? Read(setting, here) : setting.Usual) is var now && setting.Kind == ExtensionSettingKind.Lines ? ExtensionSetting.OnOneLine(now) : now,
            (_, value) => App.Current is not { } here || !IsFor(setting, here) ? "a channel or private chat has to be open"
                : ChangeTyped(setting, here, value))
        {
            Entries = setting.Kind == ExtensionSettingKind.Lines ? _ => App.Current is { } here ? ExtensionSetting.LinesOf(Read(setting, here)) : [] : null,
            Keep = setting.Kind == ExtensionSettingKind.Lines ? (_, all) => App.Current is { } here && IsFor(setting, here) ? Change(setting, here, string.Join('\n', all)) : "a channel or private chat has to be open" : null,
            IsSwitch = isSwitch,
            IsFixed = true,
            Range = setting.Range,
            Owner = (this, setting),
        });
        return where => Read(setting, where);
    }

    /// <summary>The settings that a conversation has from this one, in the order they were added.</summary>
    public IReadOnlyList<ExtensionSetting> SettingsOf(Conversation where) => [.. _conversationSettings.Select(s => s.Setting).Where(s => IsFor(s, where))];

    /// <summary>The same by name, for /chanset.</summary>
    internal IEnumerable<NamedSetting<Conversation>> NamedSettingsOf(Conversation where) => SettingsOf(where).Select(s => new NamedSetting<Conversation>(
        Full(s), s.Label, s.Kind == ExtensionSettingKind.Switch ? ["on", "off"] : s.Choices, c => s.Kind == ExtensionSettingKind.Lines ? ExtensionSetting.OnOneLine(Read(s, c)) : Read(s, c), (c, value) => ChangeTyped(s, c, value))
    {
        Entries = s.Kind == ExtensionSettingKind.Lines ? c => ExtensionSetting.LinesOf(Read(s, c)) : null,
        Keep = s.Kind == ExtensionSettingKind.Lines ? (c, all) => Change(s, c, string.Join('\n', all)) : null,
        IsSwitch = s.Kind == ExtensionSettingKind.Switch,
        IsFixed = true,
        Range = s.Range,
        Owner = (this, s),
        Usual = s.Usual,
    });

    private string? ChangeTyped(ExtensionSetting setting, Conversation where, string value) =>
        Change(setting, where, setting.Kind == ExtensionSettingKind.Switch && value.Equals("toggle", StringComparison.OrdinalIgnoreCase) ? Read(setting, where) == "on" ? "off" : "on" : setting.Typed(value));

    private bool IsFor(ExtensionSetting setting, Conversation where) =>
        where.IsTalk && _conversationSettings.Find(s => s.Setting == setting).IsFor is var isFor && (isFor is null || Guard(() => isFor(where), false));

    private string Full(ExtensionSetting setting) => $"{Name}.{setting.Name}";

    /// <summary>What a setting is for one conversation.</summary>
    public string Read(ExtensionSetting setting, Conversation where)
    {
        ArgumentNullException.ThrowIfNull(setting);
        ArgumentNullException.ThrowIfNull(where);
        return where.Config?.Added.GetValueOrDefault(Full(setting)) is { } value && setting.Take(value).Problem is null ? value : setting.Usual;
    }

    /// <summary>Changes a setting of one conversation and keeps it. Returns what is wrong, or null.</summary>
    public string? Change(ExtensionSetting setting, Conversation where, string value)
    {
        ArgumentNullException.ThrowIfNull(where);
        if (!where.IsTalk)
        {
            return "only a channel or private chat has this";
        }

        if (WhyNot(setting, value) is { } problem)
        {
            return problem;
        }

        // A new list, because another thread may be reading the old one.
        value = setting.Take(value).Value;
        var values = new Dictionary<string, string>(where.Config?.Added ?? []);
        if (value == setting.Usual ? values.Remove(Full(setting)) : values.GetValueOrDefault(Full(setting)) != value)
        {
            if (value != setting.Usual)
            {
                values[Full(setting)] = value;
            }

            where.Remember().Added = values;
            App.SaveSoon();
            TellChanged(setting, where);
        }

        return null;
    }

    private readonly HashSet<string> _variables = new(StringComparer.OrdinalIgnoreCase);
    private string? _space;

    /// <summary>
    /// What its variables have before the dot, such as np in $np.track, so that those of all scripts
    /// and plugins stay apart. It is the name in small letters, unless it chooses another before it
    /// adds the first one. In its own settings and texts they go without it.
    /// </summary>
    public string VariableSpace
    {
        get => _space ??= UsualSpace();
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (!ChatApp.IsVariablePart(value) || AppleCat.Core.Variables.All.Any(v => v.Name == value))
            {
                throw new ArgumentException($"{value} can't be before the dot of variables. Use letters and digits, a letter first, and not what is a variable of AppleCat.");
            }

            if (_variables.Count > 0)
            {
                throw new InvalidOperationException("Choose it before adding variables");
            }

            _space = value;
        }
    }

    private string UsualSpace()
    {
        var name = string.Concat(Name.Where(char.IsAsciiLetterOrDigit)).ToLowerInvariant();
        return ChatApp.IsVariablePart(name) ? name : "x" + name;
    }

    /// <summary>The variables that this one adds, by the names that they have in its own texts: track for $np.track.</summary>
    public IReadOnlyList<Variable> Variables =>
        [.. App.AddedVariables.Where(v => _variables.Contains(v.Name)).Select(v => v with { Name = v.Name[(VariableSpace.Length + 1)..] })];

    /// <summary>Fills in variables and says the text in a conversation, as <see cref="ChatApp.TellAsync(Conversation, string, bool)"/> does. Its own go without what is before the dot.</summary>
    public Task<bool> TellAsync(Conversation where, string text, bool isOnlyForUser = false) => App.TellAsync(where, text, isOnlyForUser, VariableSpace);

    /// <summary>Fills in variables. Its own go without what is before the dot.</summary>
    public string Fill(string text, Conversation where)
    {
        ArgumentNullException.ThrowIfNull(where);
        return AppleCat.Core.Variables.Fill(text, where.Network, where, VariableSpace);
    }

    /// <summary>
    /// The names of AppleCat's own commands that a line comes to, also through the user's aliases, such as msg for "/tell ann hi".
    /// Null when nobody can tell, as for a command of a script or plugin. For what is put together with words that others chose:
    /// ask right before it runs, since an alias can be changed at any time.
    /// </summary>
    public IReadOnlySet<string>? LeadsTo(string command)
    {
        ArgumentNullException.ThrowIfNull(command);
        return AppleCat.Core.Commands.LeadsTo(App, command);
    }

    /// <summary>Sets a variable such as song, which is $myplugin.song everywhere else. Null takes it away.</summary>
    public void SetVariable(string name, string? value, string about = "")
    {
        ArgumentNullException.ThrowIfNull(name);
        var full = $"{VariableSpace}.{name}";
        if (value is null)
        {
            if (_variables.Remove(full))
            {
                App.RemoveVariable(full);
            }

            return;
        }

        CheckLoaded();
        App.AddVariable(VariableSpace, name, about.Length > 0 ? about : "from " + Name, () => value, this);
        _variables.Add(full);
    }

    /// <summary>
    /// Adds a variable, such as track for $np.track, that is worked out each time something asks for it. Any thread may ask, as
    /// those of connections do for CTCP replies, so <paramref name="read"/> has to stand that, and be quick.
    /// </summary>
    public void AddVariable(string name, string about, Func<string> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        CheckLoaded();
        App.AddVariable(VariableSpace, name, about.Length > 0 ? about : "from " + Name, () =>
        {
            try
            {
                return read();
            }
#pragma warning disable CA1031 // A mistake in there only leaves it empty. This isn't the thread to tell of it.
            catch (Exception)
#pragma warning restore CA1031
            {
                return "";
            }
        }, this);
        _variables.Add($"{VariableSpace}.{name}");
    }

    /// <summary>Does something every so often, or once. Returns a number to stop it with.</summary>
    public int AddTimer(TimeSpan time, Action run, bool isRepeated)
    {
        CheckLoaded();
        Timers.Add(new ExtensionTimer(++_lastTimer, time < TimeSpan.Zero ? TimeSpan.Zero : time, run, isRepeated) { At = App.Clock.GetTimestamp() });
        return _lastTimer;
    }

    public void StopTimer(int number) => Timers.RemoveAll(t => t.Number == number);

    // ---- Mistakes.

    /// <summary>Tells the user about a mistake of the extension.</summary>
    public void Report(Exception mistake)
    {
        ArgumentNullException.ThrowIfNull(mistake);
        _all.Report(this, mistake);
    }

    /// <summary>Runs its code, whose mistakes must never be AppleCat's.</summary>
    internal T Guard<T>(Func<T> run, T otherwise)
    {
        if (IsUnloaded)
        {
            return otherwise;
        }

        var began = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            return run();
        }
#pragma warning disable CA1031 // Anything can go wrong in there, and AppleCat has to go on.
        catch (Exception e)
#pragma warning restore CA1031
        {
            Report(e);
            return otherwise;
        }
        finally
        {
            var took = System.Diagnostics.Stopwatch.GetElapsedTime(began);
            (_runs, _spent, _longest) = (_runs + 1, _spent + took, took > _longest ? took : _longest);
        }
    }

    private int _runs;
    private TimeSpan _spent;
    private TimeSpan _longest;

    /// <summary>What it added to AppleCat, what it listens to and how long that took, for its maker.</summary>
    internal string Describe()
    {
        var listens = IsPlugin
            ? new[] { ("events", Events.Count), ("typed text", Typed.Count), ("sending", Sending.Count), ("speech", Spoken.Count), ("sounds", Sounds.Count), ("lines", Lines.Count + Showing.Count),
                ("switching", Switched.Count), ("Tab", Completing.Count), ("files", Files.Count), ("settings", SettingChanged.Count), ("connecting", Connecting.Count) }
                .Where(h => h.Item2 > 0).Select(h => h.Item2 == 1 ? h.Item1 : $"{h.Item1} {h.Item2} times").ToList()
            : ListensTo.Distinct().ToList();
        var parts = new List<string>
        {
            OwnCommands.Count > 0 ? "commands " + string.Join(", ", OwnCommands.Select(c => "/" + c.Command.Name)) : "no commands",
            listens.Count > 0 ? "listens to " + string.Join(", ", listens) : "listens to nothing",
        };
        void Add(int count, string one, string many)
        {
            if (count > 0)
            {
                parts.Add(Wording.Count(count, one, many));
            }
        }

        Add(Timers.Count, "timer", "timers");
        Add(_settings.Count + _conversationSettings.Count, "setting", "settings");
        Add(Actions.Count, "menu item", "menu items");
        Add(_runs, "run", "runs");
        return string.Join("; ", parts) + (_runs > 0 ? $", {Core.Commands.Milliseconds(_spent)} in all and {Core.Commands.Milliseconds(_longest)} at most" : "");
    }

    internal void Unload()
    {
        foreach (var action in _unloading.ToArray())
        {
            Guard(() =>
            {
                action();
                return true;
            }, false);
        }

        IsUnloaded = true;
        foreach (var variable in _variables)
        {
            App.RemoveVariable(variable);
        }

        _variables.Clear();
        Events.Clear();
        Typed.Clear();
        Sending.Clear();
        Spoken.Clear();
        Sounds.Clear();
        Lines.Clear();
        Switched.Clear();
        Completing.Clear();
        Showing.Clear();
        Files.Clear();
        SettingChanged.Clear();
        CloseWindows();
        OwnCommands.Clear();
        Actions.Clear();
        Settings.Clear();
        Timers.Clear();
        ListensTo.Clear();
    }

    private void CheckName(string name)
    {
        CheckLoaded();
        if (string.IsNullOrEmpty(name) || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')))
        {
            throw new ArgumentException($"\"{name}\" can't be a name here: only letters, digits, - and _ can be in it.");
        }
    }
}

internal sealed record Hook<T>(T Run, int Priority);

internal sealed record ExtensionTimer(int Number, TimeSpan Time, Action Run, bool IsRepeated)
{
    public long At { get; set; }
}
