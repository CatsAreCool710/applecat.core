using System.Collections.ObjectModel;
using AppleCat.Irc.Session;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AppleCat.Core;

public enum ConversationKind
{
    /// <summary>The network itself.</summary>
    Server,
    Channel,

    /// <summary>One other person.</summary>
    Chat,
}

/// <summary>Someone in a channel.</summary>
public sealed class Person(ChannelMember member) : ObservableObject
{
    public ChannelMember Member { get; private set; } = member;

    public string Nick => Member.User.Nick;

    public string Status => Member.Status;

    public bool IsAway => Member.User.IsAway;

    public string Spoken => Wording.Person(Member);

    internal void Update(ChannelMember member)
    {
        if (Member != member)
        {
            Member = member;
            OnPropertyChanged("");
        }
    }

    public override string ToString() => Spoken;
}

/// <summary>A channel, a private chat or the network itself, with its messages.</summary>
public sealed partial class Conversation : ObservableObject
{
    /// <summary>How many lines are kept in memory. The rest is in the history file.</summary>
    public const int MostLines = 5000;

    private readonly Dictionary<string, ChatLine> _byId = [];
    private readonly Dictionary<long, ChatLine> _bySendId = [];
    private readonly HashSet<ChatLine> _replayed = [];
    private readonly Dictionary<string, (TypingState State, long At)> _typing;
    private ChatLine? _firstUnread;

    internal Conversation(ChatNetwork network, string name, ConversationKind kind)
    {
        Network = network;
        _name = name;
        Kind = kind;
        _typing = new(network.Names);
    }

    public ChatNetwork Network { get; }

    public ConversationKind Kind { get; }

    [ObservableProperty]
    private string _name;

    /// <summary>In the channel now, or for a chat, connected.</summary>
    [ObservableProperty]
    private bool _isIn;

    [ObservableProperty]
    private string _topic = "";

    [ObservableProperty]
    private int _unread;

    [ObservableProperty]
    private int _mentions;

    /// <summary>What the message box holds while another conversation is open.</summary>
    public string Draft { get; set; } = "";

    /// <summary>The message being replied to.</summary>
    [ObservableProperty]
    private ChatLine? _replyingTo;

    /// <summary>Who is typing, in words, or empty.</summary>
    [ObservableProperty]
    private string _typingText = "";

    /// <summary>The other person in a chat is online, when known.</summary>
    [ObservableProperty]
    private bool? _isOnline;

    public ObservableCollection<ChatLine> Lines { get; } = [];

    /// <summary>Everyone in the channel: highest status first, then by nick.</summary>
    public ObservableCollection<Person> People { get; } = [];

    /// <summary>What was sent from the message box, oldest first.</summary>
    public List<string> Sent { get; } = [];

    /// <summary>Its messages from the history file are in.</summary>
    internal Task Loading { get; set; } = Task.CompletedTask;

    /// <summary>The oldest message from the history file, to go on from.</summary>
    internal StoredLine? OldestStored { get; set; }

    internal bool HasAllStored { get; set; }

    /// <summary>The server has nothing older.</summary>
    internal bool HasAllFromServer { get; set; }

    /// <summary>What it is in the conversation list, in words.</summary>
    public string Spoken
    {
        get
        {
            var text = Kind == ConversationKind.Server ? Network.Title : Name;
            text += Kind switch
            {
                ConversationKind.Server => ", " + Wording.State(Network.State).ToLowerInvariant(),
                ConversationKind.Channel when !IsIn => ", not in it",
                ConversationKind.Chat when IsOnline == false => ", offline",
                _ => "",
            };
            if (Mentions > 0)
            {
                text += ", " + Wording.Count(Mentions, "mention", "mentions");
            }

            return Unread > 0 ? $"{text}, {Unread} unread" : text;
        }
    }

    public NoticeLevel Notices
    {
        get => Config?.Notices ?? NoticeLevel.Usual;
        set
        {
            if (Notices != value)
            {
                Remember().Notices = value;
                Network.App.SaveSoon();
                OnPropertyChanged();
            }
        }
    }

    /// <summary>The first line that wasn't read when it was opened, or null.</summary>
    public ChatLine? FirstUnread
    {
        get => _firstUnread;
        private set
        {
            if (_firstUnread != value)
            {
                _firstUnread?.MarkFirstUnread(false);
                _firstUnread = value;
                value?.MarkFirstUnread(true);
            }
        }
    }

    internal ConversationConfig? Config => Network.Config.Conversations.Find(c => Network.Names.Equals(c.Name, Name));

    internal ConversationConfig Remember()
    {
        if (Config is { } known)
        {
            return known;
        }

        var made = new ConversationConfig { Name = Name };
        Network.Config.Conversations.Add(made);
        return made;
    }

    public ChatLine? Find(string? messageId) => messageId is null ? null : _byId.GetValueOrDefault(messageId);

    internal ChatLine? FindSent(long sendId) => _bySendId.GetValueOrDefault(sendId);

