using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using AppleCat.Irc;
using AppleCat.Irc.Net;
using AppleCat.Irc.Protocol;
using AppleCat.Irc.Session;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AppleCat.Core;

/// <summary>
/// One network: its connection, its conversations and what happens in them. Used from one thread
/// only, which for the window is its own.
/// </summary>
public sealed partial class ChatNetwork : ObservableObject, IAsyncDisposable
{
    private const int HistoryPage = 100;

    private IrcNetwork? _irc;
    private Task _pump = Task.CompletedTask;
    private ImmutableSortedSet<string> _capabilities = [];
    private bool _isDisposed;
    private bool _wantsWhoisWindow;

    /// <summary>The newest message we had before connecting. In a new chat, what came later wasn't read.</summary>
    private DateTimeOffset? _seenBefore;

    /// <summary>Channels being left, whose last messages aren't wanted any more.</summary>
    private readonly HashSet<string> _closing;

    internal ChatNetwork(ChatApp app, NetworkConfig config)
    {
        App = app;
        Config = config;
        _nick = config.Nick;
        _isShown = config.ConnectAtStart;
        Names = new NameComparer(this);
        _closing = new HashSet<string>(Names);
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

    public ServerRules Rules { get; private set; } = ServerRules.Default;

    /// <summary>The conversation that stands for the network itself. Always the first.</summary>
    public Conversation Server { get; }

    public ObservableCollection<Conversation> Conversations { get; } = [];

    [ObservableProperty]
    private ConnectionState _state;

    [ObservableProperty]
    private string _nick;

    [ObservableProperty]
    private bool _isAway;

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

    public bool IsConnected => State == ConnectionState.Connected;

    /// <summary>The networks a soju looks after, when we are connected to soju itself.</summary>
    public Dictionary<string, BouncerNetwork> BouncerNetworks { get; } = [];

    /// <summary>The network's channels, from the last time they were listed.</summary>
    public List<ListedChannelEvent> Channels { get; } = [];

    /// <summary>The channel we were last invited to.</summary>
    public string? LastInvitation { get; private set; }

    /// <summary>Friends who are online.</summary>
    public ObservableCollection<string> OnlineFriends { get; } = [];

    public bool Can(string capability) => IsConnected && _capabilities.Contains(capability);

    public bool CanReact => Can("message-tags") && Rules.AllowsTag("+draft/react");

    public bool CanDelete => Can("draft/message-redaction");

    private bool HasServerHistory => Can("draft/chathistory");

    // ---- Connecting.

    public async Task ConnectAsync()
    {
        if (_isDisposed)
        {
            return;
        }

        IsShown = true;
        try
        {
            if (_irc is null)
            {
                var seen = _seenBefore = await App.History.NewestAsync(Config.Id);
                if (_irc is not null || _isDisposed)
                {
                    return;
                }

                _irc = new IrcNetwork(BuildSettings(seen), App.Promises) { ReportsRawLines = App.ShowsRawLines };
                _pump = PumpAsync(_irc);
            }
            else
            {
                _irc.UpdateSettings(BuildSettings(null));
            }

            _irc.WatchFor(Config.Friends);
            _irc.Connect();
        }
        catch (Exception e) when (e is CryptographicException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            Trouble($"Can't connect: {e.Message}");
        }
    }

    public Task DisconnectAsync(string? message = null) =>
        _irc?.DisconnectAsync(OneLine(message ?? App.Preferences.QuitMessage)) ?? Task.CompletedTask;

    public void CheckNow() => _irc?.CheckNow();

    internal void ReportRawLines(bool reports)
    {
        if (_irc is not null)
        {
            _irc.ReportsRawLines = reports;
        }
    }

    /// <summary>Takes changed settings. The connection uses them from its next start.</summary>
    public void Reconfigure(NetworkConfig config)
    {
        // What happened while it was being edited stays.
        config.Conversations = Config.Conversations;
        config.AcceptedCertificates = config.Host == Config.Host ? Config.AcceptedCertificates : [];
        Config = config;
        if (!IsConnected)
        {
            Nick = config.Nick;
        }

        OnPropertyChanged(nameof(Title));
        Server.StateChanged();
        try
        {
            _irc?.UpdateSettings(BuildSettings(null));
        }
        catch (Exception e) when (e is CryptographicException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            Trouble(e.Message);
        }

        _irc?.WatchFor(config.Friends);
        App.SaveSoon();
    }

    /// <summary>Trusts a certificate from now on, and connects.</summary>
    public Task AcceptCertificateAsync(string fingerprint)
    {
        Config.AcceptedCertificates = [fingerprint];
        App.SaveSoon();
        return ConnectAsync();
    }

    public async ValueTask DisposeAsync()
    {
        _isDisposed = true;
        if (_irc is { } irc)
        {
            await irc.DisposeAsync();
            await _pump;
        }
    }

    internal NetworkSettings BuildSettings(DateTimeOffset? seenUpTo)
    {
        var c = Config;
        string? Secret(string name) => App.Secrets.Find(name);
        string? Text(string text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

        X509Certificate2? certificate = null;
        if (c.Login == LoginKind.Certificate && c.Bouncer == BouncerKind.None)
        {
            var password = Secret(Model.Secrets.Certificate(c.Id));
            certificate = c.CertificateFile.EndsWith(".pem", StringComparison.OrdinalIgnoreCase)
                ? FromPem(c.CertificateFile, password)
                : X509CertificateLoader.LoadPkcs12FromFile(c.CertificateFile, password);
        }

        return new NetworkSettings
        {
            Host = c.Host.Trim(),
            Port = c.Port,
            UseTls = c.UseTls,
            Nick = c.Nick.Trim(),
            OtherNicks = [.. c.OtherNicks],
            UserName = Text(c.UserName),
            RealName = Text(c.RealName),
            ServerPassword = Secret(Model.Secrets.Server(c.Id)),
            Login = c.Login == LoginKind.None ? null : new LoginDetails
            {
                Account = Text(c.Account) ?? c.Nick.Trim(),
                Password = c.Login == LoginKind.Password ? Secret(Model.Secrets.Account(c.Id)) : null,
                UseClientCertificate = c.Login == LoginKind.Certificate,
                Device = Text(c.Device),
            },
            Bouncer = c.Bouncer == BouncerKind.None ? null : new BouncerLogin
            {
                Kind = c.Bouncer,
                User = c.BouncerUser.Trim(),
                Password = Secret(Model.Secrets.Bouncer(c.Id)) ?? "",
                Network = Text(c.BouncerNetwork),
                Device = Text(c.Device),
            },
            SeenUpTo = seenUpTo,
            ClientCertificate = certificate,
            AcceptedCertificates = [.. c.AcceptedCertificates],
            Channels = [.. c.Channels.Select(ch => new ChannelToJoin(ch.Name, ch.HasKey ? Secret(Model.Secrets.ChannelKey(c.Id, ch.Name)) : null))],
            CommandsOnConnect = [.. c.CommandsOnConnect.Select(l => l.TrimStart('/')).Where(l => l.Length > 0)],
            Proxy = !c.UseProxy ? null : new ProxySettings
            {
                Kind = c.ProxyKind,
                Host = c.ProxyHost.Trim(),
                Port = c.ProxyPort,
                UserName = Text(c.ProxyUser),
                Password = Secret(Model.Secrets.Proxy(c.Id)),
            },
            FallbackEncoding = Encoding(c.OldEncoding),
            VersionReply = App.Preferences.AnswersVersion ? "AppleCat " + ChatApp.Version : null,
        };

        static X509Certificate2 FromPem(string file, string? password)
        {
            using var pem = string.IsNullOrEmpty(password)
                ? X509Certificate2.CreateFromPemFile(file)
                : X509Certificate2.CreateFromEncryptedPemFile(file, password);

            // Windows can only use the key for a connection after this.
            return X509CertificateLoader.LoadPkcs12(pem.Export(X509ContentType.Pkcs12), null);
        }

        static Encoding Encoding(string name)
        {
            if (name.Length > 0)
            {
                try
                {
                    System.Text.Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                    return System.Text.Encoding.GetEncoding(name);
                }
                catch (ArgumentException)
                {
                    // Not one this computer knows.
                }
            }

            return Irc.Text.TextEncodings.Western;
        }
    }

    // ---- Conversations.

    public Conversation? Find(string name) =>
        Conversations.FirstOrDefault(c => c.Kind != ConversationKind.Server && Names.Equals(c.Name, name));

    /// <summary>Opens a chat with someone, or gives the one that is open.</summary>
    public Conversation OpenChat(string nick)
    {
        var chat = Open(nick, ConversationKind.Chat);
        if (!chat.Remember().IsOpenChat)
        {
            chat.Remember().IsOpenChat = true;
            App.SaveSoon();
        }

        return chat;
    }

    /// <summary>Closes a conversation: a chat is put away, and a channel is left.</summary>
    public async Task CloseAsync(Conversation conversation, string reason = "")
    {
        if (conversation.Kind == ConversationKind.Server)
        {
            return;
        }

        if (conversation is { Kind: ConversationKind.Channel, IsIn: true } && IsConnected)
        {
            _closing.Add(conversation.Name);
            await SendAsync(irc => irc.PartAsync(conversation.Name, OneLine(reason)));
        }

        ForgetChannel(conversation.Name);
        if (conversation.Config is { } config)
        {
            config.IsOpenChat = false;
        }

        App.Closing(conversation);
        Conversations.Remove(conversation);
        App.SaveSoon();
    }

    internal Conversation Open(string name, ConversationKind kind)
    {
        if (Find(name) is { } known)
        {
            return known;
        }

        var made = new Conversation(this, name, kind) { IsIn = kind == ConversationKind.Chat && IsConnected };
        if (kind == ConversationKind.Chat)
        {
            made.IsOnline = OnlineFriends.Contains(name, Names) ? true : null;
        }

        // The network, then channels, then chats, each in the order of the alphabet.
        var index = 1;
        while (index < Conversations.Count && Order(Conversations[index]).CompareTo(Order(made)) < 0)
        {
            index++;
        }

        Conversations.Insert(index, made);
        made.Loading = LoadStoredAsync(made);
        return made;

        static (ConversationKind, string) Order(Conversation c) => (c.Kind, c.Name.TrimStart('#', '&', '+', '!').ToUpperInvariant());
    }

    private string Key(Conversation conversation) => Key(conversation.Name);

    /// <summary>The name a conversation's messages are kept under in the history file.</summary>
    public string HistoryKey(string conversation) => Key(conversation);

    internal string Key(string conversation) => Rules.CaseMapping.Fold(conversation);

    // ---- History.

    internal async Task LoadStoredAsync(Conversation conversation) => await ShowStoredAsync(conversation, 200);

    private async Task<int> ShowStoredAsync(Conversation conversation, int limit)
    {
        var stored = await App.History.LatestAsync(Config.Id, Key(conversation), limit, conversation.OldestStored);
        if (stored.Length < limit)
        {
            conversation.HasAllStored = true;
        }

        if (stored.IsEmpty)
        {
            return 0;
        }

        conversation.OldestStored = stored[0];
        var added = 0;
        foreach (var line in stored)
        {
            var shown = new ChatLine(App.Wording)
            {
                Time = line.Time,
                Kind = line.Kind,
                Sender = line.Sender,
                Text = line.Text,
                MessageId = line.MessageId,
                ReplyTo = line.ReplyTo,
                IsOwn = line.IsOwn,
                IsMention = line.IsMention,
                OnlyFor = line.OnlyFor,
                IsHistory = true,
            };
            if (line.IsDeleted)
            {
                shown.Delete();
            }

            added += conversation.Add(shown) ? 1 : 0;
        }

        return added;
    }

    /// <summary>Gets older messages, from the history file and then from the server. Returns how many came.</summary>
    public async Task<int> LoadOlderAsync(Conversation conversation)
    {
        await conversation.Loading;
        while (!conversation.HasAllStored)
        {
            if (await ShowStoredAsync(conversation, 200) is > 0 and var count)
            {
                return count;
            }
        }

        if (!IsConnected || !HasServerHistory || conversation.HasAllFromServer || conversation.Kind == ConversationKind.Server || _irc is not { } irc)
        {
            return 0;
        }

        var oldest = conversation.Lines.FirstOrDefault(l => l.IsChat);
        var point = oldest is null ? null : new HistoryPoint(oldest.Time, oldest.MessageId);
        var added = 0;
        while (added == 0)
        {
            var page = await irc.GetHistoryAsync(
                conversation.Name, point is null ? HistoryRange.Latest : HistoryRange.Before, point, HistoryPage);
            added = ShowPage(conversation, page);
            if (page.IsEnd || page.Events.IsEmpty)
            {
                conversation.HasAllFromServer = true;
                break;
            }

            point = PointOf(page.Events[0]);
        }

        return added;
    }

    /// <summary>Gets what was said while we were away, from where we left off.</summary>
    private async Task CatchUpAsync(Conversation conversation, DateTimeOffset arrivedAt)
    {
        if (!HasServerHistory || _irc is not { } irc)
        {
            return;
        }

        try
        {
            await conversation.Loading;
            var point = conversation.NewestBefore(arrivedAt);
            if (point is null)
            {
                ShowPage(conversation, await irc.GetHistoryAsync(conversation.Name, limit: HistoryPage));
                return;
            }

            for (var i = 0; i < 10; i++)
            {
                var page = await irc.GetHistoryAsync(conversation.Name, HistoryRange.After, point, HistoryPage);
                ShowPage(conversation, page);
                if (page.IsEnd || page.Events.IsEmpty)
                {
                    return;
                }

                point = PointOf(page.Events[^1]);
            }

            // Away for so long that the newest matter more than everything in between.
            ShowPage(conversation, await irc.GetHistoryAsync(conversation.Name, limit: HistoryPage));
        }
        catch (Exception e) when (e is RequestFailedException or NotConnectedException or ObjectDisposedException)
        {
            // There will be another chance after the next connection.
        }
    }

    /// <summary>Opens the private chats that people wrote in while we were away.</summary>
    private async Task FindMissedChatsAsync(DateTimeOffset arrivedAt)
    {
        if (!HasServerHistory || _irc is not { } irc)
        {
            return;
        }

        var chats = Conversations.Where(c => c.Kind == ConversationKind.Chat).ToList();
        try
        {
            var since = await App.History.NewestAsync(Config.Id) ?? arrivedAt.AddDays(-7);
            _seenBefore = since;
            foreach (var found in await irc.GetConversationsAsync(since, arrivedAt.AddMinutes(1)))
            {
                if (!Rules.IsChannel(found.Conversation) && !Names.Equals(found.Conversation, Nick) && Find(found.Conversation) is null)
                {
                    chats.Add(OpenChat(found.Conversation));
                }
            }
        }
        catch (Exception e) when (e is RequestFailedException or NotConnectedException or ObjectDisposedException)
        {
            // Not every server can say. The chats that are open are still brought up to date.
        }

        foreach (var chat in chats)
        {
            await CatchUpAsync(chat, arrivedAt);
        }
    }

    private int ShowPage(Conversation conversation, HistoryPage page)
    {
        var before = conversation.Lines.Count(l => l.IsChat);
        foreach (var happened in page.Events)
        {
            Handle(happened);
        }

        return conversation.Lines.Count(l => l.IsChat) - before;
    }

    private static HistoryPoint PointOf(IrcEvent happened) => new(happened.Time, (happened as MessageEvent)?.MessageId);

    // ---- Doing things.

    /// <summary>Does something that needs the connection, and says so when there is none.</summary>
    internal Task<bool> SendAsync(Func<IrcNetwork, Task> action)
    {
        if (_irc is { } irc)
        {
            return TryAsync(() => action(irc));
        }

        App.Announcer.Answer("Not connected");
        return Task.FromResult(false);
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
            App.Announcer.Answer("Not connected");
        }
        catch (ObjectDisposedException)
        {
            // Closing.
        }
        catch (Exception e) when (e is ArgumentException or FormatException)
        {
            App.Announcer.Answer(e.Message);
        }
        catch (RequestFailedException e)
        {
            App.Announcer.Answer(e.Message.Length > 0 ? e.Message : "The server didn't answer");
        }

        return false;
    }

    public Task<bool> SayAsync(Conversation conversation, string text, MessageKind kind = MessageKind.Message, string? replyTo = null) =>
        SendAsync(irc => irc.SayAsync(conversation.Name, text, kind, replyTo));

    public Task<bool> SendAsync(string command, params string[] parameters) =>
        SendAsync(irc => irc.SendAsync(new IrcMessage(command, parameters)));

    public Task<bool> JoinAsync(string channel, string? key = null)
    {
        if (!string.IsNullOrEmpty(key))
        {
            App.Secrets.Keep(Model.Secrets.ChannelKey(Config.Id, channel), key);
        }

        return SendAsync(irc => irc.JoinAsync(channel, string.IsNullOrEmpty(key) ? null : key));
    }

    public Task<bool> WhoisAsync(string nick)
    {
        _wantsWhoisWindow = true;
        return SendAsync("WHOIS", nick);
    }

    public Task<bool> ListChannelsAsync()
    {
        Channels.Clear();
        return SendAsync("LIST");
    }

    public Task<bool> ReactAsync(Conversation conversation, ChatLine line, string reaction)
    {
        if (line.MessageId is not { } id || !CanReact)
        {
            App.Announcer.Answer("This server has no reactions");
            return Task.FromResult(false);
        }

        var has = line.Reactions.Any(r => r.Text == reaction && r.Nicks.Contains(Nick, Names));
        return SendAsync(irc => irc.ReactAsync(conversation.Name, id, reaction, !has));
    }

    public Task<bool> DeleteAsync(Conversation conversation, ChatLine line) =>
        line.MessageId is { } id && CanDelete
            ? SendAsync(irc => irc.RedactAsync(conversation.Name, id))
            : Task.FromResult(false);

    /// <summary>Tells others that the user is typing, unless they turned that off.</summary>
    public async Task TypingAsync(Conversation conversation, TypingState state)
    {
        if (!App.Preferences.SendsTyping || conversation.Kind == ConversationKind.Server || !IsConnected || _irc is null)
        {
            return;
        }

        try
        {
            await _irc.SetTypingAsync(conversation.Name, state);
        }
        catch (Exception e) when (e is NotConnectedException or ObjectDisposedException)
        {
            // Nobody to tell.
        }
    }

    internal void TellRead(Conversation conversation, DateTimeOffset time)
    {
        if (conversation.Kind != ConversationKind.Server && Can("draft/read-marker") && _irc is { } irc)
        {
            _ = SendAsync(i => i.MarkReadAsync(conversation.Name, time));
        }
    }

    public Task<bool> CancelSendingAsync() => SendAsync(async irc =>
        App.Announcer.Answer(await irc.CancelQueuedMessagesAsync() is > 0 and var count
            ? $"{Wording.Count(count, "message", "messages")} not sent" : "Nothing was waiting"));

    // ---- Friends and ignoring.

    public void SetFriend(string nick, bool isFriend)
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

        _irc?.WatchFor(Config.Friends);
        App.SaveSoon();
    }

