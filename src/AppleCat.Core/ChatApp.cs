using System.Collections.ObjectModel;
using AppleCat.Irc.Net;
using AppleCat.Irc.Session;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AppleCat.Core;

/// <summary>Things worth a sound or a notification.</summary>
public enum AlertKind
{
    Message,
    Mention,
    PrivateMessage,
    Connected,
    Disconnected,
    Failure,
}

/// <summary>Something worth a sound or a notification.</summary>
public sealed record Alert(AlertKind Kind, Conversation Conversation, ChatLine? Line, bool IsSeen);

/// <summary>A certificate that nobody vouches for, for the user to decide about.</summary>
public sealed record CertificateQuestion(ChatNetwork Network, CertificateRefusedException Certificate);

/// <summary>
/// The whole program apart from its window: networks, conversations, what is open, what is said.
/// Everything here is used from one thread, the window's.
/// </summary>
public sealed partial class ChatApp : ObservableObject, IAsyncDisposable
{
    private readonly SettingsStore? _store;
    private long? _saveAt;

    public ChatApp(
        Settings settings, SettingsStore? store, ISecretStore secrets, ISecurePromiseStore promises,
        HistoryStore history, ISpeaker speaker, TimeProvider? clock = null)
    {
        Settings = settings;
        _store = store;
        Secrets = secrets;
        Promises = promises;
        History = history;
        Clock = clock ?? TimeProvider.System;
        Wording = new Wording(() => Preferences);
        Announcer = new Announcer(this, speaker);
        foreach (var network in settings.Networks)
        {
            Networks.Add(new ChatNetwork(this, network));
        }

        _current = Networks.FirstOrDefault(n => n.IsShown)?.Server;
    }

    public static string Version { get; } = typeof(ChatApp).Assembly.GetName().Version?.ToString(3) ?? "";

    public Settings Settings { get; }

    public Preferences Preferences => Settings.Preferences;

    public ISecretStore Secrets { get; }

    public ISecurePromiseStore Promises { get; }

    public HistoryStore History { get; }

    public TimeProvider Clock { get; }

    public Wording Wording { get; }

    public Announcer Announcer { get; }

    public ObservableCollection<ChatNetwork> Networks { get; } = [];

    /// <summary>The conversation that is open. Null while no network is in use.</summary>
    [ObservableProperty]
    private Conversation? _current;

    /// <summary>The window is in front.</summary>
    [ObservableProperty]
    private bool _isActive;

    /// <summary>The user is reading further up, so nothing there may move.</summary>
    public Func<Conversation, bool> IsBeingReadAbove { get; set; } = _ => false;

    /// <summary>
    /// Whether a channel may open when joining it succeeds. Not while the user is writing: the
    /// rest of the message would go to the new channel.
    /// </summary>
    public Func<bool> MayOpen { get; set; } = () => true;

    /// <summary>Lets the window answer keys between many events.</summary>
    public Func<Task> Pause { get; set; } = () => Task.CompletedTask;

    public bool ShowsRawLines { get; private set; }

    public event Action<Alert>? Alerted;

    public event Action<ChatNetwork, WhoisEvent>? WhoisArrived;

    public event Action<ChatNetwork>? ChannelsListed;

    public event Action<ChatNetwork, RawLineEvent>? RawLine;

    public event Action<CertificateQuestion>? CertificateAsked;

    /// <summary>A command asked for a window, with what was typed after it.</summary>
    public event Action<WindowRequest, Conversation, string>? WindowAsked;

    /// <summary>A mistake in AppleCat that was got over, to log.</summary>
    public event Action<Exception>? Failed;

    /// <summary>Settings that change how lines read or look changed.</summary>
    public event Action? PreferencesChanged;

    // ---- Networks.

    public async Task StartAsync()
    {
        await History.ReadyAsync();
        if (Preferences.HistoryDays > 0)
        {
            History.ForgetBefore(Clock.GetUtcNow().AddDays(-Preferences.HistoryDays));
        }

        SaveSoon();
        foreach (var network in Networks.Where(n => n.Config.ConnectAtStart).ToList())
        {
            _ = network.ConnectAsync();
        }
    }

