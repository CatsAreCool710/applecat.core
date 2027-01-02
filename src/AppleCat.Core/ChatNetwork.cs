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
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using AppleCat.Irc;
using AppleCat.Irc.Net;
using AppleCat.Irc.Protocol;
using AppleCat.Irc.Session;
using AppleCat.Irc.Text;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AppleCat.Core;

/// <summary>
/// One network: its connection, its conversations and what happens in them. Used from one thread
/// only, which for the window is its own.
/// </summary>
public sealed partial class ChatNetwork : ObservableObject, IAsyncDisposable
{
    /// <summary>What everyone who is away said last, to say it once.</summary>
    private readonly Dictionary<string, string> _awayReplies = [];

    private bool _isAskingToJoin;

    /// <summary>The connection broke, and isn't there again yet.</summary>
    private bool _wasLost;


    private const int HistoryPage = 100;

    private IrcNetwork? _irc;
    private Task _pump = Task.CompletedTask;
    private ImmutableSortedSet<string> _capabilities = [];
    private bool _isDisposed;
    /// <summary>Whose WHOIS answer a window is to show, and when it was asked for.</summary>
    private (string Nick, long At)? _whoisFor;
    private bool _wasConnected;
    private bool _heardFromServer;
    private bool _isSlow;
    private readonly Dictionary<string, long> _soundedAt = [];

    /// <summary>Counts what the user asked of the connection, to tell when they changed their mind.</summary>
    private int _wish;

    /// <summary>Private chats that open now have nothing to catch up on.</summary>
    private bool _hasAllChats;

    /// <summary>Whose program we asked something, and when.</summary>
    private readonly Dictionary<string, long> _asked;
    private readonly Dictionary<string, TaskCompletionSource<UserInfo?>> _lookUps;

    /// <summary>When the list of channels was asked for, while it hasn't all come.</summary>
    private long? _listedAt;

    /// <summary>Channels whose people the user asked for.</summary>
    private readonly Dictionary<string, (NickGroups Groups, bool OnlyCounts)> _listing;

    /// <summary>Channels being left, whose last messages aren't wanted any more.</summary>
    private readonly HashSet<string> _closing;

    /// <summary>Whom /msg just wrote to, and when, until their chat opens.</summary>
    private (string Name, long At)? _wanted;

    /// <summary>Channels that we leave only to join them again, and since when.</summary>
    private readonly Dictionary<string, long> _cycling;

    /// <summary>Who was said to have set which topic last, and when that was said.</summary>
    private readonly Dictionary<string, (string Text, long At)> _toldSetBy;

    /// <summary>The newest message there was before we connected.</summary>
    internal DateTimeOffset? SeenBefore { get; set; }

    internal ChatNetwork(ChatApp app, NetworkConfig config)
    {
        App = app;
        Config = config;
        _nick = config.Nick;
        Rules = config.CaseMapping.Length > 0 ? ServerRules.ForCaseMapping(config.CaseMapping) : ServerRules.Default;
        _isShown = config.ConnectAtStart;
        Names = new NameComparer(this);
        Shared = new SharedMarks(this);
        Blocks = new BouncerBlocks(this);
        Profiles = new ProfileDetails(this);
        Spam = new SpamGuard(this);
        Fish = new Fish(this);
        AwayAnswers = new AwayAnswers(this);
        AwayNick = new AwayNick(this);
        Otr = new Otr(this);
        _closing = new HashSet<string>(Names);
        _unwanted = new HashSet<string>(Names);
        _kicked = new HashSet<string>(Names);
        _staying = new HashSet<string>(Names);
        _cycling = new Dictionary<string, long>(Names);
        _toldSetBy = new Dictionary<string, (string, long)>(Names);
        _listing = new Dictionary<string, (NickGroups, bool)>(Names);
        _asked = new Dictionary<string, long>(Names);
        _renamed = new Dictionary<string, (string, DateTimeOffset, bool)>(Names);
        _newKeys = new Dictionary<string, string>(Names);
        _linkKeys = new Dictionary<string, string>(Names);
        _wished = new Dictionary<string, (bool, bool)?>(Names);
        _joinsAsked = new HashSet<string>(Names);
        _claimed = new Dictionary<string, JoinedEvent>(Names);
        _lookUps = new Dictionary<string, TaskCompletionSource<UserInfo?>>(Names);
        _readAsked = new Dictionary<string, TaskCompletionSource<DateTimeOffset?>>(Names);
        Strangers = new Strangers(this);
        _bothers = new(app.Clock, 5, TimeSpan.FromMinutes(1));
        Server = new Conversation(this, "", ConversationKind.Server) { IsIn = true };
        Conversations.Add(Server);
        foreach (var chat in config.Conversations.Where(c => c.IsOpenChat && c.Name.Length > 0).ToList())
        {
            Open(chat.Name, ConversationKind.Chat);
        }

        foreach (var channel in config.Channels.Where(c => c.Name.Length > 0).ToList())
        {
            Open(channel.Name, ConversationKind.Channel);
        }
    }

    public ChatApp App { get; }

    public NetworkConfig Config { get; private set; }

    /// <summary>Compares nicks and channels by this server's rules.</summary>
    public IEqualityComparer<string> Names { get; }

    public ServerRules Rules { get; private set; }

    /// <summary>The conversation that stands for the network itself. Always the first.</summary>
    public Conversation Server { get; }

    public ObservableCollection<Conversation> Conversations { get; } = [];

    [ObservableProperty]
    private ConnectionState _state;

    [ObservableProperty]
    private string _nick;

    [ObservableProperty]
    private bool _isAway;

    /// <summary>We were when the connection was lost, and will be again when it is back.</summary>
    internal bool WasAway { get; private set; }

    /// <summary>What the server runs, as it said on connecting.</summary>
    public string ServerSoftware => ServerProgram?.Split(' ') is [_, var software, ..] ? software : "";

    /// <summary>The bouncer in between, or empty.</summary>
    public string BouncerName => NameOf(Config.Bouncer);

    /// <summary>The bouncer that the server showed itself to be, also when the settings don't say so.</summary>
    public BouncerKind FoundBouncer { get; private set; }

    public static string NameOf(BouncerKind bouncer) => bouncer switch
    {
        BouncerKind.None => "",
        BouncerKind.Znc => "ZNC",
        _ => "soju",
    };

    /// <summary>How long it has been connected, or null when it isn't.</summary>
    public TimeSpan? ConnectedFor => IsConnected && _readyAt is { } since ? App.Clock.GetElapsedTime(since) : null;

    /// <summary>Since when the user is away there, and why.</summary>
    public AwayInfo? OwnAway { get; private set; }

    private long _awayShownAt;

    /// <summary>The conversation that was open here last.</summary>
    internal Conversation? LastOpen { get; set; }

    /// <summary>
    /// It is among the conversations: it connects by itself, or was connected to since AppleCat
    /// started. The others are only in the list of networks.
    /// </summary>
    [ObservableProperty]
    private bool _isShown;

    /// <summary>How long the server takes to answer, when known.</summary>
    [ObservableProperty]
    private TimeSpan? _lag;

    /// <summary>The account we are logged in to.</summary>
    [ObservableProperty]
    private string? _account;

    public string Title => Config.ToString();

    /// <summary>What it is called in speech.</summary>
    public string SpokenName => Config.SpokenName.Length > 0 ? Config.SpokenName : Title;

    public bool IsConnected => State == ConnectionState.Connected;

    /// <summary>The networks a soju looks after, when we are connected to soju itself.</summary>
    public Dictionary<string, BouncerNetwork> BouncerNetworks { get; } = [];

    /// <summary>The most channels of a list that are kept, and the most characters in all of their topics.</summary>
    private const int MostListed = 100_000;
    private const int MostListedText = 16_000_000;
    private int _listedText;
    private bool _isListCut;

    /// <summary>Buffers for channels that we aren't in and that nobody asked for. Past these, what is said there goes to the server's.</summary>
    internal const int MostStrayChannels = 50;

    /// <summary>New chats that others may open within <see cref="ChatsWithin"/>. What comes from more of them goes to the server's buffer.</summary>
    internal const int MostNewChats = 50;
    private static readonly TimeSpan ChatsWithin = TimeSpan.FromMinutes(5);
    private readonly Queue<long> _newChats = [];

    private bool MayOpenStray() => Conversations.Count(c => c is { Kind: ConversationKind.Channel, IsIn: false } && !Config.Channels.Exists(k => Names.Equals(k.Name, c.Name))) < MostStrayChannels;

    private bool MayOpenChat()
    {
        while (_newChats.TryPeek(out var first) && App.Clock.GetElapsedTime(first) >= ChatsWithin)
        {
            _newChats.Dequeue();
        }

        if (_newChats.Count >= MostNewChats)
        {
            TellMany("Many people write at once. Further ones are in the server's buffer");
            return false;
        }

        _newChats.Enqueue(App.Clock.GetTimestamp());
        return true;
    }

    /// <summary>The network's channels, from the last time they were listed.</summary>
    public List<ListedChannelEvent> Channels { get; } = [];