    public void SetIgnored(string mask, bool isIgnored)
    {
        Config.Ignored.RemoveAll(m => m.Equals(mask, StringComparison.OrdinalIgnoreCase));
        if (isIgnored)
        {
            Config.Ignored.Add(mask);
        }

        App.SaveSoon();
    }

    public bool IsIgnored(IrcSource who)
    {
        var full = $"{who.Name}!{who.User ?? "*"}@{who.Host ?? "*"}";
        return Config.Ignored.Any(mask => mask.AsSpan().ContainsAny('!', '@')
            ? IrcMask.IsMatch(mask, full, Rules.CaseMapping)
            : IrcMask.IsMatch(mask, who.Name, Rules.CaseMapping));
    }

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

    internal ChatLine NewLine(LineKind kind, string text, DateTimeOffset time, bool isHistory = false) =>
        new(App.Wording) { Kind = kind, Text = text, Time = time, IsHistory = isHistory };

    /// <summary>Adds a line that nobody said, and returns it.</summary>
    internal ChatLine Tell(Conversation where, LineKind kind, string text, IrcEvent? about = null)
    {
        var line = NewLine(kind, text, about?.Time ?? App.Clock.GetUtcNow(), about?.IsHistory ?? false);
        where.Add(line);
        App.Trim(where);
        return line;
    }