    /// <summary>
    /// Puts a line where its time says, and returns false when it was there already. Lines that
    /// just happened go at the end, whatever the clocks say.
    /// </summary>
    internal bool Add(ChatLine line)
    {
        if (line.MessageId is { } id)
        {
            if (!_byId.TryAdd(id, line))
            {
                return false;
            }
        }
        else if (line.IsHistory && line.IsChat && FindSame(line) is { } same)
        {
            _replayed.Add(same);
            return false;
        }

        if (line.SendId is { } sendId)
        {
            _bySendId[sendId] = line;
        }

        var index = Lines.Count;
        if (line.IsHistory)
        {
            while (index > 0 && Lines[index - 1].Time > line.Time)
            {
                index--;
            }
        }

        AddDay(ref index, line);
        Lines.Insert(index, line);
        line.RepliesTo ??= Find(line.ReplyTo);
        return true;
    }

    /// <summary>The server confirmed a message of ours.</summary>
    internal void Confirm(ChatLine line, DateTimeOffset time, string? messageId)
    {
        if (messageId is not null && !_byId.TryAdd(messageId, line) && _byId[messageId] != line)
        {
            // It came as history first, after a reconnect.
            Lines.Remove(line);
            return;
        }

        line.Confirm(time, messageId);
    }

    /// <summary>Takes lines off the top when there are too many. Not while someone reads there.</summary>
    internal void Trim()
    {
        while (Lines.Count > MostLines)
        {
            var line = Lines[0];
            Lines.RemoveAt(0);
            if (line.MessageId is { } id)
            {
                _byId.Remove(id);
            }

            if (line.SendId is { } sendId)
            {
                _bySendId.Remove(sendId);
            }

            _replayed.Remove(line);
            HasAllStored = false;
            HasAllFromServer = false;
            OldestStored = new StoredLine(Lines[0].Time, LineKind.Message, "", "") { Id = long.MaxValue };
        }
    }

    /// <summary>Clears what is on screen. The history file keeps it.</summary>
    internal void Clear()
    {
        FirstUnread = null;
        ReplyingTo = null;

        // Asking for older messages brings them back.
        OldestStored = null;
        HasAllStored = false;
        Lines.Clear();
        _byId.Clear();
        _bySendId.Clear();
        _replayed.Clear();
    }

    /// <summary>After a new connection, what is replayed can match any line again.</summary>
    internal void ForgetReplayed() => _replayed.Clear();

    /// <summary>The newest message known before a time, to ask the server for what came after it.</summary>
    internal HistoryPoint? NewestBefore(DateTimeOffset time)
    {
        for (var i = Lines.Count - 1; i >= 0; i--)
        {
            var line = Lines[i];
            if (line.IsChat && line.SendState == SendState.Done && line.Time < time && (line.MessageId is not null || !line.IsOwn))
            {
                return new HistoryPoint(line.Time, line.MessageId);
            }
        }

        return null;
    }

    // ---- Reading.

    internal void CountUnread(ChatLine line)
    {
        Unread++;
        if (line.IsMention || Kind == ConversationKind.Chat)
        {
            Mentions++;
        }

        FirstUnread ??= line;
        OnPropertyChanged(nameof(Spoken));
    }

    /// <summary>Everything up to a time was read, here or on another device.</summary>
    internal void ReadUpTo(DateTimeOffset time)
    {
        var config = Remember();
        if (config.ReadUpTo >= time)
        {
            return;
        }

        config.ReadUpTo = time;
        Network.App.SaveSoon();
        var rest = Lines.Where(l => l.IsChat && !l.IsOwn && l.Time > time).ToList();
        Unread = Math.Min(Unread, rest.Count);
        Mentions = Math.Min(Mentions, Kind == ConversationKind.Chat ? rest.Count : rest.Count(l => l.IsMention));
        OnPropertyChanged(nameof(Spoken));
    }

    /// <summary>It was opened, or the window came to the front with it open.</summary>
    internal void MarkAllRead()
    {
        Unread = 0;
        Mentions = 0;
        OnPropertyChanged(nameof(Spoken));
        var newest = Lines.LastOrDefault(l => l.IsChat && l.SendState == SendState.Done);
        if (newest is not null && !(Config?.ReadUpTo >= newest.Time))
        {
            Remember().ReadUpTo = newest.Time;
            Network.App.SaveSoon();
            Network.TellRead(this, newest.Time);
        }
    }

    /// <summary>It was left, so the next unread line starts anew.</summary>
    internal void ForgetFirstUnread() => FirstUnread = null;

    // ---- People.

    public Person? FindPerson(string nick) => People.FirstOrDefault(p => Network.Names.Equals(p.Nick, nick));

    internal void SetPeople(IEnumerable<ChannelMember> members)
    {
        var now = members.DistinctBy(m => m.User.Nick, Network.Names).ToDictionary(m => m.User.Nick, Network.Names);
        for (var i = People.Count - 1; i >= 0; i--)
        {
            if (now.Remove(People[i].Nick, out var member) && member.Status == People[i].Status)
            {
                People[i].Update(member);
            }
            else
            {
                if (member is not null)
                {
                    now[member.User.Nick] = member;
                }

                People.RemoveAt(i);
            }
        }

        if (People.Count == 0)
        {
            foreach (var member in now.Values.Order(Comparer<ChannelMember>.Create(Compare)))
            {
                People.Add(new Person(member));
            }

            return;
        }

        foreach (var member in now.Values)
        {
            Place(new Person(member));
        }
    }

