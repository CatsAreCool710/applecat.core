namespace AppleCat.Core;

/// <summary>Says things through the screen reader.</summary>
public interface ISpeaker
{
    /// <summary>Speaks, and shows in braille. Interrupting is only for answers to what the user just did.</summary>
    void Say(string text, bool interrupts);
}

/// <summary>Decides what is spoken, and when. Works from the settings and from what is open.</summary>
public sealed class Announcer(ChatApp app, ISpeaker speaker)
{
    /// <summary>More than this many messages from one channel in <see cref="BusyTime"/> are counted, not read.</summary>
    internal const int BusyCount = 6;

    internal static readonly TimeSpan BusyTime = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan QuietTime = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(15);

    private readonly Dictionary<Conversation, Pace> _paces = [];

    private Preferences Preferences => app.Preferences;

    /// <summary>An answer to something the user just did. Always spoken, and at once.</summary>
    public void Answer(string text) => speaker.Say(text, interrupts: true);

    /// <summary>A message arrived.</summary>
    internal void Message(Conversation where, ChatLine line)
    {
        if (!Preferences.Speaks || where.Notices == NoticeLevel.Nothing)
        {
            return;
        }

        var isOpen = app.Current == where;
        var isPersonal = (line.IsMention && Preferences.SpeaksMentions)
            || (where.Kind == ConversationKind.Chat && Preferences.SpeaksPrivateMessages)
            || line.IsPrivateInChannel;
        if (isPersonal && where.Notices != NoticeLevel.Nothing)
        {
            if (app.IsActive || Preferences.SpeaksInBackground)
            {
                speaker.Say(Whole(where, line, isOpen && app.IsActive), interrupts: false);
            }

            return;
        }

        var isWanted = where.Notices switch
        {
            NoticeLevel.Everything => app.IsActive || Preferences.SpeaksInBackground,
            NoticeLevel.Mentions => false,
            _ => app.IsActive && (isOpen ? Preferences.SpeaksOpenConversation : Preferences.SpeaksOtherChannels),
        };
        if (isWanted && !IsTooBusy(where))
        {
            speaker.Say(Whole(where, line, isOpen), interrupts: false);
        }
    }

    /// <summary>A message of ours was sent.</summary>
    internal void Own(Conversation where, ChatLine line)
    {
        if (Preferences.Speaks && Preferences.SpeaksOwnMessages && app.IsReading(where))
        {
            speaker.Say(line.Spoken, interrupts: false);
        }
    }

    internal void Personal(string text)
    {
        if (Preferences.Speaks && Preferences.SpeaksMentions && (app.IsActive || Preferences.SpeaksInBackground))
        {
            speaker.Say(text, interrupts: false);
        }
    }

    /// <summary>Something went wrong.</summary>
    internal void Problem(string text)
    {
        if (Preferences.Speaks && (app.IsActive || Preferences.SpeaksInBackground))
        {
            speaker.Say(text, interrupts: false);
        }
    }

    internal void Connection(ChatNetwork network, string text)
    {
        if (Preferences.Speaks && Preferences.SpeaksConnection && (app.IsActive || Preferences.SpeaksInBackground))
        {
            speaker.Say($"{network.Title}: {text}", interrupts: false);
        }
    }

    internal void Traffic(Conversation where, string text) => InOpen(where, text, Preferences.SpeaksJoins);

    internal void Channel(Conversation where, string text) => InOpen(where, text, Preferences.SpeaksChannelChanges);

    internal void Typing(Conversation where, string nick) => InOpen(where, $"{nick} is typing", Preferences.SpeaksTyping);

    internal void Reaction(Conversation where, string text) => InOpen(where, text, true);

    internal void Friend(string text)
    {
        if (Preferences.Speaks && Preferences.SpeaksFriends && (app.IsActive || Preferences.SpeaksInBackground))
        {
            speaker.Say(text, interrupts: false);
        }
    }

    /// <summary>Its messages can be read now, so there is no point in counting them.</summary>
    internal void Forget(Conversation? where)
    {
        if (where is not null)
        {
            _paces.Remove(where);
        }
    }

    internal void Tick()
    {
        foreach (var (where, pace) in _paces.ToList())
        {
            var quiet = app.Clock.GetElapsedTime(pace.LastAt);
            if (pace.Held > 0 && (quiet > QuietTime || app.Clock.GetElapsedTime(pace.HeldSince) > LongestWait))
            {
                speaker.Say($"{Wording.Count(pace.Held, "more message", "more messages")} in {where.Name}", interrupts: false);
                pace.Held = 0;
            }

            if (quiet > BusyTime)
            {
                _paces.Remove(where);
            }
        }
    }

    private void InOpen(Conversation where, string text, bool isWanted)
    {
        if (Preferences.Speaks && isWanted && app.IsReading(where) && where.Notices is not (NoticeLevel.Nothing or NoticeLevel.Mentions))
        {
            speaker.Say(text, interrupts: false);
        }
    }

    private static string Whole(Conversation where, ChatLine line, bool isOpen) => (isOpen, where.Kind) switch
    {
        (true, _) or (_, ConversationKind.Server) => line.Spoken,
        (_, ConversationKind.Chat) => $"Private message, {line.Spoken}",
        _ => $"{where.Name}, {line.Spoken}",
    };

    private bool IsTooBusy(Conversation where)
    {
        if (!Preferences.SumsUpBusyChannels)
        {
            return false;
        }

        if (!_paces.TryGetValue(where, out var pace))
        {
            _paces[where] = pace = new Pace();
        }

        var now = app.Clock.GetTimestamp();
        pace.LastAt = now;
        while (pace.Spoken.TryPeek(out var oldest) && app.Clock.GetElapsedTime(oldest) > BusyTime)
        {
            pace.Spoken.Dequeue();
        }

        // Once some are held, the rest are too, until they are summed up. Otherwise the order is lost.
        if (pace.Held == 0 && pace.Spoken.Count < BusyCount)
        {
            pace.Spoken.Enqueue(now);
            return false;
        }

        if (pace.Held++ == 0)
        {
            pace.HeldSince = now;
        }

        return true;
    }

    private sealed class Pace
    {
        public Queue<long> Spoken { get; } = new();

        public int Held { get; set; }

        public long HeldSince { get; set; }

        public long LastAt { get; set; }
    }
}