    private void Trouble(string text)
    {
        Tell(Server, LineKind.Error, text);
        App.Announcer.Connection(this, text);
    }

    internal void Handle(IrcEvent happened)
    {
        switch (happened)
        {
            case RawLineEvent raw:
                App.TellRaw(this, raw);
                break;
            case MessageEvent e:
                Message(e);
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
                _capabilities = e.Enabled;
                break;
            case ServerRulesChangedEvent e:
                Rules = e.Rules;
                break;
            case OwnAccountChangedEvent e:
                Account = e.Account;
                break;
            case LoginFailedEvent e:
                Tell(Server, LineKind.Error, Wording.LoginFailed(e), e);
                break;
            case NickRefusedEvent e:
                NickRefused(e);
                break;
            case LagEvent e:
                Lag = e.Lag;
                break;
            case JoinedEvent e:
                Joined(e);
                break;
            case PartedEvent e:
                Left(e.Channel, e.User.Nick, Wording.Parted(e), e, e.IsSelf);
                break;
            case KickedEvent e:
                Left(e.Channel, e.Nick, Wording.Kicked(e), e, e.IsSelf);
                break;
            case QuitEvent e:
                Quit(e);
                break;
            case NickChangedEvent e:
                NickChanged(e);
                break;
            case MembersEvent e:
                Find(e.Channel)?.SetPeople(e.Members);
                break;
            case UserChangedEvent e:
                UserChanged(e);
                break;
            case ChannelModeChangedEvent e:
                ModeChanged(e);
                break;
            case ChannelModesEvent e:
                Tell(Find(e.Channel) ?? Server, LineKind.Channel, "Modes: " + (e.Modes.IsEmpty ? "none" : string.Join(' ',
                    e.Modes.Select(m => $"+{m.Mode}{(m.Value is null ? "" : " " + m.Value)}"))), e);
                break;
            case TopicEvent e:
                Topic(e);
                break;
            case TopicSetByEvent { IsHistory: false } e:
                Tell(Find(e.Channel) ?? Server, LineKind.Channel,
                    $"Topic set by {IrcSource.Parse(e.By).Name}{(e.SetAt is { } at ? ", " + Wording.Moment(at) : "")}", e);
                break;
            case ChannelRenamedEvent e:
                Renamed(e);
                break;
            case TypingEvent e when !IsIgnored(e.Sender):
                if (Find(e.Conversation) is { } typedIn && typedIn.SetTyping(e.Sender.Name, e.State))
                {
                    App.Announcer.Typing(typedIn, e.Sender.Name);
                }

                break;
            case ReactionEvent e when !IsIgnored(e.Sender):
                Reacted(e);
                break;
            case RedactedEvent e:
                if (Find(e.Conversation) is { } within)
                {
                    within.Find(e.MessageId)?.Delete();
                    App.History.Delete(Config.Id, Key(within), e.MessageId);
                }

                break;
            case ReadMarkerEvent { ReadUpTo: { } upTo } e:
                Find(e.Conversation)?.ReadUpTo(upTo);
                break;
            case PresenceEvent e:
                Presence(e);
                break;
            case OwnAwayChangedEvent e:
                IsAway = e.IsAway;
                App.Announcer.Answer(e.IsAway ? "You are away" : "You are back");
                break;
            case AwayReplyEvent e:
                Tell(Find(e.Nick) ?? Server, LineKind.Info, $"{e.Nick} is away: {Irc.Text.FormattedText.Strip(e.Reason)}", e);
                break;
            case InvitedEvent e:
                Invited(e);
                break;
            case WhoisEvent e:
                foreach (var text in Wording.Whois(e))
                {
                    Tell(Server, LineKind.Info, text, e);
                }

                if (_wantsWhoisWindow)
                {
                    _wantsWhoisWindow = false;
                    App.TellWhois(this, e);
                }

                break;
            case ListedChannelEvent e:
                Channels.Add(e);
                break;
            case ListEndedEvent:
                App.TellListed(this);
                break;
            case MessageOfTheDayEvent e:
                foreach (var text in e.Lines)
                {
                    Tell(Server, LineKind.Info, text, e);
                }

                break;
            case JoinFailedEvent e:
                Tell(Find(e.Channel) ?? Server, LineKind.Error, $"Couldn't join {e.Channel}: {e.Detail}", e);
                App.Announcer.Problem($"Couldn't join {e.Channel}: {e.Detail}");
                break;
            case CtcpRequestEvent { IsHistory: false } e:
                Tell(Server, LineKind.Info, $"{e.Sender.Name} asked AppleCat for {e.Command}", e);
                break;
            case CtcpReplyEvent { IsHistory: false } e:
                var answer = Tell(Here(), LineKind.Info, $"{e.Sender.Name} answered {e.Command}: {e.Argument}", e);
                App.Announcer.Answer(answer.PlainText);
                break;
            case ServerReplyEvent e:
                ServerSaid(e);
                break;
            case AccountCreatedEvent e:
                Tell(Server, LineKind.Info, e.NeedsVerification
                    ? $"Account {e.Account} needs the code that was sent to you: {e.Text}" : $"Account {e.Account} was made", e);
                break;
            case AlwaysOnEvent e:
                Tell(Server, LineKind.Info, $"Staying connected without AppleCat is {(e.IsInEffect ? "on" : "off")}, set to {e.Setting}", e);
                break;
            case BouncerNetworkEvent e:
                BouncerNetwork(e);
                break;
            case LineSkippedEvent e:
                Tell(Server, LineKind.Error, $"AppleCat couldn't handle a {e.Command} from the server: {e.Detail}", e);
                break;
        }
    }