    /// <summary>The listed channels with a text in their name or topic, the largest first or by name. Topics have no formatting.</summary>
    public List<ListedChannelEvent> FindChannels(string text, bool isByName)
    {
        ArgumentNullException.ThrowIfNull(text);
        var wanted = text.Trim();
        var found = Channels.Select(c => c with { Topic = $"{Irc.Text.FormattedText.Strip(c.Topic)} {(Preferences.ListsChannelModes && c.Modes.Length > 0 ? $"Modes: {c.Modes}" : "")}".Trim() })
            .Where(c => c.Channel.Contains(wanted, StringComparison.CurrentCultureIgnoreCase) || c.Topic.Contains(wanted, StringComparison.CurrentCultureIgnoreCase));
        return [.. isByName ? found.OrderBy(c => c.Channel, StringComparer.CurrentCultureIgnoreCase)
            : found.OrderByDescending(c => c.Users).ThenBy(c => c.Channel, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>The channel we were last invited to.</summary>
    public string? LastInvitation => Invitations.Count > 0 ? Invitations[0].Channel : null;

    /// <summary>The channels that others invited us to, the newest first.</summary>
    public List<(string Channel, string By, DateTimeOffset At)> Invitations { get; } = [];

    // For the variables. They hold what happened since AppleCat started, and nothing that is encrypted.
    internal string AwayText { get; private set; } = "";

    internal string LastSaid { get; private set; } = "";

    internal string LastTold { get; private set; } = "";

    internal string LastTeller { get; private set; } = "";

    internal string LastSpeaker { get; private set; } = "";

    internal string LastJoined { get; private set; } = "";

    internal string LastFriend { get; private set; } = "";

    private TaskCompletionSource<TimeSpan>? _measuring;

    /// <summary>Measures the lag now. Null when not connected, or when no answer comes for a while.</summary>
    public async Task<TimeSpan?> MeasureLagAsync()
    {
        if (!IsConnected || _irc is not { } irc)
        {
            return null;
        }

        var measuring = _measuring ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
        irc.MeasureLag();
        try
        {
            return await measuring.Task.WaitAsync(TimeSpan.FromSeconds(15), App.Clock);
        }
        catch (TimeoutException)
        {
            return null;
        }
    }

    /// <summary>The channel that a notice names at its start, as in [#cats] Welcome. Only from a service or someone who is there, or anyone could write into any channel.</summary>
    private Conversation? NoticeAbout(MessageEvent e)
    {
        var text = Irc.Text.FormattedText.Strip(e.Text);
        var end = text.IndexOf(']', StringComparison.Ordinal);
        return text is ['[', ..] && end > 2 && Rules.IsChannel(text[1..end]) && Find(text[1..end]) is { Kind: ConversationKind.Channel, IsIn: true } channel
            && (LineRedactor.IsKnownService(e.Sender.Name, e.Sender.Host) || channel.FindPerson(e.Sender.Name) is not null) ? channel : null;
    }

    private void Noticed(MessageEvent e, string sender, string text, bool isPrivate)
    {
        if (e.IsHistory || e.Conversation is not { } name)
        {
            return;
        }

        if (e.IsOwn)
        {
            LastSaid = e.IsEncrypted || Encrypts(name) ? "" : WithoutPassword(name, text);
            LastTold = isPrivate ? name : LastTold;
            if (isPrivate)
            {
                AwayAnswers.Wrote(name);
            }
        }
        else if (!isPrivate)
        {
            LastSpeaker = sender;
        }
        else if (!LineRedactor.IsKnownService(name))
        {
            LastTeller = sender;
        }
    }

    /// <summary>Friends who are online.</summary>
    public ObservableCollection<string> OnlineFriends { get; } = [];

    /// <summary>What the server and AppleCat agreed on, such as "message-tags".</summary>
    public IReadOnlyCollection<string> Capabilities => IsConnected ? _capabilities : [];

    public bool Can(string capability) => IsConnected && _capabilities.Contains(capability);

    public bool CanReact => Can("message-tags") && Rules.AllowsReactions;

    public bool CanDelete => Can("draft/message-redaction");

    /// <summary>The bouncer can search what it keeps.</summary>
    public bool CanSearch => Can("batch") && Can("soju.im/search");

    /// <summary>
    /// Searches what the bouncer keeps, in one conversation or in all of this network, newest first.
    /// Null when it couldn't be asked, which the user was told.
    /// </summary>
    public async Task<ImmutableArray<FoundLine>?> SearchBouncerAsync(string text, string? conversation = null, string? sender = null, int most = 100)
    {
        var answer = ImmutableArray<MessageEvent>.Empty;
        if (!await SendAsync(async irc => answer = await irc.SearchAsync(text, conversation, sender, most)))
        {
            return null;
        }

        return [.. answer.OrderByDescending(e => e.Time).Select(e => new FoundLine(Config.Id, Key(e.Conversation ?? e.Sender.Name),
            new StoredLine(e.Time, e.Kind switch { MessageKind.Action => LineKind.Action, MessageKind.Notice => LineKind.Notice, _ => LineKind.Message },
                e.Sender.Name, e.Text, e.MessageId, IsOwn: e.IsOwn, IsMention: !e.IsOwn && HasMention(e.Text))))];
    }

    /// <summary>What others call us: our nick, and while we have another for being away, the usual one too.</summary>
    private ImmutableArray<string> OwnNicks => [.. new[] { Nick, AwayNick.Usual }.OfType<string>().Where(n => n.Length > 0)];

    /// <summary>Whether a text from somewhere else, which nobody was told of here, has our nick or a word that is a mention.</summary>
    internal bool HasMention(string text) => MentionsNow()(text);

    /// <summary>The same as it is set now, for a thread that goes through many.</summary>
    internal Func<string, bool> MentionsNow()
    {
        var (nicks, mapping, atStart) = (Preferences.HighlightsNick ? OwnNicks : [], Rules.CaseMapping, Preferences.IsNickAtStartOnly);
        ImmutableArray<string> words = [.. App.Preferences.MentionWords, .. Config.MentionWords];
        return text => nicks.Any(n => Mentions.IsFor(text, n, mapping, _ => false, atStart)) || Mentions.IsIn(text, "", words, mapping);
    }

    /// <summary>The same for all that can be typed. The bouncer finds the words, and what it knows nothing of is left out here.</summary>
    internal async Task<ImmutableArray<FoundLine>?> SearchBouncerAsync(SearchWords words, string? conversation, string? sender) =>
        await SearchBouncerAsync(words.AllWords, conversation, sender ?? (words.Senders is [var one] ? one : null)) is { } found
            ? [.. found.Where(f => FitsAnswer(words, f.Line.Sender, f.Line.Text, f.Line.Time, f.Line.IsMention) && words.Takes?.Invoke(f.NetworkId, f.Conversation) != false)] : null;

    /// <summary>The words can be in any order in what a bouncer found, or parts of others, as it has them. The rest has to be so.</summary>
    internal bool FitsAnswer(SearchWords words, string sender, string text, DateTimeOffset time, bool isMention) =>
        words.WithoutText.Fits(sender, Irc.Text.FormattedText.Strip(text), time, isMention, Names);

    /// <summary>Whose messages the server holds back or lets through.</summary>
    public ServerLists Lists => field ??= new ServerLists(this);

    /// <summary>A bouncer that can stay in a channel that is left here.</summary>
    public bool CanDetach => IsConnected && FoundBouncer is BouncerKind.Soju or BouncerKind.Znc;

    /// <summary>How fast lines go out, unless there is a bouncer.</summary>
    internal SendPace PaceNow => App.Pace != SendPace.Usual ? App.Pace : Config.Pace switch
    {
        NetworkPace.Slow => new SendPace(TimeSpan.FromSeconds(4), 60, TimeSpan.FromSeconds(8)),
        NetworkPace.Fast => new SendPace(TimeSpan.FromSeconds(0.5), 1000, TimeSpan.FromSeconds(10)),
        NetworkPace.Unlimited => SendPace.None,
        _ => PaceOf(Preferences.SendDelay, Preferences.SendAtOnce),
    };

    /// <summary>So many lines at once, and then one each time so many milliseconds went by.</summary>
    private static SendPace PaceOf(int delay, int atOnce)
    {
        var usual = new Preferences();
        return delay == 0 ? SendPace.None
            : (delay, atOnce) == (usual.SendDelay, usual.SendAtOnce) ? SendPace.Usual
            // A long line counts for more, as servers have it.
            : new SendPace(TimeSpan.FromMilliseconds(delay), Math.Max(1, SendPace.Usual.BytesPerSecond * usual.SendDelay / delay), TimeSpan.FromMilliseconds(delay * atOnce));
    }

    /// <summary>The server takes files, and gives links to them.</summary>
    public bool CanUpload => IsConnected && Rules.FileHost is not null;

    /// <summary>Files can go somewhere from here: to the server, or to an upload site of the user's own.</summary>
    public bool CanSendFiles => CanUpload || App.Uploads.SiteFor(this) is not null;

    internal SharedMarks Shared { get; }

    /// <summary>Whom the bouncer hides in all programs of the user, where it can.</summary>
    public BouncerBlocks Blocks { get; }

    /// <summary>What people say about themselves here.</summary>
    public ProfileDetails Profiles { get; }

    public SpamGuard Spam { get; }

    /// <summary>What the server offers besides plain IRC, with what it says about each.</summary>
    public IReadOnlyDictionary<string, string> OfferedCapabilities { get; private set; } = ImmutableSortedDictionary<string, string>.Empty;

    /// <summary>What it offered and then refused.</summary>
    public IReadOnlyCollection<string> RefusedCapabilities { get; private set; } = [];

    /// <summary>What it took back while connected.</summary>
    public IReadOnlyCollection<string> WithdrawnCapabilities { get; private set; } = [];

    /// <summary>The levels of lines that are spoken on this network.</summary>
    public Levels SpokenLevels
    {
        get => LevelsOn(Config, App.Preferences);
        set => (Config.AlsoSpoken, Config.Unspoken) = (value & ~App.Preferences.SpokenLevels, App.Preferences.SpokenLevels & ~value);
    }

    internal static Levels LevelsOn(NetworkConfig config, Preferences preferences) => (preferences.SpokenLevels | config.AlsoSpoken) & ~config.Unspoken;

    /// <summary>People can say something about themselves on this server, such as a display name.</summary>
    internal bool KeepsProfiles { get; private set; }

    internal bool HasCapability(string name) => _capabilities.Contains(name);

    /// <summary>The keys of encrypted conversations.</summary>
    public Fish Fish { get; }

    /// <summary>Private chats that are Off-the-Record.</summary>
    public Otr Otr { get; }

    /// <summary>The address of the server, or null behind a bouncer, which doesn't tell it.</summary>
    internal string? ServerName => Config.Bouncer == BouncerKind.None ? Config.Host : null;

    /// <summary>What is said there is encrypted, or isn't sent.</summary>
    internal bool Encrypts(string? conversation) => Fish.Has(conversation) || Otr.StateOf(conversation) is OtrState.On or OtrState.Ended;

    /// <summary>What is said there is no business of scripts.</summary>
    internal bool IsHiddenFromScripts(string? conversation) =>
        App.HidesFromScripts && (Encrypts(conversation) || Otr.StateOf(conversation) == OtrState.Waiting || App.DirectChats.IsSecret(this, conversation));

    /// <summary>A text for someone without a password in it. The service that the user logs in to is one, whatever its name.</summary>
    internal string WithoutPassword(string to, string text) =>
        LineRedactor.RedactMessage(string.Join(',', to.Split(',').Select(t => Names.Equals(t.Split('@')[0], NickServName.Split('@')[0]) ? NickServ : t)), text, IsBitlBee);

    /// <summary>Passwords are told to root there. Before the first connection nobody knows, and then it may be.</summary>
    internal bool IsBitlBee => _irc?.IsBitlBee != false;

    /// <summary>The same for a line as it is sent.</summary>
    private RawLineEvent WithoutPassword(RawLineEvent raw)
    {
        var safe = LineRedactor.Redact(raw.Line, NickServName, IsBitlBee);
        return safe == raw.Line ? raw : raw with { Line = safe };
    }

    internal Task<Uri> UploadAsync(Stream content, string name, string type, CancellationToken cancellation) =>
        _irc is { } irc ? irc.UploadAsync(content, name, type, cancellation) : throw new InvalidOperationException("Only while CanUpload is so.");

    /// <summary>What is saved about a conversation, whether it is open or not.</summary>
    internal ConversationConfig ConfigOf(string name)
    {
        var config = Config.Conversations.Find(c => Names.Equals(c.Name, name));
        if (config is null)
        {
            Config.Conversations.Add(config = new ConversationConfig { Name = name });
        }

        return config;
    }

    internal void SetMuted(ConversationConfig config, bool isMuted)
    {
        (config.IsMuted, config.MutedUntil) = (isMuted, null);
        Find(config.Name)?.NoticesChanged();
    }

    /// <summary>soju says what is pinned here, for all programs that use it, unless the user doesn't want that in this one.</summary>
    internal bool TakesPinsFromBouncer => Config.SharesPins && FoundBouncer == BouncerKind.Soju;

    internal void SetPinned(ConversationConfig config, bool isPinned)
    {
        config.IsPinned = isPinned;
        App.SaveSoon();
        if (Find(config.Name) is not { IsTalk: true } conversation)
        {
            return;
        }

        conversation.PinChanged();
        var from = Conversations.IndexOf(conversation);
        var to = 1 + Conversations.Count(c => c != conversation && c.Kind != ConversationKind.Server && Order(c).CompareTo(Order(conversation)) < 0);
        if (from != to)
        {
            Conversations.Move(from, to);
        }
    }

    /// <summary>Pinned ones, then those in an order made by hand, then channels, then chats, each in the order of the alphabet.</summary>
    private static (bool, int, ConversationKind, string) Order(Conversation c)
    {
        var config = c.Config;
        var place = config is { IsPinned: true } ? config.PinPlace : config is { ListPlace: > 0 and var own } ? own : int.MaxValue;
        return (config is not { IsPinned: true }, place, c.Kind, c.Name.TrimStart('#', '&', '+', '!').ToUpperInvariant());
    }

    /// <summary>Puts all of them where they belong now. Those that are there already aren't touched.</summary>
    internal void SortConversations()
    {
        // The network itself is always the first.
        foreach (var (index, conversation) in Conversations.Skip(1).OrderBy(Order).ToList().Index())
        {
            var from = Conversations.IndexOf(conversation);
            if (from != index + 1)
            {
                Conversations.Move(from, index + 1);
            }
        }
    }

    /// <summary>Moves a pinned conversation up or down among the pinned ones. False at the end of them.</summary>
    public bool MovePin(Conversation conversation, bool isUp)
    {
        var pinned = Conversations.Where(c => c.IsPinned && c.Config is not null).ToList();
        var at = pinned.IndexOf(conversation);
        var to = isUp ? at - 1 : at + 1;
        if (at < 0 || to < 0 || to >= pinned.Count)
        {
            return false;
        }

        (pinned[at], pinned[to]) = (pinned[to], pinned[at]);
        for (var i = 0; i < pinned.Count; i++)
        {
            pinned[i].Config!.PinPlace = i;
        }

        Conversations.Move(Conversations.IndexOf(conversation), Conversations.IndexOf(pinned[at]));
        App.SaveSoon();
        return true;
    }

    private bool HasServerHistory => Can("batch") && Can("draft/chathistory");

    // ---- Connecting.

    /// <param name="server">The place of the server to begin with, in <see cref="NetworkConfig.Servers"/>, or null for the last one used.</param>
    public async Task ConnectAsync(int? server = null)
    {
        if (_isDisposed)
        {
            return;
        }

        if (Config.Servers.IsEmpty)
        {
            Trouble($"{Title} has no server yet. /server add -network {CommandOptions.Quoted(Title)} ADDRESS adds one");
            return;
        }

        if (App.TrialPort is { } port && Config.Servers.Any(s => s.Host != "127.0.0.1" || s.Port != port))
        {
            Trouble("A trial has only its own network");
            return;
        }

        if (server is { } other && State != ConnectionState.Disconnected && _irc is not null)
        {
            // From one server of the network to another, or to the same with other settings.
            await DisconnectAsync();
        }

        IsShown = true;
        WasAway &= State != ConnectionState.Disconnected;
        OwnAway = WasAway ? OwnAway : null;
        var wish = ++_wish;
        try
        {
            if (_irc is null)
            {
                var seen = SeenBefore = await App.History.NewestAsync(Config.Id);
                if (_irc is not null || _isDisposed || wish != _wish)
                {
                    return;
                }

                _irc = new IrcNetwork(BuildSettings(Config.SeenUpTo ?? seen), App.Promises, App.Turns, App.ConnectionClock) { ReportsRawLines = App.NeedsRawLines };
                _pump = PumpAsync(_irc);
            }
            else
            {
                _irc.UpdateSettings(BuildSettings(null));
            }

            if (_certificateProblem is { } problem && !IsConnected)
            {
                Tell(null, LineKind.Error, Levels.ClientError, $"Your certificate couldn't be read: {problem.TrimEnd('.')}, so the server doesn't get it");
            }

            WatchFriends();
            _irc.Connect(server);
            App.Announcer.Connection(this, IsConnected ? "already connected" : "connecting");
        }
        catch (Exception e) when (e is CryptographicException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            Trouble($"Can't connect: {e.Message}");
        }
    }

    public async Task DisconnectAsync(string? message = null)
    {
        var wish = ++_wish;
        if (_irc is { } irc)
        {
            var ready = _readyAt;
            var text = message is null ? await QuitMessageAsync() : OneLine(message);
            if (wish == _wish)
            {
                await irc.DisconnectAsync(ready == _readyAt ? text : "");
            }
        }
    }

    internal async Task<string> QuitMessageAsync()
    {
        if (!IsConnected)
        {
            return "";
        }

        var text = OwnOrUsual(Config.QuitMessage, App.Preferences.QuitMessage);
        try
        {
            await App.Extensions.PrepareAsync(text).WaitAsync(TimeSpan.FromSeconds(1), App.Clock);
        }
        catch (TimeoutException)
        {
            return "";
        }

        return IsConnected ? Ours(text) : "";
    }

    internal long? ReadyAt => _readyAt;

    private static string OwnOrUsual(string own, string usual) => own.Length > 0 ? own : usual;

    private string Ours(string text, Conversation? where = null) => OneLine(Variables.Fill(text, this, where ?? Server));

    /// <summary>While an extension looked something up, we may have left the network or the channel.</summary>
    internal async Task<bool> PrepareAsync(string text, Conversation? where = null)
    {
        var ready = _readyAt;
        var entered = where?.EnteredAt;
        var wish = _wish;
        await App.Extensions.PrepareAsync(text);
        return ready == _readyAt && wish == _wish && !App.IsLeaving && App.Networks.Contains(this)
            && (where is null || (!where.IsClosed && where.EnteredAt == entered));
    }

    internal async Task<string?> KickMessageAsync(Conversation? where)
    {
        var text = OwnOrUsual(Config.KickMessage, App.Preferences.KickMessage);
        return await PrepareAsync(text, where) ? Ours(text) : null;
    }

    private string AwayMessage => OwnOrUsual(Config.AwayMessage, App.Preferences.AwayMessage);

    /// <summary>The automatic away message, filled in, or null if the connection changed in the meantime.</summary>
    public async Task<string?> AutoAwayMessageAsync()
    {
        var text = OwnOrUsual(App.Preferences.AutoAwayMessage, AwayMessage);
        return await PrepareAsync(text) && IsConnected ? AwayReason(text) : null;
    }

    // An empty reason would mean we were back.
    private string AwayReason(string text) => Ours(text) is { Length: > 0 } reason ? reason : "Away";

    /// <summary>The reply to a program that asked something. The connection's own thread asks, so it only reads what is replaced whole.</summary>
    private string? CtcpReply(CtcpQuestion question)
    {
        var (own, usual) = (Config.CtcpReplies, App.Preferences.CtcpReplies);
        return CtcpReplies.Answer(question, usual.Keys.Union(own.Keys), n => own.GetValueOrDefault(n) ?? usual.GetValueOrDefault(n), t => Variables.Fill(t, this));
    }

    /// <summary>Puts into the settings how far the bouncer came.</summary>
    internal void Remember()
    {
        Config.SeenUpTo = _irc?.SeenUpTo ?? Config.SeenUpTo;
        Strangers.Remember();
        foreach (var conversation in Conversations.Where(c => c.IsTalk && (c.Draft.Length > 0 || c.Waiting.Count > 0 || c.Config is { Draft.Length: > 0 })))
        {
            KeepDraft(conversation);
        }
    }

    /// <summary>The settings file can be read by anyone who gets at it, so what isn't kept elsewhere isn't kept there.</summary>
    private void KeepDraft(Conversation conversation)
    {
        var config = conversation.Remember();
        var draft = conversation.WithWaiting(conversation.Draft);
        config.Draft = CanKeepDraft(conversation, draft) ? draft : "";
        config.IsDraftTyped = config.Draft.Length > 0 && conversation.IsDraftTyped && conversation.Waiting.Count == 0;
    }

    internal bool CanKeepDraft(Conversation conversation, string draft) =>
        conversation.IsKept && !Encrypts(conversation.Name) && Otr.StateOf(conversation.Name) == OtrState.Off
        && !App.DirectChats.IsSecret(this, conversation.Name) && !Commands.HasSecret(App, conversation, draft);

    public void CheckNow() => _irc?.CheckNow();

    /// <summary>What time it is for the server, whose times messages have.</summary>
    internal DateTimeOffset ServerTime => _irc?.ServerTime ?? App.Clock.GetUtcNow();

    /// <summary>The time for lines of the program's own, by the same clock as those of the server.</summary>
    internal DateTimeOffset Present => _irc?.Now ?? App.Clock.GetUtcNow();

    /// <summary>Who is away here, for the next time that AppleCat is opened.</summary>
    internal Task<AwayMemory?> WhoIsAwayAsync() => _irc?.WhoIsAwayAsync() ?? Task.FromResult<AwayMemory?>(null);

    /// <summary>What is said in a conversation is kept in the message history, whether it is open or not. What is encrypted there isn't counted.</summary>
    public bool KeepsHistory(string conversation)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        return Config.Conversations.Find(c => Names.Equals(c.Name, conversation))?.KeepsHistory ?? Config.KeepsHistory ?? App.Preferences.KeepsHistory;
    }

    /// <summary>How many lines and bytes this network took since AppleCat was started, without what encryption adds.</summary>
    public IrcTraffic Moved => _irc?.Traffic ?? default;

    internal void ReportRawLines(bool reports)
    {
        if (_irc is not null)
        {
            _irc.ReportsRawLines = reports;
        }
    }

    /// <summary>For when something that the connection uses changed.</summary>
    internal void RefreshSettings()
    {
        try
        {
            _irc?.UpdateSettings(BuildSettings(null));
        }
        catch (Exception e) when (e is CryptographicException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            Trouble(e.Message);
        }
    }

    /// <summary>Takes changed settings. The connection uses them from its next start.</summary>
    public void Reconfigure(NetworkConfig config)
    {
        // What happened while it was being edited stays.
        var (oldTitle, before) = (Title, Config.Channels);
        config.KeepStateOf(Config);
        config.AcceptedCertificates = config.Servers.Any(s => Config.Servers.Any(o => o.Host.Equals(s.Host, StringComparison.OrdinalIgnoreCase))) ? Config.AcceptedCertificates : [];
        _nickForNow = config.Nick == Config.Nick ? _nickForNow : null;
        Config = config;
        foreach (var gone in before.Where(b => !config.Channels.Exists(c => Names.Equals(c.Name, b.Name)) && Find(b.Name) is not { IsIn: true }).ToList())
        {
            ForgetSecretsOf(gone.Name);
        }

        ForgetPreferences();
        if (Title != oldTitle)
        {
            PersonSounds.Renamed(App.Preferences, oldTitle, Title);
        }

        if (!IsConnected)
        {
            Nick = _nickForNow ?? config.Nick;
        }

        OnPropertyChanged(nameof(Title));
        foreach (var window in App.Windows)
        {
            window.NetworkRenamed();
        }
        Server.StateChanged();
        RefreshSettings();
        WatchFriends();
        App.LookAtList();
        App.TellColors(this);
        App.SaveSoon();
    }

    /// <summary>The fingerprint of the certificate that the last connection failed for, or null.</summary>
    public string? RefusedCertificate { get; private set; }

    /// <summary>The server that it is from.</summary>
    private (string Host, int Port) _refusedBy;

    /// <summary>The fingerprint of the certificate that a file wasn't sent to, as another one is trusted for the server.</summary>
    internal string? RefusedForFiles { get; private set; }

    /// <summary>A file wasn't sent, because of this certificate. Says how to trust it as well.</summary>
    internal void FileRefused(CertificateRefusedException certificate)
    {
        RefusedForFiles = certificate.Fingerprint;
        Tell(null, LineKind.Info, Levels.ClientNotice, $"The place for files at {certificate.Host} has a certificate with the SHA-256 fingerprint {certificate.Fingerprint}. "
            + $"To trust it as well, if you know that it is right, type /certificate trust {certificate.Fingerprint}", isSaid: false);
    }

    /// <summary>
    /// Trusts a certificate from now on. Where that is for one of several servers, or for files, what
    /// is trusted for the others stays.
    /// </summary>
    internal void Trust(string fingerprint)
    {
        Config.AcceptedCertificates = Config.OtherServers.Count > 0 || fingerprint == RefusedForFiles ? [.. Config.AcceptedCertificates.Append(fingerprint).Distinct()] : [fingerprint];
        App.SaveSoon();
    }

    /// <summary>Trusts a certificate from now on, and connects.</summary>
    public async Task AcceptCertificateAsync(string fingerprint)
    {
        // Other networks of the same bouncer have the same certificate. One question is enough.
        var (host, port) = RefusedCertificate == fingerprint && _refusedBy.Host.Length > 0 ? _refusedBy : (Config.Host, Config.Port);
        List<ChatNetwork> waiting = [this, .. App.Networks.Where(n => n != this && n.RefusedCertificate == fingerprint)];
        foreach (var network in waiting.Union(App.Networks.Where(n => n.Config is { AcceptedCertificates.Count: 0, OtherServers.Count: 0 }
            && n.Config.Host.Equals(host, StringComparison.OrdinalIgnoreCase) && n.Config.Port == port)))
        {
            network.Trust(fingerprint);
        }

        foreach (var network in waiting)
        {
            network.RefusedCertificate = null;
            await network.ConnectAsync();
        }
    }

    public async ValueTask DisposeAsync()
    {
        _isDisposed = true;
        if (_irc is { } irc)
        {
            await irc.DisposeAsync();
            await _pump;
        }

        Otr.Dispose();
    }

    private Preferences? _preferences;

    /// <summary>The settings as they are for this network: its own where it has some, and otherwise those of the program.</summary>
    public Preferences Preferences
    {
        get
        {
            if (Config.Own.Count == 0)
            {
                return App.Preferences;
            }

            if (_preferences is null)
            {
                _preferences = App.Preferences.Copy();
                foreach (var (name, value) in Config.Own)
                {
                    Options.Overridable.FirstOrDefault(o => o.Name == name)?.Write(_preferences, value);
                }
            }

            return _preferences;
        }
    }

    /// <summary>What the settings said about connecting when the connection got them last.</summary>
    private string? _connecting;

    /// <summary>Those that count at once although they have little to do with connecting.</summary>
    private static readonly HashSet<string> _askedFor = ["channel_sync", "channel_max_who_sync", "account_max_chase", "notify_check_time", "notify_whois_time"];

    private string Connecting() => string.Join('\n', Options.Program.Where(o => o.Section is "connection" or "reconnecting" or "sending" or "proxy" || _askedFor.Contains(o.Name)).Select(o => o.Read(Preferences)).Append(Preferences.SplitMarks.ToString()));

    /// <summary>It goes through a proxy, its own or that of the settings.</summary>
    internal bool UsesProxy => Config.ProxyUse == ProxyUse.On || (Config.ProxyUse == ProxyUse.Default && App.Preferences.UsesProxy);

    internal void ForgetPreferences()
    {
        _preferences = null;
        foreach (var where in Conversations.Concat(App.Windows.Where(w => w.Network == this)))
        {
            where.RefreshFormatting();
        }

        if (_irc is not null && _connecting != Connecting())
        {
            RefreshSettings();
        }
    }

    /// <summary>Why the certificate couldn't be read the last time, where the login works without it, or null.</summary>
    private string? _certificateProblem;

    internal NetworkSettings BuildSettings(DateTimeOffset? seenUpTo)
    {
        var (c, its) = (Config, Preferences);
        _connecting = Connecting();
        string? Secret(string name) => App.Secrets.Find(name);
        string? Text(string text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

        // It is shown to the server whatever the login, or no account could ever be told of it.
        X509Certificate2? certificate = null;
        _certificateProblem = CertificatePath is { } gone && !File.Exists(gone) ? $"There is no file {gone}" : null;
        if (CertificatePath is { } file && (c.NeedsCertificate || File.Exists(file)))
        {
            try
            {
                certificate = OwnCertificate.Load(file, Secret(Core.Secrets.Certificate(c.Id)));
            }
            catch (Exception e) when (!c.NeedsCertificate && e is CryptographicException or IOException or UnauthorizedAccessException)
            {
                // The password still works. The user hears of it when they connect.
                _certificateProblem = e.Message;
            }
        }

        var key = c.Login == LoginKind.Key && c.Bouncer == BouncerKind.None ? OwnCertificate.KeyOf(certificate!) : null;

        return new NetworkSettings
        {
            Host = c.Host.Trim(),
            Port = c.Port,
            UseTls = c.UseTls,
            Nick = (_nickForNow ?? c.Nick).Trim(),
            OtherNicks = [.. (c.OtherNicks.Count > 0 ? c.OtherNicks : [.. App.Preferences.AlternateNicks.Split(' ', StringSplitOptions.RemoveEmptyEntries)]).Where(n => n != c.Nick.Trim())],
            UserName = Text(c.UserName),
            RealName = Text(c.RealName),
            ServerPassword = Secret(Core.Secrets.Server(c.Id)),
            Login = c.Login is LoginKind.None or LoginKind.NickServ ? null : new LoginDetails
            {
                Account = c.LoginAccount,
                Password = c.Login == LoginKind.Password ? Secret(Core.Secrets.Account(c.Id)) : null,
                UseClientCertificate = c.Login == LoginKind.Certificate,
                Sign = key is null ? null : challenge => key.SignHash(challenge, DSASignatureFormat.Rfc3279DerSequence),
                Method = c.LoginMethod,
                IsOptional = c.ConnectsWithoutLogin,
                Device = Text(c.Device),
            },
            KnownLoginMethod = c.KnownLoginMethod,
            Bouncer = c.Bouncer == BouncerKind.None ? null : new BouncerLogin
            {
                Kind = c.Bouncer,
                User = c.BouncerUser.Trim(),
                Password = Secret(Core.Secrets.Bouncer(c.Id)) ?? "",
                Network = Text(c.BouncerNetwork),
                NetworkId = c.Bouncer == BouncerKind.Soju ? Text(c.BouncerNetworkId) : null,
                Device = Text(c.Device),
                UseClientCertificate = c.UsesBouncerCertificate && c.Bouncer == BouncerKind.Soju,
            },
            SeenUpTo = seenUpTo,
            AwayBefore = App.AwayKept.Of(c.Id),
            LoginService = Text(NickServName),
            Playback = c.Playback,
            ClearsPlayback = c.ClearsPlayback,

            // Without a network of its own, soju would mean those of all networks by it.
            MetadataKeys = c.Bouncer == BouncerKind.Soju && (c.BouncerNetwork.Length > 0 || c.BouncerNetworkId.Length > 0) ? [.. SharedMarks.KeysOf(c), BouncerBlocks.Key, .. ProfileDetail.All.Select(d => d.Key)] : [.. ProfileDetail.All.Select(d => d.Key)],
            TrustedUploadHosts = [.. c.UploadHosts],
            ClientCertificate = certificate,
            AcceptedCertificates = [.. c.AcceptedCertificates],
            Channels = [.. ChannelsToJoin()],
            CommandsOnConnect = [.. (IdentifyLine() is { } identify ? [identify] : Array.Empty<string>()), .. ConnectCommands.Take(FirstOwnCommand(App, c.CommandsOnConnect)).Select(ConnectLine).Where(l => l.Length > 0 && !IsForEncrypted(l))],
            Proxy = c.ProxyUse != ProxyUse.On ? UsesProxy ? App.Proxy : null : new ProxySettings
            {
                Kind = c.ProxyKind,
                Host = c.ProxyHost.Trim(),
                Port = c.ProxyPort,
                UserName = Text(c.ProxyUser),
                Password = Secret(Core.Secrets.Proxy(c.Id)),
            },
            Cipher = Fish,
            Pace = PaceNow,
            SplitMarks = its.SplitMarks,
            MostToAskAbout = its.SyncsChannels ? its.MostToAskAbout : 0,
            MostAccountsToAsk = its.MostAccountsToAsk,
            CheckFriendsEvery = TimeSpan.FromMinutes(its.FriendCheckMinutes),
            AskAboutFriendsEvery = TimeSpan.FromMinutes(its.FriendWhoisMinutes),
            OtherServers = [.. c.Servers.Skip(1).Select(s => new ServerAddress(s.Host, s.PortIn(c.UseTls), s.IsEncrypted(c.UseTls) || (c.UseTls && c.Bouncer != BouncerKind.None))
            {
                Password = Secret(NetworkEdits.PasswordName(c, s)),
                AddressKind = s.AddressKind ?? its.AddressKind,
                LocalAddress = LocalAddress(s),
            })],
            AddressKind = c.Servers.FirstOrDefault()?.AddressKind ?? its.AddressKind,
            FallsBackToIPv4 = its.FallsBackToIPv4,
            LocalAddress = LocalAddress(c.Servers.FirstOrDefault()),
            ConnectTimeout = TimeSpan.FromSeconds(its.ConnectTimeout),
            PingEvery = TimeSpan.FromSeconds(its.PingSeconds),
            PingTimeout = TimeSpan.FromSeconds(its.PingTimeout),
            ReconnectsAutomatically = c.Reconnects,
            ReconnectDelay = TimeSpan.FromSeconds(its.ReconnectSeconds),
            LongestReconnectDelay = TimeSpan.FromSeconds(its.LongestReconnectSeconds),
            ReconnectTries = its.ReconnectTries,
            Rejoins = its.Rejoins,
            ArrivalDelay = TimeSpan.FromSeconds(c.JoinDelay),
            UnwantedCapabilities = [.. ServerCapabilities.TurnedOff(c)],
            WantsCapability = App.Extensions.WantsCapability,
            FreshSecrets = App.Extensions.SecretsFor(this),
            SendEncoding = SendEncoding,
            FallbackEncoding = FallbackEncoding,
            MayAnswer = who => !IsIgnored(who, Levels.Ctcps),
            CtcpReply = CtcpReply,
        };

        System.Net.IPAddress? LocalAddress(ServerEntry? server) =>
            System.Net.IPAddress.TryParse(server?.LocalAddress is { Length: > 0 } own ? own : its.LocalAddress, out var address) ? address : null;
    }

    internal Encoding SendEncoding => Config.SendsOldEncoding && Config.OldEncoding.Length > 0 ? FallbackEncoding : Irc.Text.TextEncodings.Utf8;

    internal Encoding FallbackEncoding => EncodingOf(Config.OldEncoding);

    /// <summary>The encoding of that name, or the usual one from before UTF-8 when there is none or this computer doesn't know it.</summary>
    internal static Encoding EncodingOf(string name) => NamedEncoding(name) ?? Irc.Text.TextEncodings.Western;

    internal static string? WhyNotEncoding(string name) => name.Length > 0 && NamedEncoding(name) is null
        ? $"There is no encoding called {name}. Try utf-8 or cp1251" : null;

    private static Encoding? NamedEncoding(string name)
    {
        if (name.Length > 0)
        {
            try
            {
                // Some code pages are known by number but not by the short name, such as cp1251.
                if (name.StartsWith("cp", StringComparison.OrdinalIgnoreCase)
                    && int.TryParse(name.AsSpan(2), NumberStyles.None, CultureInfo.InvariantCulture, out var page) && page is > 0 and <= 65535)
                {
                    name = CodePagesEncodingProvider.Instance.GetEncoding(page)?.WebName ?? name;
                }

                return Irc.Text.TextEncodings.Get(name);
            }
            catch (ArgumentException)
            {
                // Not one this computer knows.
            }
        }

        return null;
    }

    // ---- Conversations.

    public Conversation? Find(string name) =>
        Conversations.FirstOrDefault(c => c.Kind != ConversationKind.Server && Names.Equals(c.Name, name));

    /// <summary>Opens a chat with someone, or gives the one that is open.</summary>
    public Conversation OpenChat(string nick)
    {
        if (DirectChats.IsName(nick))
        {
            return Open(nick, ConversationKind.Direct);
        }

        if (Find(nick) is null)
        {
            TakeBack(nick);
        }

        var chat = Open(nick, ConversationKind.Chat);
        Strangers.Opened(nick);
        chat.Remember().ClosedAt = null;
        if (!chat.Remember().IsOpenChat)
        {
            chat.Remember().IsOpenChat = true;
            App.SaveSoon();

            // Servers say by themselves how far channels were read on other devices, but not chats.
            if (IsConnected && HasReadMarkers && _irc is { } irc)
            {
                _ = TryAsync(() => irc.AskReadMarkerAsync(NetworkNames.OnServer(nick)));
            }
        }

        return chat;
    }

    /// <summary>Opens a channel that we aren't in, to read what was said there.</summary>
    internal Conversation OpenLeft(string channel) =>
        Open(Config.Conversations.Find(c => Names.Equals(c.Name, channel))?.Name ?? channel, ConversationKind.Channel);

    /// <summary>Closes a conversation: a chat is put away, and a channel is left.</summary>
    /// <param name="conversation">The conversation.</param>
    /// <param name="reason">What to say in the channel, or empty for the usual.</param>
    /// <param name="isByUser">The user is there and closed it.</param>
    public async Task CloseAsync(Conversation conversation, string reason = "", bool isByUser = true)
    {
        if (conversation.Kind == ConversationKind.Window)
        {
            App.CloseWindow(conversation);
            return;
        }

        if (conversation.Kind == ConversationKind.Server)
        {
            App.CloseStatus(conversation);
            return;
        }

        // Once it is left, nothing of it is known any more.
        var closed = ToReopen(conversation);
        if (conversation is { Kind: ConversationKind.Channel, IsIn: true } && IsConnected && !await PartAsync(conversation, reason) && IsConnected)
        {
            // The server still has us in it, so what is said there goes on being shown.
            return;
        }

        if (isByUser)
        {
            if (conversation.Kind != ConversationKind.Direct)
            {
                App.Closed(closed);
            }

            App.SoundClosed();
        }

        if (conversation.Kind == ConversationKind.Direct && App.DirectChats.With(this, conversation.Nick) is { State: not DirectChatState.Offered } direct)
        {
            App.DirectChats.Close(direct);
        }

        if (conversation.Kind == ConversationKind.Channel && !_closing.Contains(conversation.Name))
        {
            _irc?.Forget(conversation.Name);
        }

        if (conversation.Kind == ConversationKind.Chat && (Config.ClearsPlayback || Config.Playback == PlaybackRange.Everything) && _irc is { } znc && IsConnected)
        {
            // Or it would be back with everything in it the next time.
            await TryAsync(() => znc.ForgetPlaybackAsync(NetworkNames.OnServer(conversation.Name)));
        }

        ForgetChannel(conversation.Name);
        if (conversation.Config is { } config)
        {
            config.IsOpenChat = false;
            if (conversation.Kind == ConversationKind.Chat)
            {
                // What is still to come from before then may never have been here, but was closed too.
                var (last, now) = (conversation.Lines.LastOrDefault(l => l is { IsChat: true, SendState: SendState.Done })?.Time, ServerTime);
                config.ClosedAt = last < now ? last : now;
            }
        }

        var buffer = conversation.Buffer;
        App.Closing(conversation);
        if (conversation.Config is { Draft.Length: > 0 } || (conversation.IsTalk && (conversation.Draft.Length > 0 || conversation.Waiting.Count > 0)))
        {
            // Or what was sent since the settings were last written would be in the message box again.
            KeepDraft(conversation);
        }

        if (conversation.IsTalk)
        {
            foreach (var line in conversation.WaitingForEcho)
            {
                if (line.SentBy == this && line.SendId is { } id)
                {
                    // The previous lines of the closed buffer needn't stay in memory for one echo.
                    line.Follow(null);
                    var name = line.Source?.Conversation ?? conversation.Name;
                    var deletes = isByUser && App.Preferences.ClosedHistory == ClosedHistory.Delete && Names.Equals(name, conversation.Name);
                    _sentElsewhere[id] = (name, deletes ? null : line);
                }
            }
        }

        _withoutHistory.Remove(conversation);
        Conversations.Remove(conversation);
        App.LookAtList();
        if (isByUser && buffer != conversation)
        {
            App.CloseWhenEmpty(buffer);
        }

        _unavailable.Remove(_unavailable.Keys.FirstOrDefault(c => Names.Equals(c, conversation.Name)) ?? "");
        if (conversation.IsTalk && isByUser)
        {
            App.HistoryOnClosing(this, conversation);
        }

        App.SaveSoon();
    }

    /// <summary>Tells the server that we part a channel that is closed. When a reason can't be sent, such as one that is too long, nothing is.</summary>
    private async Task<bool> PartAsync(Conversation channel, string reason)
    {
        _closing.Add(channel.Name);
        if (await SendPartAsync(channel, reason))
        {
            return true;
        }

        _closing.Remove(channel.Name);
        return false;
    }

    private async Task<bool> SendPartAsync(Conversation channel, string reason)
    {
        if (reason.Length > 0)
        {
            return await SendAsync(irc => irc.PartAsync(channel.Name, OneLine(reason)));
        }

        // The usual one keeps nobody in, however long it gets with what it is filled with.
        var text = OwnOrUsual(Config.PartMessage, App.Preferences.PartMessage);
        if (!await PrepareAsync(text, channel) || !channel.IsIn)
        {
            return false;
        }

        var usual = Ours(text, channel);
        return await SendAsync(async irc =>
        {
            try
            {
                await irc.PartAsync(channel.Name, usual);
            }
            catch (ArgumentException e) when (e.ParamName == "message" && usual.Length > 0 && IsConnected)
            {
                await irc.PartAsync(channel.Name);
                Tell($"Left {channel.Name} without your message, which is too long");
            }
        });
    }

    /// <summary>Tells what became of something that has no buffer any more.</summary>
    internal void Tell(string text)
    {
        Server.Add(NewLine(LineKind.Info, Levels.ClientCrap, text, Present));
        App.Announcer.Say(text);
    }

    internal Conversation Open(string name, ConversationKind kind)
    {
        if (Find(name) is { } known)
        {
            return known;
        }

        var made = new Conversation(this, name, kind) { OpenedAt = App.Clock.GetUtcNow(), IsIn = kind == ConversationKind.Chat && IsConnected, IsCaughtUp = kind == ConversationKind.Chat && _hasAllChats };
        if (kind == ConversationKind.Chat)
        {
            made.Away = Conversations.Where(c => c.Kind == ConversationKind.Channel).Select(c => c.FindPerson(name)).FirstOrDefault(p => p is not null)?.Member.User.Away;
            made.IsOnline = OnlineFriends.Contains(name, Names) ? true : null;
        }

        (made.Draft, made.IsDraftTyped) = (made.Config?.Draft ?? "", made.Config?.IsDraftTyped == true);

        // The network itself is always the first.
        var index = 1;
        while (index < Conversations.Count && Order(Conversations[index]).CompareTo(Order(made)) < 0)
        {
            index++;
        }

        Conversations.Insert(index, made);
        App.LookAtList();
        made.Loading = ShowStoredAsync(made, 200, countsUnread: true);
        return made;
    }

    private string Key(Conversation conversation) => Key(conversation.Name);

    /// <summary>The name a conversation's messages are kept under in the history file.</summary>
    public string HistoryKey(string conversation) => Key(conversation);

    internal string Key(string conversation) => Rules.CaseMapping.Fold(conversation);

    // ---- History.

    private string? _olderProblem;

    private async Task<ImmutableArray<StoredLine>?> OlderAsync(Conversation conversation, int limit, StoredLine? before, bool reports)
    {
        try
        {
            var lines = await App.History.ReadLatestAsync(Config.Id, Key(conversation), limit, before);
            _olderProblem = null;
            return lines;
        }
        catch (HistoryException e)
        {
            if (reports && _olderProblem != e.Message)
            {
                _olderProblem = e.Message;
                App.TellProblem("Older messages can't be read: " + e.Message);
            }

            return null;
        }
    }

    internal Task<int> LoadStoredAsync(Conversation conversation, int limit = 200, bool reports = true) =>
        conversation.HasAllStored ? Task.FromResult(0) : ShowStoredAsync(conversation, limit, reports: reports);

    /// <summary>
    /// Looks for the next older line in the history file, page by page, and takes in what is up to it.
    /// Without one, nothing is taken in. False when there is none, null on a read error. Only looked for from
    /// <paramref name="since"/> to before <paramref name="until"/>, where they are given.
    /// </summary>
    internal async Task<bool?> LoadToStoredAsync(Conversation conversation, Func<StoredLine, bool> fits, DateTimeOffset? since = null, DateTimeOffset? until = null)
    {
        await conversation.Loading;
        var before = conversation.OldestStored;
        if (until is { } end && !(before?.Time < end))
        {
            // Years can be between, and none of them has to be read for it.
            before = new StoredLine(end, LineKind.Message, "", "");
        }

        while (!conversation.HasAllStored)
        {
            if (await OlderAsync(conversation, 1000, before, reports: false) is not { } page)
            {
                return null;
            }

            if (page.IsEmpty || page[^1].Time < since || !Conversations.Contains(conversation))
            {
                return false;
            }

            if (page.LastOrDefault(fits) is { } found)
            {
                using var whole = conversation.StayWhole();
                while (!conversation.HasAllStored && !(conversation.OldestStored is { } oldest && (oldest.Time < found.Time || (oldest.Time == found.Time && oldest.Id <= found.Id))))
                {
                    if (await LoadStoredAsync(conversation, 1000, reports: false) < 0)
                    {
                        return null;
                    }
                }

                return true;
            }

            before = page[0];
        }

        return false;
    }

    /// <summary>Gets what is older until it goes back to a time, from the history file and then the server.</summary>
    internal async Task<bool> LoadBackToAsync(Conversation conversation, DateTimeOffset time)
    {
        await conversation.Loading;
        using var whole = conversation.StayWhole();
        bool IsThere() => conversation.Lines.FirstOrDefault(l => !l.IsSeparator)?.Time <= time;
        while (!IsThere() && conversation is { IsTalk: true, HasAllStored: false })
        {
            // A page can be hidden as a whole, which isn't the end of it.
            if (await LoadStoredAsync(conversation, 1000, reports: false) < 0)
            {
                return false;
            }
        }

        // A server can have years of it, which isn't worth the wait.
        for (var i = 0; i < 50 && !IsThere() && conversation.IsTalk; i++)
        {
            var count = 0;
            if (!await TryAsync(async () => count = await LoadOlderOfAsync(conversation)) || count <= 0)
            {
                break;
            }
        }

        return true;
    }

    /// <summary>Has an open conversation look through the history again, after something was put between what it shows.</summary>
    internal async Task ShowImportedAsync(string name)
    {
        if (Find(name) is not { IsTalk: true } conversation)
        {
            return;
        }

        await conversation.Loading;
        (conversation.OldestStored, conversation.HasAllStored) = (null, false);
        conversation.Loading = ShowStoredAsync(conversation, 200);
        await conversation.Loading;
    }

    private async Task<int> ShowStoredAsync(Conversation conversation, int limit, bool countsUnread = false, bool reports = true)
    {
        var before = conversation.OldestStored;
        if (await OlderAsync(conversation, limit, before, reports) is not { } stored)
        {
            return -1;
        }

        if (conversation.ForgotThrough > 0)
        {
            stored = stored.RemoveAll(l => l.Id <= conversation.ForgotThrough);
        }
        if (conversation.OldestStored != before)
        {
            // Meanwhile others were loaded, or so much was said that the oldest lines are only in the history file by now.
            return await ShowStoredAsync(conversation, limit, countsUnread, reports);
        }

        if (stored.IsEmpty)
        {
            conversation.HasAllStored = true;
            return 0;
        }

        conversation.OldestStored = stored[0];
        conversation.ForgetReplayed();
        var readUpTo = countsUnread && !App.Sees(conversation) ? conversation.Config?.ReadUpTo : null;
        var added = 0;
        foreach (var line in stored)
        {
            var shown = new ChatLine(App.Wording)
            {
                StoredId = Task.FromResult(line.Id),
                IsImported = (line.Level & HistoryStore.Imported) != 0,
                KeptAt = line.IsOwn ? line.Time : null,
                Time = line.Time,
                Kind = line.Kind,
                Level = (line.Level & Levels.All) is not Levels.None and var level ? level : LevelOf(line.Kind, conversation.IsPrivate, line.IsMention),
                Sender = line.Sender,
                Text = line.Text,
                MessageId = line.MessageId,
                ReplyTo = line.ReplyTo,
                IsOwn = line.IsOwn,
                IsMention = line.IsMention,
                OnlyFor = line.OnlyFor,
                RelayedBy = line.RelayedBy,
                IsEncrypted = line.Secrecy == Secrecy.Encrypted,
                IsNotEncrypted = line.Secrecy == Secrecy.NotEncrypted,
                IsHistory = true,
            };
            if (line.IsDeleted)
            {
                shown.Delete();
            }

            if (conversation.Hides(shown.Level) || (App.Preferences.LoadsOnlyMessages && !countsUnread && !shown.IsChat) || (shown is { IsChat: true, IsOwn: false } && conversation.FiltersOut(shown.PlainText, shown.IsMention))
                || !conversation.Add(shown))
            {
                continue;
            }

            added++;
            if (shown.IsChat)
            {
                conversation.Spoke(shown.Sender, shown.Time);
            }

            // What was imported from a log was said long ago, or read elsewhere.
            if (shown is { IsChat: true, IsOwn: false } && shown.Time > readUpTo && (line.Level & HistoryStore.Imported) == Levels.None && conversation.HasActivity(shown.Level))
            {
                conversation.CountUnread(shown);
            }
        }

        conversation.ForgetReplayed();
        return added;
    }

    /// <summary>Gets older messages, from the history file and then from the server. Returns how many came.</summary>
    public async Task<int> LoadOlderAsync(Conversation conversation)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        if (conversation.Buffer.Parts.Count == 0)
        {
            return await LoadOlderOfAsync(conversation);
        }

        // First of the one that goes back least far, so that nothing is left out between the others.
        foreach (var part in conversation.Buffer.Parts.OrderByDescending(p => p.Lines.FirstOrDefault(l => !l.IsSeparator)?.Time ?? DateTimeOffset.MaxValue).ToList())
        {
            if (await part.Network.LoadOlderOfAsync(part) is not 0 and var count)
            {
                return count;
            }
        }

        return 0;
    }

    private async Task<int> LoadOlderOfAsync(Conversation conversation)
    {
        if (!conversation.IsTalk)
        {
            // Its name can be that of a person.
            return 0;
        }

        await conversation.Loading;
        while (!conversation.HasAllStored)
        {
            if (await ShowStoredAsync(conversation, 200, reports: false) is not 0 and var count)
            {
                return count;
            }
        }

        if (conversation.Kind == ConversationKind.Direct || !IsConnected || !HasServerHistory || conversation.HasAllFromServer || _irc is not { } irc)
        {
            return 0;
        }

        using (conversation.StayWhole())
        {
            return await LoadFromServerAsync(irc, conversation);
        }
    }

    private async Task<int> LoadFromServerAsync(IrcNetwork irc, Conversation conversation)
    {
        var oldest = conversation.Lines.FirstOrDefault(l => l.IsChat);
        var point = oldest is null ? null : new HistoryPoint(oldest.Time, oldest.MessageId);
        var added = 0;
        while (added == 0)
        {
            var page = await irc.GetHistoryAsync(
                NetworkNames.OnServer(conversation.Name), point is null ? HistoryRange.Latest : HistoryRange.Before, point, HistoryPage);
            if (!Conversations.Contains(conversation))
            {
                // It was closed meanwhile, and would come back.
                break;
            }

            if (await ShowPageAsync(conversation, page) is not { } count)
            {
                break;
            }

            added = count;
            if (page.IsEnd || page.Events.IsEmpty)
            {
                conversation.HasAllFromServer = true;
                break;
            }

            point = PointOf(page.Events[0]);
        }

        return added;
    }

    /// <summary>For what nobody waits for: a mistake there would otherwise never be heard of.</summary>
    internal async Task WatchAsync(Task task)
    {
        try
        {
            await task;
        }
#pragma warning disable CA1031 // It is told, and the rest goes on.
        catch (Exception e)
#pragma warning restore CA1031
        {
            App.Report(e);
        }
    }

    // What was missing when we connected, before newer messages move the time on.
    private readonly Dictionary<Conversation, (DateTimeOffset? Known, DateTimeOffset At)> _withoutHistory = [];
    private DateTimeOffset? _chatsBeforeHistory;
    private bool _toldOfMissingChats;

    private void RememberBeforeHistory(Conversation conversation, DateTimeOffset at) =>
        _withoutHistory.TryAdd(conversation, (conversation.Config?.CaughtUpTo, at));

    private async Task HistoryStartedAsync(DateTimeOffset at)
    {
        var ready = _readyAt;
        _hasAllChats = false;
        var channels = Conversations.Where(c => c.Kind == ConversationKind.Channel && c.IsIn).ToList();
        foreach (var conversation in channels.Concat(Conversations.Where(c => c.Kind == ConversationKind.Chat)))
        {
            conversation.IsCaughtUp = false;
            if (_withoutHistory.TryGetValue(conversation, out var earlier) && conversation.Config is { } config)
            {
                // Leave the gap for the next connection if this one breaks before the answer.
                config.CaughtUpTo = earlier.Known ?? conversation.NewestBefore(earlier.At)?.Time;
                App.SaveSometime();
            }
        }

        foreach (var channel in channels)
        {
            if (!HasServerHistory || ready != _readyAt)
            {
                return;
            }

            if (channel.IsIn && Conversations.Contains(channel))
            {
                await CatchUpAsync(channel, at);
            }
        }

        if (HasServerHistory && ready == _readyAt)
        {
            await FindMissedChatsAsync(at);
        }
    }

    /// <summary>Gets what was said while we were away, from where we left off.</summary>
    private async Task CatchUpAsync(Conversation conversation, DateTimeOffset arrivedAt)
    {
        if (!HasServerHistory || _irc is not { } irc)
        {
            RememberBeforeHistory(conversation, arrivedAt);
            // ZNC's playback says when it is over. Without any of that, there is nothing to wait for.
            conversation.IsCaughtUp = !Can("znc.in/playback");
            return;
        }

        try
        {
            await conversation.Loading;
            var most = Preferences.HistoryFetch;
            if (most == 0)
            {
                HasAll(conversation, arrivedAt);
                return;
            }

            // Some servers give only a few at once, so it is the messages that count, not how often it asks.
            var (atOnce, came) = (Math.Min(HistoryPage, most), 0);
            var (known, at) = _withoutHistory.Remove(conversation, out var earlier) ? earlier : (conversation.Config?.CaughtUpTo, arrivedAt);
            var point = known is { } time ? new HistoryPoint(time, null) : conversation.NewestBefore(at);
            while (true)
            {
                if (point is null || came >= most)
                {
                    // New to us, or away for so long that the newest matter more than everything in between.
                    var newest = await irc.GetHistoryAsync(NetworkNames.OnServer(conversation.Name), limit: atOnce);
                    if (!Conversations.Contains(conversation))
                    {
                        return;
                    }

                    if (point is not null && newest.Events is [var first, ..] && first.Time > point.Time)
                    {
                        conversation.Add(NewLine(LineKind.Info, Levels.ClientNotice, "Some messages are missing here, because there were too many", first.Time.AddTicks(-1), isHistory: true));
                    }

                    if (await ShowPageAsync(conversation, newest) is null)
                    {
                        return;
                    }

                    break;
                }

                var page = await irc.GetHistoryAsync(NetworkNames.OnServer(conversation.Name), HistoryRange.After, point, atOnce);
                if (!Conversations.Contains(conversation))
                {
                    return;
                }

                if (await ShowPageAsync(conversation, page) is null)
                {
                    return;
                }

                came += page.Events.Length;
                if (page.IsEnd || page.Newest is null || page.Newest.Time < point.Time
                    || (page.Newest.Time == point.Time && (page.Newest.MessageId is null || page.Newest.MessageId == point.MessageId)))
                {
                    break;
                }

                // If the connection breaks now, it goes on from here.
                point = page.Newest;
                conversation.CaughtUpTo(point.Time);
            }

            HasAll(conversation, arrivedAt);
            if (App.Sees(conversation))
            {
                conversation.MarkAllRead();
            }
        }
        catch (Exception e) when (e is RequestFailedException or NotConnectedException or ObjectDisposedException)
        {
            // There will be another chance after the next connection.
        }
    }

    /// <summary>Nothing said there until a time is missing any more, nor what came since we are back.</summary>
    private static void HasAll(Conversation conversation, DateTimeOffset until)
    {
        conversation.IsCaughtUp = true;
        var newest = conversation.Lines.LastOrDefault(l => l is { IsChat: true, SendState: SendState.Done } && (!l.IsOwn || l.MessageId is not null));
        conversation.CaughtUpTo(newest?.Time > until ? newest.Time : until);
    }

    /// <summary>ZNC has played all that it kept.</summary>
    private void Played(DateTimeOffset time)
    {
        _hasAllChats = true;
        foreach (var conversation in Conversations.Where(c => c.IsTalk))
        {
            if (!HasServerHistory)
            {
                RememberBeforeHistory(conversation, time);
            }

            conversation.ForgetReplayed();
            HasAll(conversation, time);
            if (App.Sees(conversation))
            {
                conversation.MarkAllRead();
            }
        }
    }

    /// <summary>
    /// Everywhere that something was said in a time. A server only tells some at once, and channels
    /// count too, so after a full answer the times that it left out are asked for.
    /// </summary>
    /// <returns>Them, and the time after which not everything could be asked for, or null when all was.</returns>
    private async Task<(IReadOnlyList<ConversationInfo> Found, DateTimeOffset? Until)> FindConversationsAsync(IrcNetwork irc, DateTimeOffset from, DateTimeOffset to)
    {
        var all = new Dictionary<string, ConversationInfo>(Names);
        var times = new Stack<(DateTimeOffset From, DateTimeOffset To)>([(from, to)]);
        DateTimeOffset? until = null;
        void LeaveOut(DateTimeOffset since) => until = until < since ? until : since;
        for (var i = 0; i < 50 && times.TryPop(out var time); i++)
        {
            var found = await irc.GetConversationsAsync(time.From, time.To, HistoryPage);
            foreach (var one in found)
            {
                all.TryAdd(one.Conversation, one);
            }

            if (found.Length >= Math.Min(HistoryPage, Rules.HistoryLimit ?? HistoryPage))
            {
                // Which end it began at differs. The ends are asked for again, as several can have the same time.
                var (first, last) = (found.Min(f => f.LastMessageAt), found.Max(f => f.LastMessageAt));
                if (first == last && (first <= time.From || last >= time.To))
                {
                    // More than it tells at once were at the very same time, and there is no other way to ask.
                    LeaveOut(time.From);
                    continue;
                }

                if (last < time.To)
                {
                    times.Push((last, time.To));
                }

                if (first > time.From)
                {
                    times.Push((time.From, first));
                }
            }
        }

        foreach (var (since, _) in times)
        {
            LeaveOut(since);
        }

        return ([.. all.Values], until);
    }

    /// <summary>Opens the private chats that people wrote in while we were away.</summary>
    private async Task FindMissedChatsAsync(DateTimeOffset arrivedAt)
    {
        // A connection event without a time has no week before it.
        arrivedAt = arrivedAt.ToUniversalTime();
        if (arrivedAt < DateTimeOffset.MinValue.AddDays(7) || arrivedAt > DateTimeOffset.MaxValue.AddMinutes(-1))
        {
            arrivedAt = App.Clock.GetUtcNow();
        }

        var weekAgo = arrivedAt >= DateTimeOffset.MinValue.AddDays(7) ? arrivedAt.AddDays(-7) : DateTimeOffset.MinValue;
        if (!HasServerHistory || _irc is not { } irc)
        {
            _chatsBeforeHistory = Config.ChatsSeenUpTo ?? SeenBefore ?? weekAgo;
            if (!Can("znc.in/playback"))
            {
                Played(arrivedAt);
            }

            return;
        }

        var chats = Conversations.Where(c => c.Kind == ConversationKind.Chat).ToList();
        var isComplete = false;
        DateTimeOffset? until = null;
        try
        {
            var since = Config.ChatsSeenUpTo ?? _chatsBeforeHistory ?? await App.History.NewestAsync(Config.Id) ?? weekAgo;
            _chatsBeforeHistory = null;
            SeenBefore = since;
            (var all, until) = await FindConversationsAsync(irc, since, arrivedAt.AddMinutes(1));
            if (until is not null && !_toldOfMissingChats)
            {
                _toldOfMissingChats = true;
                Tell(null, LineKind.Info, Levels.ClientNotice, "Not every private chat from while you were away could be asked for. /query NICK opens one and gets its history");
            }

            isComplete = true;
            foreach (var there in all)
            {
                var found = there with { Conversation = NetworkNames.Shown(there.Conversation) };
                if (Rules.IsChannel(found.Conversation) || Names.Equals(found.Conversation, Nick) || Find(found.Conversation) is not null
                    || LineRedactor.IsService(found.Conversation))
                {
                    continue;
                }

                // Only something new opens one, and what was looked at before, was closed, or was
                // read on another device isn't new.
                var its = Config.Conversations.Find(c => Names.Equals(c.Name, found.Conversation));
                var from = Later(Later(its?.CaughtUpTo, its?.ClosedAt), Config.ChatsSeenUpTo) ?? since;
                if (found.LastMessageAt <= from)
                {
                    continue;
                }

                var missed = new List<IrcEvent>();
                var opens = false;
                try
                {
                    from = Later(from, await ReadUpToAsync(irc, found.Conversation))!.Value;
                    if (found.LastMessageAt <= from)
                    {
                        continue;
                    }

                    var point = new HistoryPoint(from);
                    for (var i = 1; ; i++)
                    {
                        var page = await irc.GetHistoryAsync(there.Conversation, HistoryRange.After, point, HistoryPage);
                        var events = page.Events.Select(NetworkNames.Shown).OfType<IrcEvent>().ToList();

                        // The answer can begin with what was said just then, which is known.
                        missed.AddRange(events.Where(e => e.Time > from));
                        opens = events.OfType<MessageEvent>().Any(m => m.Time > from && OpensChat(m, its));
                        if (opens || page.IsEnd || page.Newest is null || Find(found.Conversation) is not null
                            || (page.Newest.Time >= found.LastMessageAt && page.Events.Length < Math.Min(HistoryPage, Rules.HistoryLimit ?? HistoryPage)))
                        {
                            break;
                        }

                        if (i == 5)
                        {
                            // Too much to check without opening the chat.
                            opens = true;
                            break;
                        }

                        point = page.Newest;
                    }
                }
                catch (RequestFailedException e)
                {
                    isComplete &= e.Code == "INVALID_TARGET";
                    continue;
                }

                if (Find(found.Conversation) is not null)
                {
                    // Someone wrote there meanwhile.
                    continue;
                }

                if (missed.OfType<MessageEvent>().ToList() is [_, ..] said && !said.Exists(m => m.IsOwn) && Strangers.Holds(said[0]))
                {
                    // As if they had written while we were here.
                    foreach (var message in said.Where(m => !IsIgnored(m.Sender, LevelIn(m), null, Irc.Text.FormattedText.Strip(m.Text))))
                    {
                        _ = Strangers.Hold(message with { IsHistory = false });
                    }

                    continue;
                }

                if (opens)
                {
                    chats.Add(OpenChat(found.Conversation));
                    continue;
                }

                // These have no chat of their own, and go where such lines go.
                foreach (var happened in missed.Where(m => m is not MessageEvent { IsOwn: true }))
                {
                    HandleNamed(happened);
                }
            }
        }
        catch (Exception e) when (e is RequestFailedException or NotConnectedException or ObjectDisposedException)
        {
            // Not every server can say. The chats that are open are still brought up to date.
            isComplete = false;
        }

        // Someone may have written while we asked, which opened a chat without what came before.
        chats = [.. chats.Union(Conversations.Where(c => c is { Kind: ConversationKind.Chat, IsCaughtUp: false }))];
        foreach (var chat in chats)
        {
            await CatchUpAsync(chat, arrivedAt);
        }

        _hasAllChats = IsConnected;
        if (isComplete && chats.TrueForAll(c => c.IsCaughtUp))
        {
            // What couldn't be asked for is asked for again the next time.
            Config.ChatsSeenUpTo = until < arrivedAt ? until : arrivedAt;
            App.SaveSoon();
        }
    }

    private static DateTimeOffset? Later(DateTimeOffset? one, DateTimeOffset? other) => one is null || other > one ? other : one;

    private bool OpensChat(MessageEvent message, ConversationConfig? its) => message.IsOwn
        ? its?.ClosedAt is null && Preferences.OpensOwnChats && (Levels.Msgs & Preferences.ChatLevels) != Levels.None
        : (LevelIn(message) & Preferences.ChatLevels) != Levels.None && !IsIgnored(message.Sender, LevelIn(message), null, Irc.Text.FormattedText.Strip(message.Text));

    private bool HasReadMarkers => Can("draft/read-marker") || Can("soju.im/read");

    private static Levels LevelIn(MessageEvent message) => LevelOf(
        message.Kind switch { MessageKind.Action => LineKind.Action, MessageKind.Notice => LineKind.Notice, _ => LineKind.Message }, isPrivate: true, isMention: false);

    /// <summary>Whoever waits to hear how far a private chat was read on the user's devices.</summary>
    private readonly Dictionary<string, TaskCompletionSource<DateTimeOffset?>> _readAsked;

    /// <summary>How far a private chat was read on any of the user's devices, or null when the server doesn't tell.</summary>
    private async Task<DateTimeOffset?> ReadUpToAsync(IrcNetwork irc, string nick)
    {
        if (!HasReadMarkers)
        {
            return null;
        }

        var answer = _readAsked[nick] = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await irc.AskReadMarkerAsync(NetworkNames.OnServer(nick));
            return await answer.Task.WaitAsync(TimeSpan.FromSeconds(10), App.Clock);
        }
        catch (TimeoutException)
        {
            return null;
        }
        finally
        {
            _readAsked.Remove(nick);
        }
    }

    private async Task<int?> ShowPageAsync(Conversation conversation, HistoryPage page)
    {
        if (!conversation.HasAllStored && page.Events.OfType<MessageEvent>().Select(m => m.Time).ToList() is { Count: > 0 } times)
        {
            var earlier = await App.History.ImportedAsync(Config.Id, Key(conversation), times.Min(), times.Max());
            if (!Conversations.Contains(conversation))
            {
                return null;
            }

            if (earlier.Count > 0)
            {
                var shown = conversation.Lines.Where(l => l.StoredId is { IsCompletedSuccessfully: true }).Select(l => l.StoredId!.Result).ToHashSet();
                earlier.RemoveAll(l => l.Id <= conversation.ForgotThrough || shown.Contains(l.Id));
                conversation.EarlierImports = earlier;
            }
        }

        conversation.ForgetReplayed();
        var before = conversation.Lines.Count(l => l.IsChat);
        try
        {
            foreach (var happened in page.Events)
            {
                Handle(happened);
            }
        }
        finally
        {
            conversation.EarlierImports = null;
        }

        if (App.Sees(conversation))
        {
            conversation.MarkAllRead();
        }

        return conversation.Lines.Count(l => l.IsChat) - before;
    }

    /// <summary>Asks ZNC again for what was said, there or, with *, everywhere.</summary>
    internal Task<bool> PlayAgainAsync(string conversation)
    {
        foreach (var where in Conversations.ToList())
        {
            where.ForgetReplayed();
        }

        return SendAsync(irc => irc.PlayAgainAsync(NetworkNames.OnServer(conversation)));
    }

    /// <summary>Shows who is in a channel. The server is only asked about those we aren't in.</summary>
    internal async Task<bool> ListPeopleAsync(string channel, NickGroups groups, bool onlyCounts)
    {
        if (IsConnected && Find(channel) is { Kind: ConversationKind.Channel, IsIn: true, KnowsPeople: true } where)
        {
            ShowPeople(where.Name, [.. where.People.Select(p => p.Member)], groups, onlyCounts, null);
            return true;
        }

        _listing[channel] = (groups, onlyCounts);
        if (await SendAsync("NAMES", channel))
        {
            return true;
        }

        _listing.Remove(channel);
        return false;
    }

    private void ShowPeople(string channel, ImmutableArray<ChannelMember> all, NickGroups groups, bool onlyCounts, IrcEvent? about, bool isAsked = true)
    {
        var own = Find(channel);
        void Show(string text, string? laid = null) =>
            Tell(own, LineKind.Info, Levels.Crap, text, about, isSaid: false, isAsked ? RoutePlace.ServerAndCurrent : RoutePlace.Server, laid);
        string Read(string text) => App.Wording.Answered(NewLine(LineKind.Info, Levels.Crap, text, about?.Time ?? Present));
        if (all.IsEmpty)
        {
            Show($"Nobody in {channel}");
            App.Announcer.Speak(Read($"Nobody in {channel}"));
            return;
        }

        var summary = NickColumns.Summary(channel, all, Rules);
        var shown = NickColumns.Sort(all, Rules, groups);
        if (onlyCounts)
        {
            shown = [];
        }
        else
        {
            Show($"Users in {channel}:");
            if (Preferences.ListsNicksInColumns)
            {
                var width = Preferences.NamesWidth > 0 ? Math.Min(Preferences.NamesWidth, App.ListWidth) : App.ListWidth;
                foreach (var row in NickColumns.Lay(shown, width, Preferences.NamesColumns))
                {
                    Show(row.Text, row.Shown);
                }
            }
            else if (!shown.IsEmpty)
            {
                Show(NickColumns.Text(shown));
            }
        }

        Show(summary);
        if (!isAsked)
        {
            return;
        }

        App.Announcer.Speak(shown.Length is 0 or > 30 ? Read(summary) : $"{Read(NickColumns.Text(shown))}. {Read(summary)}");
    }

    private void People(MembersEvent e)
    {
        if (Find(e.Channel) is { } where)
        {
            where.SetPeople(e.Members);
            if (!e.IsHistory && App.Settings.Later.Count > 0)
            {
                foreach (var member in e.Members)
                {
                    App.Later.Seen(this, member.User);
                }
            }

            if (!where.KnowsPeople)
            {
                where.KnowsPeople = true;
                App.KnowsPeople(where);
                if (!e.IsHistory)
                {
                    _ = WatchAsync(RunChannelCommandsAsync(where));
                }

                if (Preferences.ListsNicksOnJoin && (Preferences.MostNicksOnJoin == 0 || e.Members.Length <= Preferences.MostNicksOnJoin) && !e.IsHistory && !_listing.ContainsKey(e.Channel))
                {
                    ShowPeople(e.Channel, e.Members, NickGroups.All, onlyCounts: false, e, isAsked: false);
                }
            }
        }

        if (_listing.Remove(e.Channel, out var wanted))
        {
            ShowPeople(e.Channel, e.Members, wanted.Groups, wanted.OnlyCounts, e);
        }
    }

    private static HistoryPoint PointOf(IrcEvent happened) => new(happened.Time, (happened as MessageEvent)?.MessageId);

    // ---- Doing things.

    private readonly List<string> _askedCapabilities = [];

    private bool AnsweredCapability(string name)
    {
        var index = _askedCapabilities.FindIndex(asked => asked.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            return false;
        }

        _askedCapabilities.RemoveAt(index);
        return true;
    }

    internal async Task<bool> AskForCapabilitiesAsync(string[] names)
    {
        _askedCapabilities.AddRange(names);
        if (await SendAsync(irc => irc.RequestCapabilitiesAsync(names)))
        {
            return true;
        }

        foreach (var name in names)
        {
            AnsweredCapability(name);
        }

        return false;
    }

    /// <summary>Does something that needs the connection, and says so when there is none.</summary>
    internal Task<bool> SendAsync(Func<IrcNetwork, Task> action)
    {
        if (_irc is { } irc)
        {
            return TryAsync(() => action(irc));
        }

        Failed("Not connected");
        return Task.FromResult(false);
    }

    /// <summary>Answers what the user did, where they are if that is on this network.</summary>
    private void Reply(string text) => App.Reply(Here(), text);

    /// <summary>The user is away there or back.</summary>
    internal void AwayChanged(string text, bool isAway)
    {
        // With several networks, it says which one it is about. A bouncer itself is none.
        var begin = isAway ? "You are away" : "You are back";
        Changed(App.Networks.Any(n => n != this && n.IsShown && !(n.HasNoNetwork && (n.IsConnected || n.IsWholeBouncer))) ? $"{begin} on {Title}{text[begin.Length..]}" : text);
    }

    /// <summary>Tells of a change that a command, the server or AppleCat itself can be the reason for.</summary>
    internal void Changed(string text)
    {
        if (IsAsking || App.IsUserActing)
        {
            Reply(text);
        }
        else
        {
            App.News(App.Current is { } here && here.Network == this ? here : Server, text);
        }
    }

    /// <summary>Does something, and says so when the server or the connection doesn't let it.</summary>
    internal async Task<bool> TryAsync(Func<Task> action)
    {
        try
        {
            await action();
            return true;
        }
        catch (NotConnectedException)
        {
            Failed("Not connected");
        }
        catch (ObjectDisposedException)
        {
            // Closing.
        }
        catch (Exception e) when (e is ArgumentException or FormatException)
        {
            // The name of a parameter is for programmers.
            var end = e is ArgumentException { ParamName: not null } ? e.Message.LastIndexOf(" (Parameter ", StringComparison.Ordinal) : -1;
            Failed(end > 0 ? e.Message[..end] : e.Message);
        }
        catch (RequestFailedException e)
        {
            Failed(e.Message.Length > 0 ? e.Message : "The server didn't answer");
        }

        return false;
    }

    /// <summary>What didn't work is told, also of a command that hides the rest.</summary>
    private void Failed(string why)
    {
        App.Unhush();
        Reply(why);
    }

    private bool _isTellingAway;

    /// <summary>The channels that know that the user is away.</summary>
    private readonly List<Conversation> _toldAway = [];

    /// <summary>When each channel was told last, so that going away again and again doesn't tell it every time.</summary>
    private readonly Dictionary<Conversation, long> _toldAwayAt = [];

    /// <summary>When the server was last asked to mark the user back because they wrote something.</summary>
    private long? _returningAt;
    private int _awayRequest;

    internal AwayAnswers AwayAnswers { get; }

    internal AwayNick AwayNick { get; }

    /// <summary>
    /// Marks the user away, with the usual message when there is no reason. After <paramref name="time"/>
    /// they are back by themselves.
    /// </summary>
    public async Task<bool> GoAwayAsync(string reason = "", TimeSpan? time = null)
    {
        ArgumentNullException.ThrowIfNull(reason);
        var asked = ++_awayRequest;
        var text = OneLine(reason);
        if (text.Length == 0)
        {
            var usual = AwayMessage;
            if (!await PrepareAsync(usual) || asked != _awayRequest)
            {
                return false;
            }

            text = AwayReason(usual);
        }

        _isTellingAway = App.IsUserActing && !IsAway;
        if (!await SendAsync("AWAY", text))
        {
            _isTellingAway = false;
            return false;
        }

        if (App.AutoAway.ReturnAfter(this, time) is { } until)
        {
            _irc?.StopRestoringAway(until);
        }

        App.Quiet.WentAway(this);
        return true;
    }

    /// <summary>Marks the user back.</summary>
    public async Task<bool> ComeBackAsync()
    {
        _awayRequest++;
        if (!IsConnected)
        {
            _irc?.StopRestoringAway();
            BackWhileDisconnected();
            Reply("You are back once this connects");
        }
        else if (!await SendAsync("AWAY"))
        {
            return false;
        }

        if (App.IsUserActing)
        {
            App.Quiet.CameBack(this);
        }

        return true;
    }

    private void BackWhileDisconnected()
    {
        App.AutoAway.Returned(this);
        _isTellingAway = false;
        _toldAway.Clear();
        AwayText = "";
        WasAway = false;
        OwnAway = null;
        AwayAnswers.Returned();
        _returningAt = null;
    }

    /// <summary>
    /// Tells the channels that were chosen for it. Only of what the user does themselves, not of
    /// being marked away by the program, and of coming back only where they know of being away.
    /// </summary>
    private void TellChannelsOfAway(bool isBack)
    {
        var told = Conversations.Where(c => c is { TellsAway: true, IsIn: true } && (isBack ? _toldAway.Contains(c) : _isTellingAway)).ToList();
        if (isBack || _isTellingAway)
        {
            _toldAway.Clear();
        }

        _isTellingAway = false;
        var p = App.Preferences;
        foreach (var channel in told)
        {
            if (!isBack)
            {
                if (_toldAwayAt.TryGetValue(channel, out var last) && App.Clock.GetElapsedTime(last) < TimeSpan.FromMinutes(p.AwayNewsGapMinutes))
                {
                    continue;
                }

                _toldAwayAt[channel] = App.Clock.GetTimestamp();
                _toldAway.Add(channel);
            }

            // Not SayAsync, which could take it for being back.
            var (text, isAction) = Variables.Compose(isBack ? p.BackNews : p.AwayNews, this, channel);
            if (text.Length > 0)
            {
                _ = SayToAsync(channel.Name, OneLine(text), isAction ? MessageKind.Action : MessageKind.Message, null, channel);
            }
        }
    }

    public Task<bool> SayAsync(Conversation conversation, string text, MessageKind kind = MessageKind.Message, string? replyTo = null)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        return SayToAsync(conversation.Name, text, kind, replyTo, conversation);
    }