    /// <summary>The nick that is used already, to start others with. Empty when there is none yet.</summary>
    public string UsualNick => Networks.Select(n => n.Config.Nick).FirstOrDefault(n => n.Length > 0) ?? "";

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
        SaveSoon();
        return network;
    }

    /// <summary>Forgets a network, with its passwords. Its history stays unless that is asked for too.</summary>
    public async Task RemoveNetworkAsync(ChatNetwork network, bool forgetsHistory)
    {
        if (Current?.Network == network)
        {
            Current = Networks.FirstOrDefault(n => n != network && n.IsShown)?.Server;
        }

        Networks.Remove(network);
        Settings.Networks.Remove(network.Config);
        var id = network.Config.Id;
        foreach (var secret in new[]
        {
            Model.Secrets.Account(id), Model.Secrets.Server(id), Model.Secrets.Bouncer(id),
            Model.Secrets.Proxy(id), Model.Secrets.Certificate(id),
        }
        .Concat(network.Config.Channels.Select(c => Model.Secrets.ChannelKey(id, c.Name))))
        {
            Secrets.Keep(secret, null);
        }

        SaveSoon();
        await network.DisconnectAsync();
        await network.DisposeAsync();
        if (forgetsHistory)
        {
            History.Forget(id, null);
        }
    }

    /// <summary>A network of ours that goes through the same soju as another.</summary>
    public ChatNetwork AddBouncerNetwork(ChatNetwork bouncer, BouncerNetwork network)
    {
        var config = bouncer.Config.Copy();
        config.Id = Guid.NewGuid().ToString("N");
        config.Name = network.Name;
        config.BouncerNetwork = network.Name;
        config.Channels = [];
        config.Conversations = [];
        Secrets.Keep(Model.Secrets.Bouncer(config.Id), Secrets.Find(Model.Secrets.Bouncer(bouncer.Config.Id)));
        Secrets.Keep(Model.Secrets.Proxy(config.Id), Secrets.Find(Model.Secrets.Proxy(bouncer.Config.Id)));
        return AddNetwork(config);
    }

    public void ShowRawLines(bool shows)
    {
        ShowsRawLines = shows;
        foreach (var network in Networks)
        {
            network.ReportRawLines(shows);
        }
    }

    // ---- Moving around.

    /// <summary>Every conversation of the networks in use, in the order of the list.</summary>
    public IEnumerable<Conversation> Conversations => Networks.Where(n => n.IsShown).SelectMany(n => n.Conversations);

    /// <summary>The conversation so many places away, going round at the ends.</summary>
    public Conversation? Neighbor(int step)
    {
        var all = Conversations.ToList();
        if (all.Count == 0)
        {
            return null;
        }

        var at = Current is null ? 0 : all.IndexOf(Current);
        return all[(((at + step) % all.Count) + all.Count) % all.Count];
    }

    /// <summary>The next conversation with something unread: mentions and private messages first.</summary>
    public Conversation? NextWithActivity()
    {
        var all = Conversations.ToList();
        var at = Current is null ? 0 : all.IndexOf(Current) + 1;
        var ordered = all.Skip(at).Concat(all.Take(at)).Where(c => c != Current).ToList();
        return ordered.Find(c => c.Mentions > 0) ?? ordered.Find(c => c.Unread > 0);
    }

    /// <summary>Conversations whose name has what was typed: those that start with it first.</summary>
    public IReadOnlyList<Conversation> Search(string text)
    {
        text = text.Trim();
        static string Bare(Conversation c) => c.Kind == ConversationKind.Server ? c.Network.Title : c.Name.TrimStart('#', '&', '+', '!');
        return [.. Conversations
            .Where(c => Bare(c).Contains(text.TrimStart('#'), StringComparison.CurrentCultureIgnoreCase))
            .OrderBy(c => Bare(c).StartsWith(text.TrimStart('#'), StringComparison.CurrentCultureIgnoreCase) ? 0 : 1)];
    }

    /// <summary>
    /// Opens the conversation that a found message is in, with everything from there on, and gives
    /// the message. Null when the conversation or the message is gone.
    /// </summary>
    public async Task<ChatLine?> OpenAsync(FoundLine found)
    {
        if (Networks.FirstOrDefault(n => n.Config.Id == found.NetworkId) is not { } network)
        {
            return null;
        }

        var where = network.Find(found.Conversation);
        if (where is null)
        {
            if (network.Rules.IsChannel(found.Conversation))
            {
                return null;
            }

            where = network.OpenChat(found.Conversation);
        }

        await where.Loading;
        ChatLine? Look() => found.Line.MessageId is { } id ? where.Find(id)
            : where.Lines.FirstOrDefault(l => l.IsChat && l.Time.ToUnixTimeMilliseconds() == found.Line.Time.ToUnixTimeMilliseconds()
                && l.Sender == found.Line.Sender && l.Text == found.Line.Text);
        var line = Look();
        while (line is null && !where.HasAllStored)
        {
            await network.LoadStoredAsync(where);
            line = Look();
        }

        Current = where;
        return line;
    }

    public bool IsReading(Conversation conversation) => IsActive && Current == conversation;

    internal void JoinedChannel(Conversation conversation)
    {
        // Only one the user just asked for, not all of them after connecting.
        if (_joining is { } wanted && wanted.Network == conversation.Network && wanted.Network.Names.Equals(wanted.Channel, conversation.Name))
        {
            _joining = null;
            if (MayOpen())
            {
                Current = conversation;
            }
            else
            {
                Announcer.Personal($"Joined {conversation.Name}");
            }
        }
    }

    private (ChatNetwork Network, string Channel)? _joining;

    /// <summary>Joins a channel, and opens it when we are in.</summary>
    public async Task JoinAsync(ChatNetwork network, string channel, string? key = null)
    {
        if (channel.Length > 0 && !network.Rules.IsChannel(channel))
        {
            channel = "#" + channel;
        }

        if (network.Find(channel) is { IsIn: true } known)
        {
            Current = known;
            return;
        }

        _joining = (network, channel);
        await network.JoinAsync(channel, key);
    }

    /// <summary>Connects to a network, and joins a channel there, which opens when we are in.</summary>
    public Task ConnectToJoinAsync(ChatNetwork network, string channel, string? key = null)
    {
        _joining = (network, channel);
        network.AlwaysJoin(channel, key);
        return network.ConnectAsync();
    }

    internal void Closing(Conversation conversation)
    {
        if (Current == conversation)
        {
            var all = Conversations.ToList();
            var at = all.IndexOf(conversation);
            Current = at + 1 < all.Count && all[at + 1].Network == conversation.Network ? all[at + 1] : all[Math.Max(0, at - 1)];
        }
    }

    partial void OnCurrentChanged(Conversation? oldValue, Conversation? newValue)
    {
        if (newValue is not null)
        {
            newValue.Network.IsShown = true;
        }

        oldValue?.ForgetFirstUnread();
        Announcer.Forget(newValue);
        if (IsActive)
        {
            newValue?.MarkAllRead();
        }
    }

    partial void OnIsActiveChanged(bool value)
    {
        if (value)
        {
            Announcer.Forget(Current);
            Current?.MarkAllRead();
        }
        else
        {
            Current?.ForgetFirstUnread();
        }
    }

    // ---- What happened.

    internal void Arrived(Conversation where, ChatLine line)
    {
        Announcer.Message(where, line);
        var kind = line.IsMention ? AlertKind.Mention
            : where.Kind == ConversationKind.Chat ? AlertKind.PrivateMessage : AlertKind.Message;
        if (where.Kind != ConversationKind.Server)
        {
            Alert(kind, where, line);
        }
    }

    internal void Alert(AlertKind kind, Conversation where, ChatLine? line)
    {
        if (where.Notices != NoticeLevel.Nothing)
        {
            Alerted?.Invoke(new Alert(kind, where, line, IsReading(where)));
        }
    }

    internal void Trim(Conversation conversation)
    {
        if (conversation.Lines.Count > Conversation.MostLines && !IsBeingReadAbove(conversation))
        {
            conversation.Trim();
        }
    }

    internal void TellRaw(ChatNetwork network, RawLineEvent line) => RawLine?.Invoke(network, line);

    internal void TellWhois(ChatNetwork network, WhoisEvent whois) => WhoisArrived?.Invoke(network, whois);

    internal void TellListed(ChatNetwork network) => ChannelsListed?.Invoke(network);

    internal void AskAboutCertificate(ChatNetwork network, CertificateRefusedException certificate) =>
        CertificateAsked?.Invoke(new CertificateQuestion(network, certificate));

    internal void AskWindow(WindowRequest request, Conversation conversation, string text) => WindowAsked?.Invoke(request, conversation, text);

    internal void Report(Exception e) => Failed?.Invoke(e);

    // ---- Saving, and time.

    /// <summary>Call once a second or so.</summary>
    public void Tick()
    {
        foreach (var network in Networks)
        {
            network.Tick();
        }

        Announcer.Tick();
        if (_saveAt is { } at && Clock.GetElapsedTime(at) > TimeSpan.FromSeconds(2))
        {
            SaveNow();
        }
    }

    /// <summary>Saves the settings in a moment, together with whatever else changes until then.</summary>
    public void SaveSoon() => _saveAt ??= Clock.GetTimestamp();

    public void SaveNow()
    {
        _saveAt = null;
        try
        {
            _store?.Save(Settings);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Report(e);
            Announcer.Problem("Settings couldn't be saved: " + e.Message);
        }
    }

    /// <summary>Uses changed preferences everywhere.</summary>
    public void ApplyPreferences()
    {
        foreach (var line in Networks.SelectMany(n => n.Conversations).SelectMany(c => c.Lines))
        {
            line.Changed();
        }

        PreferencesChanged?.Invoke();
        SaveSoon();
    }

    /// <summary>Leaves every network and saves everything.</summary>
    public async ValueTask DisposeAsync()
    {
        SaveNow();
        await Task.WhenAll(Networks.Select(n => n.DisconnectAsync()));
        foreach (var network in Networks)
        {
            await network.DisposeAsync();
        }

        SaveNow();
        await History.DisposeAsync();
    }
}