    /// <summary>The open conversation if it is on this network, and the network itself if not.</summary>
    private Conversation Here() => App.Current is { } current && current.Network == this ? current : Server;

    private void Message(MessageEvent e)
    {
        if (!e.IsOwn && IsIgnored(e.Sender))
        {
            return;
        }

        Conversation where;
        if (e.Conversation is null)
        {
            where = Server;
        }
        else if (Find(e.Conversation) is { } known)
        {
            where = known;
        }
        else if (_closing.Contains(e.Conversation))
        {
            return;
        }
        else if (Rules.IsChannel(e.Conversation))
        {
            where = Open(e.Conversation, ConversationKind.Channel);
        }
        else if (e.Kind == MessageKind.Notice)
        {
            // Services and bots. They would only clutter the list.
            where = e.IsHistory || e.IsOwn ? Server : Here();
        }
        else
        {
            where = OpenChat(e.Conversation);
        }

        if (!e.IsOwn)
        {
            where.StopTyping(e.Sender.Name);
        }

        var text = e.IsOwn ? HideSecret(e.Conversation ?? "", e.Text) : e.Text;
        if (e.SendId is { } sendId && where.FindSent(sendId) is { } waiting)
        {
            where.Confirm(waiting, e.Time, e.MessageId);
            Keep(where, waiting);
            App.Announcer.Own(where, waiting);
            return;
        }

        var kind = e.Kind switch
        {
            MessageKind.Action => LineKind.Action,
            MessageKind.Notice => LineKind.Notice,
            _ => LineKind.Message,
        };
        var line = new ChatLine(App.Wording)
        {
            Time = e.Time,
            Kind = kind,
            Sender = e.Sender.Name,
            Text = text,
            MessageId = e.MessageId,
            ReplyTo = e.ReplyTo,
            IsOwn = e.IsOwn,
            IsHistory = e.IsHistory,
            IsMention = !e.IsOwn && where.Kind != ConversationKind.Server && Mentions.IsIn(e.Text, Nick, App.Preferences.MentionWords, Rules.CaseMapping),
            OnlyFor = e.OnlyFor,
            IsPrivateInChannel = e.IsPrivateInChannel,
            IsFromBot = e.IsFromBot,
        };
        if (!where.Add(line))
        {
            return;
        }

        Keep(where, line);
        if (!line.IsOwn && where.Kind != ConversationKind.Server && !App.IsReading(where)
            && (!e.IsHistory || e.Time > (where.Config?.ReadUpTo ?? (where.Kind == ConversationKind.Chat ? _seenBefore : null))))
        {
            where.CountUnread(line);
        }
        else if (App.IsReading(where) && !e.IsHistory)
        {
            where.MarkAllRead();
        }

        if (!e.IsHistory && !e.IsOwn)
        {
            App.Arrived(where, line);
        }

        App.Trim(where);
    }