    /// <summary>
    /// Marks the user back when they write to people themselves, if they want that. What scripts
    /// and the program say doesn't count, nor do notices and what goes to a service. Being away
    /// for Do not disturb lasts as long as that.
    /// </summary>
    private void Wrote(string target, MessageKind kind)
    {
        if (IsAway && kind != MessageKind.Notice && Preferences.ReturnsOnWriting && App.IsUserActing && !LineRedactor.IsService(target) && !App.Quiet.IsAway(this)
            && (_returningAt is not { } at || App.Clock.GetElapsedTime(at) > TimeSpan.FromSeconds(10)))
        {
            _returningAt = App.Clock.GetTimestamp();
            _ = ComeBackAsync();
        }
    }

    /// <summary>Says something to a channel or a person by name, whether there is a conversation or not. False when it didn't go out.</summary>
    public Task<bool> SayAsync(string target, string text, MessageKind kind = MessageKind.Message) => SayToAsync(target, text, kind, null);

    /// <summary>
    /// Whom the user wrote to with /msg just now without a chat being there yet. It opens with what the
    /// server says came of the message, which can be after the command is done.
    /// </summary>
    internal void Wants(string? name) => _wanted = name is null ? null : (name, App.Clock.GetTimestamp());

    /// <summary>Whether it is that chat which opens now. Only once, and not when it took so long that the user is elsewhere by now.</summary>
    private bool TakesWanted(string name)
    {
        if (_wanted is not var (wanted, at) || !Names.Equals(wanted, name))
        {
            return false;
        }

        _wanted = null;
        return App.Clock.GetElapsedTime(at) < TimeSpan.FromSeconds(30);
    }

    /// <summary>Says something to a channel or a person, whether there is a conversation or not.</summary>
    internal async Task<bool> SayToAsync(string target, string text, MessageKind kind, string? replyTo, Conversation? where = null)
    {
        var place = target.Length > 1 && Rules.StatusMessageSymbols.Contains(target[0], StringComparison.Ordinal) && Rules.IsChannel(target[1..]) ? target[1..] : target;
        if (Fish.HasLostKey(place))
        {
            Reply($"Not sent, because the key of {place} can't be read. Type /setkey with it again, or /delkey");
            return false;
        }

        ForgetNewPassword(new IrcMessage("PRIVMSG", target, text));
        if (WithoutPassword(target, text) == text && !IsHiddenFromScripts(place))
        {
            if (App.Extensions.OnSending(where ?? Find(target) ?? Server, text) is not { } changed)
            {
                return true;
            }

            text = changed;
        }

        Hush(target, text);

        // Only what really goes out: a script may keep it, and an ended OTR chat sends nothing.
        if (text.Length > 0 && Otr.StateOf(target) != OtrState.Ended && !Otr.WouldHold(target))
        {
            Wrote(place, kind);
        }

        if (DirectChats.IsName(target))
        {
            return await App.DirectChats.SayAsync(this, target, text, kind);
        }

        if (text.Length > 0 && Otr.StateOf(target) != OtrState.Off)
        {
            return await Otr.SayAsync(target, text, kind);
        }

        if (text.Length > 0 && Otr.Holds(target))
        {
            return false;
        }

        return text.Length > 0 && await SendAsync(irc => irc.SayAsync(NetworkNames.OnServer(target), text, kind, replyTo));
    }

    /// <summary>Adds a line of the program's own, or a script's.</summary>
    public void Print(Conversation where, LineKind kind, Levels level, string text) => Print(where, kind, level, text, null);

    /// <summary>The same with a picture, whose text alone is enough until the picture itself is there. Returns the line.</summary>
    public ChatLine Print(Conversation where, LineKind kind, Levels level, string text, LinkPreview? picture)
    {
        ArgumentNullException.ThrowIfNull(where);
        var line = NewLine(kind, level, text, Present);
        if (picture is not null)
        {
            App.LinkPreviews.Keep(line, picture);
        }

        where.Add(line);
        App.Trim(where);
        return line;
    }

    /// <summary>Takes a line as if the server had sent it. False when it isn't one, and null when not connected.</summary>
    public async Task<bool?> SimulateAsync(string line)
    {
        try
        {
            return _irc is { } irc ? await irc.SimulateAsync(line) : null;
        }
        catch (NotConnectedException)
        {
            return null;
        }
    }

    public Task<bool> SendAsync(string command, params string[] parameters) =>
        SendAsync(new IrcMessage(command, parameters));

    /// <summary>Sends a line as it is, except that nothing goes to an encrypted conversation as plain text.</summary>
    internal async Task<bool> SendAsync(IrcMessage message)
    {
        if (message is { Command: "PRIVMSG", Parameters: [var asked, ['\x01', ..]] })
        {
            _asked[asked] = App.Clock.GetTimestamp();
        }

        if (message.Parameters.Length == 1 && message.Command.Equals("MODE", StringComparison.OrdinalIgnoreCase) && Find(message.Parameters[0]) is { } modesOf)
        {
            modesOf.WantsModes = true;
        }

        ForgetNewPassword(message);
        if (message.Command.Equals("AWAY", StringComparison.OrdinalIgnoreCase))
        {
            HushSent(message);
            App.AwayTogether.Asked(this, message.Parameters.Any(p => p.Length > 0));
            if (!await SendAsync(irc => irc.SendAsync(message)))
            {
                App.AwayTogether.Forget(this);
                return false;
            }

            AwayText = message.Parameters.FirstOrDefault() ?? "";
            return true;
        }

        if (!IsForEncrypted(message))
        {
            HushSent(message);
            return await SendAsync(irc => irc.SendAsync(message));
        }

        const string Action = "\u0001ACTION ";
        var text = message.Parameters[^1];
        var isAction = text.StartsWith(Action, StringComparison.Ordinal);
        var kind = message.Command.Equals("NOTICE", StringComparison.OrdinalIgnoreCase) ? MessageKind.Notice : isAction ? MessageKind.Action : MessageKind.Message;
        foreach (var target in message.Parameters[0].Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!await SayToAsync(target, isAction ? text[Action.Length..].TrimEnd('\x01') : text, kind, null))
            {
                return false;
            }
        }