    internal void SetPerson(ChannelMember member)
    {
        if (FindPerson(member.User.Nick) is not { } known)
        {
            Place(new Person(member));
        }
        else if (known.Status == member.Status && known.Nick == member.User.Nick)
        {
            known.Update(member);
        }
        else
        {
            People.Remove(known);
            known.Update(member);
            Place(known);
        }
    }

    internal void RemovePerson(string nick)
    {
        if (FindPerson(nick) is { } person)
        {
            People.Remove(person);
        }

        StopTyping(nick);
    }

    internal void RenamePerson(string from, string to)
    {
        if (FindPerson(from) is { } person)
        {
            People.Remove(person);
            person.Update(person.Member with { User = person.Member.User with { Nick = to } });
            Place(person);
        }

        StopTyping(from);
    }

    private void Place(Person person)
    {
        int low = 0, high = People.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (Compare(People[middle].Member, person.Member) < 0)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        People.Insert(low, person);
    }

    private int Compare(ChannelMember a, ChannelMember b)
    {
        var symbols = Network.Rules.StatusSymbols;
        int Rank(ChannelMember m) => m.Status.Length > 0 && symbols.IndexOf(m.Status[0], StringComparison.Ordinal) is >= 0 and var i ? i : symbols.Length;
        return Rank(a) != Rank(b) ? Rank(a).CompareTo(Rank(b)) : string.Compare(a.User.Nick, b.User.Nick, StringComparison.OrdinalIgnoreCase);
    }

    // ---- Typing.

    /// <summary>Returns true when they weren't typing before.</summary>
    internal bool SetTyping(string nick, TypingState state)
    {
        var isNew = false;
        if (state == TypingState.Done)
        {
            _typing.Remove(nick);
        }
        else
        {
            isNew = !_typing.ContainsKey(nick);
            _typing[nick] = (state, Network.App.Clock.GetTimestamp());
        }

        TellTyping();
        return isNew;
    }

    internal void StopTyping(string? nick)
    {
        if (nick is null)
        {
            _typing.Clear();
        }
        else if (!_typing.Remove(nick))
        {
            return;
        }

        TellTyping();
    }

    internal void Tick()
    {
        if (_typing.Count == 0)
        {
            return;
        }

        foreach (var (nick, (state, at)) in _typing.ToList())
        {
            if (Network.App.Clock.GetElapsedTime(at).TotalSeconds > (state == TypingState.Active ? 6 : 30))
            {
                _typing.Remove(nick);
            }
        }

        TellTyping();
    }

    private void TellTyping()
    {
        var nicks = _typing.Keys.Order(StringComparer.OrdinalIgnoreCase).ToList();
        TypingText = nicks.Count == 0 ? "" : $"{Wording.Names(nicks)} {(nicks.Count == 1 ? "is" : "are")} typing";
    }

    // ---- Details.

    /// <summary>A replayed message without an identifier, that we have from when it was sent.</summary>
    private ChatLine? FindSame(ChatLine line)
    {
        for (var i = Lines.Count - 1; i >= 0 && Lines[i].Time > line.Time.AddSeconds(-5); i--)
        {
            var other = Lines[i];
            if (other.IsChat && (other.Time - line.Time).Duration() <= TimeSpan.FromSeconds(5) && other.Kind == line.Kind
                && other.Text == line.Text && Network.Names.Equals(other.Sender, line.Sender) && !_replayed.Contains(other))
            {
                return other;
            }
        }

        return null;
    }

    private void AddDay(ref int index, ChatLine line)
    {
        static DateTime DayOf(ChatLine l) => l.Time.ToLocalTime().Date;
        ChatLine Day(ChatLine of) => Network.NewLine(LineKind.Day, Wording.Day(of.Time), new DateTimeOffset(DayOf(of)));

        var before = index > 0 ? Lines[index - 1] : null;
        if (before is null || DayOf(before) != DayOf(line))
        {
            if (index < Lines.Count && Lines[index].Kind == LineKind.Day && DayOf(Lines[index]) == DayOf(line))
            {
                // The day is there already, just below.
                index++;
            }
            else
            {
                Lines.Insert(index++, Day(line));
            }
        }

        if (index < Lines.Count && Lines[index].Kind != LineKind.Day && DayOf(Lines[index]) != DayOf(line))
        {
            Lines.Insert(index, Day(Lines[index]));
        }
    }

    partial void OnIsInChanged(bool value) => OnPropertyChanged(nameof(Spoken));

    partial void OnIsOnlineChanged(bool? value) => OnPropertyChanged(nameof(Spoken));

    partial void OnNameChanged(string value) => OnPropertyChanged(nameof(Spoken));

    internal void StateChanged() => OnPropertyChanged(nameof(Spoken));
}