    private void Keep(Conversation where, ChatLine line)
    {
        if (!App.Preferences.KeepsHistory || where.Kind == ConversationKind.Server || !line.IsChat)
        {
            return;
        }

        App.History.Add(Config.Id, Key(where), new StoredLine(
            line.Time, line.Kind, line.Sender, line.Text, line.MessageId, line.ReplyTo, line.IsOwn, line.IsMention, line.OnlyFor));
    }

    private void Queued(MessageQueuedEvent e)
    {
        // A message to a channel's operators belongs in the channel.
        var name = e.Conversation;
        var onlyFor = "";
        if (name.Length > 1 && Rules.StatusMessageSymbols.Contains(name[0], StringComparison.Ordinal) && Rules.IsChannel(name[1..]))
        {
            (onlyFor, name) = (name[..1], name[1..]);
        }

        var where = Find(name) ?? (Rules.IsChannel(name) || e.Kind == MessageKind.Notice || IsService(name) ? Here() : OpenChat(name));
        var line = new ChatLine(App.Wording)
        {
            Time = e.Time,
            Kind = e.Kind switch
            {
                MessageKind.Action => LineKind.Action,
                MessageKind.Notice => LineKind.Notice,
                _ => LineKind.Message,
            },
            Sender = Nick,
            Text = HideSecret(name, e.Text),
            IsOwn = true,
            SendId = e.SendId,
            OnlyFor = onlyFor,
        };
        line.SetSendState(SendState.Sending);
        where.Add(line);
        App.Trim(where);
    }