        return true;
    }

    private bool IsForEncrypted(IrcMessage message) =>
        message.Parameters.Length > 1 && message.Command.ToUpperInvariant() is "PRIVMSG" or "NOTICE"
        && message.Parameters[^1] is var text && OtrLine.Read(text) is null
        && (text is not ['\x01', ..] || text.StartsWith("\u0001ACTION ", StringComparison.Ordinal))
        && message.Parameters[0].Split(',').Any(t => t.TrimStart([.. Rules.StatusMessageSymbols]) is var place && (Fish.Has(place) || Otr.StateOf(place) != OtrState.Off));

    private bool IsForEncrypted(string line) => IrcMessage.TryParse(line, out var message) && IsForEncrypted(message);

    /// <summary>Keys that channels are being joined with. Only one that works is kept.</summary>
    private readonly Dictionary<string, string> _newKeys;

    /// <summary>Those that came with a link, for joining as soon as there is a connection.</summary>
    private readonly Dictionary<string, string> _linkKeys;

    /// <summary>A key from a link was tried, or the user wants something else. The one that is saved counts again.</summary>
    private void ForgetLinkKey(string channel)
    {
        if (_linkKeys.Remove(channel))
        {
            RefreshSettings();
        }
    }

    public Task<bool> JoinAsync(string channel, string? key = null)
    {
        if (channel.Contains(',', StringComparison.Ordinal))
        {
            var keys = (key ?? "").Split(',');
            return JoinAsync([.. channel.Split(',', StringSplitOptions.RemoveEmptyEntries).Select((name, i) => new ChannelToJoin(name, i < keys.Length ? keys[i] : null))]);
        }

        return StartJoin(channel, key) ?? SendAsync(irc => irc.JoinAsync(channel, KeyFor(channel, key)));
    }

    /// <summary>Joins several channels in as few lines as the server takes. One without a key gets the one that is saved for it.</summary>
    public async Task<bool> JoinAsync(IReadOnlyList<ChannelToJoin> channels)
    {
        ArgumentNullException.ThrowIfNull(channels);
        var isDone = true;
        List<ChannelToJoin> together = [];
        foreach (var channel in channels)
        {
            if (StartJoin(channel.Name, channel.Key) is { } opened)
            {
                isDone &= await opened;
            }
            else if (!string.IsNullOrEmpty(channel.Key) && _irc?.IsLessPrivate == true)
            {
                // A typed key goes there all the same. Together, the library would leave it out.
                isDone &= await SendAsync(irc => irc.JoinAsync(channel.Name, channel.Key));
            }
            else
            {
                together.Add(new(channel.Name, KeyFor(channel.Name, channel.Key)));
            }
        }

        return (together.Count == 0 || await SendAsync(irc => irc.JoinAsync(together))) && isDone;
    }

    /// <summary>Notes that the user wants to be in a channel. Not null when we are in it already and it only had to open.</summary>
    private Task<bool>? StartJoin(string channel, string? key)
    {
        _newKeys.Remove(channel);
        ForgetLinkKey(channel);
        _joinsAsked.Add(channel);
        if (OpenClaimed([channel]) is { } opened)
        {
            return opened;
        }

        if (!string.IsNullOrEmpty(key))
        {
            _newKeys[channel] = key;
        }

        return null;
    }

    /// <summary>Without a key, the one that worked before. No server minds one that isn't needed.</summary>
    private string? KeyFor(string channel, string? typed)
    {
        if (!string.IsNullOrEmpty(typed))
        {
            return typed;
        }

        var known = App.Secrets.Find(Core.Secrets.ChannelKey(Config.Id, channel));
        if (!string.IsNullOrEmpty(known) && _irc?.IsLessPrivate == true)
        {
            Trouble($"The key of {channel} wasn't sent, because this server has no encryption. /join {channel} and the key does it anyway");
            return null;
        }

        return string.IsNullOrEmpty(known) ? null : known;
    }

    /// <summary>Changes a topic, or takes it away when the text is empty. In an encrypted channel it is encrypted too.</summary>
    public Task<bool> SetTopicAsync(string channel, string text)
    {
        if (Fish.Cover(channel, OneLine(text)) is not { } covered)
        {
            Reply($"Not changed, because the key of {channel} couldn't be read");
            return Task.FromResult(false);
        }

        return SendAsync("TOPIC", channel, text.Length == 0 ? "" : covered);
    }

    /// <summary>
    /// Leaves a channel, and joins it again with the key it had once we are out of it. Bouncers such
    /// as soju ignore a join while they still have us in the channel.
    /// </summary>
    public async Task<bool> CycleAsync(string channel, string reason)
    {
        _cycling[channel] = App.Clock.GetTimestamp();
        if (await (reason.Length == 0 ? SendAsync("PART", channel) : SendAsync("PART", channel, OneLine(reason))))
        {
            return true;
        }

        _cycling.Remove(channel);
        return false;
    }

    public Task<bool> WhoisAsync(string nick)
    {
        _whoisFor = (nick, App.Clock.GetTimestamp());
        return AskWhoisAsync(nick);
    }

    /// <summary>Whom the user asked about, for a /whowas when they aren't there.</summary>
    private HashSet<string> AskedAbout => field ??= new(Names);

    /// <summary>Asks the server who someone is, also with the server or nick to ask before it. The answer is shown.</summary>
    internal Task<bool> AskWhoisAsync(params string[] words)
    {
        if (Preferences.AsksWhowas && words is [.., var nick] && !nick.AsSpan().ContainsAny("*?,"))
        {
            if (AskedAbout.Count > 50)
            {
                AskedAbout.Clear();
            }

            AskedAbout.Add(nick);
        }

        return SendAsync("WHOIS", words);
    }

    /// <summary>
    /// Asks the server who someone is, for a command or plugin that needs to know. Nothing is shown.
    /// Null when they aren't there, or the server doesn't say.
    /// </summary>
    public async Task<UserInfo?> LookUpAsync(string nick)
    {
        ArgumentException.ThrowIfNullOrEmpty(nick);
        if (_lookUps.TryGetValue(nick, out var asked))
        {
            return await asked.Task;
        }

        var answer = new TaskCompletionSource<UserInfo?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _lookUps[nick] = answer;
        try
        {
            return await SendAsync("WHOIS", nick) ? await answer.Task.WaitAsync(TimeSpan.FromSeconds(10), App.Clock) : null;
        }
        catch (TimeoutException)
        {
            return null;
        }
        finally
        {
            // Whoever asked for the same meanwhile waits for this.
            answer.TrySetResult(null);
            _lookUps.Remove(nick);
        }
    }

    public async Task<bool> ListChannelsAsync()
    {
        // Asked again while the list still comes, there would be two of them in one.
        if (_listedAt is { } at && App.Clock.GetElapsedTime(at) < TimeSpan.FromMinutes(2))
        {
            return IsConnected;
        }

        _listedAt = App.Clock.GetTimestamp();
        Channels.Clear();
        (_listedText, _isListCut) = (0, false);
        if (await SendAsync("LIST"))
        {
            return true;
        }

        _listedAt = null;
        return false;
    }

    /// <summary>Reacts to a line where it belongs, which can be another conversation or network than the one that shows it.</summary>
    public Task<bool> ReactAsync(Conversation conversation, ChatLine line, string reaction) =>
        line.Source is { } source ? source.Network.ReactAsync(source.Conversation, line, reaction) : ReactAsync(conversation.Name, line, reaction);

    /// <summary>
    /// Whether what is said there, or was said in a line, is encrypted. A reaction goes to the server as it is, so
    /// it would tell a part of the talk to everyone in between.
    /// </summary>
    private bool KeepsReactionsOut(string conversation, ChatLine line) =>
        line.IsEncrypted || Encrypts(conversation) || Otr.StateOf(conversation) != OtrState.Off;

    /// <summary>Whether the user can react to a line, wherever it is shown.</summary>
    public static bool CanReactTo(Conversation shown, ChatLine line)
    {
        ArgumentNullException.ThrowIfNull(shown);
        ArgumentNullException.ThrowIfNull(line);
        var (network, conversation) = line.Source is { } source ? (source.Network, source.Conversation) : (shown.Network, shown.Name);
        return line is { IsChat: true, IsDeleted: false, MessageId: not null } && network.CanReact && !network.KeepsReactionsOut(conversation, line);
    }

    private Task<bool> ReactAsync(string conversation, ChatLine line, string reaction)
    {
        if (line.MessageId is not { } id || !CanReact)
        {
            Reply("This server doesn't support reactions");
            return Task.FromResult(false);
        }

        // One that went out before it was encrypted can be taken back.
        var has = line.Reactions.Any(r => r.Text == reaction && r.Nicks.Contains(Nick, Names));
        if (!has && KeepsReactionsOut(conversation, line))
        {
            Reply("Reactions can't be encrypted, so none is sent here");
            return Task.FromResult(false);
        }

        return SendAsync(irc => irc.ReactAsync(NetworkNames.OnServer(conversation), id, reaction, !has));
    }

    public Task<bool> DeleteAsync(Conversation conversation, ChatLine line) =>
        line.Source is { } source ? source.Network.DeleteAsync(source.Conversation, line) : DeleteAsync(conversation.Name, line);

    private Task<bool> DeleteAsync(string conversation, ChatLine line) =>
        line.MessageId is { } id && CanDelete
            ? SendAsync(irc => irc.RedactAsync(NetworkNames.OnServer(conversation), id))
            : Task.FromResult(false);

    /// <summary>Tells others that the user is typing, unless they turned that off.</summary>
    public async Task TypingAsync(Conversation conversation, TypingState state)
    {
        if (!(Config.SendsTyping ?? App.Preferences.SendsTyping) || conversation is not { IsTalk: true, Kind: not ConversationKind.Direct } || !IsConnected || _irc is null)
        {
            return;
        }

        try
        {
            await _irc.SetTypingAsync(NetworkNames.OnServer(conversation.Name), state);
        }
        catch (Exception e) when (e is NotConnectedException or ObjectDisposedException)
        {
            // Nobody to tell.
        }
    }

    internal void TellRead(Conversation conversation, DateTimeOffset time)
    {
        if (conversation is { IsTalk: true, Kind: not ConversationKind.Direct })
        {
            _irc?.MarkRead(conversation.Name, time);
        }
    }

    /// <summary>What the server says about someone, and what they say themselves, in lines.</summary>
    public ImmutableArray<string> DescribeWhois(WhoisEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        return [.. Wording.Whois(e, ServerTime, Preferences.HidesChannelIds), .. Profiles.Of(e.User.Nick).Select(p => $"{p.Detail.Title}: {p.Value}")];
    }

    public Task<bool> CancelSendingAsync() => SendAsync(async irc =>
    {
        var here = Here();
        if (await irc.CancelQueuedMessagesAsync() == 0)
        {
            Reply("No queued messages");
        }
        else
        {
            // The failures give the command its one reply, with the buffer when there is only one.
            _cancelledAt = here;
        }
    });

    // ---- Friends, bridges and ignoring.

    /// <summary>The user says that this is a bot that passes on what others say in another chat.</summary>
    public bool IsBridge(string nick) => Config.Bridges.Contains(nick, Names);

    public void SetBridge(string nick, bool isBridge)
    {
        Config.Bridges.RemoveAll(b => Names.Equals(b, nick));
        if (isBridge)
        {
            Config.Bridges.Add(nick);
        }

        App.SaveSoon();
    }

    public void SetFriend(string nick, bool isFriend) => SetFriends([nick], isFriend);

    private bool _toldFriendLimit;

    private void WatchFriends()
    {
        _irc?.WatchFor(FriendsToWatch);
        var tooMany = Config.Friends.Count > IrcNetwork.MostWatched && FriendsToWatch.Distinct(Names).Skip(IrcNetwork.MostWatched).Any();
        if (tooMany && !_toldFriendLimit)
        {
            Reply($"At most the first {IrcNetwork.MostWatched} friends are watched on {Title}. If AppleCat is waiting for your nick, it counts too");
        }

        _toldFriendLimit = tooMany;
    }

    /// <summary>Several at once, so that the server is asked about them only once.</summary>
    public void SetFriends(IReadOnlyCollection<string> nicks, bool isFriend)
    {
        ArgumentNullException.ThrowIfNull(nicks);
        foreach (var nick in nicks)
        {
            Config.Friends.RemoveAll(f => Names.Equals(f, nick));
            if (isFriend)
            {
                Config.Friends.Add(nick);
            }
            else if (OnlineFriends.FirstOrDefault(f => Names.Equals(f, nick)) is { } online)
            {
                OnlineFriends.Remove(online);
            }
        }

        WatchFriends();
        App.SaveSoon();
    }

    /// <summary>Ignores someone, or a channel, or stops that. <paramref name="what"/> is what comes after the name: levels, and a pattern.</summary>
    public void SetIgnored(string mask, bool isIgnored, string what = "", bool isEverywhere = false)
    {
        // A new list each time, since the connection reads it too, and not on our thread.
        if (!isIgnored || !isEverywhere)
        {
            Config.Ignored = IgnoredLines.With(Config.Ignored, mask, isIgnored ? what : null);
        }

        if (!isIgnored || isEverywhere)
        {
            App.Preferences.Ignored = IgnoredLines.With(App.Preferences.Ignored, mask, isIgnored ? what : null);
        }

        App.SaveSoon();
        App.SilenceAll();
    }

    internal void IgnoreForAWhile(string mask, string what)
    {
        Config.Ignored = IgnoredLines.WithForAWhile(Config.Ignored, mask, what);
        App.SaveSoon();
        App.SilenceAll();
    }

    /// <summary>Whom and what is ignored here, and on every network.</summary>
    public IReadOnlyList<IgnoredEntry> IgnoredEntries
    {
        get
        {
            var now = App.Clock.GetUtcNow();
            IEnumerable<IgnoredEntry> Of(List<string> list, bool isEverywhere) => IgnoredLines.Current(list, now).Select(i => new IgnoredEntry(IgnoredLines.Parse(i).Mask, IgnoredLines.Parse(i).Describe(now), isEverywhere) { Text = i });
            return [.. Of(Config.Ignored, false), .. Of(App.Preferences.Ignored, true)];
        }
    }

    /// <summary>Takes one of them away, and leaves others for the same nick or mask.</summary>
    public void StopIgnoring(IgnoredEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.IsEverywhere)
        {
            App.Preferences.Ignored = [.. App.Preferences.Ignored.Where(i => i != entry.Text)];
        }
        else
        {
            Config.Ignored = [.. Config.Ignored.Where(i => i != entry.Text)];
        }

        App.SaveSoon();
        App.SilenceAll();
    }

    /// <summary>Whether there is an entry for exactly this, here or for all networks.</summary>
    public bool HasIgnored(string mask) =>
        Config.Ignored.Concat(App.Preferences.Ignored).Any(entry => CommandCall.Split(entry).First.Equals(mask, StringComparison.OrdinalIgnoreCase));

    public bool IsIgnored(IrcSource who, Levels level = Levels.All, string? channel = null, string text = "") =>
        Ignoring(who, level, channel, text).IsHidden;

    /// <summary>Whether a message is one that the user ignores.</summary>
    internal bool IsIgnored(MessageEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        var text = Irc.Text.FormattedText.Strip(e.Text);
        return e.Conversation is { } channel && Rules.IsChannel(channel) ? IsIgnored(e.Sender, Levels.Public, channel, text) : IsIgnored(e.Sender, Levels.Msgs, null, text);
    }

    /// <summary>Whether what someone says there is ignored, for what goes with talking, such as typing.</summary>
    private bool IgnoresTalk(IrcSource who, string conversation) => Rules.IsChannel(conversation)
        ? IsIgnored(who, Levels.Public, conversation) : IsIgnored(who, Levels.Msgs);

    /// <summary>Whether what someone does there goes unspoken, though it is shown.</summary>
    private bool IsUnspoken(IrcSource who, string conversation) => Rules.IsChannel(conversation)
        ? Ignoring(who, Levels.Public, conversation, "").IsNoSpeech : Ignoring(who, Levels.Msgs, null, "").IsNoSpeech;

    /// <summary>Whether a text of the user's keeps someone's message from being spoken. One for a single channel lets mentions through.</summary>
    private bool IsSilenced(Conversation? where, string text, bool isMention) =>
        Filters.Fits(App.Preferences.SpeechFilters, text) || Filters.Fits(Config.SpeechFilters, text)
        || (!isMention && where is not null && Filters.Fits(where.SpeechFilters, text));

    /// <summary>What the lists of ignored people say about a line, this network's and the one for all.</summary>
    private Ignored Ignoring(IrcSource who, Levels level, string? channel, string text)
    {
        if (Blocks.Hides(who, level))
        {
            return new(true, false, false, false);
        }

        var all = default(Ignored);
        var full = $"{who.Name}!{who.User ?? "*"}@{who.Host ?? "*"}";
        var now = App.Clock.GetUtcNow();
        foreach (var entry in Config.Ignored.Concat(App.Preferences.Ignored))
        {
            var ignored = IgnoredLines.Parse(entry);
            if ((ignored.Levels & level) == Levels.None || ignored.Until <= now
                || !(Rules.IsChannel(ignored.Mask) ? channel is not null && IrcMask.IsMatch(ignored.Mask, channel, Rules.CaseMapping)
                    : IrcMask.IsMatch(ignored.Mask, ignored.Mask.AsSpan().ContainsAny('!', '@') ? full : who.Name, Rules.CaseMapping))
                || !ignored.Fits(text))
            {
                continue;
            }

            if (ignored.IsExcept)
            {
                return default;
            }

            all = new(
                all.IsHidden || (ignored.Levels & Levels.Marks) == Levels.None,
                all.IsNoActivity || ignored.Levels.HasFlag(Levels.NoAct),
                all.IsNoMention || ignored.Levels.HasFlag(Levels.NoHilight),
                all.IsNoSpeech || ignored.Levels.HasFlag(Levels.NoSpeech));
        }

        return all;
    }

    /// <summary>What isn't done with a line because of who it is from.</summary>
    private readonly record struct Ignored(bool IsHidden, bool IsNoActivity, bool IsNoMention, bool IsNoSpeech);

    // ---- What happened.

    private async Task PumpAsync(IrcNetwork irc)
    {
        while (await irc.Events.WaitToReadAsync())
        {
            var count = 0;
            while (irc.Events.TryRead(out var happened))
            {
                try
                {
                    Handle(happened);
                }
#pragma warning disable CA1031 // One event that goes wrong must not stop the ones after it.
                catch (Exception e)
#pragma warning restore CA1031
                {
                    App.Report(e);
                }

                if (++count % 50 == 0)
                {
                    await App.Pause();
                }
            }
        }
    }

    internal ChatLine NewLine(LineKind kind, Levels level, string text, DateTimeOffset time, bool isHistory = false, string? laid = null) =>
        new(App.Wording) { Kind = kind, Level = level, Text = text, Time = time, IsHistory = isHistory, LaidText = laid };

    /// <summary>
    /// Adds a line that nobody said, and says it if that is wanted. It goes where its level goes:
    /// <paramref name="own"/> is the channel or chat that it is about, if any.
    /// </summary>
    internal void Tell(Conversation? own, LineKind kind, Levels level, string text, IrcEvent? about = null, bool isSaid = true, RoutePlace place = RoutePlace.Server, string? laid = null)
    {
        if (App.IsQuiet)
        {
            if (isSaid && about?.IsHistory != true)
            {
                App.Hearing.NotSpoken(own ?? Server, text, StoppedByScript);
            }

            return;
        }

        const Levels Events = Levels.Joins | Levels.Parts | Levels.Quits | Levels.Kicks | Levels.Modes | Levels.Topics | Levels.Nicks | Levels.Invites;
        if (own is { IsTalk: true } && (level & Events) != Levels.None && about is not (null or TopicEvent { IsNew: false }))
        {
            // What is played again was written down when it happened.
            var kept = NewLine(kind, level, text, about.Time, about.IsHistory);
            if (!about.IsHistory || !own.HasSame(kept))
            {
                Keep(own.Name, kept, isEvent: true);
            }
        }
        else if (own is not { IsTalk: true } && about?.IsHistory != true)
        {
            var stored = StoredLine.Of(NewLine(kind, level, text, about?.Time ?? Present, false));
            App.LogExtra(this, "server", level, stored);
            if (App.Preferences.LogsNetworks && IsLogging(null, level))
            {
                App.Log(this, "server", stored, Config.LogName);
            }
        }

        // What the history has about a channel belongs there, whatever takes such lines now.
        var first = about?.IsHistory == true && own is not null ? own : App.Route(this, own, level);
        List<Conversation> places = [first];
        if (about?.IsHistory != true && place == RoutePlace.ServerAndCurrent && App.Current is { } current
            && (current.Network == this || current == first || (first == Server && !Server.Buffer.IsListed)))
        {
            places.Add(current);
        }
        else if (about?.IsHistory != true && place == RoutePlace.Everywhere)
        {
            // Once in a buffer that has several of them.
            places.AddRange(Conversations.DistinctBy(c => c.Buffer));
        }

        var isAnswer = IsAnswer(about, level, own);
        if (isAnswer && App.Current is { } here && here.Network == this)
        {
            places.Add(here);
        }

        // Said once, where the user is if it is there too.
        var heard = places.Find(App.IsReading) ?? first;
        foreach (var where in places.DistinctBy(p => p.Buffer))
        {
            TellIn(where, own, kind, level, text, about, isSaid && where == heard, isAnswer, laid);
        }
    }

    /// <summary>The user typed a command a moment ago.</summary>
    private long? _askedAt;

    /// <summary>When the server had said all that it says to everyone who connects.</summary>
    private long? _readyAt;

    internal bool IsAsking => _askedAt is { } at && App.Clock.GetElapsedTime(at) < TimeSpan.FromSeconds(15);

    internal void WasAsked() => _askedAt = App.Clock.GetTimestamp();

    /// <summary>What the server says now is news, not its usual greeting.</summary>
    internal bool IsSettled => _readyAt is { } at && App.Clock.GetElapsedTime(at) > TimeSpan.FromSeconds(10);

    /// <summary>Most likely what a command of the user's asked for, so it has to come to where they are.</summary>
    private bool IsAnswer(IrcEvent? about, Levels level, Conversation? own) =>
        about is { IsHistory: false } && _readyAt is not null && IsAsking && ((level == Levels.Crap && about is not UserChangedEvent) || about is TopicEvent { IsNew: false } or TopicSetByEvent) && own?.IsEntering != true;

    internal void TellIn(Conversation where, Conversation? own, LineKind kind, Levels level, string text, IrcEvent? about, bool isSaid, bool isAnswer = false, string? laid = null)
    {
        // What happened to the user themself is shown whatever is hidden of others.
        if ((about is null && App.IsHushed ? ChatApp.Hushed
            : where.Hides(level) && about is not (JoinedEvent { IsSelf: true } or KickedEvent { IsSelf: true } or NickChangedEvent { IsSelf: true }) ? NotShown : null) is { } why)
        {
            if (isSaid && about?.IsHistory != true)
            {
                App.Hearing.NotSpoken(where, NewLine(kind, level, text, Present), why);
            }

            return;
        }

        var line = NewLine(kind, level, text, about?.Time ?? Present, about?.IsHistory ?? false, laid);
        line.From = From(where, own);
        where.Add(line);
        if (!line.IsHistory)
        {
            Count(where, line);
            if (isSaid)
            {
                Say(where, line, isAnswer);
            }
        }

        App.Trim(where);
    }

    /// <summary>What to put before a line that isn't where it is from.</summary>
    private string From(Conversation where, Conversation? own) =>
        where == own || (own is null && where.Network == this && where.Kind != ConversationKind.Window) ? ""
        : own is not null ? own.Name
        : App.Networks.Count(n => n.IsShown) > 1 ? Title : "";

    /// <summary>Counts a line as unread, or everything as read when the user is looking.</summary>
    private void Count(Conversation where, ChatLine line)
    {
        if (App.Sees(where))
        {
            where.MarkAllRead();
        }
        else if (where.HasActivity(line.Level))
        {
            where.CountUnread(line);
        }
    }

    internal static Levels LevelOf(LineKind kind, bool isPrivate, bool isMention) => (kind switch
    {
        LineKind.Action => Levels.Actions | (isPrivate ? Levels.Msgs : Levels.Public),
        LineKind.Notice => isPrivate ? Levels.Notices : Levels.PubNotices,
        LineKind.Message => isPrivate ? Levels.Msgs : Levels.Public,
        LineKind.Traffic => Levels.Joins,
        LineKind.Channel => Levels.Modes,
        LineKind.Error => Levels.ClientError,
        _ => Levels.Crap,
    })
    | (isMention ? Levels.Hilight : Levels.None);

    /// <summary>A sound for something that can be told twice, or in a burst.</summary>
    private void SoundOnce(SoundEvent sound, string about, int seconds)
    {
        var key = $"{sound} {about}";
        if (!_soundedAt.TryGetValue(key, out var last) || App.Clock.GetElapsedTime(last) > TimeSpan.FromSeconds(seconds))
        {
            _soundedAt[key] = App.Clock.GetTimestamp();
            App.Sound(sound, null);
        }
        else
        {
            App.Hearing.NotSounded(null, Sounds.Of(sound).File, "it was heard a moment ago for the same");
        }
    }

    private void Trouble(string text)
    {
        Tell(null, LineKind.Error, Levels.ClientError, text, isSaid: false);
        App.Announcer.Connection(this, text);
        App.Alert(AlertKind.Error, Server, text, isProblem: true);
    }

    /// <summary>Takes in what happened on the network. Nothing from there gets into a direct chat.</summary>
    internal void Handle(IrcEvent happened)
    {
        App.CheckTime(happened);
        if (NetworkNames.Shown(happened) is { } safe)
        {
            HandleNamed(safe);
        }
        else if (happened is JoinedEvent { IsSelf: true, IsHistory: false } e)
        {
            Tell(null, LineKind.Error, Levels.ClientError, $"AppleCat can't show {e.Channel}, because the names of direct chats begin with {DirectChats.Sign}", e);
        }
    }

    /// <summary>Takes in what happened, after scripts and plugins had their say. Its names are those that are used here.</summary>
    internal void HandleNamed(IrcEvent happened)
    {
        if (happened is MessageEvent received)
        {
            // What came straight is not from the server, so nothing that is done with those is done with it.
            if (received.Conversation is not { } from || !DirectChats.IsName(from))
            {
                if (Otr.Take(received) is not { } said)
                {
                    return;
                }

                happened = said;
            }
        }

        // Passwords go no further than this: not on screen, into a file, or to a script.
        happened = happened switch
        {
            RawLineEvent e => WithoutPassword(e),
            MessageQueuedEvent e when WithoutPassword(e.Conversation, e.Text) is var safe && safe != e.Text => e with { Text = safe },
            SendFailedEvent e when WithoutPassword(e.Target, e.Text) is var safe && safe != e.Text => e with { Text = safe },
            MessageEvent { IsOwn: true, Conversation: { } to } e when WithoutPassword(to, e.Text) is var safe && safe != e.Text => e with { Text = safe },
            _ => happened,
        };

        // Scripts and the buffer must agree on who spoke. Keep the bridge for ignore rules.
        MessageEvent? bridge = null;
        if (happened is MessageEvent { IsOwn: false, RelayedBy: null, Conversation: { } channel } posted
            && Rules.IsChannel(channel) && IsBridge(posted.Sender.Name) && RelayedText.Read(posted.Text) is { } relayed)
        {
            bridge = posted;
            happened = posted with
            {
                Sender = new IrcSource(relayed.Sender),
                RelayedBy = posted.Sender.Name,
                Text = relayed.Text,
                Account = null,
                SenderRoles = [],
                IsFromServerOperator = false,
            };
        }

        var about = happened switch
        {
            MessageEvent e => e.Conversation,
            MessageQueuedEvent e => e.Conversation,
            SendFailedEvent e => e.Target.TrimStart([.. Rules.StatusMessageSymbols]),
            TopicEvent e => e.Channel,
            _ => null,
        };
        var filtered = IsHiddenFromScripts(about) || (App.HidesFromScripts && happened is MessageEvent { IsEncrypted: true })
            || (bridge is not null && IsIgnored(bridge)) ? happened : App.Extensions.Filter(this, happened);

        // Our own message has to be known to have arrived, whatever anyone thinks of it.
        if (filtered is null && happened is MessageEvent { SendId: null } stopped)
        {
            App.Hearing.NotSpoken(this, stopped, StoppedByScript);
            return;
        }

        var wasQuiet = App.IsQuiet;
        App.IsQuiet |= filtered is null;
        try
        {
            TakeIn(filtered ?? happened, bridge);
        }
        finally
        {
            App.IsQuiet = wasQuiet;
        }
    }

    private void TakeIn(IrcEvent happened, MessageEvent? bridge)
    {
        if (happened is RawLineEvent { IsFromServer: true } or RegisteredEvent or ReadyEvent or ServerReplyEvent
            or CapabilitiesChangedEvent or ServerRulesChangedEvent or OwnModeChangedEvent or MessageEvent { IsHistory: false })
        {
            _heardFromServer = true;
        }

        switch (happened)
        {
            case RawLineEvent raw:
                App.TellRaw(this, raw);
                break;
            case MessageEvent e:
                Message(e, bridge);
                if (e is { IsOwn: false, IsHistory: false } && BouncerText.HowToLoad(e.Sender.Name, e.Text) is { } hint)
                {
                    Tell(null, LineKind.Info, Levels.ClientCrap, hint);
                }

                if (e.Conversation is not { } about || !DirectChats.IsName(about))
                {
                    AnswerNickServ(e);
                }

                break;
            case MessageQueuedEvent e:
                Queued(e);
                break;
            case SendFailedEvent e:
                Failed(e);
                break;
            case ConnectionStateEvent e:
                StateChanged(e.State);
                break;
            case DisconnectedEvent e:
                Disconnected(e);
                break;
            case RegisteredEvent e:
                Nick = e.Nick;
                break;
            case ReadyEvent e:
                Ready(e);
                break;
            case CapabilitiesChangedEvent e:
                var refused = e.Rejected.Where(AnsweredCapability).ToList();
                foreach (var name in refused)
                {
                    Tell(null, LineKind.Error, Levels.ClientError, $"The server refused to turn {(name.StartsWith('-') ? "off" : "on")} {name.TrimStart('-')}", e);
                }

                _askedCapabilities.RemoveAll(n => e.Withdrawn.Contains(n.TrimStart('-')) || (n.StartsWith('-') ? !e.Enabled.Contains(n[1..]) : e.Enabled.Contains(n)));
                if (Preferences.ShowsCapabilities)
                {
                    foreach (var news in ServerCapabilities.News(_capabilities, e.Enabled, [.. OfferedCapabilities.Keys], [.. e.Offered.Keys], [.. RefusedCapabilities, .. refused], e.Refused))
                    {
                        Tell(null, LineKind.Info, Levels.Crap, news, e);
                    }
                }

                var hadHistory = HasServerHistory;
                _capabilities = e.Enabled;
                (KeepsProfiles, OfferedCapabilities, RefusedCapabilities, WithdrawnCapabilities) = (e.KeepsProfiles, e.Offered, e.Refused, e.Withdrawn);
                if (!hadHistory && HasServerHistory && _readyAt is not null)
                {
                    _ = WatchAsync(HistoryStartedAsync(e.Time));
                }

                break;
            case ServerRulesChangedEvent e:
                UseRules(e.Rules);
                break;
            case PlaybackEndedEvent e:
                Played(e.Time);
                break;
            case LoginSucceededEvent e:
                LearnLogin(e);
                break;
            case LoginFellBackEvent e:
                TellOfPassword(e);
                break;
            case OwnAccountChangedEvent e:
                if (e.Account != Account)
                {
                    var login = e.Account is null ? "logged out" : $"logged in as {e.Account}";
                    Tell(null, LineKind.Info, Levels.ClientNotice, char.ToUpperInvariant(login[0]) + login[1..], e, isSaid: false);
                    App.Announcer.Connection(this, login);
                }

                Account = e.Account;
                if (e.Account is { } account)
                {
                    LoggedIn(account);
                }

                if (e.Account is not null)
                {
                    NickServWasRight();
                    SoundOnce(SoundEvent.Identified, "", 5);
                }

                break;
            case LoginFailedEvent e:
                Tell(null, LineKind.Error, Levels.ClientError, Wording.LoginFailed(e), e, isSaid: false, Preferences.ErrorsGo);
                App.Announcer.Problem(Wording.LoginFailed(e));
                App.Alert(AlertKind.Login, Server, Wording.LoginFailed(e), isProblem: true);
                SoundOnce(SoundEvent.IdentifyFailed, "", 5);
                break;
            case NickRefusedEvent e:
                NickRefused(e);
                break;
            case LagEvent e:
                Lag = e.Lag;
                _measuring?.TrySetResult(e.Lag);
                _measuring = null;
                if (e.Lag >= TimeSpan.FromSeconds(5) && !_isSlow)
                {
                    _isSlow = true;
                    App.Sound(SoundEvent.LagHigh, null);
                    App.Announcer.Connection(this, $"lag {(int)e.Lag.TotalSeconds} seconds");
                }
                else if (e.Lag < TimeSpan.FromSeconds(2) && _isSlow)
                {
                    _isSlow = false;
                    App.Sound(SoundEvent.LagOk, null);
                    App.Announcer.Connection(this, "lag back to normal");
                }

                break;
            case ChannelsNotRestoredEvent e:
                if (Config.Channels.RemoveAll(c => c.WasJoined && (JoinsOnConnect(c) || c is { Keeping: ChannelKeeping.ForNow, IsLeft: false }) && e.Channels.Contains(c.Name, Names) && Find(c.Name)?.IsIn != true) > 0)
                {
                    App.SaveSoon();
                }

                break;
            case JoinedEvent e:
                Joined(e);
                break;
            case PartedEvent e:
                Left(e.Channel, e.User, Wording.Parted(e, Preferences.ShowsHosts), e, e.IsSelf);
                break;
            case KickedEvent e:
                Left(e.Channel, new UserInfo(e.Nick), Wording.Kicked(e), e, e.IsSelf);
                break;
            case QuitEvent e:
                Quit(e);
                if (!e.IsHistory)
                {
                    Profiles.Left(e.User.Nick);
                }

                break;
            case NickChangedEvent e:
                NickChanged(e);
                break;
            case MembersEvent e:
                People(e);
                break;
            case UserChangedEvent e:
                UserChanged(e);
                break;
            case ChannelModeChangedEvent e:
                ModeChanged(e);
                break;
            case ChannelModesEvent e when Find(e.Channel) is { } modesOf && !modesOf.TakeModes(e.Modes):
                break;
            case ChannelModesEvent e:
                Tell(Find(e.Channel), LineKind.Channel, Levels.Crap, "Modes: " + (e.Modes.IsEmpty ? "none" : Wording.ModeLetters(e.Modes, hasKeys: true)), e);
                break;
            case TopicEvent e:
                Topic(e);
                break;
            case TopicSetByEvent { IsHistory: false } e:
                var topicSetBy = $"Topic set by {IrcSource.Parse(e.By).Name}{(e.SetAt is { } at ? ", " + Wording.Moment(at) : "")}";
                if (Find(e.Channel) is { } entered)
                {
                    entered.TopicSetBy = topicSetBy;
                }

                // A bouncer passes on what the server says, and then says it itself.
                var isRepeated = _toldSetBy.TryGetValue(e.Channel, out var told) && told.Text == topicSetBy && App.Clock.GetElapsedTime(told.At) < TimeSpan.FromSeconds(3);
                _toldSetBy[e.Channel] = (topicSetBy, App.Clock.GetTimestamp());
                if (isRepeated || (!Preferences.ShowsTopicOnJoin && Find(e.Channel)?.IsEntering == true))
                {
                    break;
                }

                Tell(Find(e.Channel), LineKind.Channel, Levels.Topics, topicSetBy, e, isSaid: Find(e.Channel)?.IsEntering != true);
                break;
            case ChannelCreatedEvent e:
                Tell(Find(e.Channel), LineKind.Channel, Levels.Crap, "Channel made " + Wording.Moment(e.CreatedAt), e, isSaid: Find(e.Channel)?.IsEntering != true);
                break;
            case ChannelRenamedEvent e:
                Renamed(e);
                break;
            case TypingEvent e when !IgnoresTalk(e.Sender, e.Conversation):
                if (Find(e.Conversation) is { } typedIn && typedIn.SetTyping(e.Sender.Name, e.State))
                {
                    if (!IsUnspoken(e.Sender, e.Conversation))
                    {
                        App.Announcer.Typing(typedIn, e.Sender.Name);
                    }

                    App.Sound(SoundEvent.Typing, typedIn, isChosen: typedIn.TypingSound is not null);
                }

                break;
            case ReactionEvent e when !IgnoresTalk(e.Sender, e.Conversation):
                Reacted(e);
                break;
            case RedactedEvent e:
                if (FindLine(e.Conversation, e.MessageId) is { IsDeleted: false } gone)
                {
                    gone.Delete();
                    if (!e.IsHistory && Find(e.Conversation) is { } place)
                    {
                        App.Announcer.Changed(place, gone.IsOwn ? "Your message was deleted" : $"A message from {gone.Sender} was deleted", gone.IsOwn);
                    }
                }

                App.History.Delete(Config.Id, Key(e.Conversation), e.MessageId);
                break;
            case ReadMarkerEvent e:
                if (e.ReadUpTo is { } upTo)
                {
                    Find(e.Conversation)?.ReadUpTo(upTo);
                }

                if (_readAsked.TryGetValue(e.Conversation, out var asking))
                {
                    asking.TrySetResult(e.ReadUpTo);
                }

                break;
            case ClientTagEvent e:
                WasRead(e);
                break;
            case MetadataEvent e:
                Profiles.Handle(e);
                Shared.Handle(e);
                Blocks.Handle(e);
                break;
            case MetadataFollowedEvent e:
                Shared.Handle(e);
                Blocks.Handle(e);
                break;
            case PresenceEvent e:
                Presence(e);
                break;
            case OwnAwayChangedEvent e:
                var isNewAway = e.IsAway != IsAway && !e.IsHistory;
                if (!e.IsAway)
                {
                    // While it is still known for how long it was.
                    TellChannelsOfAway(isBack: true);
                    App.AutoAway.Returned(this);
                    AwayAnswers.Returned();
                    _returningAt = null;
                }

                IsAway = e.IsAway;
                var wasAway = OwnAway;
                // Another message while away doesn't begin the time again.
                OwnAway = !e.IsAway ? null : OwnAway is { } same ? same with { Reason = AwayText } : new AwayInfo(AwayText, App.Clock.GetUtcNow(), IsExact: true);
                var awayNews = e.IsAway ? "You are away" + (App.AutoAway.LeftOf(this) is { } left ? " for " + Wording.Duration(left) : "") + (Preferences.ShowsAwayMessage ? Wording.Because(AwayText) : "")
                    : Wording.IsBack("You are", wasAway, App.Clock.GetUtcNow());
                if (e.IsHistory || !App.AwayTogether.Answered(this, e.IsAway, isNewAway, awayNews))
                {
                    if (isNewAway)
                    {
                        App.Sound(e.IsAway ? SoundEvent.OwnAway : SoundEvent.OwnBack, null);
                    }

                    AwayChanged(awayNews, e.IsAway);
                }

                if (e.IsAway)
                {
                    TellChannelsOfAway(isBack: false);
                }

                if (e.IsAway && !e.IsHistory)
                {
                    AwayNick.WentAway();
                }
                else if (!e.IsHistory)
                {
                    AwayNick.Returned();
                }

                break;
            case AwayReplyEvent e:
                var hadReply = _awayReplies.TryGetValue(Key(e.Nick), out var before) && before == (e.Away?.Reason ?? e.Reason);
                _awayReplies[Key(e.Nick)] = e.Away?.Reason ?? e.Reason;
                if (Find(e.Nick) is { Kind: ConversationKind.Chat } awayChat)
                {
                    awayChat.Away = e.Away;
                }

                if (hadReply && Preferences.ShowsAwayReplyOnce && !e.IsHistory)
                {
                    break;
                }

                Tell(Find(e.Nick), LineKind.Info, Levels.Crap, Wording.IsAway(e.Nick, e.Away ?? new AwayInfo(e.Reason, e.Time, IsExact: false), ServerTime), e, place: RoutePlace.ServerAndCurrent);

                if (!e.IsHistory)
                {
                    App.Sound(SoundEvent.Away, null);
                }

                break;
            case InvitedEvent e:
                Invited(e);
                break;
            case WhoisEvent e when _lookUps.Remove(e.User.Nick, out var asked):
                asked.TrySetResult(e.User);
                break;
            case BouncerReturnedEvent:
                SilenceAgain();
                break;
            case ServerReplyEvent { Code: "718", Context: [var asker, ..] } e:
                WantsToWrite(asker, e);
                break;
            case ServerReplyEvent { Code: "401", Context: [var unknown, ..] } when _lookUps.Remove(unknown, out var asked):
                asked.TrySetResult(null);
                App.Files.Gone(this, unknown, $"There is nobody called {unknown}");
                break;
            case WhoisEvent e:
                AskedAbout.Remove(e.User.Nick);
                var hasWindow = _whoisFor is var (askedFor, whoisAt) && Names.Equals(askedFor, e.User.Nick) && App.Clock.GetElapsedTime(whoisAt) < TimeSpan.FromSeconds(30);
                foreach (var text in DescribeWhois(e))
                {
                    Tell(null, LineKind.Info, Levels.Crap, text, e, isSaid: !hasWindow);
                }

                if (hasWindow)
                {
                    _whoisFor = null;
                    App.TellWhois(this, e);
                }

                break;
            case ListedChannelEvent when Channels.Count >= MostListed || _listedText >= MostListedText:
                _isListCut = true;
                break;
            case ListedChannelEvent e:
                Channels.Add(e);
                _listedText += e.Channel.Length + e.Topic.Length;
                break;
            case ListEndedEvent:
                _listedAt = null;
                if (_isListCut)
                {
                    _isListCut = false;
                    Trouble($"The list of channels was too long. The first {Wording.Count(Channels.Count, "channel", "channels")} are there");
                }

                App.TellListed(this);
                break;
            case ServerSupportEvent e when Preferences.ShowsServerSupport:
                Tell(null, LineKind.Info, Levels.Crap, $"{string.Join(' ', e.Tokens)} {e.Text}", e);
                break;
            case MessageOfTheDayEvent e when Preferences.ShowsMessageOfTheDay || e.IsHistory || WasMotdAsked()
                // A bouncer that isn't on a network of its own tells there how it is.
                || (FoundBouncer != BouncerKind.None && Config.BouncerNetwork.Length == 0 && Config.BouncerNetworkId.Length == 0):
                foreach (var text in e.Lines)
                {
                    Tell(null, LineKind.Info, Levels.Crap, text, e);
                }

                break;
            case ChannelForwardedEvent e:
                Tell(Find(e.Channel), LineKind.Info, Levels.ClientNotice, $"{e.Channel} sends you on to {e.To}", e, place: Preferences.ChannelErrorsGo);
                if (_joinsAsked.Remove(e.Channel))
                {
                    _joinsAsked.Add(e.To);
                }

                App.JoinsInstead(this, e.Channel, e.To);
                break;
            case ChannelKeyChangedEvent { IsHistory: false } e when Config.Channels.Find(c => Names.Equals(c.Name, e.Channel)) is { } known:
                known.HasKey = e.Key is not null;
                App.Secrets.Keep(Core.Secrets.ChannelKey(Config.Id, known.Name), e.Key);
                App.SaveSoon();
                break;
            case OwnModeChangedEvent { IsHistory: false } e:
                ChangeOwnModes(e);
                break;
            case JoinFailedEvent e:
                if (e is { Code: "437", IsHistory: false } && Preferences.RejoinsUnavailable)
                {
                    if (!WaitsFor(e.Channel))
                    {
                        // Told once, and not each time that it still can't be joined.
                        break;
                    }
                }
                else
                {
                    // Trying again wouldn't help, whatever it was before.
                    _newKeys.Remove(e.Channel);
                    ForgetLinkKey(e.Channel);
                    DropWish(e.Channel);
                    _joinsAsked.Remove(e.Channel);
                    _unavailable.Remove(_unavailable.Keys.FirstOrDefault(c => Names.Equals(c, e.Channel)) ?? "");
                }

                Tell(Find(e.Channel), LineKind.Error, Levels.ClientError, $"Couldn't join {e.Channel}: {e.Detail}", e, isSaid: false, Preferences.ChannelErrorsGo);
                App.Announcer.Problem($"Couldn't join {e.Channel}: {e.Detail}");
                App.JoinFailed(this, e.Channel);
                if (!e.IsHistory)
                {
                    App.Alert(AlertKind.Error, Find(e.Channel) ?? Server, $"Couldn't join {e.Channel}: {e.Detail}", isProblem: true);
                    App.Sound(e.Code == "474" ? SoundEvent.Banned : SoundEvent.Locked, null);
                }

                break;
            case CtcpRequestEvent { IsHistory: false } e:
                var isOffer = e.Command.Equals("DCC", StringComparison.OrdinalIgnoreCase);
                if (!IsIgnored(e.Sender, isOffer ? Levels.Dcc : Levels.Ctcps) && !AutoIgnore.Count(e.Sender, isOffer ? Levels.Dcc : Levels.Ctcps))
                {
                    if (isOffer && Names.Equals(e.Target, Nick))
                    {
                        TakeFile(e);
                        break;
                    }

                    var all = Rules.IsChannel(e.Target) ? $" everyone in {e.Target}" : "";
                    Tell(null, LineKind.Info, isOffer ? Levels.Dcc : Levels.Ctcps,
                        isOffer ? $"{e.Sender.Name} offers{all} a file, which can only go to one person"
                            : $"{e.Sender.Name} asked{(all.Length > 0 ? all : " AppleCat")} for {e.Command}", e);
                    App.Sound(SoundEvent.Ctcp, null);
                }

                break;
            case CtcpReplyEvent { IsHistory: false, Command: "DCC" } e when e.Argument.StartsWith("REJECT SEND", StringComparison.OrdinalIgnoreCase)
                && App.Files.Declined(this, e.Sender.Name, e.Argument["REJECT SEND".Length..].Trim().Trim('"')):
                break;
            case CtcpReplyEvent { IsHistory: false, Command: "DCC" } e when e.Argument.StartsWith("REJECT CHAT", StringComparison.OrdinalIgnoreCase)
                && App.DirectChats.Declined(this, e.Sender.Name):
                break;
            case CtcpReplyEvent { IsHistory: false } e when !IsIgnored(e.Sender, Levels.Ctcps):
                var answer = $"{e.Sender.Name} answered {e.Command}: {CtcpAnswer(e)}";

                // Anyone can send an answer that nobody asked for.
                var wasAsked = _asked.TryGetValue(e.Sender.Name, out var askedAt) && App.Clock.GetElapsedTime(askedAt) < TimeSpan.FromMinutes(2);
                Tell(null, LineKind.Info, Levels.Ctcps, answer, e, isSaid: !wasAsked, wasAsked ? RoutePlace.ServerAndCurrent : RoutePlace.Server);
                if (wasAsked)
                {
                    Reply(answer);
                }

                break;
            case ServerReplyEvent e:
                TakeAccountAnswer(e);
                if (e.Code == "381" && Preferences.OperModes.Trim() is { Length: > 0 } operModes)
                {
                    _ = SendAsync("MODE", [Nick, .. CommandCall.Words(operModes)]);
                }

                ServerSaid(e);
                if (e is { Code: "401", Context: [var missing, ..] })
                {
                    App.Files.Gone(this, missing, $"There is nobody called {missing}");
                }

                if (e is { Code: "401" or "402", Context: [var sought, ..] } && AskedAbout.Remove(sought))
                {
                    _ = WatchAsync(SendAsync("WHOWAS", sought));
                }

                break;
            case AccountCreatedEvent e:
                TakeAccountAnswer(e);
                Tell(null, LineKind.Info, Levels.Crap, e.NeedsVerification
                    ? $"Account {e.Account} needs the code that was sent to you: {e.Text}" : $"Account {e.Account} was made", e);
                break;
            case AlwaysOnEvent e:
                Tell(null, LineKind.Info, Levels.Crap, $"Staying connected without AppleCat is {(e.IsInEffect ? "on" : "off")}, set to {e.Setting}", e);
                break;
            case ChannelListEvent e:
                Listed(e);
                break;
            case BouncerNetworkEvent e:
                BouncerNetwork(e);
                break;
            case LineSkippedEvent { IsOurs: true } e:
                // Logging in has words of its own.
                if (!(_irc?.IsLessPrivate == true && IdentifyLine() is { } identify && identify.StartsWith(e.Command + " ", StringComparison.OrdinalIgnoreCase)))
                {
                    Tell(null, LineKind.Error, Levels.ClientError, $"{e.Command} wasn't sent: {e.Detail}", e);
                }

                break;
            case LineSkippedEvent e:
                Tell(null, LineKind.Error, Levels.ClientError, $"AppleCat couldn't handle a {e.Command} from the server: {e.Detail}", e);
                break;
        }
    }

    /// <summary>Something that isn't a person said something, such as NickServ or a bouncer: who, and what.</summary>
    public event Action<string, string>? ServiceSpoke;

    /// <summary>A line by its identifier, in its own conversation or wherever it was put instead.</summary>
    private ChatLine? FindLine(string conversation, string messageId) =>
        Find(conversation)?.Find(messageId) ?? App.Windows.Append(Server).Select(w => w.Find(messageId)).FirstOrDefault(l => l is not null);

    /// <summary>Where we put a message of ours, to say what became of it.</summary>
    // Only until an echo, a failure or a disconnect. Keep just the number if its history was deleted.
    private readonly Dictionary<long, (string Name, ChatLine? Line)> _sentElsewhere = [];

    internal ChatLine[] WaitingIn(string key) => [.. _sentElsewhere.Values.Where(e => e.Line is not null && Key(e.Name) == key).Select(e => e.Line!)];

    internal void ForgetWaiting(ChatLine[] waiting)
    {
        foreach (var line in waiting)
        {
            if (line.SendId is { } id && _sentElsewhere.TryGetValue(id, out var pending) && pending.Line == line)
            {
                _sentElsewhere[id] = (pending.Name, null);
            }
        }
    }

    private (Conversation Where, ChatLine Line)? FindSent(long sendId) => Conversations.Concat(App.Windows)
        .Select(c => (Where: c, Line: c.FindSent(sendId)!)).Where(f => f.Line is not null && f.Line.SentBy == this)
        .Select(f => ((Conversation, ChatLine)?)f).FirstOrDefault();

    /// <summary>A message that came or went straight, which the server knows nothing of.</summary>
    internal void HearDirect(MessageEvent e) => HandleNamed(e);

    /// <summary>A message that waited until the user took it. Scripts and OTR had it when it came.</summary>
    internal void HearHeld(MessageEvent e)
    {
        if (e.Kind == MessageKind.Message && OtrLine.Read(e.Text) is { } line)
        {
            Otr.HearHeld(e, line);
            return;
        }

        Message(e);
    }

    /// <summary>Those whose private messages wait for the user.</summary>
    public Strangers Strangers { get; }

    // Playback starts with the last millisecond we saw. Even after a short break,
    // what comes again then can match a line from before the connection broke.
    private bool StartsPlayback(DateTimeOffset time) => !_hasAllChats && Can("znc.in/playback")
        && Config.Playback != PlaybackRange.None && time == (Config.SeenUpTo ?? SeenBefore);

    private void Message(MessageEvent e, MessageEvent? relayed = null)
    {
        if (!e.IsHistory && e.SendId is null && StartsPlayback(e.Time))
        {
            e = e with { IsHistory = true };
        }

        if (e is { IsOwn: true, IsHistory: false, Conversation: { } hushed } && (e.SendId is { } hushedId ? _hushedSends.Remove(hushedId) : WasHushed(hushed, e.Text)))
        {
            LastTold = Rules.IsChannel(hushed) ? LastTold : hushed;
            App.Hearing.NotSpoken(this, e, ChatApp.Hushed);
            return;
        }

        e = BouncerText.WithoutPassword(e.Sender.Name, e.Text) is var clean && clean != e.Text ? e with { Text = clean } : e;
        var name = e.Conversation;
        var notice = name is null && !e.IsOwn ? ServerNotices.KindOf(Irc.Text.FormattedText.Strip(e.Text), e.LogEvent) : (ServerNoticeKind?)null;
        var noticePlace = notice is { } sort ? Preferences.NoticePlaces.GetValueOrDefault(sort) : NoticePlace.Server;
        if (noticePlace == NoticePlace.Hidden)
        {
            App.Hearing.NotSpoken(this, e, $"the setting notices_{notice.ToString()!.ToLowerInvariant()} hides server notices of this kind");
            return;
        }

        var isPrivate = name is not null && !Rules.IsChannel(name);
        var isDirect = name is not null && DirectChats.IsName(name);
        if (isPrivate && !isDirect && e is { IsOwn: false, IsHistory: false } && LineRedactor.IsKnownService(e.Sender.Name, e.Sender.Host))
        {
            ServiceSpoke?.Invoke(e.Sender.Name, Irc.Text.FormattedText.Strip(e.Text));
        }

        if (isPrivate && !isDirect && e is { IsOwn: false, Kind: MessageKind.Notice } && Preferences.PutsNoticesInChannels && NoticeAbout(e) is { } about)
        {
            // Of a channel, but still to the user alone.
            (e, name, isPrivate) = (e with { Conversation = about.Name, IsPrivateInChannel = true }, about.Name, false);
        }

        var kind = e.Kind switch
        {
            MessageKind.Action => LineKind.Action,
            MessageKind.Notice => LineKind.Notice,
            _ => LineKind.Message,
        };
        var level = name is null ? Levels.SNotes : isDirect ? Levels.DccMsgs | (kind == LineKind.Action ? Levels.Actions : Levels.None) : LevelOf(kind, isPrivate, isMention: false);
        var sender = e.Sender.Name;
        var text = e.Text;
        var ignoring = relayed is null ? default : Ignoring(relayed.Sender, level, name, Irc.Text.FormattedText.Strip(relayed.Text));
        if (!e.IsOwn && !ignoring.IsHidden)
        {
            ignoring = Ignoring(e.Sender, level, isPrivate ? null : name, Irc.Text.FormattedText.Strip(text));
        }

        if (ignoring.IsHidden || (!e.IsOwn && name is not null && (Filters.Fits(App.Preferences.Filters, Irc.Text.FormattedText.Strip(text)) || Filters.Fits(Config.Filters, Irc.Text.FormattedText.Strip(text)))))
        {
            App.Hearing.NotSpoken(this, e, ignoring.IsHidden ? "they are ignored" : Filtered);
            return;
        }

        var sameAddress = isPrivate && !isDirect && !e.IsOwn && (level & Preferences.ChatLevels) != Levels.None ? FollowChat(e, name!) : [];

        if (isPrivate && !isDirect)
        {
            if (e.IsOwn)
            {
                Strangers.Meet(name!);
            }
            else if (Strangers.Hold(e))
            {
                App.Hearing.NotSpoken(this, e, "you don't know them, so it waits in /requests, as the setting hold_strangers says");
                return;
            }
        }

        Noticed(e, sender, text, isPrivate);
        if (e.SendId is { } closedId && _sentElsewhere.Remove(closedId, out var closed))
        {
            if (closed.Line is { } waiting)
            {
                waiting.Correct(text);
                waiting.Confirm(e.Time, e.MessageId);
                Keep(closed.Name, waiting);
            }

            return;
        }

        if (e.SendId is { } sendId && FindSent(sendId) is { } sent)
        {
            sent.Line.Correct(text);
            if (sent.Where.Confirm(sent.Line, e.Time, e.MessageId))
            {
                Keep(name ?? "", sent.Line);
            }

            if (name is not null)
            {
                Reached(name, e);
            }

            App.Announcer.Own(sent.Where, sent.Line);
            OwnSound(sent.Line.Kind, isPrivate, sent.Where);
            return;
        }

        var own = name is null ? null : Find(name);
        var isNewChat = false;
        if (own is null && name is not null)
        {
            if (_closing.Contains(name))
            {
                App.Hearing.NotSpoken(this, e, "its buffer was being closed");
                return;
            }

            var its = isPrivate && e.IsHistory ? Config.Conversations.Find(c => Names.Equals(c.Name, name)) : null;
            if (its?.ClosedAt >= e.Time)
            {
                // Played again after the user closed it.
                return;
            }

            if (!isPrivate)
            {
                own = MayOpenStray() ? Open(name, ConversationKind.Channel) : null;
                if (own is null)
                {
                    TellMany("The server sends messages from many channels that you aren't in. Further ones are in its buffer");
                }
            }
            else if (!isDirect && !e.IsOwn && (level & Preferences.ChatLevels) != Levels.None && !LineRedactor.IsKnownService(name) && !MayOpenChat())
            {
                // It goes to the server's buffer.
            }
            else if (isDirect || (!LineRedactor.IsKnownService(name) && (e.IsHistory ? OpensChat(e, its)
                : e.IsOwn ? Preferences.OpensOwnChats : (level & Preferences.ChatLevels) != Levels.None)))
            {
                own = OpenChat(name);
                isNewChat = !e.IsHistory && !isDirect && (!e.IsOwn || TakesWanted(name));
                if (sameAddress.Count > 0)
                {
                    Tell(own, LineKind.Info, Levels.ClientNotice, $"The same address as {Wording.Names(sameAddress)} had. It can be someone else");
                }
            }
        }

        if (own is { Kind: ConversationKind.Chat } && !e.IsOwn && !e.IsHistory && e.Sender is { User.Length: > 0, Host.Length: > 0 })
        {
            own.CameFrom = ($"{e.Sender.User}@{e.Sender.Host}", e.Account);
            if (App.Settings.Later.Count > 0)
            {
                App.Later.Seen(this, new UserInfo(own.Name, e.Sender.User, e.Sender.Host, e.Account));
            }
        }

        if (!e.IsOwn)
        {
            own?.StopTyping(relayed?.Sender.Name ?? e.Sender.Name);
        }

        own?.Spoke(relayed?.Sender.Name ?? e.Sender.Name, e.Time);
        if (!e.IsOwn && !e.IsHistory && relayed is null && e.RelayedBy is null && name is not null && !isDirect
            && AutoIgnore.Count(e.Sender, level & (Levels.Public | Levels.Msgs | Levels.Notices), isPrivate ? "" : own?.FindPerson(sender)?.Member.Status ?? ""))
        {
            App.Hearing.NotSpoken(this, e, "they wrote too much at once, so they are ignored for a while, as autoignore_level says");
            return;
        }

        var spam = !e.IsOwn && !e.IsHistory && relayed is null && e.RelayedBy is null && name is not null && !isDirect && !LineRedactor.IsKnownService(sender, e.Sender.Host)
            ? Spam.Check(sender, e.Sender is { User.Length: > 0, Host.Length: > 0 } ? $"{e.Sender.User}@{e.Sender.Host}" : "", isPrivate ? null : own, isPrivate ? sender : name,
                Irc.Text.FormattedText.Strip(text), e.Time) : null;
        var isSpam = spam is not null;
        if (spam is { IsAllTheirs: true } && App.Preferences.SpamIgnoreMinutes > 0)
        {
            // With the address, as whoever floods a channel has another nick soon.
            var mask = e.Sender is { User.Length: > 0, Host.Length: > 0 } ? $"*!{e.Sender.User}@{e.Sender.Host}" : sender;
            IgnoreForAWhile(mask, IgnoredLines.WriteUntil(App.Clock.GetUtcNow().AddMinutes(App.Preferences.SpamIgnoreMinutes)));
            Tell(own, LineKind.Info, Levels.ClientNotice, $"Ignoring {sender} for {Phrases.Count(App.Preferences.SpamIgnoreMinutes, "minute")}, for spam. /unignore {mask} ends it");
        }

        if (isSpam && App.Preferences.HidesSpam)
        {
            App.Hearing.NotSpoken(this, e, "it looks like spam, and the setting spam_hide is on");
            return;
        }

        if (isPrivate && e is { IsOwn: false, IsHistory: false } && !isDirect && Spam.Warn(sender, Irc.Text.FormattedText.Strip(text)) is { } careful)
        {
            Tell(own, LineKind.Info, Levels.ClientNotice, careful, isSaid: true);
        }

        var mentions = !e.IsOwn && name is not null && !ignoring.IsNoMention && !isSpam;
        var isNickIn = mentions && Preferences.HighlightsNick && OwnNicks.Any(nick => (nick == Nick || own?.FindPerson(nick) is null)
            && Mentions.IsFor(text, nick, Rules.CaseMapping, n => own?.FindPerson(n) is not null, Preferences.IsNickAtStartOnly));
        var unreadable = e.IsEncrypted ? null : Fish.Unreadable(name, e.Text);
        var answersUs = mentions && own?.Find(e.ReplyTo) is { IsOwn: true };
        var isMention = isNickIn || answersUs || (mentions && Mentions.IsIn(text, "", [.. App.Preferences.MentionWords, .. Config.MentionWords, .. own?.MentionWords ?? []], Rules.CaseMapping));
        if (!e.IsOwn && own?.FiltersOut(Irc.Text.FormattedText.Strip(text), isMention) == true)
        {
            App.Hearing.NotSpoken(this, e, Filtered);
            return;
        }

        level |= isMention ? Levels.Hilight : Levels.None;
        var who = relayed is null ? own?.FindPerson(sender)?.Member.User : null;
        var line = new ChatLine(App.Wording)
        {
            Time = e.Time,
            Kind = kind,
            Level = level,
            Sender = sender,
            SenderStatus = e.IsHistory || relayed is not null ? "" : StatusOf(own, sender),
            RelayedBy = e.RelayedBy ?? "",
            Text = unreadable ?? (e.IsOwn ? WithoutPassword(name ?? "", text) : text),
            IsEncrypted = e.IsEncrypted || unreadable is not null,
            IsNotEncrypted = !e.IsEncrypted && unreadable is null && Encrypts(name),
            NicksInIt = own is null ? [] : Emphasis.NicksIn(text, n => own.FindPerson(n) is not null),
            MessageId = e.MessageId,
            ReplyTo = e.ReplyTo,
            IsOwn = e.IsOwn,
            IsHistory = e.IsHistory,
            IsMention = isMention,
            OnlyFor = e.OnlyFor,
            IsPrivateInChannel = e.IsPrivateInChannel,
            IsFromBot = e.IsFromBot || who?.IsBot == true,
            IsFromServerOperator = e.IsFromServerOperator || who?.IsServerOperator == true,
            OtherRoles = [.. e.SenderRoles.Select(OneLine).Where(r => r.Length > 0)],
            Note = OneLine(e.Note),
            WhyUnspoken = ignoring.IsNoSpeech ? NoSpeechOfThem : !e.IsOwn && IsSilenced(own, Irc.Text.FormattedText.Strip(text), isMention) ? "it has one of the texts in speech_filters" : null,
        };

        if (e.IsHistory && own?.WasElsewhere(line) == true)
        {
            return;
        }

        if (e.IsHistory && own?.MatchesImport(line) == true)
        {
            return;
        }

        if (!line.IsImported && e is { IsHistory: true, IsOwn: true } && own?.FindUnconfirmed(line) is { } unsure)
        {
            var wasUnsure = unsure.IsKeptAsUnsure;
            var before = unsure.KeptAt is { } at ? (wasUnsure ? StoredLine.Kept(unsure) : StoredLine.Of(unsure)) with { Time = at } : null;
            var isHere = own.Confirm(unsure, e.Time, e.MessageId);
            if (before is not null)
            {
                // It was kept when it was sent, by our clock.
                App.History.Confirm(Config.Id, Key(own.Name), before, e.Time, e.MessageId, wasUnsure ? StoredLine.Of(line) : null);
                if (wasUnsure)
                {
                    // What the text log says can't be changed, so that it did arrive comes after it.
                    WriteLog(own.Name, unsure, StoredLine.Of(unsure));
                }
            }
            else if (isHere)
            {
                // The connection was lost before we heard that it arrived. It did.
                Keep(own.Name, unsure);
            }

            return;
        }

        if (e is { IsHistory: true, IsOwn: true } && own?.FindUnsure(line) is { } left)
        {
            // Since the last start it is only a line that says so, and this is the message itself.
            own.Lines.Remove(left);
            App.History.Confirm(Config.Id, Key(own.Name), StoredLine.Of(left), e.Time, e.MessageId, StoredLine.Of(line));
        }

        // What services, bouncers and bots say has no chat of its own. It answers something, so it goes where the user is.
        var where = noticePlace == NoticePlace.Window ? NoticeWindow(notice!.Value)
            : e.IsHistory && own is not null ? own
            : App.Route(this, own, level, usual: own is null && isPrivate && !e.IsHistory && (!e.IsOwn || !Preferences.OpensOwnChats) ? Here() : null);
        if (where != own)
        {
            line.Source = new LineSource(this, name ?? "");
            if (!e.IsHistory)
            {
                own?.WentElsewhere(line);
            }
        }

        line.From = own is null && isPrivate && where.Kind != ConversationKind.Window ? "" : From(where, own);
        var treatment = e.IsOwn || IsHiddenFromScripts(name) ? Extensions.Treatment.Usual : App.Extensions.OnShowing(where, line);
        treatment |= isSpam ? Extensions.Treatment.NotSpoken | Extensions.Treatment.NoSound | Extensions.Treatment.NotCounted : Extensions.Treatment.Usual;
        line.WhyUnspoken ??= isSpam ? "it looks like spam, and the setting spam_guard is on" : treatment.HasFlag(Extensions.Treatment.NotSpoken) ? "a script or plugin keeps it from being spoken" : null;
        var isShown = e.IsOwn || (!where.Hides(level) && !treatment.HasFlag(Extensions.Treatment.Hidden));
        if (isShown && own is not null && !e.IsOwn)
        {
            ShowHeld(own, relayed?.Sender.Name ?? e.Sender.Name, e);
        }

        if (isShown && isNewChat && !isSpam && where == own)
        {
            App.ChatOpened(where);
        }

        if (isShown && !where.Add(line))
        {
            return;
        }

        if (name is not null && !line.IsImported)
        {
            Keep(name, line);
            if (!e.IsHistory)
            {
                Reached(name, e);
            }
        }

        if (!isShown)
        {
            App.Hearing.NotSpoken(this, e, where.Hides(level) ? NotShown : "a script or plugin hides it");
            return;
        }

        if (e.IsHistory)
        {
            Replayed(where, line);
            var readUpTo = where.Config?.ReadUpTo ?? (where.Kind is ConversationKind.Chat or ConversationKind.Window ? SeenBefore : null);
            if (!line.IsOwn && !(e.Time <= readUpTo))
            {
                App.Hearing.NotSpoken(where, line, "the network played it again, as something from before", ServerTime - e.Time);
            }

            if (!line.IsOwn && !ignoring.IsNoActivity && App.Sees(where) && line.IsChat && e.Time > readUpTo)
            {
                // It is open, so nothing is unread, but this is where what was missed starts.
                where.MissedFrom(line);
            }
            else if (!line.IsOwn && !ignoring.IsNoActivity && !App.Sees(where) && where.HasActivity(level)
                && where.Kind != ConversationKind.Server && !(e.Time <= readUpTo))
            {
                if (readUpTo is not null)
                {
                    where.CountUnread(line);
                    if (isMention || (isPrivate && kind != LineKind.Notice))
                    {
                        App.Sound(isPrivate ? SoundEvent.Private : isNickIn ? SoundEvent.Mention : SoundEvent.HighlightWord, where, ServerTime - e.Time, e.Sender.Name, isPrivate);
                    }
                }
            }
        }
        else
        {
            if (e.IsOwn)
            {
                App.LinkPreviews.Arrived(where, line);
            }

            if (App.Sees(where) || (!line.IsOwn && !ignoring.IsNoActivity && !treatment.HasFlag(Extensions.Treatment.NotCounted)))
            {
                Count(where, line);
            }

            if (!e.IsOwn)
            {
                var isSilent = treatment.HasFlag(Extensions.Treatment.NoSound);
                App.Arrived(where, line, isAlert: !isSilent);
                if (!isSilent)
                {
                    MessageSound(e, where, isPrivate, isMention, isNickIn);
                }
                else
                {
                    App.Hearing.NotSounded(where, Sounds.Of(SoundOf(e, isPrivate)).File, isSpam ? "the message looks like spam" : "a script or plugin keeps the message from having one");
                }

                if (isPrivate && !isDirect)
                {
                    AwayAnswers.Arrived(e);
                }
            }
            else
            {
                // From another of our devices, or sent without the server.
                App.Announcer.Own(where, line, isFromHere: isDirect);
                OwnSound(kind, isPrivate, where);
            }
        }

        App.Trim(where);
    }

    /// <summary>The window for one kind of server notices. It is made when the first one comes.</summary>
    private Conversation NoticeWindow(ServerNoticeKind kind)
    {
        var name = ServerNotices.NameOf(kind);
        return App.Windows.FirstOrDefault(w => w.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? App.AddWindow(name, Levels.None) ?? Server;
    }

    /// <summary>A new message came, so nothing before it is missing if nothing was.</summary>
    private void Reached(string conversation, MessageEvent e)
    {
        // Our own that no echo confirmed are by our clock. With one that is fast, what others said
        // just after them would count as seen, and nobody would ask for it.
        if (Find(conversation) is { IsCaughtUp: true } where && (!e.IsOwn || e.MessageId is not null || Can("echo-message")))
        {
            where.CaughtUpTo(e.Time < ServerTime ? e.Time : ServerTime);
        }
    }

    private void UseRules(ServerRules rules)
    {
        var before = Rules.CaseMapping;
        Rules = rules;
        var mapping = rules.CaseMapping.Name;
        if (!rules.Tokens.ContainsKey("CASEMAPPING") || mapping == Config.CaseMapping)
        {
            return;
        }

        // What was kept is under names as this server writes them.
        Config.CaseMapping = mapping;
        App.SaveSoon();
        foreach (var conversation in Conversations.Where(c => c.IsTalk && before.Fold(c.Name) != Key(c)))
        {
            conversation.OldestStored = null;
            conversation.HasAllStored = false;
            conversation.Loading = ShowStoredAsync(conversation, 200, countsUnread: true);
        }
    }

    private void MessageSound(MessageEvent e, Conversation where, bool isPrivate, bool isMention, bool isNickIn)
    {
        if (e.Conversation is null)
        {
            // Those about ourselves, while connecting, aren't news.
            if (IsConnected)
            {
                App.Sound(Remarks.FromServer(e.Text), null);
            }
        }
        else if (isPrivate && Remarks.FromService(e.Sender.Name, Irc.Text.FormattedText.Strip(e.Text)) is { } remark)
        {
            SoundOnce(remark, "", 5);
        }
        else if ((isMention || isPrivate) && !App.Preferences.PlaysWhenReading && App.Sees(where))
        {
            App.Hearing.NotSounded(where, Sounds.Of(isMention ? SoundEvent.Mention : SoundEvent.Private).File, "you are reading its buffer, and the setting sound_reading is off");
        }
        else if (!isMention && App.PersonSound(e.Sender, where, isPrivate))
        {
            // Theirs instead of the usual one.
        }
        else if (isMention)
        {
            // One who writes a mention may have a sound too, in its place or with it.
            var how = Preferences.PersonSoundsOnMention;
            if (how == MentionSound.Person && App.PersonSound(e.Sender, where, isPrivate))
            {
                return;
            }

            if (App.Sound(isNickIn ? SoundEvent.Mention : SoundEvent.HighlightWord, where, default, e.Sender.Name, isPrivate) && how == MentionSound.Both)
            {
                App.PersonSound(e.Sender, where, isPrivate, isWithAnother: true);
            }
        }
        else
        {
            App.Sound(SoundOf(e, isPrivate), where, default, e.Sender.Name, isPrivate);
        }
    }

    private static SoundEvent SoundOf(MessageEvent e, bool isPrivate) => e.Kind == MessageKind.Notice ? SoundEvent.Notice
        : isPrivate ? SoundEvent.Private : e.Kind == MessageKind.Action ? SoundEvent.Action : SoundEvent.Message;

    // ---- Why something isn't heard, in words for /debug speech.

    private const string StoppedByScript = "a script or plugin stopped the event";
    private const string NotShown = "hide_levels keeps lines of its kind from being shown";
    private const string Filtered = "it has one of the texts in filters, so it isn't shown";
    private const string NoSpeechOfThem = "they are ignored for speech";

    /// <summary>An answer to our PING has the time that we sent, which says how long it took.</summary>
    private string CtcpAnswer(CtcpReplyEvent e) =>
        e.Command.Equals("PING", StringComparison.OrdinalIgnoreCase)
        && long.TryParse(e.Argument, NumberStyles.None, CultureInfo.InvariantCulture, out var sent)
        && App.Clock.GetUtcNow().ToUnixTimeMilliseconds() - sent is >= 0 and < 3_600_000 and var took
            ? string.Create(CultureInfo.CurrentCulture, $"{took:N0} milliseconds") : Irc.Text.FormattedText.Strip(e.Argument);

    private void OwnSound(LineKind kind, bool isPrivate, Conversation where) => App.Sound(
        kind == LineKind.Notice ? SoundEvent.OwnNotice : kind == LineKind.Action ? SoundEvent.OwnAction
            : isPrivate ? SoundEvent.OwnPrivate : SoundEvent.OwnMessage, where);

    private bool IsLogging(ConversationConfig? its, Levels level) =>
        (its?.Logs ?? Config.Logs ?? App.Preferences.WritesLogs) && (App.Preferences.LogLevels & level) != Levels.None;

    private void Keep(string conversation, ChatLine line, bool isEvent = false)
    {
        if (conversation.Length == 0)
        {
            return;
        }

        // Nobody expects something encrypted to be in a file for all to read, unless they said so.
        var isWanted = MayKeep(conversation, line);
        if (line.IsOwn)
        {
            (line.KeptAt, line.IsKeptAsUnsure) = (line.Time, line.SendState == SendState.Unknown);
        }

        var stored = StoredLine.Kept(line);
        var its = Config.Conversations.Find(c => Names.Equals(c.Name, conversation));
        if (isWanted && (!isEvent || Preferences.KeepsEvents) && (its?.KeepsHistory ?? Config.KeepsHistory ?? App.Preferences.KeepsHistory))
        {
            line.StoredId = App.History.StoreAsync(Config.Id, Key(conversation), stored);
        }

        // Older messages that were asked for aren't news, and would be out of place in the text.
        if (!(line.IsHistory && line.Time <= its?.CaughtUpTo && !StartsPlayback(line.Time)))
        {
            WriteLog(conversation, line, stored);
        }
    }

    private bool MayKeep(string conversation, ChatLine line) => Preferences.KeepsEncrypted || !(line.IsSecret || (line.IsChat && Encrypts(conversation)));

    private void WriteLog(string conversation, ChatLine line, StoredLine stored)
    {
        if (!MayKeep(conversation, line))
        {
            return;
        }

        var its = Config.Conversations.Find(c => Names.Equals(c.Name, conversation));
        App.LogExtra(this, conversation, line.Level, stored);
        if (IsLogging(its, line.Level))
        {
            App.Log(this, conversation, stored, its?.LogName ?? Config.LogName);
        }
    }

    private void Queued(MessageQueuedEvent e)
    {
        // What had this number on the connection before is done with.
        _hushedSends.Remove(e.SendId);
        foreach (var conversation in Conversations.Concat(App.Windows))
        {
            conversation.ForgetSent(e.SendId, this);
        }

        var name = e.Conversation;
        if (WasHushed(name, e.Text))
        {
            _hushedSends.Add(e.SendId);
            return;
        }

        var kind = e.Kind switch
        {
            MessageKind.Action => LineKind.Action,
            MessageKind.Notice => LineKind.Notice,
            _ => LineKind.Message,
        };
        var where = Find(name);
        if (where is null && (Rules.IsChannel(name) || e.Kind == MessageKind.Notice || LineRedactor.IsKnownService(name) || !Preferences.OpensOwnChats))
        {
            where = Here();
        }
        else if (where is null)
        {
            where = OpenChat(name);
            if (TakesWanted(name))
            {
                App.ChatOpened(where);
            }
        }

        var line = new ChatLine(App.Wording)
        {
            Time = e.Time,
            Kind = kind,
            Level = LevelOf(kind, !Rules.IsChannel(name), isMention: false),
            Sender = Nick,
            Text = e.Text,
            IsOwn = true,
            SenderStatus = StatusOf(where, Nick),
            SendId = e.SendId,
            SentBy = this,
            OnlyFor = e.OnlyFor,
            IsEncrypted = Fish.Has(name),
        };
        if (!Names.Equals(where.Name, name))
        {
            line.Source = new LineSource(this, name);
        }

        line.SetSendState(SendState.Sending);
        where.Add(line);
        App.Trim(where);
    }

    /// <summary>Shows a message of ours that went out as something else.</summary>
    internal void ShowOwn(string nick, string text, MessageKind kind)
    {
        if (App.IsHushed)
        {
            return;
        }

        var where = Find(nick) ?? OpenChat(nick);
        var line = new ChatLine(App.Wording)
        {
            Time = Present,
            Kind = kind == MessageKind.Action ? LineKind.Action : LineKind.Message,
            Level = LevelOf(kind == MessageKind.Action ? LineKind.Action : LineKind.Message, isPrivate: true, isMention: false),
            Sender = Nick,
            Text = text,
            IsOwn = true,
            IsEncrypted = true,
        };
        where.Add(line);
        Keep(nick, line);
        if (App.Sees(where))
        {
            where.MarkAllRead();
        }

        App.Announcer.Own(where, line);
        OwnSound(line.Kind, isPrivate: true, where);
        App.Trim(where);
    }

    private Conversation? _cancelledAt;
    private int _failedCount;
    private long _firstFailure;
    private string? _failedIn;
    private ChatLine? _failedLine;
    private string _failedText = "";

    private void TellFailures()
    {
        if (_failedCount == 0 || App.Clock.GetElapsedTime(_firstFailure) < TimeSpan.FromMilliseconds(250))
        {
            return;
        }

        var text = _failedCount == 1 ? _failedText : $"{_failedCount} messages not sent" + (_failedIn is null ? "" : $" in {_failedIn}");
        var line = _failedCount == 1 ? _failedLine : null;
        (_failedCount, _failedText, _failedLine) = (0, "", null);
        if (_cancelledAt is { } where)
        {
            _cancelledAt = null;
            App.Reply(App.Conversations.Contains(where) ? where : Here(), text);
        }
        else
        {
            App.Announcer.Problem(text, line);
        }

        App.Sound(SoundEvent.SendFailed, null);
    }

    private void Failed(SendFailedEvent e)
    {
        var sent = FindSent(e.SendId);
        var wasClosed = _sentElsewhere.Remove(e.SendId, out var closed);
        var line = wasClosed ? closed.Line : sent?.Line;
        sent?.Where.BringBack(line!);
        var wasSending = line?.SendState == SendState.Sending;
        line?.SetSendState(e.MayHaveArrived ? SendState.Unknown : SendState.Failed, e.Detail);
        if (wasSending && line is not null)
        {
            // If it arrived after all and the server plays it again, the kept line is put right.
            Keep(wasClosed ? closed.Name : e.Target.TrimStart([.. Rules.StatusMessageSymbols]), line);
        }

        TellFailures();
        if (_failedCount++ == 0)
        {
            _firstFailure = App.Clock.GetTimestamp();
            _failedIn = e.Target;
            _failedLine = line;
            _failedText = line?.Spoken ?? $"Not sent to {e.Target}: {e.Detail}";
        }
        else if (!Names.Equals(_failedIn, e.Target))
        {
            _failedIn = null;
        }
    }

    private void StateChanged(ConnectionState state)
    {
        State = state;
        OnPropertyChanged(nameof(IsConnected));
        if (state == ConnectionState.Connected)
        {
            ConnectionNumber++;
            _wasConnected = true;
            _hasToldBlocked = false;
            _friendsAt = App.Clock.GetTimestamp();
            if (_lostFriendsAt is not { } lost || App.Clock.GetElapsedTime(lost) > TimeSpan.FromMinutes(2))
            {
                _friendsBefore.Clear();
            }

            Tell(null, LineKind.Info, Levels.ClientNotice, "Connected", isSaid: false);

            // The library sends the others, as they are.
            foreach (var line in ConnectCommands.Take(FirstOwnCommand(App, Config.CommandsOnConnect)).Where(c => c.TrimStart().TrimStart('/').StartsWith('^')).Select(ConnectLine))
            {
                if (IrcMessage.TryParse(line, out var hushed))
                {
                    HushSent(hushed, isWanted: true);
                }
            }

            foreach (var line in ConnectCommands.Take(FirstOwnCommand(App, Config.CommandsOnConnect)).Select(ConnectLine).Where(IsForEncrypted))
            {
                if (IrcMessage.TryParse(line, out var message))
                {
                    _ = SendAsync(message);
                }
            }
        }
        else
        {
            Lag = null;
            _isSlow = false;
            Account = null;
            _ownModes.Clear();
            OwnModes = "";
            WasAway |= IsAway;
            ForgetNickServ();
            _awayReplies.Clear();
            _replay = null;
            IsAway = false;
        }

        foreach (var conversation in Conversations.ToList())
        {
            if (state != ConnectionState.Connected)
            {
                conversation.StopTyping(null);
                conversation.IsOnline = null;
                conversation.Away = null;
            }

            if (conversation.Kind == ConversationKind.Chat)
            {
                conversation.IsIn = state == ConnectionState.Connected;
            }
            else if (conversation.Kind == ConversationKind.Channel && state != ConnectionState.Connected)
            {
                conversation.IsIn = false;
                conversation.SetPeople([]);
            }
        }

        if (state != ConnectionState.Connected)
        {
            foreach (var ((channel, mode), request) in _lists)
            {
                channel.Asked.Remove(mode);
                request.Ready.TrySetResult(false);
            }

            _lists.Clear();
            _closing.Clear();
            _unwanted.Clear();
            OnlineFriends.Clear();
            BouncerNetworks.Clear();
            Shared.Reset();
            Blocks.Reset();
        }

        Server.StateChanged();
    }

    /// <summary>That macOS may block it was said since it was connected last.</summary>
    private bool _hasToldBlocked;

    private void Disconnected(DisconnectedEvent e)
    {
        foreach (var (name, waiting) in _sentElsewhere.Values)
        {
            if (waiting is not null)
            {
                waiting.SetSendState(SendState.Unknown);
                Keep(name, waiting);
            }
        }

        _sentElsewhere.Clear();
        App.Later.Left(this);
        if (_wasConnected || e.Reason == DisconnectReason.Requested)
        {
            _lostFriendsAt = e.Reason == DisconnectReason.Requested ? null : App.Clock.GetTimestamp();
            // If the first announcement hadn't gone out yet, don't lose it.
            _friendsBefore = [.. OnlineFriends.Except(_firstFriends, Names)];
        }

        _firstFriends.Clear();
        _friendsAt = null;
        if (e.Reason != DisconnectReason.Requested)
        {
            // The server didn't say any more that we left, so we can't join again after that.
            foreach (var (channel, _) in _cycling.Where(c => App.Clock.GetElapsedTime(c.Value) < TimeSpan.FromMinutes(1)))
            {
                JoinAgain(channel);
            }
        }

        _cycling.Clear();
        var early = !_wasConnected && !_heardFromServer;
        _heardFromServer = false;
        var plain = early && !(Config.Servers.ElementAtOrDefault(ServerIndex)?.IsEncrypted(Config.UseTls) ?? Config.UseTls)
            && !(Config.UseTls && Config.Bouncer != BouncerKind.None);
        var text = Wording.Disconnected(e, early, plain);
        TellSplits(all: true);
        _splitUsers.Clear();
        _registering?.TrySetResult(new AccountAnswer(false, false, "The connection was lost"));
        foreach (var conversation in Conversations.ToList())
        {
            conversation.ForgetReplayed();
            conversation.IsCaughtUp = false;
            if (conversation is { IsIn: true, IsTalk: true, Kind: not ConversationKind.Direct })
            {
                TellIn(conversation, conversation, LineKind.Info, Levels.ClientNotice, text, null, isSaid: false);
            }
        }

        // Channels of this network have it already. Elsewhere, a closed Status window would hide it.
        var isHidden = !Server.Buffer.IsListed && !(App.Current is { IsIn: true, IsTalk: true } open && open.Network == this);
        Tell(null, e.Reason == DisconnectReason.Requested ? LineKind.Info : LineKind.Error,
            e.Reason == DisconnectReason.Requested ? Levels.ClientNotice : Levels.ClientError, text, isSaid: false,
            place: isHidden && Preferences.ErrorsGo != RoutePlace.Server ? RoutePlace.ServerAndCurrent : RoutePlace.Server);
        App.Announcer.Connection(this, text);
        if (!_hasToldBlocked && LocalNetwork.CanBeBlocked && e.Reason == DisconnectReason.Unreachable
            && LocalNetwork.IsLikely(e.Detail, Config.Servers.ElementAtOrDefault(ServerIndex)?.Host ?? Config.Host))
        {
            _hasToldBlocked = true;
            Tell(null, LineKind.Info, Levels.ClientNotice, LocalNetwork.Advice(App.Client?.Can(ClientAbility.Windows) == false));
        }

        if (_wasConnected || e.Reason != DisconnectReason.Requested)
        {
            if (!App.IsLeaving)
            {
                App.Sound(_wasConnected ? SoundEvent.Disconnected : SoundEvent.ConnectFailed, null);
            }

            if (_wasConnected && e.Reason != DisconnectReason.Requested)
            {
                _wasLost = true;
                App.Alert(AlertKind.Connection, Server, text, isProblem: true);
            }
        }

        _cantConnect = e.Reason != DisconnectReason.Requested && (!_wasConnected || e.RetryIn is null);
        LastProblem = e.Reason == DisconnectReason.Requested ? null : Wording.Disconnected(e with { RetryIn = null }, early, plain);
        OnPropertyChanged(nameof(StateText));
        App.LookAtList();
        _wasConnected = false;
        RefusedCertificate = e.Certificate is { Fingerprint.Length: > 0, CanBeAccepted: true } ? e.Certificate.Fingerprint : null;
        _refusedBy = e.Certificate is { } its ? (its.Host, its.Port) : default;
        if (RefusedCertificate is not null)
        {
            Tell(null, LineKind.Info, Levels.ClientNotice, $"Its SHA-256 fingerprint is {RefusedCertificate}. To trust it from now on, if you know that it is right, type /certificate trust", isSaid: false);
        }

        (_readyAt, _askedAt) = (null, null);
        _silenced.Clear();
        _motdAskedAt = null;
        _capabilities = [];
        (OfferedCapabilities, RefusedCapabilities, WithdrawnCapabilities) = (ImmutableSortedDictionary<string, string>.Empty, [], []);
        _claimed.Clear();
        _toldMany.Clear();
        Profiles.Reset();
        _hasAllChats = false;
        _withoutHistory.Clear();
        _askedCapabilities.Clear();
        _toldOfMissingChats = false;
        _chatsBeforeHistory = null;
        if (_listedAt is not null)
        {
            // The rest won't come, so a window needn't wait for it.
            _listedAt = null;
            App.TellListed(this);
        }

        _listing.Clear();
        Remember();

        if (e.Certificate is { } certificate)
        {
            App.AskAboutCertificate(this, certificate);
        }
    }

    private void Ready(ReadyEvent e)
    {
        _readyAt = App.Clock.GetTimestamp();
        TellKicked();
        App.Announcer.Connection(this, "Connected");
        App.Sound(SoundEvent.Connected, null);
        if (_wasLost)
        {
            _wasLost = false;
            App.Alert(AlertKind.Connection, Server, "Connected again");
        }

        if (App.AutoAway.IsOver(this) && !IsAway)
        {
            BackWhileDisconnected();
        }

        App.Quiet.Connected(this);
        _replay = (Config.SeenUpTo ?? SeenBefore) is { } there ? new Replay { Since = there, LastAt = App.Clock.GetTimestamp() } : null;
        var isLessPrivate = _irc?.IsLessPrivate == true;
        if (isLessPrivate && IdentifyLine() is not null)
        {
            Trouble("Not logged in, because your password would go to this server without encryption. /login does it anyway");
        }
        else if (IdentifyLine() is not null)
        {
            _identifiedAt = App.Clock.GetTimestamp();
            NameAccount();
        }
        else if (TakesOnlyPassword && NickServPassword is not null)
        {
            TellOnlyPassword(isLessPrivate);
        }
        else if (!isLessPrivate && ProvesPassword && Config is { Login: LoginKind.NickServ, Bouncer: BouncerKind.None } && App.Secrets.Find(Core.Secrets.Account(Config.Id)) is { Length: > 0 } password)
        {
            _ = WatchAsync(IdentifyAsync(Config.Account, password));
        }

        // Back since the connection was lost, so nothing will say it.
        AwayNick.Changed();
        if (AwayText.Length == 0 && e.Bouncer == BouncerKind.None)
        {
            AwayNick.Returned();
        }

        WasAway = false;
        FoundBouncer = e.Bouncer;
        if (!HasNoNetwork && (Config.UserModes.Trim() is { Length: > 0 } itsOwn ? itsOwn : Preferences.UserModes.Trim()) is { Length: > 0 } modes)
        {
            _ = SendAsync("MODE", [Nick, .. CommandCall.Words(modes)]);
        }

        Silence();
        _ = WatchAsync(RunOwnCommandsAsync());
        _ = WatchAsync(FindMissedChatsAsync(e.Time));
        (_cantConnect, LastProblem) = (false, null);
        App.LookAtList();
        if (Config.Bouncer != BouncerKind.None)
        {
            if (HasNoNetwork && !IsWholeBouncer)
            {
                var name = Config.BouncerNetwork;
                var wanted = name.Length == 0 ? Config.BouncerNetworkId : name;
                var closest = name.Length is > 0 and <= 128 ? BouncerNetworks.Values.Select(n => n.Name)
                    .Where(n => n.Length is > 0 and <= 128 && !n.Equals(name, StringComparison.OrdinalIgnoreCase))
                    .MinBy(n => Extensions.ExtensionCheck.Distance(name, n)) : null;
                Trouble($"Your bouncer has no network called {wanted}, so nothing can be joined or said here. /bouncer list names those it has"
                    + (closest is null ? "" : $". Did you mean {closest}?"));
            }

            _ = WatchAsync(TellOfBouncerNetworksAsync());
        }
        else if (e.Bouncer != BouncerKind.None)
        {
            Tell(null, LineKind.Info, Levels.ClientNotice, $"This is {NameOf(e.Bouncer)}, a bouncer. To look after its networks here, {App.BouncerPlace}type /bouncer use", isSaid: true);
        }

        // Someone new to a network would otherwise be left in the server's window.
        else if (Config is { Channels.Count: 0, CommandsOnConnect.Count: 0 } && !Conversations.Any(c => c.IsTalk))
        {
            Tell(null, LineKind.Info, Levels.ClientNotice, "To join a channel, type /join and its name, such as /join #cats. To see which there are, type /list", isSaid: true);
        }
    }

    private bool _toldAboutNick;

    private void NickRefused(NickRefusedEvent e)
    {
        AwayNick.Refused(e.Nick);
        var text = $"The nick {e.Nick} was refused: {e.Detail}";
        if (e.Trying is { } next)
        {
            text = $"{text.TrimEnd().TrimEnd('.')}. Trying {next}";
        }

        if (e.Trying is not null && !_toldAboutNick)
        {
            _toldAboutNick = true;
            text += $". To change it for good, type /network modify -nick NEW {CommandOptions.Quoted(Title)}";
        }

        Tell(null, LineKind.Error, Levels.ClientError, text, e, isSaid: e.Trying is not null, Preferences.ErrorsGo);
        if (e.Trying is null)
        {
            App.Announcer.Problem(text);
        }
    }

    /// <summary>Channels we closed while joining. The library leaves them as soon as the server lets us in.</summary>
    private readonly HashSet<string> _unwanted;

    private void Joined(JoinedEvent e)
    {
        if (e.IsHistory || !e.IsSelf)
        {
            if (!e.IsHistory)
            {
                Find(e.Channel)?.SetPerson(new ChannelMember(e.User, ""));
                LastJoined = e.User.Nick;
                App.Later.Seen(this, e.User);
            }

            Traffic(e.Channel, e.User, Levels.Joins, Wording.Joined(e, Preferences.ShowsHosts, Preferences.ShowsExtendedJoins), e, SoundEvent.Join);
            return;
        }

        if (e.IsUnwanted)
        {
            _unwanted.Add(e.Channel);
            App.JoinFailed(this, e.Channel);
            return;
        }

        _unwanted.Remove(e.Channel);
        if (!MayOpenJoined(e))
        {
            return;
        }

        _closing.Remove(e.Channel);
        if (_newKeys.Remove(e.Channel, out var key))
        {
            App.Secrets.Keep(Core.Secrets.ChannelKey(Config.Id, e.Channel), key);
        }

        _wished.Remove(e.Channel);
        var hadLinkKey = _linkKeys.Remove(e.Channel);
        var where = Open(e.Channel, ConversationKind.Channel);
        where.IsIn = true;
        _kicked.Remove(where.Name);
        (where.EnteredAt, where.KnowsPeople) = (App.Clock.GetTimestamp(), false);
        where.HasAllFromServer = false;
        where.WantsModes = false;
        where.TopicSetBy = "";
        Tell(where, LineKind.Traffic, Levels.Joins, Wording.Joined(e, Preferences.ShowsHosts), e, isSaid: false);
        RememberChannel(e.Channel, wasJoined: true);
        if (hadLinkKey)
        {
            RefreshSettings();
        }

        if (IsSettled)
        {
            App.Sound(SoundEvent.OwnJoin, null);
        }
        else
        {
            // All those that are joined after connecting are heard once.
            SoundOnce(SoundEvent.OwnJoin, "", 10);
        }

        App.JoinedChannel(where);
        _ = WatchAsync(CatchUpAsync(where, e.Time));
    }

    private void RememberChannel(string channel, bool wasJoined = false)
    {
        var known = Config.Channels.Find(c => Names.Equals(c.Name, channel));
        if (known is null)
        {
            ForgetOldCommand(channel);
            Config.Channels.Add(known = new ChannelConfig { Name = channel, Keeping = ChannelKeeping.ForNow });
        }

        if (known.Keeping == ChannelKeeping.ForNow && KeepsJoined)
        {
            known.Keeping = ChannelKeeping.UntilLeft;
        }

        known.HasKey = App.Secrets.Find(Core.Secrets.ChannelKey(Config.Id, channel)) is not null;
        known.IsLeft = false;
        known.WasJoined |= wasJoined;
        App.SaveSoon();
    }

    /// <summary>Whether a channel that is joined is joined on connecting from then on. A bouncer has a list of its own, and ours follows that.</summary>
    private bool KeepsJoined => Preferences.KeepsJoined || LooksLikeBouncer;

    /// <summary>Channels that we are leaving and that stay open.</summary>
    private readonly HashSet<string> _staying;

    /// <summary>Which of <see cref="NetworkConfig.Servers"/> is used, or would be next.</summary>
    internal int ServerIndex => _irc?.ServerIndex ?? 0;

    /// <summary>Whether a channel of the settings is joined on connecting. One that was only left is told as one that is.</summary>
    internal bool JoinsAlways(ChannelConfig channel) => Config.Conversations.Find(c => Names.Equals(c.Name, channel.Name)) is not { SkipsJoin: true };

    /// <summary>Adds or changes a channel of the settings. What is null stays as it is.</summary>
    internal void KeepChannel(string name, string? key, bool? joins, string? bots, string? command)
    {
        var channel = Config.Channels.Find(c => Names.Equals(c.Name, name));
        if (channel is null)
        {
            Config.Channels.Add(channel = new ChannelConfig { Name = name });
        }

        channel.Keeping = ChannelKeeping.Chosen;
        if (joins is { } isJoined)
        {
            NetworkEdits.SetJoinsOnConnect(Config, name, isJoined);
        }

        if (key is not null)
        {
            App.Secrets.Keep(Core.Secrets.ChannelKey(Config.Id, name), key.Length > 0 ? key : null);
            channel.HasKey = key.Length > 0;
        }

        channel.IsLeft &= joins != true;
        channel.Bots = bots ?? channel.Bots;
        if (command is not null)
        {
            App.Secrets.Keep(Core.Secrets.ChannelCommand(Config.Id, name), command.Length > 0 ? command : null);
        }

        RefreshSettings();
        if (joins == true)
        {
            JoinAgain(name);
        }

        App.SaveSoon();
    }

    /// <summary>Takes a channel out of the settings. It stays open when it is.</summary>
    internal void ForgetChannel(ChannelConfig channel)
    {
        if (Find(channel.Name) is { IsIn: true })
        {
            // It is as any other that was joined for now.
            (channel.Keeping, channel.HasKey, channel.Bots) = (ChannelKeeping.ForNow, false, "");
        }
        else
        {
            Config.Channels.Remove(channel);
        }

        ForgetSecretsOf(channel.Name);
        RefreshSettings();
        App.SaveSoon();
    }

    /// <summary>Whether a channel is joined when AppleCat connects. One that was left and stays open isn't.</summary>
    internal bool JoinsOnConnect(ChannelConfig channel) =>
        channel is { IsLeft: false, Keeping: not ChannelKeeping.ForNow } && Config.Conversations.Find(c => Names.Equals(c.Name, channel.Name)) is not { SkipsJoin: true };

    internal bool JoinsOnConnect(Conversation channel) =>
        Config.Channels.Find(c => Names.Equals(c.Name, channel.Name)) is { } known ? JoinsOnConnect(known) : KeepsJoined && channel.Config is not { SkipsJoin: true };

    internal void SetJoinsOnConnect(Conversation channel, bool joins)
    {
        if (joins != JoinsOnConnect(channel))
        {
            channel.Remember().SkipsJoin = !joins;
            if (joins)
            {
                RememberChannel(channel.Name);
                Config.Channels.Find(c => Names.Equals(c.Name, channel.Name))!.Keeping = ChannelKeeping.Chosen;
            }

            RefreshSettings();
            if (joins)
            {
                JoinAgain(channel.Name);
            }

            App.SaveSoon();
        }
    }

    /// <summary>Leaves a channel. It stays open when the settings say so, and is closed when we aren't in it any more.</summary>
    /// <param name="staysOpen">Whether it stays open, or null for what the settings say.</param>
    /// <returns>False when the server couldn't be told, so that we are still in it.</returns>
    public async Task<bool> LeaveAsync(Conversation channel, string reason = "", bool? staysOpen = null)
    {
        if (channel is not { Kind: ConversationKind.Channel, IsIn: true } || !IsConnected || !(staysOpen ?? (channel.IsProtected || App.Preferences.KeepsLeftChannels)))
        {
            await CloseAsync(channel, reason);
            return !Conversations.Contains(channel);
        }

        // Should the connection break before the server answers, we have left all the same.
        _staying.Add(channel.Name);
        if (Config.Channels.Find(c => Names.Equals(c.Name, channel.Name)) is { } known)
        {
            known.IsLeft = true;
        }

        if (await SendPartAsync(channel, reason) || !IsConnected)
        {
            return true;
        }

        _staying.Remove(channel.Name);
        if (Config.Channels.Find(c => Names.Equals(c.Name, channel.Name)) is { } still)
        {
            still.IsLeft = false;
        }

        return false;
    }

    /// <summary>Joins a channel when the network connects now. The key is only kept once it worked.</summary>
    internal void JoinOnConnecting(string channel, string? key)
    {
        if (string.IsNullOrEmpty(key))
        {
            ForgetLinkKey(channel);
        }
        else
        {
            _newKeys[channel] = _linkKeys[channel] = key;
        }

        // Even when it isn't joined on connecting otherwise, or was left on another device.
        var known = Config.Channels.Find(c => Names.Equals(c.Name, channel));
        _wished.TryAdd(channel, known is null ? null : (known.IsLeft, known.WasJoined));
        RememberChannel(channel);
        Config.Channels.Find(c => Names.Equals(c.Name, channel))?.WasJoined = false;
        RefreshSettings();
        JoinAgain(channel, isAskedFor: true);
    }

    /// <summary>
    /// Channels to join as soon as there is a connection, because the user asked for them, and whether each
    /// was left and had been joined before that. Null for one that wasn't known.
    /// </summary>
    private readonly Dictionary<string, (bool IsLeft, bool WasJoined)?> _wished;

    /// <summary>A channel that the user asked for can't be joined. They know now, so it isn't tried at each connection from then on.</summary>
    private void DropWish(string channel)
    {
        if (!_wished.Remove(channel, out var before))
        {
            return;
        }

        if (Config.Channels.Find(c => Names.Equals(c.Name, channel)) is { } known)
        {
            if (before is { } its)
            {
                (known.IsLeft, known.WasJoined) = its;
            }
            else if (known.Keeping != ChannelKeeping.Chosen)
            {
                Config.Channels.Remove(known);
            }
        }

        if (ToJoinOnConnecting(channel) is null)
        {
            _irc?.DontJoinAgain(channel);
        }

        App.SaveSoon();
    }

    private IEnumerable<ChannelToJoin> ChannelsToJoin() => Config.Channels.Where(ch => JoinsOnConnect(ch) || _wished.ContainsKey(ch.Name) || (ch is { Keeping: ChannelKeeping.ForNow, IsLeft: false } && (Preferences.Rejoins == RejoinKind.All || !ch.WasJoined)))
        .Select(ch => new ChannelToJoin(ch.Name, _linkKeys.GetValueOrDefault(ch.Name) ?? (ch.HasKey ? App.Secrets.Find(Core.Secrets.ChannelKey(Config.Id, ch.Name)) : null)) { WasJoined = ch.WasJoined });

    private ChannelToJoin? ToJoinOnConnecting(string channel) => ChannelsToJoin().FirstOrDefault(c => Names.Equals(c.Name, channel));

    /// <summary>
    /// Has a channel joined with the others once there is a connection, if the settings say so. They can have
    /// said that all the time, and then only this tells the connection that it was left and is wanted again.
    /// </summary>
    private void JoinAgain(string channel, bool isAskedFor = false)
    {
        if (ToJoinOnConnecting(channel) is { } its)
        {
            _irc?.JoinAgain(its, isAskedFor);
        }
    }

    /// <summary>Connects with another nick than the one in the settings from now on.</summary>
    internal void UseForNow(string nick)
    {
        _nickForNow = nick;
        if (State == ConnectionState.Disconnected)
        {
            Nick = nick;
        }

        RefreshSettings();
    }

    /// <summary>The nick for the time that AppleCat runs, instead of the one in the settings, until the user changes that.</summary>
    private string? _nickForNow;

    /// <summary>Takes a channel that was left or closed out of the settings, unless the user chose to have it there.</summary>
    private void ForgetChannel(string channel)
    {
        _wished.Remove(channel);
        if (Config.Channels.Exists(c => c.Keeping == ChannelKeeping.Chosen && Names.Equals(c.Name, channel)))
        {
            App.SaveSoon();
            return;
        }

        Config.Channels.RemoveAll(c => Names.Equals(c.Name, channel));
        ForgetSecretsOf(channel);
        App.SaveSoon();
    }

    private void Left(string channel, UserInfo who, string text, IrcEvent e, bool isSelf)
    {
        if (isSelf && !e.IsHistory)
        {
            _claimed.Remove(channel);
        }

        var kick = e as KickedEvent;
        if (e.IsHistory || !isSelf)
        {
            if (!e.IsHistory)
            {
                Find(channel)?.RemovePerson(who.Nick);
            }

            var isByUs = kick?.By is { } by && Names.Equals(by.Name, Nick);
            Traffic(channel, who, kick is null ? Levels.Parts : Levels.Kicks, text, e,
                kick is null ? SoundEvent.Part : isByUs ? SoundEvent.OwnKick : SoundEvent.Kick);
            return;
        }

        if (e is PartedEvent && _unwanted.Remove(channel))
        {
            return;
        }

        var isClosing = _closing.Remove(channel);
        if (_cycling.Remove(channel, out var since) && App.Clock.GetElapsedTime(since) < TimeSpan.FromMinutes(1))
        {
            _ = JoinAsync(channel);
        }
        else if (e is PartedEvent)
        {
            if ((_staying.Remove(channel) || App.Preferences.KeepsLeftChannels) && Find(channel) is not null && Config.Channels.Find(c => Names.Equals(c.Name, channel)) is { } left)
            {
                left.IsLeft = true;
                App.SaveSoon();
            }
            else
            {
                ForgetChannel(channel);
            }
        }

        if (kick is null)
        {
            App.Announcer.Did(text);
            if (!isClosing)
            {
                App.Sound(SoundEvent.OwnPart, null);
            }
        }

        if (Find(channel) is not { } where)
        {
            return;
        }

        where.IsIn = false;
        where.SetPeople([]);
        where.StopTyping(null);
        Tell(where, LineKind.Traffic, kick is null ? Levels.Parts : Levels.Kicks, text, e, isSaid: false);
        if (kick is not null)
        {
            App.Announcer.Problem($"{text}, {channel}");
            App.Sound(SoundEvent.Kicked, null);
            App.Alert(AlertKind.Kick, where, text);
            RejoinAfter(channel);
            _kicked.Add(channel);
        }
    }

    /// <summary>Channels we were kicked from and didn't get back in. A new connection doesn't join them.</summary>
    private readonly HashSet<string> _kicked;

    private void TellKicked()
    {
        foreach (var channel in _kicked)
        {
            if (Find(channel) is { IsIn: false } where)
            {
                Tell(where, LineKind.Info, Levels.ClientNotice, "Not joined again, because you were kicked. /join joins it");
            }
        }

        _kicked.Clear();
    }

    private long? _motdAskedAt;

    /// <summary>Asks for the message of the day, which is shown then even when it isn't on connecting.</summary>
    internal Task<bool> AskMotdAsync(string server = "")
    {
        _motdAskedAt = App.Clock.GetTimestamp();
        return SendAsync("MOTD", server.Length > 0 ? [server] : []);
    }

    private bool WasMotdAsked()
    {
        var wasAsked = _motdAskedAt is { } at && App.Clock.GetElapsedTime(at) < TimeSpan.FromMinutes(1);
        _motdAskedAt = null;
        return wasAsked;
    }

    /// <summary>Part of what a server says to everyone who connects, and not an answer.</summary>
    private bool IsGreeting(string code) => code is "002" or "003" or "004" or "020" or "042" or "250" or "251" or "252" or "253" or "254" or "255" or "265" or "266" && !IsSettled && !IsAsking;

    /// <summary>Whoever floods is ignored for a while.</summary>
    internal AutoIgnore AutoIgnore => field ??= new(this);

    /// <summary>The one channel to show a quit in, when it goes in only one: the open one, or where they said something last. Null for all.</summary>
    private string? OnlyPlaceOf(QuitEvent e)
    {
        if (!Preferences.ShowsQuitOnce || e.IsNetsplit || e.IsHistory || e.Channels.Length < 2)
        {
            return null;
        }

        var places = e.Channels.Select(Find).Where(c => c is not null && !c.Hides(Levels.Quits)).ToList();
        return places.Count == 0 ? null : (places.Find(c => c == App.Current)
            ?? places.MaxBy(c => c!.Lines.LastOrDefault(l => l.IsChat && Names.Equals(l.Sender, e.User.Nick))?.Time ?? DateTimeOffset.MinValue))!.Name;
    }

    private void Quit(QuitEvent e)
    {
        if (!e.IsHistory)
        {
            App.Later.Left(this, e.User.Nick);
            if (!e.IsNetsplit)
            {
                App.Files.Gone(this, e.User.Nick, $"{e.User.Nick} left the network");
            }
        }

        var only = OnlyPlaceOf(e);
        foreach (var channel in e.Channels)
        {
            if (!e.IsHistory)
            {
                Find(channel)?.RemovePerson(e.User.Nick);
            }

            if (only is null || Names.Equals(only, channel))
            {
                Traffic(channel, e.User, Levels.Quits, Wording.Quit(e, Preferences.ShowsHosts) + (only is null ? "" : $", from {Phrases.Join(e.Channels)}"), e,
                    e.IsNetsplit ? SoundEvent.Netsplit : SoundEvent.Quit);
            }
        }

        SayTogether(Levels.Quits);

        var nick = NetworkNames.Shown(e.User.Nick);
        if (!e.IsHistory && _renamed.TryGetValue(nick, out var before))
        {
            _renamed[nick] = before with { HasGone = true };
        }

        if (!e.IsHistory && Find(nick) is { } chat)
        {
            chat.StopTyping(null);
            Traffic(chat.Name, e.User, Levels.Quits, Wording.Quit(e, Preferences.ShowsHosts), e, null);
        }
    }

    /// <summary>
    /// Chats that went along with a new nick: what they were called before, when that was, and
    /// whether whoever had the new nick has left.
    /// </summary>
    private readonly Dictionary<string, (string Nick, DateTimeOffset At, bool HasGone)> _renamed;

    /// <summary>
    /// A nick is back whose chat had gone along with another one, such as the Guest123 that services
    /// give out. Its messages go back too, unless too long ago for it to be the same person.
    /// </summary>
    private void TakeBack(string nick)
    {
        var now = App.Clock.GetUtcNow();
        var later = _renamed.Where(r => r.Value.HasGone && Names.Equals(r.Value.Nick, nick) && now - r.Value.At < TimeSpan.FromDays(1)).Select(r => r.Key).FirstOrDefault();
        if (later is null || !_renamed.Remove(later) || Find(later) is not { Kind: ConversationKind.Chat } chat
            || Config.Conversations.Exists(c => Names.Equals(c.Name, nick)))
        {
            return;
        }

        Rename(chat, nick);
    }

    /// <summary>
    /// Someone new writes from the address that a chat had last. With the same account it is the same person, unless
    /// the other nick is still around, or something of the chat is only for that nick, such as a key. Otherwise it can be
    /// anyone, as many people can share an address. Gives the chats that had it, when nothing says whether it is the same person.
    /// </summary>
    private List<string> FollowChat(MessageEvent e, string nick)
    {
        if (!Preferences.FollowsChats || e.IsHistory || Find(nick) is not null || e.Sender is not { User.Length: > 0, Host.Length: > 0 } || Config.Conversations.Exists(c => Names.Equals(c.Name, nick)))
        {
            return [];
        }

        var address = $"{e.Sender.User}@{e.Sender.Host}";
        var fitting = Conversations.Where(c => c.Kind == ConversationKind.Chat && address.Equals(c.CameFrom?.Address, StringComparison.OrdinalIgnoreCase)).ToList();
        static bool IsAccount(string? name) => name is not (null or "" or "*" or "0");
        var unproven = fitting.Where(c => !IsAccount(e.Account) || !IsAccount(c.CameFrom?.Account)).Select(c => c.Name).ToList();
        if (fitting.FindAll(c => IsAccount(e.Account) && Names.Equals(e.Account, c.CameFrom?.Account)) is not [var chat]
            || (_renamed.TryGetValue(chat.Name, out var now) && !now.HasGone) || Encrypts(chat.Name) || Otr.StateOf(chat.Name) != OtrState.Off || Config.Friends.Contains(chat.Name, Names)
            || Conversations.Any(c => c.Kind == ConversationKind.Channel && c.FindPerson(chat.Name) is not null))
        {
            return unproven;
        }

        var before = chat.Name;
        Tell(chat, LineKind.Traffic, Levels.Nicks, $"{before} is {nick} now, with the same account and address", e);
        _renamed[nick] = (_renamed.Remove(before, out var earlier) ? earlier.Nick : before, App.Clock.GetUtcNow(), true);
        Strangers.Renamed(before, nick);
        Rename(chat, nick);
        return [];
    }

    private void Rename(Conversation chat, string nick)
    {
        if (chat.Config is { } config)
        {
            Fish.Rename(config, nick);
        }

        App.Later.Renamed(this, chat.Name, nick);
        App.History.Rename(Config.Id, Key(chat.Name), Key(nick));
        chat.Name = nick;
        App.SaveSoon();
    }

    private void NickChanged(NickChangedEvent e)
    {
        if (!e.IsHistory)
        {
            Strangers.Renamed(e.OldNick, e.NewNick);
            string? Now(string? nick) => Names.Equals(nick, e.OldNick) ? e.NewNick : nick;
            (LastSpeaker, LastTeller, LastTold) = (Now(LastSpeaker)!, Now(LastTeller)!, Now(LastTold)!);
        }

        foreach (var channel in e.Channels)
        {
            if (!e.IsHistory)
            {
                Find(channel)?.RenamePerson(e.OldNick, e.NewNick);
            }

            if (!e.IsSelf || e.IsHistory)
            {
                Traffic(channel, new UserInfo(e.OldNick), Levels.Nicks, Wording.NickChanged(e), e, SoundEvent.Nick);
                Find(channel)?.SpokeAs(e.OldNick, e.NewNick);
            }
            else if (Find(channel) is { } here && (!Preferences.ShowsOwnNickOnce || here == App.Current))
            {
                Tell(here, LineKind.Traffic, Levels.Nicks, Wording.NickChanged(e), e, isSaid: false);
            }
        }

        SayTogether(Levels.Nicks);

        if (e.IsHistory)
        {
            return;
        }

        // The message follows even if the chat is closed or the new nick already has one.
        App.Later.Renamed(this, e.OldNick, e.NewNick);
        Profiles.Renamed(e.OldNick, e.NewNick);
        if (e.IsSelf)
        {
            // Another nick while still connecting isn't something the user did.
            if (IsConnected)
            {
                App.Sound(SoundEvent.OwnNick, null);
            }

            Nick = e.NewNick;
            AwayNick.Changed();
            Tell(null, LineKind.Info, Levels.Nicks, Wording.NickChanged(e), e, isSaid: false);
            Changed(Wording.NickChanged(e));
            Otr.Renamed(e.NewNick);
            return;
        }

        // What follows is about chats, where a nick must not pass for a direct chat.
        e = e with { OldNick = NetworkNames.Shown(e.OldNick), NewNick = NetworkNames.Shown(e.NewNick) };

        // Settings or a chat under the new nick are somebody else's, as far as anyone can tell.
        var isTaken = !Names.Equals(e.OldNick, e.NewNick)
            && (Find(e.NewNick) is not null || (Config.Conversations.Exists(c => Names.Equals(c.Name, e.NewNick)) && !Fish.IsLeftBehind(e.NewNick, e.OldNick)));
        Otr.Rename(e.OldNick, e.NewNick, isTaken);
        App.Files.Renamed(this, e.OldNick, e.NewNick);
        App.DirectChats.Renamed(this, e.OldNick, e.NewNick);
        if (Find(DirectChats.Sign + e.OldNick) is { } direct && Find(DirectChats.Sign + e.NewNick) is null)
        {
            Tell(direct, LineKind.Traffic, Levels.Nicks, Wording.NickChanged(e), e, isSaid: false);
            Rename(direct, DirectChats.Sign + e.NewNick);
        }

        AwayAnswers.Renamed(e.OldNick, e.NewNick);

        // The chat follows the person, unless there was one under the new name already.
        if (Find(e.OldNick) is { Kind: ConversationKind.Chat } chat)
        {
            Tell(chat, LineKind.Traffic, Levels.Nicks, Wording.NickChanged(e), e);
            if (isTaken)
            {
                // Two people's messages must not end up as one conversation.
                Tell(OpenChat(e.NewNick), LineKind.Traffic, Levels.Nicks, Wording.NickChanged(e), e, isSaid: false);
            }
            else
            {
                var first = _renamed.Remove(e.OldNick, out var earlier) ? earlier.Nick : e.OldNick;
                if (!Names.Equals(first, e.NewNick))
                {
                    _renamed[e.NewNick] = (first, App.Clock.GetUtcNow(), false);
                }

                Rename(chat, e.NewNick);
            }
        }
    }

    /// <summary>The sign of someone's highest status in a channel, or nothing.</summary>
    private static string StatusOf(Conversation? where, string nick) =>
        where is { Kind: ConversationKind.Channel } && where.FindPerson(nick) is { Status.Length: > 0 } person ? person.Status[..1] : "";

    /// <summary>Someone came or went, unless they are ignored.</summary>
    private void Traffic(string channel, UserInfo who, Levels level, string text, IrcEvent e, SoundEvent? sound)
    {
        var ignoring = Ignoring(new IrcSource(who.Nick, who.User, who.Host), level, channel, "");
        if (Find(channel) is not { } where || ignoring.IsHidden)
        {
            return;
        }

        var p = App.Preferences;
        var isHeld = HoldSplit(where, who, e);
        if (!isHeld && where.HidesIdleTraffic && where.Kind == ConversationKind.Channel && !Names.Equals(who.Nick, Nick)
            && !where.HasSpoken(who.Nick, e.Time, TimeSpan.FromMinutes(p.IdleMinutes)))
        {
            var hiddenLine = NewLine(LineKind.Traffic, level, text, e.Time, e.IsHistory);
            where.Hold(who.Nick, hiddenLine);
            if (!e.IsHistory)
            {
                App.Hearing.NotSpoken(where, hiddenLine, "they haven't said anything lately, and smart_filter is on");
            }

            if (p.SoundsHiddenEvents && !e.IsHistory && sound is { } hidden)
            {
                App.Sound(hidden, where);
            }

            return;
        }

        if (!isHeld)
        {
            Tell(where, LineKind.Traffic, level, text, e, isSaid: !ignoring.IsNoSpeech);
            if (ignoring.IsNoSpeech && !e.IsHistory)
            {
                App.Hearing.NotSpoken(where, text, NoSpeechOfThem);
            }
        }

        // Everyone who comes back at once would be a burst of sounds.
        if (!e.IsHistory && sound is { } made && (p.SoundsHiddenEvents || !where.Hides(level)) && !(isHeld && e is JoinedEvent) && !HadSound(where, text))
        {
            if (made == SoundEvent.Netsplit)
            {
                // One for all of them.
                if (App.IsHeard(where))
                {
                    SoundOnce(made, (e as QuitEvent)?.Reason ?? "", 30);
                }
            }
            else
            {
                App.Sound(made, where);
            }
        }
    }

    /// <summary>Someone whose join was hidden says something, so now it matters. It goes where it belongs by its time.</summary>
    private void ShowHeld(Conversation where, string nick, IrcEvent e)
    {
        foreach (var line in where.TakeHeld(nick, e.Time, TimeSpan.FromMinutes(App.Preferences.IdleMinutes)))
        {
            Keep(where.Name, line, isEvent: true);
            if (!where.Hides(line.Level) && where.Add(line, isByTime: true) && !line.IsHistory)
            {
                App.Announcer.Line(where, line);
            }
        }
    }

    private void UserChanged(UserChangedEvent e)
    {
        if (!e.IsHistory)
        {
            App.Later.Seen(this, e.After);
        }

        foreach (var conversation in Conversations.ToList())
        {
            if (conversation.FindPerson(e.Before.Nick) is { } person)
            {
                person.Update(person.Member with { User = e.After });
            }

            if (conversation.Kind == ConversationKind.Chat && Names.Equals(conversation.Name, e.Before.Nick))
            {
                conversation.Away = e.After.Away;
            }
        }

        if ((e.IsLookedUp ? Preferences.ShowsExtendedJoins : Preferences.ShowsAccounts) && !e.IsHistory && e.Before.Account != e.After.Account && !Names.Equals(e.After.Nick, Nick)
            && !IsIgnored(new IrcSource(e.After.Nick, e.After.User, e.After.Host), Levels.Crap, null))
        {
            var said = e.IsLookedUp ? $"{e.After.Nick} has the account {e.After.Account}" : e.After.Account is { } account ? $"{e.After.Nick} logged in to the account {account}" : $"{e.After.Nick} logged out";
            foreach (var channel in Conversations.Where(c => c.Kind == ConversationKind.Channel && c.FindPerson(e.After.Nick) is not null).ToList())
            {
                Tell(channel, LineKind.Traffic, Levels.Crap, said, e);
            }
        }

        // One we only heard of now was away before, which is no news.
        if (e.Before.IsAway != e.After.IsAway && e.After.Away?.IsExact != false)
        {
            AwayChanged(e);
        }
    }

    /// <summary>Someone went away or came back. Told in their private chat, for friends, and in channels unless the user doesn't want it. The sound never comes alone.</summary>
    private void AwayChanged(UserChangedEvent e)
    {
        var nick = e.After.Nick;
        var now = ServerTime;
        if (!e.After.IsAway)
        {
            _awayReplies.Remove(Key(nick));
        }

        var text = e.After.IsAway ? Wording.IsAway(nick, e.After.Away, now, Preferences.ShowsAwayMessage) : Wording.IsBack(nick + " is", e.Before.Away, now);
        var isFriend = Config.Friends.Exists(f => Names.Equals(f, nick));
        var chat = Find(nick) is { Kind: ConversationKind.Chat } open ? open : null;
        if (chat is not null)
        {
            Tell(chat, LineKind.Traffic, Levels.Crap, text, e, isSaid: !isFriend && chat.SpeaksAwayNow);
        }

        var isIgnored = IsIgnored(new IrcSource(nick, e.After.User, e.After.Host), Levels.Crap, null);
        List<Conversation> channels = isIgnored ? [] : [.. Conversations.Where(c => c.Kind == ConversationKind.Channel && c.ShowsAway
            && (!Preferences.ShowsAwayOnce || c.AlwaysShowsAway || c == App.Current) && c.FindPerson(nick) is not null
            && (isFriend || !c.HidesIdleTraffic || c.HasSpoken(nick, e.Time, TimeSpan.FromMinutes(Preferences.IdleMinutes))))];

        // Shown in all of them, and said once.
        var said = channels.Find(App.IsReading) ?? channels.Find(App.IsHeard) ?? channels.FirstOrDefault();
        channels.ForEach(c => Tell(c, LineKind.Traffic, Levels.Crap, text, e, isSaid: !isFriend && c == said && c.SpeaksAwayNow));

        if (!e.IsHistory && !isIgnored)
        {
            // Friends wherever the user is, and others where they were told of and are heard.
            var place = chat is not null && App.IsHeard(chat) ? chat : channels.Find(App.IsHeard);
            if (isFriend || place is not null)
            {
                App.Sound(e.After.IsAway ? SoundEvent.GoneAway : SoundEvent.Back, isFriend ? null : place, from: nick);
            }
        }

        if (isFriend && !e.IsHistory)
        {
            Tell(null, LineKind.Info, Levels.ClientNotice, text, e, isSaid: false);
            App.Announcer.Friend(this, text);
        }
    }

    /// <summary>Lists who is away in a channel, the longest first.</summary>
    internal int ListAway(Conversation where, Action<string> show)
    {
        var now = ServerTime;
        var away = where.People.Where(p => p.IsAway).OrderBy(p => p.Member.User.Away?.Since ?? now).ThenBy(p => p.Nick, StringComparer.OrdinalIgnoreCase).ToList();
        away.ForEach(p => show($"{p.Nick}, {Wording.Away(p.Member.User.Away, now, hasReason: true)}"));
        return away.Count;
    }

    private void ModeChanged(ChannelModeChangedEvent e)
    {
        if (Find(e.Channel) is not { } where)
        {
            return;
        }

        var text = Wording.Modes(e, Rules, Preferences.ShowsModesInWords);
        Tell(where, LineKind.Channel, Levels.Modes, text, e);
        if (e.IsHistory)
        {
            return;
        }

        where.ChangeModes(e.Changes);
        foreach (var change in e.Changes.Where(c => c is { IsAdded: false, Value: not null }))
        {
            // Gone, whoever did it. One that someone sets later is theirs.
            Forget(where.Name, change.Mode, change.Value!);
        }

        foreach (var member in e.Members)
        {
            where.SetPerson(member);
        }

        if (where.Speaks && !where.IsNew && !App.Announcer.Hears(where) && e.Changes.Any(c => c.Kind == ModeKind.Status && c.Value is { } nick && Names.Equals(nick, Nick)))
        {
            App.Announcer.Personal(this, $"{App.Announcer.NameOf(where)}, {text}");
        }

        // What happens to us, or what we do to others. Each sound is played once, for however many people.
        var isByUs = e.By is { } by && Names.Equals(by.Name, Nick);
        foreach (var sound in e.Changes.Select(c => SoundOf(c, isByUs)).OfType<SoundEvent>().Distinct())
        {
            App.Sound(sound, sound is SoundEvent.Op or SoundEvent.Deop or SoundEvent.Voice or SoundEvent.Devoice ? null : where);
        }
    }

    private SoundEvent? SoundOf(ModeChange change, bool isByUs)
    {
        if (change.Value is not { } value)
        {
            return null;
        }

        // A mute is a list of its own on some servers.
        if (change.Kind == ModeKind.List)
        {
            return !isByUs || change.Mode is not ('b' or 'q') ? null : change.IsAdded ? SoundEvent.OwnBan : SoundEvent.OwnUnban;
        }

        var isUs = Names.Equals(value, Nick);
        if (change.Kind != ModeKind.Status || !(isUs || isByUs))
        {
            return null;
        }

        var at = Rules.StatusModes.IndexOf(change.Mode, StringComparison.Ordinal);
        var isVoice = at >= 0 && at < Rules.StatusSymbols.Length && Rules.StatusSymbols[at] == '+';
        return (isUs, isVoice, change.IsAdded) switch
        {
            (true, true, true) => SoundEvent.Voice,
            (true, true, false) => SoundEvent.Devoice,
            (true, false, true) => SoundEvent.Op,
            (true, false, false) => SoundEvent.Deop,
            (false, true, true) => SoundEvent.OwnVoice,
            (false, true, false) => SoundEvent.OwnDevoice,
            (false, false, true) => SoundEvent.OwnOp,
            _ => SoundEvent.OwnDeop,
        };
    }

    private void Topic(TopicEvent e)
    {
        if (Find(e.Channel) is not { } where)
        {
            Tell(null, LineKind.Info, Levels.Crap, $"{e.Channel}: {Wording.Topic(e)}", e);
            return;
        }

        if (!e.IsHistory)
        {
            where.FormattedTopic = e.Topic ?? "";
            where.Topic = Irc.Text.FormattedText.Strip(e.Topic ?? "");
            if (e.IsNew)
            {
                where.TopicSetBy = e.By is { Length: > 0 } by ? $"Topic set by {IrcSource.Parse(by).Name}, {Wording.Moment(e.Time)}" : "";
            }
        }

        if (e.IsNew || !where.IsEntering || Preferences.ShowsTopicOnJoin)
        {
            Tell(where, LineKind.Channel, Levels.Topics, Wording.Topic(e), e, isSaid: e.IsNew || !where.IsEntering);
        }

        if (!e.IsHistory && e.IsNew)
        {
            App.Sound(e.By is { Length: > 0 } setter && Names.Equals(IrcSource.Parse(setter).Name, Nick) ? SoundEvent.OwnTopic : SoundEvent.Topic, where);
        }
    }

    private async Task TakeEarlierLinesAsync(Conversation where, Conversation earlier)
    {
        await Task.WhenAll(where.Loading, earlier.Loading);
        if (!Conversations.Contains(where))
        {
            return;
        }

        where.TakeEarlierLines(earlier);
        if (!earlier.HasAllStored)
        {
            // The two buffers can have loaded different stretches of the same history.
            (where.OldestStored, where.HasAllStored) = (null, false);
        }
    }

    private void Renamed(ChannelRenamedEvent e)
    {
        App.Later.Renamed(this, e.OldName, e.NewName);
        foreach (var mode in Config.TimedModes.Where(m => Names.Equals(m.Channel, e.OldName)))
        {
            mode.Channel = e.NewName;
        }

        var held = App.Settings.Windows.SelectMany(w => w.Places).FirstOrDefault(p => p.Network == Config.Id && Names.Equals(p.Name, e.OldName));
        if (held is not null)
        {
            foreach (var window in App.Settings.Windows)
            {
                window.Places.RemoveAll(p => p != held && p.Network == Config.Id && Names.Equals(p.Name, e.NewName));
            }

            held.Name = e.NewName;
        }

        foreach (var place in App.Settings.OwnWindows.Where(p => p.OpenNetwork == Config.Id && Names.Equals(p.OpenName, e.OldName)))
        {
            place.OpenName = e.NewName;
        }

        App.History.Rename(Config.Id, Key(e.OldName), Key(e.NewName), $"{e.NewName} on {Title}");
        RenameInSettings(e.OldName, e.NewName);
        if (Find(e.OldName) is not { } where)
        {
            App.SaveSoon();
            return;
        }

        foreach (var timer in App.Timers.Where(t => t.Where.Network == this && t.Where.Kind == ConversationKind.Channel && Names.Equals(t.Where.Name, e.OldName)))
        {
            timer.Where = where;
        }

        string? waiting = null;
        if (Find(e.NewName) is { Kind: ConversationKind.Channel, IsIn: false } earlier && earlier != where)
        {
            // This is already the name of our joined channel. Closing in the usual way
            // would tell the connection to forget it.
            App.Closing(earlier);
            waiting = earlier.WithWaiting(earlier.Draft);
            Conversations.Remove(earlier);
            _withoutHistory.Remove(earlier);
            App.LookAtList();
            where.Loading = TakeEarlierLinesAsync(where, earlier);
        }

        if (!Names.Equals(e.OldName, e.NewName))
        {
            waiting ??= Config.Conversations.Find(c => Names.Equals(c.Name, e.NewName))?.Draft;
            Config.Conversations.RemoveAll(c => Names.Equals(c.Name, e.NewName));
        }

        if (where.Config is { } config)
        {
            Fish.Rename(config, e.NewName);
        }

        where.Name = e.NewName;
        RememberChannel(e.NewName, wasJoined: where.IsIn);
        App.LookAtList();
        if (waiting is { Length: > 0 })
        {
            where.Give(waiting);
        }

        Tell(where, LineKind.Channel, Levels.Crap, $"{e.OldName} is now {e.NewName}{(e.Reason.Length > 0 ? ": " + e.Reason : "")}", e);
    }

    private void Reacted(ReactionEvent e)
    {
        if (FindLine(e.Conversation, e.MessageId) is not { } line)
        {
            return;
        }

        line.React(e.Sender.Name, e.Reaction, e.IsAdded, Names);
        if (e.IsHistory)
        {
            return;
        }

        if (!e.IsAdded)
        {
            if (Find(e.Conversation) is { } there && (e.IsOwn || (line.IsOwn && there.SpeaksMentions)))
            {
                App.Announcer.Changed(there, $"{(e.IsOwn ? "You" : e.Sender.Name)} removed the reaction {e.Reaction}", e.IsOwn);
            }

            return;
        }

        if (e.IsOwn)
        {
            App.Sound(SoundEvent.OwnReaction, null);
            if (Find(e.Conversation) is { } there)
            {
                App.Announcer.Changed(there, $"You reacted {e.Reaction}", isOwn: true);
            }
        }
        else if (line.IsOwn && Find(e.Conversation) is { } where)
        {
            App.Sound(SoundEvent.Reacted, where, default, e.Sender.Name, where.IsPrivate);
            var text = $"{e.Sender.Name} reacted {e.Reaction} to {Wording.Shorten(line.PlainText)}";
            if (!where.SpeaksMentions)
            {
                App.Hearing.NotSpoken(where, text, "mentions aren't spoken there");
            }
            else if (IsUnspoken(e.Sender, e.Conversation))
            {
                App.Hearing.NotSpoken(where, text, NoSpeechOfThem);
            }
            else
            {
                App.Announcer.Added(where, text, isPersonal: true);
            }

            if (!line.IsSecret)
            {
                App.Alert(AlertKind.Reaction, where, text);
            }
        }
    }

    private long? _friendsAt;
    private long? _lostFriendsAt;
    private List<string> _friendsBefore = [];
    private readonly List<string> _firstFriends = [];

    private void TellFirstFriends()
    {
        if (_friendsAt is not { } at || App.Clock.GetElapsedTime(at) < TimeSpan.FromSeconds(3))
        {
            return;
        }

        _friendsAt = null;
        _friendsBefore.Clear();
        var names = _firstFriends.Where(n => OnlineFriends.Contains(n, Names)).ToList();
        _firstFriends.Clear();
        if (names.Count == 0)
        {
            return;
        }

        FriendChanged(names.Count == 1 ? $"{names[0]} is online" : $"{Wording.Count(names.Count, "friend", "friends")} are online: {string.Join(", ", names.Take(10))}"
            + (names.Count > 10 ? $" and {names.Count - 10} more" : ""), true);
    }

    private void Presence(PresenceEvent e)
    {
        TellFirstFriends();
        if (Find(e.Nick) is { Kind: ConversationKind.Chat } chat)
        {
            chat.IsOnline = e.IsOnline;
            chat.Away = e.IsOnline ? chat.Away : null;
        }

        var known = OnlineFriends.FirstOrDefault(f => Names.Equals(f, e.Nick));
        if (e.IsOnline == known is not null)
        {
            return;
        }

        if (e.IsOnline)
        {
            OnlineFriends.Add(e.Nick);
            LastFriend = e.Nick;
        }
        else
        {
            OnlineFriends.Remove(known!);
        }

        var text = $"{e.Nick} is {(e.IsOnline ? "online" : "offline")}";
        Tell(null, LineKind.Info, Levels.ClientNotice, text, e, isSaid: false);
        if (_friendsAt is not null && !e.IsHistory && !App.IsQuiet)
        {
            if (e.IsOnline)
            {
                if (!_friendsBefore.Contains(e.Nick, Names))
                {
                    _firstFriends.Add(e.Nick);
                }

                return;
            }

            _friendsBefore.RemoveAll(n => Names.Equals(n, e.Nick));
            if (_firstFriends.RemoveAll(n => Names.Equals(n, e.Nick)) > 0)
            {
                return;
            }
        }

        FriendChanged(text, e.IsOnline, e.IsHistory);
    }

    private void FriendChanged(string text, bool online, bool isHistory = false)
    {
        App.Announcer.Friend(this, text);
        if (!isHistory)
        {
            App.Sound(online ? SoundEvent.NotifyOnline : SoundEvent.NotifyOffline, null);
            if (online ? Preferences.NotifiesFriends : Preferences.NotifiesFriendsGone)
            {
                App.Alert(AlertKind.Friend, Server, text);
            }
        }
    }

    /// <summary>Someone writes to us while the server only lets those through whom we accept.</summary>
    private void WantsToWrite(string asker, ServerReplyEvent e)
    {
        // Some servers put the address into the same word.
        var at = asker.IndexOf('[', StringComparison.Ordinal);
        var hasAddress = at > 0 && asker.EndsWith(']') && asker.Contains('@', StringComparison.Ordinal);
        var nick = hasAddress ? asker[..at] : asker;
        var address = hasAddress ? asker[(at + 1)..^1] : e.Context.Length > 1 ? e.Context[1] : "";
        if (IsIgnored(IrcSource.Parse(address.Contains('@', StringComparison.Ordinal) ? $"{nick}!{address}" : nick), Levels.Msgs, null))
        {
            return;
        }

        var told = $"{nick} wants to write to you, but you only get messages from people you accept";
        Tell(null, LineKind.Info, Levels.ClientNotice, $"{told}. To let them: /accept {nick}", e, isSaid: false);
        if (!e.IsHistory && _bothers.Take() && !App.Quiet.Holds(nick, isPrivate: true))
        {
            App.Announcer.Personal(this, $"{told}. To let them: /accept {nick}");
            App.Alert(AlertKind.Mention, Server, NewLine(LineKind.Info, Levels.ClientNotice, told, e.Time), from: nick);
        }
    }

    private void Invited(InvitedEvent e)
    {
        var by = e.By?.Name ?? "Someone";
        if (!e.IsSelf)
        {
            Tell(Find(e.Channel), LineKind.Channel, Levels.Invites, $"{by} invited {e.Nick}", e);
            if (!e.IsHistory && Names.Equals(by, Nick))
            {
                App.Sound(SoundEvent.OwnInvite, null);
            }

            return;
        }

        if (e.By is { } source && (IsIgnored(source, Levels.Invites, e.Channel) || (!e.IsHistory && AutoIgnore.Count(source, Levels.Invites))))
        {
            return;
        }

        var isTold = e.IsHistory || _bothers.Take();

        Invitations.RemoveAll(i => Names.Equals(i.Channel, e.Channel));
        Invitations.Insert(0, (e.Channel, by, e.Time));
        if (Invitations.Count > 20)
        {
            Invitations.RemoveAt(20);
        }

        var text = $"{by} invited you to {e.Channel}";
        Tell(null, LineKind.Info, Levels.Invites, text, e, isSaid: false, Preferences.InvitesGo);
        if (!e.IsHistory && isTold)
        {
            if (!App.Quiet.Holds(by, isPrivate: true))
            {
                App.Announcer.Personal(this, text);
            }

            App.Alert(AlertKind.Mention, Server, NewLine(LineKind.Info, Levels.Invites, text, e.Time), from: by);
            App.Sound(SoundEvent.Invite, null, from: by, isPrivate: true);
            if (Preferences.JoinsOnInvite || (Preferences.JoinsKnownOnInvite && Find(e.Channel)?.IsIn != true && Config.Channels.Find(c => Names.Equals(c.Name, e.Channel)) is { } known && JoinsOnConnect(known)))
            {
                _ = WatchAsync(JoinAsync(e.Channel, null));
            }
            else if (Preferences.AsksOnInvite && !App.Quiet.Holds(by, isPrivate: true))
            {
                _ = WatchAsync(AskToJoinAsync(e.Channel, by));
            }
        }
    }

    /// <summary>Invites and offers that are heard. Any more within a minute are only in the list.</summary>
    private readonly Few _bothers;

    /// <summary>One question at a time, however many invite us.</summary>
    private async Task AskToJoinAsync(string channel, string by)
    {
        if (_isAskingToJoin || App.Client is not { } client || Find(channel)?.IsIn == true)
        {
            return;
        }

        _isAskingToJoin = true;
        try
        {
            if (await client.AskAsync(new Question("Invitation", $"{by} invited you to {channel} on {Title}. Do you want to join it?", []) { Yes = "Join" }) is not null)
            {
                await JoinAsync(channel, null);
            }
        }
        finally
        {
            _isAskingToJoin = false;
        }
    }

    private void TakeFile(CtcpRequestEvent e)
    {
        if (App.Files.Take(this, e) is not var (text, isOffer))
        {
            return;
        }

        if (isOffer && !App.Preferences.TakesFileOffers
            && App.Files.All.LastOrDefault(t => t is { IsSending: false, IsOver: false } && t.Network == this && Names.Equals(t.Nick, e.Sender.Name)) is { } unwanted)
        {
            App.Files.Stop(unwanted);
            Tell(null, LineKind.Info, Levels.Dcc, $"{text}. It was refused, because file offers are off", e, isSaid: false);
            return;
        }

        Tell(null, LineKind.Info, Levels.Dcc, text, e, isSaid: false, RoutePlace.ServerAndCurrent);
        var isHeld = App.Quiet.Holds(e.Sender.Name, isPrivate: true) || !_bothers.Take();
        if (isOffer && !(isHeld && App.Preferences.QuietStopsNotifications))
        {
            App.Alert(AlertKind.Mention, Server, NewLine(LineKind.Info, Levels.Dcc, text, e.Time), from: e.Sender.Name);
        }

        if (isHeld)
        {
            return;
        }

        App.Announcer.Problem(text);

        App.Sound(SoundEvent.DccOffer, null, from: e.Sender.Name, isPrivate: true);
    }

    /// <summary>Through what files between people have to go, so that they don't show where we are.</summary>
    internal ProxySettings? Proxy => BuildSettings(null).Proxy;

    internal System.Net.IPAddress? OwnAddress => _irc?.OwnAddress;

    /// <summary>The address of this computer that the user wants to go out from, or null for any.</summary>
    internal System.Net.IPAddress? LocalAddress => IsConnected ? _irc?.LocalAddress : BuildSettings(null).LocalAddress;

    /// <summary>What the server runs, as it said on connecting, such as solanum-1.0-dev. Empty if it didn't.</summary>
    public string ServerProgram { get; private set; } = "";

    private void ServerSaid(ServerReplyEvent e)
    {
        if (Lists.Take(e))
        {
            return;
        }

        if (e.Code == "004")
        {
            ServerProgram = string.Join(' ', e.Context.Append(e.Text));
        }

        var own = e.Context.Select(Find).FirstOrDefault(c => c is not null);
        var about = e.Context.Where(c => own is null || Find(c) != own).ToList();
        var text = about.Count > 0 && e.Text.Length > 0 ? $"{string.Join(' ', about)}: {e.Text}" : string.Join(' ', about) + e.Text;
        if (text.Length == 0)
        {
            return;
        }

        if (e.Code.ToUpperInvariant() is "WALLOPS" or "GLOBOPS" or "LOCOPS" or "OPERWALL" or "CHATOPS")
        {
            Tell(null, LineKind.Info, Levels.Wallops, $"{e.Code}{(e.Source is { } by ? " from " + by.Name : "")}: {text}", e, place: Preferences.WallopsGo);
            if (!e.IsHistory)
            {
                App.Sound(SoundEvent.Wallops, null);
            }

            return;
        }

        if (e.Severity == ReplySeverity.Info)
        {
            if (!Preferences.ShowsGreeting && IsGreeting(e.Code))
            {
                return;
            }

            Tell(own, LineKind.Info, Levels.Crap, text, e);
        }
        else
        {
            var isSaid = !e.IsHistory && IsConnected;
            Tell(own, LineKind.Error, Levels.ClientError, text, e, isSaid: false, own is null ? Preferences.ErrorsGo : Preferences.ChannelErrorsGo);
            if (isSaid)
            {
                App.Announcer.Problem(text);
                App.Alert(AlertKind.Error, own ?? Server, text, isProblem: true);
            }
        }

        if (e.Code == "710" && !e.IsHistory)
        {
            App.Sound(SoundEvent.Knock, null);
        }
    }

    /// <summary>Asks for a channel's modes, for a window instead of as lines in the channel.</summary>
    public Task<bool> AskModesAsync(Conversation channel)
    {
        ArgumentNullException.ThrowIfNull(channel);
        channel.Asked.Add('\0');
        return SendAsync(irc => irc.SendAsync(new IrcMessage("MODE", channel.Name)));
    }

    // A window waits only for the question to go out. Commands and timed bans need its answer too.
    private sealed record ListRequest(Task<bool> Sent, Task<IReadOnlyList<ChannelListEntry>?> Answer, TaskCompletionSource<bool> Ready);

    private readonly Dictionary<(Conversation, char), ListRequest> _lists = [];

    private ListRequest ListOf(Conversation channel, char mode)
    {
        if (_lists.TryGetValue((channel, mode), out var running))
        {
            return running;
        }

        channel.Asked.Add(mode);
        var sent = SendAsync("MODE", channel.Name, "+" + mode);
        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var request = new ListRequest(sent, ReadListAsync(channel, mode, sent, ready), ready);
        if (!request.Answer.IsCompleted)
        {
            _lists[(channel, mode)] = request;
        }

        return request;
    }

    /// <summary>Asks for one of a channel's lists, such as 'b' for the bans, for a window.</summary>
    public Task<bool> AskListAsync(Conversation channel, char mode)
    {
        ArgumentNullException.ThrowIfNull(channel);
        return ListOf(channel, mode).Sent;
    }

    /// <summary>
    /// The entries of a channel's lists that keep someone out or quiet, or that have a text in them
    /// when it isn't a person. Null when the server didn't answer.
    /// </summary>
    internal async Task<IReadOnlyList<(char Mode, ChannelListEntry Entry)>?> FindBansAsync(Conversation channel, string text)
    {
        List<(char, ChannelListEntry)> found = [];
        var isMask = text.AsSpan().ContainsAny("*?!@");
        var user = isMask ? null : channel.FindPerson(text)?.Member.User ?? channel.FindGone(text);
        if (user is null or { Host: null } && !isMask && IsNick(text))
        {
            // The server knows the address of someone who isn't here.
            user = await LookUpAsync(text) ?? user;
        }

        foreach (var mode in Rules.ListModes.Contains('q', StringComparison.Ordinal) ? "bq" : "b")
        {
            if (await FetchListAsync(channel, mode) is not { } entries)
            {
                return null;
            }

            found.AddRange(entries.Where(e => user is not null ? BanMasks.Fits(e.Mask, user, Rules.CaseMapping) : e.Mask.Contains(text.Replace("*", "", StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase))
                .Select(e => (mode, e)));
        }

        return found;
    }

    private static bool IsNick(string text) => text.Length > 0 && !char.IsAsciiDigit(text[0]) && !text.AsSpan().ContainsAny(" ,:.");

    /// <summary>One of a channel's lists, asked for now. Null when it doesn't come.</summary>
    internal Task<IReadOnlyList<ChannelListEntry>?> FetchListAsync(Conversation channel, char mode) => ListOf(channel, mode).Answer;

    private async Task<IReadOnlyList<ChannelListEntry>?> ReadListAsync(Conversation channel, char mode, Task<bool> sent, TaskCompletionSource<bool> ready)
    {
        void Came()
        {
            if (!channel.Asked.Contains(mode))
            {
                ready.TrySetResult(true);
            }
        }

        channel.RulesChanged += Came;
        try
        {
            if (!await sent)
            {
                return null;
            }

            return await ready.Task.WaitAsync(TimeSpan.FromSeconds(10), App.Clock) ? channel.EntriesOf(mode) : null;
        }
        catch (TimeoutException)
        {
            return null;
        }
        finally
        {
            channel.RulesChanged -= Came;
            if (!_lists.TryGetValue((channel, mode), out var current) || current.Ready == ready)
            {
                channel.Asked.Remove(mode);
                _lists.Remove((channel, mode));
            }
        }
    }

    public async Task<bool> ChangeListAsync(Conversation channel, char mode, string mask, bool isAdded)
    {
        ArgumentNullException.ThrowIfNull(channel);
        if (!await SendAsync("MODE", channel.Name, (isAdded ? "+" : "-") + mode, mask))
        {
            return false;
        }

        // An earlier answer won't have this change yet.
        if (_lists.TryGetValue((channel, mode), out var earlier))
        {
            await earlier.Answer;
        }

        return !channel.IsClosed && await AskListAsync(channel, mode);
    }

    /// <summary>Sends what is different from the modes the channel has.</summary>
    public async Task<bool> SetModesAsync(Conversation channel, IReadOnlyDictionary<char, bool> switches, string key, string limit)
    {
        ArgumentNullException.ThrowIfNull(channel);
        ArgumentNullException.ThrowIfNull(switches);
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(limit);
        var (on, off, values) = ("", "", new List<string>());
        foreach (var (mode, isOn) in switches.Where(s => s.Value != channel.HasMode(s.Key)))
        {
            (on, off) = isOn ? (on + mode, off) : (on, off + mode);
        }

        var (oldKey, oldLimit) = (channel.ModeValue('k') ?? "", channel.ModeValue('l') ?? "");
        if (limit != oldLimit)
        {
            (on, off) = limit.Length > 0 ? (on + 'l', off) : (on, off + 'l');
            if (limit.Length > 0)
            {
                values.Add(limit);
            }
        }

        if (key != oldKey)
        {
            // Another key can't be set over the one there is.
            if (oldKey.Length > 0 && !await SendAsync("MODE", channel.Name, "-k", oldKey))
            {
                return false;
            }

            if (key.Length > 0)
            {
                on += 'k';
                values.Add(key);
            }
        }

        var text = (on.Length > 0 ? "+" + on : "") + (off.Length > 0 ? "-" + off : "");
        if (text.Length == 0)
        {
            if (key == oldKey)
            {
                Reply("Nothing changed");
                return true;
            }

            return await AskModesAsync(channel);
        }

        return await SendAsync("MODE", [channel.Name, text, .. values]) && await AskModesAsync(channel);
    }

    private void Listed(ChannelListEvent e)
    {
        var (one, many) = e.Mode switch
        {
            'b' => ("ban", "bans"),
            'e' => ("exception", "exceptions"),
            'I' => ("invitation exception", "invitation exceptions"),
            'q' => ("quiet", "quiets"),
            _ => ($"entry for mode {e.Mode}", $"entries for mode {e.Mode}"),
        };
        if (!e.IsWhole)
        {
            Tell(Find(e.Channel), LineKind.Error, Levels.ClientError, $"The list of {many} is too long. Only the first {e.Entries.Length} are there", e);
        }

        if (Find(e.Channel)?.TakeList(e.Mode, e.Entries) == true)
        {
            return;
        }

        foreach (var (index, entry) in e.Entries.Index())
        {
            Tell(Find(e.Channel), LineKind.Info, Levels.Crap, $"{index + 1}. {entry.Mask}"
                + (entry.SetBy is { } by ? $", by {IrcSource.Parse(by).Name}" : "")
                + (entry.SetAt is { } at ? $", {at.ToLocalTime():g}" : ""), e, isSaid: false);
        }

        Tell(Find(e.Channel), LineKind.Info, Levels.Crap, $"{e.Channel}: {(e.Entries.IsEmpty ? "no " + many : Wording.Count(e.Entries.Length, one, many))}", e);
    }

    /// <summary>Another one after each connection, to notice that it is no longer the same.</summary>
    internal int ConnectionNumber { get; private set; }

    private Task<ImmutableArray<BouncerNetwork>>? _zncList;

    /// <summary>Finds out which networks ZNC has. It says nothing itself when that changes.</summary>
    internal async Task<bool> ListZncNetworksAsync(bool isAsked, bool afterRemoval = false)
    {
        try
        {
            if (_irc is { } irc && IsConnected)
            {
                var number = ConnectionNumber;
                var config = Config;
                bool IsSame() => number == ConnectionNumber && config == Config && IsConnected && App.Networks.Contains(this);

                // Ordinary readers share a list. A removal needs one asked for after the command.
                if (afterRemoval && _zncList is { IsCompleted: false } earlier)
                {
                    await earlier;
                    if (!IsSame())
                    {
                        return false;
                    }
                }

                var networks = await (!afterRemoval && _zncList is { IsCompleted: false } running
                    ? running : _zncList = irc.ListZncNetworksAsync(needsAnswer: afterRemoval));
                if (!IsSame())
                {
                    return false;
                }

                BouncerNetworks.Clear();
                foreach (var network in networks)
                {
                    BouncerNetworks[network.Id] = network;
                }

                ToldOfBouncer();

                return true;
            }
        }
        catch (Exception e) when (e is RequestFailedException or InvalidOperationException)
        {
            if (!isAsked)
            {
                return false;
            }

            Reply(e.Message);
            return false;
        }

        if (isAsked)
        {
            Reply("Not connected");
        }

        return false;
    }

    private void BouncerNetwork(BouncerNetworkEvent e)
    {
        if (e.IsRemoved)
        {
            BouncerNetworks.Remove(e.Network.Id);
            _toldOfNetworks.Remove(e.Network.Id);
            _toldErrors.Remove(e.Network.Id);
            ToldOfBouncer();
            return;
        }

        BouncerNetworks[e.Network.Id] = e.Network;
        OfferSoon();

        // An imported entry may have only the name. Learn its number before the name changes.
        var entries = App.Networks.Where(n => n.IsOnSameBouncer(this)).Select(n => n.Config).ToList();
        var (id, name) = (e.Network.Id, e.Network.Name);
        if (Config.Bouncer == BouncerKind.Soju && id.Length > 0 && name.Length > 0 && !entries.Any(c => c.BouncerNetworkId == id)
            && entries.Where(c => c.BouncerNetworkId.Length == 0 && c.BouncerNetwork.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList() is [var known])
        {
            known.BouncerNetworkId = id;
            App.SaveSoon();
        }

        foreach (var entry in entries.Where(c => id.Length > 0 && c.BouncerNetworkId == id && c.BouncerNetwork != name))
        {
            entry.BouncerNetwork = name;
            App.SaveSoon();
        }

        ToldOfBouncer();

        // A bouncer lists them all again after each connection.
        var text = $"{e.Network.Name}: {(e.Network.State.Length > 0 ? e.Network.State : "known")}{(e.Network.Error is { } error ? ", " + error : "")}";
        if (_toldOfNetworks.TryGetValue(e.Network.Id, out var told) && told == text)
        {
            return;
        }

        _toldOfNetworks[e.Network.Id] = text;
        TellState(e.Network, text, e);
    }

    /// <summary>What was said last about each of the bouncer's networks.</summary>
    private readonly Dictionary<string, string> _toldOfNetworks = new(StringComparer.Ordinal);

    internal void Tick()
    {
        Otr.Tick();
        OfferIfDue();
        TellFirstFriends();
        TellSplits();
        DoLater();
        EndReplay();
        TellFailures();
        SilenceIfDue();
        TellThatRead();
        foreach (var conversation in Conversations.ToList())
        {
            conversation.Tick();
        }

        // How long someone is away changes on screen by the minute.
        if (App.Clock.GetElapsedTime(_awayShownAt) >= TimeSpan.FromMinutes(1))
        {
            // More than one can be on screen, in windows of their own.
            _awayShownAt = App.Clock.GetTimestamp();
            foreach (var conversation in Conversations.ToList())
            {
                foreach (var person in conversation.People.Where(p => p.IsAway).ToList())
                {
                    person.Reword();
                }

                if (conversation.Away is not null)
                {
                    conversation.StateChanged();
                }
            }
        }
    }

    /// <summary>
    /// The first of the commands on connecting that only AppleCat understands, such as /wait or an
    /// alias. What is before it goes out before channels are joined. From there on, AppleCat does
    /// one after the other.
    /// </summary>
    internal static int FirstOwnCommand(ChatApp app, IReadOnlyList<string> commands)
    {
        for (var i = 0; i < commands.Count; i++)
        {
            var text = DefaultAliases.InFull(app.Settings, commands[i].Trim());
            if (text.StartsWith('/') && CommandCall.Split(Commands.Bare(text)[1..]).First is var name
                && (app.Settings.Aliases.Keys.Any(a => a.Equals(name, StringComparison.OrdinalIgnoreCase))
                    || (Commands.Find(app, name) is not null && !AsTyped.Contains(name) && ConnectLine(text).StartsWith(name, StringComparison.OrdinalIgnoreCase))))
            {
                return i;
            }
        }

        return commands.Count;
    }

    /// <summary>The commands that servers take just as they are typed.</summary>
    private static readonly System.Collections.Frozen.FrozenSet<string> AsTyped = System.Collections.Frozen.FrozenSet.Create(
        StringComparer.OrdinalIgnoreCase, "JOIN", "MODE", "OPER", "NICK", "AWAY", "NS", "CS", "MS", "HS", "BS", "AS", "X3", "RAW", "QUOTE");

    /// <summary>Whether a command that runs by itself has a password that everyone on the way could read here, though the network is encrypted otherwise. That is told.</summary>
    private bool IsExposed(string command)
    {
        if (_irc?.IsLessPrivate != true || !Commands.HasSecret(command, NickServName))
        {
            return false;
        }

        Trouble("A command with a password wasn't sent, because this server has no encryption");
        return true;
    }

    private async Task RunOwnCommandsAsync()
    {
        var at = _readyAt;
        var commands = ConnectCommands.ToList();
        foreach (var command in commands.Skip(FirstOwnCommand(App, Config.CommandsOnConnect)))
        {
            // It is about this connection only.
            if (!IsConnected || _readyAt != at)
            {
                return;
            }

            if (IsExposed(command))
            {
                continue;
            }

            await App.DoKeptAsync(command, () => Commands.DoAsync(App, Server, command.TrimStart() switch
            {
                ['/', ..] => command.Trim(),
                ['^', ..] => "/^raw " + ConnectLine(command),
                _ => "/raw " + ConnectLine(command),
            }));
        }
    }

    /// <summary>Our own modes on the network, as /umode has them.</summary>
    private void ChangeOwnModes(OwnModeChangedEvent e)
    {
        foreach (var change in e.Changes)
        {
            _ = change.IsAdded ? _ownModes.Add(change.Mode) : _ownModes.Remove(change.Mode);
        }

        OwnModes = _ownModes.Count == 0 ? "" : "+" + string.Concat(_ownModes);
        Tell(null, LineKind.Info, Levels.Modes, OwnModeText, e, isSaid: IsSettled);
    }

    private readonly SortedSet<char> _ownModes = [];

    /// <summary>Our modes, such as +iw. Replaced whole, as connections read it too.</summary>
    internal string OwnModes { get; private set; } = "";

    public string OwnModeText => _ownModes.Count == 0 ? "You have no modes" : "Your modes: +" + string.Concat(_ownModes);

    // ---- Things that are done later.

    private readonly Dictionary<string, long> _kickedAt = [];
    private readonly List<(string Channel, long At)> _rejoins = [];

    /// <summary>Channels that the server says are unavailable for now, and when they were last tried.</summary>
    private readonly Dictionary<string, long> _unavailable = [];

    /// <summary>Tries the channel again in a while. False when that was so already.</summary>
    private bool WaitsFor(string channel)
    {
        var isNew = !_unavailable.Keys.Any(c => Names.Equals(c, channel));
        _unavailable[_unavailable.Keys.FirstOrDefault(c => Names.Equals(c, channel)) ?? channel] = App.Clock.GetTimestamp();
        return isNew;
    }

    private void TryUnavailable()
    {
        foreach (var (channel, at) in _unavailable.ToList())
        {
            if (!Preferences.RejoinsUnavailable || Find(channel) is { IsIn: true })
            {
                _unavailable.Remove(channel);
            }
            else if (IsConnected && App.Clock.GetElapsedTime(at) >= TimeSpan.FromMinutes(5))
            {
                _unavailable[channel] = App.Clock.GetTimestamp();
                _ = WatchAsync(JoinAsync(channel, _newKeys.GetValueOrDefault(channel)));
            }
        }
    }

    /// <summary>Leaves the channels that would be joined again after a kick, and gives them.</summary>
    internal IReadOnlyList<string> StopRejoining()
    {
        var all = _rejoins.Select(r => r.Channel).Concat(_unavailable.Keys).Distinct(Names).ToList();
        _rejoins.Clear();
        _unavailable.Clear();
        return all;
    }

    /// <summary>Comes back after a kick when that is wanted. Not again within a minute, as then someone means it.</summary>
    private void RejoinAfter(string channel)
    {
        var now = App.Clock.GetTimestamp();
        var isAgain = _kickedAt.TryGetValue(channel, out var last) && App.Clock.GetElapsedTime(last) < TimeSpan.FromMinutes(1);
        _kickedAt[channel] = now;
        if (Preferences.RejoinsAfterKick && !isAgain)
        {
            _rejoins.Add((channel, now));
        }
    }

    /// <summary>When the server was last asked to take back what was for a time.</summary>
    private readonly Dictionary<TimedMode, DateTimeOffset> _liftedAt = [];
    private readonly HashSet<TimedMode> _toldOver = [];

    /// <summary>
    /// Takes back what was for a time. It is kept until the server did it, and tried again. A ban that
    /// someone else set again since, by the channel's list, stays.
    /// </summary>
    private async Task LiftAsync(TimedMode due)
    {
        if (Find(due.Channel) is not { } where)
        {
            return;
        }

        if (await FetchListAsync(where, due.Mode) is not { } entries)
        {
            // Without the list, it could be a new one that someone else set. It is tried again soon.
            return;
        }

        var entry = entries.FirstOrDefault(e => e.Mask.Equals(due.Mask, StringComparison.OrdinalIgnoreCase));
        if (!Config.TimedModes.Contains(due))
        {
            return;
        }

        // After a netsplit it can be a server that set it, and only the time tells whether it is ours.
        if (entry is { SetBy: { } by } && by.Split('!')[0] is var nick && !Names.Equals(nick, Nick) && !Names.Equals(nick, due.By)
            && ((due.By.Length > 0 && !nick.Contains('.', StringComparison.Ordinal)) || (due.Made != default && entry.SetAt > due.Made.AddMinutes(2))))
        {
            Forget(due);
            App.Announcer.Did($"The time is over for {due.Mask} in {due.Channel}, but {nick} set it again since, so it stays");
            return;
        }

        if (_toldOver.Add(due))
        {
            App.Announcer.Did($"The time is over for {due.Mask} in {due.Channel}");
        }

        await SendAsync("MODE", due.Channel, "-" + due.Mode, due.Mask);
        if (entry is null && where.Listings.ContainsKey(due.Mode))
        {
            // It isn't on the list, so the server says nothing about it.
            Forget(due);
        }
    }

    private void Forget(TimedMode done)
    {
        _liftedAt.Remove(done);
        _toldOver.Remove(done);
        if (Config.TimedModes.Remove(done))
        {
            App.SaveSoon();
        }
    }

    /// <summary>Takes a mode back at some time, even after AppleCat was closed.</summary>
    internal void TakeBackLater(string channel, char mode, string mask, DateTimeOffset at)
    {
        Forget(channel, mode, mask);
        Config.TimedModes.Add(new TimedMode { Channel = channel, Mode = mode, Mask = mask, At = at, Made = ServerTime, By = Nick });
        App.SaveSoon();
    }

    /// <summary>Nothing more is to be taken back: the user did it.</summary>
    internal void Forget(string channel, char mode, string mask)
    {
        foreach (var done in Config.TimedModes.Where(m => Names.Equals(m.Channel, channel) && m.Mode == mode && m.Mask == mask).ToList())
        {
            Forget(done);
        }
    }

    private IEnumerable<string> ConnectCommands => Config.CommandsOnConnect.Select(c => DefaultAliases.InFull(App.Settings, Commands.FillTyped(c, Server)));

    private void DoLater()
    {
        var now = App.Clock.GetUtcNow();
        TryUnavailable();
        foreach (var (channel, at) in _rejoins.Where(r => App.Clock.GetElapsedTime(r.At) >= TimeSpan.FromSeconds(3)).ToList())
        {
            _rejoins.Remove((channel, at));
            if (IsConnected && Find(channel) is { IsIn: false } kickedFrom)
            {
                // Nobody asked for it just now, so it doesn't take the user away from what is open.
                _ = App.Current == kickedFrom ? App.JoinAsync(this, channel) : JoinAsync(channel);
            }
        }

        foreach (var due in Config.TimedModes.Where(m => m.At <= now && IsConnected && Find(m.Channel) is { IsIn: true, KnowsPeople: true, IsOperator: true }
            && !(_liftedAt.TryGetValue(m, out var tried) && now - tried < TimeSpan.FromMinutes(2))).ToList())
        {
            _liftedAt[due] = now;
            _ = WatchAsync(LiftAsync(due));
        }

        if (Config.Ignored.Exists(i => IgnoredLines.Parse(i).Until <= now))
        {
            Config.Ignored = IgnoredLines.Current(Config.Ignored, now);
            App.SaveSoon();
        }
    }

    /// <summary>
    /// A line to send on connecting, as IRC has it. The commands for messages are understood as
    /// they are typed in the message box: "/msg NickServ identify me".
    /// </summary>
    internal static string ConnectLine(string text)
    {
        var (name, rest) = CommandCall.Split(text.Trim().TrimStart('/').TrimStart('^'));
        string To(string command, string target, string said) => target.Length > 0 && said.Length > 0 ? $"{command} {target} :{said}" : "";
        var (first, after) = CommandCall.Split(rest);
        return name.ToUpperInvariant() switch
        {
            "MSG" or "M" or "TELL" or "QUERY" or "Q" => To("PRIVMSG", first, after),
            "NOTICE" when !after.StartsWith(':') => To("NOTICE", first, after),
            "NS" => To("PRIVMSG", "NickServ", rest),
            "CS" => To("PRIVMSG", "ChanServ", rest),
            "MS" => To("PRIVMSG", "MemoServ", rest),
            "HS" => To("PRIVMSG", "HostServ", rest),
            "BS" => To("PRIVMSG", "BotServ", rest),
            "AS" => To("PRIVMSG", "AuthServ", rest),
            "X3" => To("PRIVMSG", "X3", rest),
            "ZNC" => To("PRIVMSG", "*status", rest),
            "CONTROLPANEL" or "CP" => To("PRIVMSG", "*controlpanel", rest),
            "BOUNCERSERV" or "SOJU" => To("PRIVMSG", "BouncerServ", rest),
            "J" => $"JOIN {rest}",
            "AWAY" when rest.Length > 0 && rest[0] != ':' => $"AWAY :{rest}",
            "RAW" or "QUOTE" => rest,
            _ => $"{name} {rest}".Trim(),
        };
    }

    internal static string OneLine(string text) => text.ReplaceLineEndings(" ").Replace("\0", "", StringComparison.Ordinal);

    private sealed class NameComparer(ChatNetwork network) : IEqualityComparer<string>
    {
        public bool Equals(string? x, string? y) => network.Rules.CaseMapping.Equals(x, y);

        /// <summary>The rules can change, so this holds for every one of them: names that any would call the same match.</summary>
        public int GetHashCode(string obj)
        {
            // The one that finds the most the same, with the brackets that another one adds.
            var hash = 0;
            foreach (var c in CaseMapping.Unicode.Fold(obj))
            {
                hash = (hash * 31) + c switch
                {
                    '[' => '{',
                    ']' => '}',
                    '\\' => '|',
                    '^' => '~',
                    _ => c,
                };
            }

            return hash;
        }
    }
}