    private void Failed(SendFailedEvent e)
    {
        var line = Conversations.Select(c => c.FindSent(e.SendId)).FirstOrDefault(l => l is not null);
        var state = e.MayHaveArrived ? SendState.Unknown : SendState.Failed;
        line?.SetSendState(state, e.Detail);
        App.Announcer.Problem(line?.Spoken ?? $"Not sent to {e.Target}: {e.Detail}");
        App.Alert(AlertKind.Failure, Find(e.Target) ?? Server, line);
    }

    private void StateChanged(ConnectionState state)
    {
        State = state;
        OnPropertyChanged(nameof(IsConnected));
        if (state == ConnectionState.Connected)
        {
            Tell(Server, LineKind.Info, "Connected");
        }
        else
        {
            Lag = null;
            Account = null;
            IsAway = false;
        }

        foreach (var conversation in Conversations)
        {
            if (state != ConnectionState.Connected)
            {
                conversation.StopTyping(null);
                conversation.IsOnline = null;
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
            _closing.Clear();
            OnlineFriends.Clear();
            BouncerNetworks.Clear();
        }

        Server.StateChanged();
    }

    private void Disconnected(DisconnectedEvent e)
    {
        var text = Wording.Disconnected(e);
        var wasIn = false;
        foreach (var conversation in Conversations)
        {
            conversation.ForgetReplayed();
            wasIn |= conversation is { Kind: ConversationKind.Channel, IsIn: true };
            if (conversation.IsIn && conversation.Kind != ConversationKind.Server)
            {
                Tell(conversation, LineKind.Info, text);
            }
        }

        Tell(Server, e.Reason == DisconnectReason.Requested ? LineKind.Info : LineKind.Error, text);
        App.Announcer.Connection(this, text);
        if (e.Reason != DisconnectReason.Requested)
        {
            App.Alert(AlertKind.Disconnected, Server, null);
        }

        if (e.Certificate is { } certificate)
        {
            App.AskAboutCertificate(this, certificate);
        }
    }

    private void Ready(ReadyEvent e)
    {
        App.Announcer.Connection(this, "Connected");
        App.Alert(AlertKind.Connected, Server, null);
        _ = FindMissedChatsAsync(e.Time);
    }

    private void NickRefused(NickRefusedEvent e)
    {
        var text = $"The nick {e.Nick} was refused: {e.Detail}{(e.Trying is { } next ? $". Trying {next}" : "")}";
        Tell(Server, LineKind.Error, text, e);
        if (e.Trying is null)
        {
            App.Announcer.Problem(text);
        }
    }

    private void Joined(JoinedEvent e)
    {
        if (e.IsHistory)
        {
            Traffic(e.Channel, Wording.Joined(e), e);
            return;
        }

        if (!e.IsSelf)
        {
            Find(e.Channel)?.SetPerson(new ChannelMember(e.User, ""));
            Traffic(e.Channel, Wording.Joined(e), e);
            return;
        }

        _closing.Remove(e.Channel);
        var where = Open(e.Channel, ConversationKind.Channel);
        where.IsIn = true;
        where.HasAllFromServer = false;
        Tell(where, LineKind.Traffic, Wording.Joined(e), e);
        RememberChannel(e.Channel);
        App.JoinedChannel(where);
        _ = CatchUpAsync(where, e.Time);
    }

    private void RememberChannel(string channel)
    {
        var known = Config.Channels.Find(c => Names.Equals(c.Name, channel));
        if (known is null)
        {
            Config.Channels.Add(known = new ChannelConfig { Name = channel });
        }

        known.HasKey = App.Secrets.Find(Model.Secrets.ChannelKey(Config.Id, channel)) is not null;
        App.SaveSoon();
    }

    /// <summary>Joins a channel whenever the network connects.</summary>
    internal void AlwaysJoin(string channel, string? key)
    {
        if (key is not null)
        {
            App.Secrets.Keep(Model.Secrets.ChannelKey(Config.Id, channel), key);
        }

        RememberChannel(channel);
    }

    private void ForgetChannel(string channel)
    {
        Config.Channels.RemoveAll(c => Names.Equals(c.Name, channel));
        App.Secrets.Keep(Model.Secrets.ChannelKey(Config.Id, channel), null);
        App.SaveSoon();
    }

    private void Left(string channel, string nick, string text, IrcEvent e, bool isSelf)
    {
        if (e.IsHistory || !isSelf)
        {
            if (!e.IsHistory)
            {
                Find(channel)?.RemovePerson(nick);
            }

            Traffic(channel, text, e);
            return;
        }

        _closing.Remove(channel);
        if (e is PartedEvent)
        {
            ForgetChannel(channel);
        }

        if (Find(channel) is not { } where)
        {
            return;
        }

        where.IsIn = false;
        where.SetPeople([]);
        where.StopTyping(null);
        Tell(where, LineKind.Traffic, text, e);
        if (e is KickedEvent)
        {
            App.Announcer.Problem($"{text}, {channel}");
            App.Alert(AlertKind.Failure, where, null);
        }
    }

    private void Quit(QuitEvent e)
    {
        foreach (var channel in e.Channels)
        {
            if (!e.IsHistory)
            {
                Find(channel)?.RemovePerson(e.User.Nick);
            }

            Traffic(channel, Wording.Quit(e), e);
        }

        if (!e.IsHistory && Find(e.User.Nick) is { } chat)
        {
            chat.StopTyping(null);
            Traffic(chat.Name, Wording.Quit(e), e);
        }
    }

    private void NickChanged(NickChangedEvent e)
    {
        foreach (var channel in e.Channels)
        {
            if (!e.IsHistory)
            {
                Find(channel)?.RenamePerson(e.OldNick, e.NewNick);
            }

            Traffic(channel, Wording.NickChanged(e), e);
        }

        if (e.IsHistory)
        {
            return;
        }

        if (e.IsSelf)
        {
            Nick = e.NewNick;
            Tell(Server, LineKind.Info, Wording.NickChanged(e), e);
            App.Announcer.Answer(Wording.NickChanged(e));
            return;
        }

        // The chat follows the person, unless there is one under the new name already.
        if (Find(e.OldNick) is { Kind: ConversationKind.Chat } chat)
        {
            Tell(chat, LineKind.Traffic, Wording.NickChanged(e), e);
            if (Find(e.NewNick) is null || Names.Equals(e.OldNick, e.NewNick))
            {
                if (chat.Config is { } config)
                {
                    config.Name = e.NewNick;
                }

                App.History.Rename(Config.Id, Key(e.OldNick), Key(e.NewNick));
                chat.Name = e.NewNick;
                App.SaveSoon();
            }
        }
    }

    /// <summary>Someone came or went: shown, if the user wants that, but never counted.</summary>
    private void Traffic(string channel, string text, IrcEvent e)
    {
        if (Find(channel) is { } where && App.Preferences.ShowsJoins)
        {
            Tell(where, LineKind.Traffic, text, e);
        }

        if (!e.IsHistory && Find(channel) is { } here)
        {
            App.Announcer.Traffic(here, text);
        }
    }

    private void UserChanged(UserChangedEvent e)
    {
        foreach (var conversation in Conversations)
        {
            if (conversation.FindPerson(e.Before.Nick) is { } person)
            {
                person.Update(person.Member with { User = e.After });
            }
        }
    }

    private void ModeChanged(ChannelModeChangedEvent e)
    {
        if (Find(e.Channel) is not { } where)
        {
            return;
        }

        var text = Wording.Modes(e, Rules);
        Tell(where, LineKind.Channel, text, e);
        if (e.IsHistory)
        {
            return;
        }

        foreach (var member in e.Members)
        {
            where.SetPerson(member);
        }

        App.Announcer.Channel(where, text);
    }

    private void Topic(TopicEvent e)
    {
        if (Find(e.Channel) is not { } where)
        {
            Tell(Server, LineKind.Info, $"{e.Channel}: {Wording.Topic(e)}", e);
            return;
        }

        if (!e.IsHistory)
        {
            where.Topic = Irc.Text.FormattedText.Strip(e.Topic ?? "");
        }

        Tell(where, LineKind.Channel, Wording.Topic(e), e);
        if (!e.IsHistory && e.IsNew)
        {
            App.Announcer.Channel(where, Wording.Topic(e));
        }
    }

    private void Renamed(ChannelRenamedEvent e)
    {
        if (Find(e.OldName) is not { } where)
        {
            return;
        }

        var key = App.Secrets.Find(Model.Secrets.ChannelKey(Config.Id, e.OldName));
        if (where.Config is { } config)
        {
            config.Name = e.NewName;
        }

        ForgetChannel(e.OldName);
        App.Secrets.Keep(Model.Secrets.ChannelKey(Config.Id, e.NewName), key);
        App.History.Rename(Config.Id, Key(e.OldName), Key(e.NewName));
        where.Name = e.NewName;
        RememberChannel(e.NewName);
        var text = $"{e.OldName} is now {e.NewName}{(e.Reason.Length > 0 ? ": " + e.Reason : "")}";
        Tell(where, LineKind.Channel, text, e);
        App.Announcer.Channel(where, text);
    }

    private void Reacted(ReactionEvent e)
    {
        if (Find(e.Conversation) is not { } where || where.Find(e.MessageId) is not { } line)
        {
            return;
        }

        line.React(e.Sender.Name, e.Reaction, e.IsAdded, Names);
        if (!e.IsHistory && !e.IsOwn && line.IsOwn && e.IsAdded)
        {
            App.Announcer.Reaction(where, $"{e.Sender.Name} reacted {e.Reaction} to {Wording.Shorten(line.PlainText)}");
        }
    }

    private void Presence(PresenceEvent e)
    {
        if (Find(e.Nick) is { Kind: ConversationKind.Chat } chat)
        {
            chat.IsOnline = e.IsOnline;
        }

        var known = OnlineFriends.FirstOrDefault(f => Names.Equals(f, e.Nick));
        if (e.IsOnline == known is not null)
        {
            return;
        }

        if (e.IsOnline)
        {
            OnlineFriends.Add(e.Nick);
        }
        else
        {
            OnlineFriends.Remove(known!);
        }

        var text = $"{e.Nick} is {(e.IsOnline ? "online" : "offline")}";
        Tell(Server, LineKind.Info, text, e);
        App.Announcer.Friend(text);
    }

    private void Invited(InvitedEvent e)
    {
        var by = e.By?.Name ?? "Someone";
        if (!e.IsSelf)
        {
            Tell(Find(e.Channel) ?? Server, LineKind.Channel, $"{by} invited {e.Nick}", e);
            return;
        }

        if (e.By is { } source && IsIgnored(source))
        {
            return;
        }

        LastInvitation = e.Channel;
        var line = Tell(Server, LineKind.Info, $"{by} invited you to {e.Channel}", e);
        if (!e.IsHistory)
        {
            App.Announcer.Personal(line.PlainText);
            App.Alert(AlertKind.Mention, Server, line);
        }
    }

    private void ServerSaid(ServerReplyEvent e)
    {
        var where = e.Context.Select(Find).FirstOrDefault(c => c is not null) ?? Server;
        var about = e.Context.Where(c => Find(c) != where || where == Server).ToList();
        var text = about.Count > 0 && e.Text.Length > 0 ? $"{string.Join(' ', about)}: {e.Text}" : string.Join(' ', about) + e.Text;
        if (text.Length == 0)
        {
            return;
        }

        Tell(where, e.Severity == ReplySeverity.Info ? LineKind.Info : LineKind.Error, text, e);
        if (e.Severity != ReplySeverity.Info && !e.IsHistory && IsConnected)
        {
            App.Announcer.Problem(text);
        }
    }

    private void BouncerNetwork(BouncerNetworkEvent e)
    {
        if (e.IsRemoved)
        {
            BouncerNetworks.Remove(e.Network.Id);
            return;
        }

        BouncerNetworks[e.Network.Id] = e.Network;
        Tell(Server, LineKind.Info,
            $"{e.Network.Name}: {(e.Network.State.Length > 0 ? e.Network.State : "known")}{(e.Network.Error is { } error ? ", " + error : "")}", e);
    }

    internal void Tick()
    {
        foreach (var conversation in Conversations)
        {
            conversation.Tick();
        }
    }

    /// <summary>What we tell a service can hold a password, which has no place on screen or in a file.</summary>
    internal static string HideSecret(string target, string text) =>
        IsService(target) && Secret().Match(text) is { Success: true } match ? match.Groups[1].Value + " [hidden]" : text;

    private static bool IsService(string name) =>
        name.EndsWith("serv", StringComparison.OrdinalIgnoreCase) || name.StartsWith('*') || name is "Q" or "X";

    private static readonly System.Buffers.SearchValues<char> NotInChannels = System.Buffers.SearchValues.Create(" ,\a\r\n\0");

    /// <summary>A channel's name as typed, with its # if that was left out, or null when it can't be one.</summary>
    public static string? CleanChannel(string text)
    {
        text = text.Trim();
        if (text.TrimStart('#', '&', '+', '!').Length == 0 || text.AsSpan().ContainsAny(NotInChannels))
        {
            return null;
        }

        return text[0] is '#' or '&' or '+' or '!' ? text : "#" + text;
    }

    internal static string OneLine(string text) => text.ReplaceLineEndings(" ").Replace("\0", "", StringComparison.Ordinal);

    [GeneratedRegex(@"^\s*(\w*(?:identify|id|login|auth|register|ghost|regain|recover|release|password|passwd|set\s+\S*pass\w*|setpass|addnetwork|network\s+(?:create|update)|sasl\s+set-plain|set))\s+\S", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Secret();

    private sealed class NameComparer(ChatNetwork network) : IEqualityComparer<string>
    {
        public bool Equals(string? x, string? y) => network.Rules.CaseMapping.Equals(x, y);

        /// <summary>The rules can change, so this holds for every one of them: names that any would call the same match.</summary>
        public int GetHashCode(string obj)
        {
            var hash = obj.Length;
            foreach (var c in obj)
            {
                hash = (hash * 31) + c switch
                {
                    >= 'A' and <= 'Z' => c + 32,
                    '[' => '{',
                    ']' => '}',
                    '\\' => '|',
                    '^' => '~',
                    > '\u007F' => 0,
                    _ => c,
                };
            }

            return hash;
        }
    }
}
