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

using AppleCat.Irc.Protocol;

namespace AppleCat.Core;

/// <summary>Says things through the screen reader.</summary>
public interface ISpeaker
{
    /// <summary>Speaks, and shows in braille. Interrupting is only for answers to what the user just did.</summary>
    void Say(string text, bool interrupts);

    /// <summary>The same, with the line that it is about, for programs that show that line some other way already.</summary>
    void Say(string text, bool interrupts, ChatLine? about) => Say(text, interrupts);

    /// <summary>Stops speaking.</summary>
    /// <remarks>What becomes of a text is told to <see cref="ChatApp.Hearing"/>, from any thread.</remarks>
    void Silence()
    {
    }

    /// <summary>A screen reader or a voice is there to speak. False when that isn't known.</summary>
    bool IsHeard => false;
}

/// <summary>Decides what is spoken, and when. Works from the settings and from what is open.</summary>
public sealed class Announcer(ChatApp app, ISpeaker speaker)
{
    private static readonly TimeSpan JoinTime = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan QuietTime = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(15);

    private readonly Dictionary<Conversation, Pace> _paces = [];

    /// <summary>Channels we are in since a moment ago, to tell of all of them at once.</summary>
    private readonly List<Conversation> _joined = [];
    private long _joinedAt;

    private Preferences Preferences => app.Preferences;

    private static TimeSpan BusyTime(Conversation where) => TimeSpan.FromSeconds(where.Network.Preferences.BusySeconds);

    /// <summary>
    /// An answer to something the user just did. Always spoken, and at once. What answers a command
    /// is also a line in the message list, also when it sums up what the command listed there.
    /// </summary>
    public void Answer(string text)
    {
        if (app.CommandNow is { } command)
        {
            app.Reply(command.Conversation, text);
        }
        else
        {
            Answer(text, null);
        }
    }

    /// <summary>The same for what is on screen already, such as lines that were just added.</summary>
    internal void Speak(string text) => Answer(text, null);

    /// <summary>
    /// An answer or a problem, whether or not anything speaks it, for a program to show. Without
    /// that, someone who sees and has no screen reader never learns why a command did nothing.
    /// </summary>
    public event Action<string>? Answered;

    /// <summary>
    /// Says where the user is now, such as "#cats, not joined". The title of the window shows that, and it
    /// can be otherwise a moment later, so it is not an answer that stays on screen. One that a command went to is.
    /// </summary>
    public void Arrived(string text)
    {
        if (app.CommandNow is not null)
        {
            Answer(text);
        }
        else
        {
            Say(text, interrupts: true, shown: text);
        }
    }

    /// <summary>Something about what the user is typing, which waits for its turn.</summary>
    public void Hint(string text) => Say(text, interrupts: false);

    /// <summary>The same, about a line.</summary>
    public void Answer(string text, ChatLine? about)
    {
        if (!app.IsHushed)
        {
            Answered?.Invoke(text);
        }

        Say(text, interrupts: true, about, shown: text);
    }

    /// <summary>The same, spoken as it stands in the message list, such as with its time.</summary>
    internal void AnswerAs(string text, string spoken)
    {
        Answered?.Invoke(text);
        Say(spoken, interrupts: true, shown: text);
    }

    /// <summary>What was spoken last, whether an answer or something that happened.</summary>
    public string Last { get; private set; } = "";

    private const int MostSaid = 50;
    private readonly List<(string Spoken, string Shown, bool IsSecret)> _said = [];

    /// <summary>A text was spoken just now, and nothing in it was encrypted.</summary>
    internal bool WasPlain(string text) => _said.FindLast(s => s.Spoken == text) is { Spoken: not null, IsSecret: false };

    /// <summary>Speaks again what was spoken that many back, 1 for the last. False when there wasn't so much.</summary>
    public bool Again(int back = 1)
    {
        if (back < 1 || back > _said.Count)
        {
            return false;
        }

        var (spoken, shown, _) = _said[^back];
        Repeat(spoken, shown);
        return true;
    }

    /// <summary>
    /// What a script or plugin wants spoken. It is as quiet as the rest when the user wants quiet,
    /// and can't go on and on.
    /// </summary>
    public void FromScript(string text)
    {
        if ((WhyNot() ?? (Preferences.SpeaksScripts ? app.Quiet.WhyNotSpeech() : IsOff("speech_scripts"))) is { } why)
        {
            app.Hearing.NotSpoken(null, text, why);
            return;
        }

        var now = app.Clock.GetTimestamp();
        while (_scripts.TryPeek(out var first) && app.Clock.GetElapsedTime(first, now) > TimeSpan.FromSeconds(10))
        {
            _scripts.Dequeue();
        }

        if (Preferences.ScriptSpeechLimit == 0 || _scripts.Count < Preferences.ScriptSpeechLimit)
        {
            _scripts.Enqueue(now);
            Say(text, interrupts: false);
        }
        else
        {
            app.Hearing.NotSpoken(null, text, "scripts and plugins said more than the setting speech_scripts_limit allows");
        }
    }

    private readonly Queue<long> _scripts = [];

    /// <summary>Stops what is being spoken, and says nothing itself.</summary>
    public void Silence() => speaker.Silence();

    /// <summary>Says again what was spoken last.</summary>
    public void Repeat()
    {
        _back = 0;
        if (!Again())
        {
            Repeat("Nothing yet");
        }
    }

    private void Repeat(string spoken, string? shown = null)
    {
        Answered?.Invoke(shown ?? spoken);
        app.Hearing.Spoke();
        speaker.Say(spoken, interrupts: true);
    }

    /// <summary>How far back the user went, or 0. What is spoken meanwhile moves it on, so that nothing is said twice or left out.</summary>
    private int _back;
    private long _wentBackAt;

    /// <summary>
    /// Says what was spoken before the last, and then the one before that, as long as the user goes
    /// on within half a minute. After that, or after <see cref="Repeat"/>, it begins again.
    /// </summary>
    public void Earlier()
    {
        _back = _back == 0 || app.Clock.GetElapsedTime(_wentBackAt) > TimeSpan.FromSeconds(30) ? 2 : _back + 1;
        _wentBackAt = app.Clock.GetTimestamp();
        if (_said.Count == 0 || !Again(_back))
        {
            _back = Math.Max(1, _said.Count);
            Repeat(_said.Count > 0 ? "Nothing earlier" : "Nothing yet");
        }
    }

    /// <summary>Somebody hears what is said.</summary>
    internal bool IsHeard => speaker.IsHeard;

    /// <summary>A message arrived. Returns whether it is spoken.</summary>
    internal bool Message(Conversation where, ChatLine line)
    {
        if (WhyNotMessage(where, line) is { } why)
        {
            app.Hearing.NotSpoken(where, line, why);
            return false;
        }

        Say(Whole(where, line), interrupts: false, line, where: where);
        return true;
    }

    private string? WhyNotMessage(Conversation where, ChatLine line)
    {
        var isPrivate = (line.Level & (Levels.Msgs | Levels.DccMsgs)) != Levels.None;
        if ((WhyNotAudible(where) ?? line.WhyUnspoken
            ?? (where.Network.IsAsking && LineRedactor.IsKnownService(line.Sender) ? null : app.Quiet.WhyNotSpeech(line.Sender, isPrivate))) is { } why)
        {
            return why;
        }

        if ((line.IsMention && where.SpeaksMentions) || (isPrivate && where.Network.Preferences.SpeaksPrivateMessages && where.Speaks) || line.IsPrivateInChannel)
        {
            return null;
        }

        why = where.WhyNotSpeaks
            ?? (isPrivate && !where.Network.Preferences.SpeaksPrivateMessages && !where.SpeaksWhenNotOpen && !app.IsAt(where) ? IsOff("speech_private") : WhyNotPlace(where, isMessage: true))
            ?? (IsOnlyPersonal ? OnlyPersonal : WhyNotLevel(where, line));
        return why is null ? IsTooBusy(where, isTraffic: false) ? Busy : null
            : line.IsMention ? why + ", and mentions aren't spoken there either" : why;
    }

    /// <summary>Whether a line of that kind is spoken there.</summary>
    internal bool Speaks(Conversation where, ChatLine line) => Hears(where) && WhyNotLevel(where, line) is null;

    /// <summary>Something happened, or the server said something.</summary>
    internal void Line(Conversation where, ChatLine line, bool isAnswer = false)
    {
        // The user asked for an answer, however busy it is, and it says nothing about how busy it is.
        var isWanted = isAnswer || line.Kind == LineKind.Error;
        if (((isWanted ? null : app.Quiet.WhyNotSpeech(line.Sender)) ?? WhyNotHeard(where) ?? WhyNotLevel(where, line)
            ?? (!isWanted && IsTooBusy(where, line.Kind == LineKind.Traffic) ? Busy : null)) is { } why)
        {
            app.Hearing.NotSpoken(where, line, why);
            return;
        }

        Say(Whole(where, line, isAnswer), interrupts: false, line, where: where);
    }

    // ---- Why something isn't spoken, in words for /debug speech, or null when nothing holds it back.

    private const string OnlyPersonal = "AppleCat is in the background, and the setting speech_background_personal is on";
    private const string Busy = "many came at once, so they are counted instead, as speech_busy_count says";

    private static string IsOff(string setting) => $"the setting {setting} is off";

    /// <summary>For anything that isn't about one conversation.</summary>
    private string? WhyNot() => !Preferences.Speaks ? IsOff("speech")
        : app.IsActive || Preferences.SpeaksInBackground ? null : "AppleCat is in the background, and the setting speech_background is off";

    /// <summary>The same for a conversation, which can be left out while another program is in front.</summary>
    private string? WhyNotAudible(Conversation where) => WhyNot() ?? (where.IsMuted ? "the buffer is muted"
        : app.IsActive || where.SpeaksInBackground ? null : "AppleCat is in the background, and speech_background is off for this buffer or its network");

    /// <summary>In the background, only what is meant for the user is spoken now.</summary>
    private bool IsOnlyPersonal => !app.IsActive && Preferences.SpeaksOnlyPersonalInBackground;

    /// <summary>
    /// Whether what happens in a conversation is spoken, such as joins. In one that isn't open only
    /// when that was asked for it: the setting for other channels is about their messages.
    /// </summary>
    internal bool Hears(Conversation where) => WhyNotHeard(where) is null;

    private string? WhyNotHeard(Conversation where) =>
        WhyNotAudible(where) ?? (IsOnlyPersonal ? OnlyPersonal : where.WhyNotSpeaks ?? WhyNotPlace(where, isMessage: false));

    /// <summary>By whether it is open.</summary>
    private string? WhyNotPlace(Conversation where, bool isMessage)
    {
        if (app.IsAt(where))
        {
            return where.Network.Preferences.SpeaksOpenConversation ? null : IsOff("speech_open");
        }

        if (where.Kind == ConversationKind.Server)
        {
            // What the server says has no channel, so it is heard wherever the user is. Not while
            // connecting, when it says a lot that is the same each time.
            return !where.Network.IsSettled ? "another buffer is open, and what a server says while connecting isn't spoken"
                : where.SpeaksWhenNotOpen ? null : "another buffer is open, and speech_servers is off, or speech_not_open for this one";
        }

        return (isMessage ? where.SpeaksWhenNotOpen : where.IsAskedWhenNotOpen == true) ? null
            : isMessage && where.Kind == ConversationKind.Channel && where.IsAskedWhenNotOpen is null ? "another buffer is open, and the setting speech_channels is off"
            : "another buffer is open, and speech_not_open is off for this one";
    }

    /// <summary>Every one of its levels has to be spoken.</summary>
    private static string? WhyNotLevel(Conversation where, ChatLine line) =>
        (line.Level & ~Levels.Hilight & ~where.SpokenLevels) is var left and not Levels.None ? $"speech_levels leaves out {LevelText.Write(left)}" : null;

    /// <summary>
    /// A message of ours was sent. It can be to somewhere else, as with /msg. One from another of
    /// the user's devices, or that goes out while another program is in front, is heard where the
    /// messages of others are.
    /// </summary>
    internal void Own(Conversation where, ChatLine line, bool isFromHere = true)
    {
        var isPrivate = where.IsPrivate || (line.Level & (Levels.Msgs | Levels.DccMsgs)) != Levels.None;
        var isExpected = app.IsActive && (isFromHere || app.IsAt(where));
        if ((!Preferences.Speaks ? IsOff("speech") : !where.SpeaksOwn ? IsOff("speech_own") : isExpected ? null : WhyNotElsewhere(where, line, isPrivate)) is { } why)
        {
            app.Hearing.NotSpoken(where, line, why);
            return;
        }

        Say(app.IsReading(where) || (!isExpected && !isPrivate) ? Whole(where, line) : app.Wording.Sent(line, SpokenTime, NameOf(where)), interrupts: false, line, where: where);
    }

    private string? WhyNotElsewhere(Conversation where, ChatLine line, bool isPrivate) =>
        line.WhyUnspoken ?? WhyNotAudible(where) ?? where.WhyNotSpeaks ?? app.Quiet.WhyNotSpeech(line.Sender, isPrivate) ?? (!isPrivate && IsOnlyPersonal ? OnlyPersonal : null)
        ?? (!app.IsAt(where) && isPrivate ? where.Network.Preferences.SpeaksPrivateMessages ? null : IsOff("speech_private") : WhyNotPlace(where, isMessage: true));

    /// <summary>Speaks a text unless there is a reason not to.</summary>
    private void Say(Conversation? where, string text, string? whyNot, ChatLine? about = null, string? shown = null)
    {
        if (whyNot is not null)
        {
            app.Hearing.NotSpoken(where, text, whyNot);
            return;
        }

        Say(text, interrupts: false, about, shown, where);
    }

    /// <summary>
    /// About the channel that the user just joined and has open. That it worked is always said,
    /// what is in it not where the user turned speech off.
    /// </summary>
    internal void Entered(Conversation where, string text, bool isResult = false)
    {
        if (app.IsAt(where))
        {
            Say(where, Placed(where, text), WhyNotAudible(where) ?? (isResult ? null : where.WhyNotSpeaks));
        }
    }

    /// <summary>In a channel that wasn't asked for just now, such as after connecting. They come many at once.</summary>
    internal void JoinedToo(Conversation where)
    {
        _joined.Add(where);
        _joinedAt = app.Clock.GetTimestamp();
    }

    internal void Personal(ChatNetwork network, string text) =>
        Say(network.Server, text, WhyNot() ?? (!network.Preferences.SpeaksMentions ? IsOff("speech_mentions") : app.Quiet.SystemMutesSpeech ? app.Quiet.WhyNotSpeech() : null));

    /// <summary>Something about the user themself, such as a channel they left, maybe on another device.</summary>
    internal void Did(string text) => Say(null, text, WhyNot());

    /// <summary>Something went wrong.</summary>
    internal void Problem(string text, ChatLine? about = null)
    {
        Answered?.Invoke(text);
        Say(null, text, WhyNot(), about, shown: text);
    }

    /// <summary>
    /// What an open conversation shows changed, without a line of its own for it. When the user
    /// did it, that is an answer, and nothing holds it back.
    /// </summary>
    internal void Changed(Conversation where, string text, bool isOwn)
    {
        if (isOwn && app.IsReading(where))
        {
            Say(text, interrupts: false, where: where);
        }
        else
        {
            WithMessages(where, text, isPersonal: isOwn);
        }
    }

    internal void Connection(ChatNetwork network, string text) =>
        Say(network.Server, $"{network.SpokenName}: {text}", WhyNot() ?? (!network.Preferences.SpeaksConnection ? IsOff("speech_connection") : IsOnlyPersonal ? OnlyPersonal : null));

    /// <summary>Whether others can read a private chat has changed, or could. Always worth knowing.</summary>
    internal void Encryption(Conversation where, string text) => Say(where, text, app.IsReading(where) ? null : WhyNotAudible(where));

    /// <summary>Somebody types, which can be heard while another program is in front too.</summary>
    internal void Typing(Conversation where, string nick)
    {
        // It is off as AppleCat comes, and then there is nothing to tell.
        if (where.HasTypingSpeech)
        {
            Say(where, TypingNotice(where, nick), WhyNotAudible(where) ?? where.WhyNotSpeaks ?? app.Quiet.WhyNotSpeech()
                ?? (app.IsActive || where.SpeaksTypingInBackground ? null : IsOff("speech_typing_background")));
        }
    }

    /// <summary>What is said then. It has the place, unless that is all that the user looks at.</summary>
    internal string TypingNotice(Conversation where, string nick)
    {
        if (app.IsReading(where) && where.Buffer.Parts.Count < 2)
        {
            return $"{nick} is typing";
        }

        // Two channels of the same name are told apart, whatever is chosen for networks.
        var network = OnNetwork(where);
        if (network.Length == 0 && app.Networks.Any(n => n != where.Network && n.Find(where.Name) is not null))
        {
            network = " on " + where.Network.SpokenName;
        }

        return $"{nick} is typing {(where.IsPrivate ? "to you" : "in " + where.SpokenTitle)}{network}";
    }

    /// <summary>Something was added to a message, such as a reaction to one of the user's, or what a link leads to.</summary>
    internal void Added(Conversation where, string text, bool isPersonal) => WithMessages(where, text, isPersonal);

    internal void Friend(ChatNetwork network, string text) => Say(network.Server, text + OnNetwork(network.Server),
        WhyNot() ?? (!network.Preferences.SpeaksFriends ? IsOff("speech_friends") : IsOnlyPersonal ? OnlyPersonal : app.Quiet.WhyNotSpeech()));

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
        if (_joined.Count > 0 && app.Clock.GetElapsedTime(_joinedAt) > JoinTime)
        {
            foreach (var network in _joined.Where(c => c.IsIn).Distinct().GroupBy(c => c.Network))
            {
                var names = network.Select(c => c.SpokenTitle).ToList();
                Connection(network.Key, names.Count > 5 ? $"joined {names.Count} channels" : "joined " + string.Join(", ", names));
            }

            _joined.Clear();
        }

        foreach (var (where, pace) in _paces.ToList())
        {
            var quiet = app.Clock.GetElapsedTime(pace.LastAt);
            if (pace.Held > 0 && (quiet > QuietTime || app.Clock.GetElapsedTime(pace.HeldSince) > LongestWait))
            {
                // Speech there may have been turned off since.
                Say(where, $"{Wording.Count(pace.Held, "more line", "more lines")} in {NameOf(where)}",
                    WhyNotAudible(where) ?? where.WhyNotSpeaks ?? app.Quiet.WhyNotSpeech() ?? (!where.IsPrivate && IsOnlyPersonal ? OnlyPersonal : null));
                pace.Held = 0;
            }

            // What is still held has to be told first, however short the time is.
            if (quiet > BusyTime(where) && pace.Held == 0)
            {
                _paces.Remove(where);
            }
        }
    }

    /// <summary>Speaks something that isn't about any line.</summary>
    public void Say(string text) => Say(text, interrupts: false);

    /// <summary>What was said last was this line, and nothing since.</summary>
    private ChatLine? _saidLine;

    private void Say(string text, bool interrupts, ChatLine? about = null, string? shown = null, Conversation? where = null)
    {
        // Most answers don't say what they are about, and then it can be anything in the open conversation.
        var isSecret = about?.IsSecret ?? (where ?? app.Current)?.HasSecrets ?? false;
        var changed = "";
        if ((app.IsQuiet ? "a script or plugin stopped the event"
            : app.IsHushed ? ChatApp.Hushed
            : app.AutoAway.IsLocked && !Preferences.SpeaksWhenLocked ? "the computer is locked, and the setting speech_locked is off"
            : (changed = isSecret && app.HidesFromScripts ? text : app.Extensions.OnSpoken(text) ?? "").Length == 0 ? "a script or plugin took its text away" : null) is { } why)
        {
            if (about is null)
            {
                app.Hearing.NotSpoken(where, text, why);
            }
            else
            {
                app.Hearing.NotSpoken(where, about, why);
            }

            return;
        }

        _saidLine = about;
        text = app.AutoAway.IsLocked && about is { IsSecret: true, IsChat: true } ? $"Encrypted message from {about.Sender}" : changed;
        Last = text;
        _said.Add((text, shown ?? text, isSecret));
        _back += _back > 0 ? 1 : 0;
        if (_said.Count > MostSaid)
        {
            _said.RemoveAt(0);
        }

        app.Hearing.Spoke();
        speaker.Say(text, interrupts, about);
    }

    /// <summary>What belongs to the messages of a conversation is heard where they are.</summary>
    private void WithMessages(Conversation where, string text, bool isPersonal) => Say(where, Placed(where, text),
        WhyNotAudible(where) ?? where.WhyNotSpeaks ?? app.Quiet.WhyNotSpeech() ?? (!isPersonal && IsOnlyPersonal ? OnlyPersonal : null)
        ?? (app.IsAt(where) ? null : !where.IsPrivate ? WhyNotPlace(where, isMessage: true) : where.Network.Preferences.SpeaksPrivateMessages ? null : IsOff("speech_private")));

    /// <summary>With the conversation first, unless the user is looking at it.</summary>
    private string Placed(Conversation where, string text) => app.IsReading(where) ? text : $"{NameOf(where)}: {text}";

    /// <summary>What a conversation that isn't open is called, with its network when it could be on another.</summary>
    internal string NameOf(Conversation where) => where.SpokenTitle + (where.IsTalk ? OnNetwork(where) : "");

    private string OnNetwork(Conversation where) => NetworkOf(where) is { Length: > 0 } network ? " on " + network : "";

    /// <summary>The network, when it is said with a conversation, or empty.</summary>
    private string NetworkOf(Conversation where) =>
        Preferences.SpokenNetwork == SpokenNetwork.Always || (Preferences.SpokenNetwork == SpokenNetwork.Several && app.Networks.Count(n => n.IsConnected) > 1)
            ? where.Network.SpokenName : "";

    /// <summary>Where the time goes in what is spoken now, which can depend on whether AppleCat is in front.</summary>
    private TimePlace SpokenTime => Preferences.SpokenTimeWhen switch
    {
        TimeWhen.Foreground when !app.IsActive => TimePlace.None,
        TimeWhen.Background when app.IsActive => TimePlace.None,
        _ => Preferences.SpokenTime,
    };

    /// <summary>
    /// A line with where it is from, unless the user is looking at that. In the background that isn't
    /// clear, so there it is always said.
    /// </summary>
    private string Whole(Conversation where, ChatLine line, bool isAnswer = false)
    {
        var isPrivate = where.IsPrivate || (line.Level & Levels.Msgs) != Levels.None;
        var isHere = app.IsReading(where);

        // The format for messages of the open conversation is only for those, so a {network} in it is
        // meant. The formats for actions and events serve everywhere, and would only repeat it here.
        var hasNetwork = where.IsTalk && (!isHere || line.Kind == LineKind.Message);
        var (channel, network) = (isHere || (isPrivate && line.IsChat) ? "" : where.SpokenTitle, hasNetwork ? NetworkOf(where) : "");
        return isAnswer ? app.Wording.Answered(line, where.Network.Config.SpeechFormats, channel, network, isPrivate && line.IsChat && !isHere)
            : app.Wording.Spoken(line, SpokenTime, where.Network.Config.SpeechFormats, channel, network, isPrivate && line.IsChat && !isHere, isContinued:
                Preferences.SpeaksNickOnce && line.IsContinued && line.Previous == _saidLine);
    }

    /// <summary>
    /// Whether to count a line instead of reading it. Messages only when the user wants that.
    /// People coming and going always, as hundreds can when servers lose each other.
    /// </summary>
    private bool IsTooBusy(Conversation where, bool isTraffic)
    {
        if (!where.SumsUp && !isTraffic)
        {
            return false;
        }

        if (!_paces.TryGetValue(where, out var pace))
        {
            _paces[where] = pace = new Pace();
        }

        var now = app.Clock.GetTimestamp();
        pace.LastAt = now;
        while (pace.Spoken.TryPeek(out var oldest) && app.Clock.GetElapsedTime(oldest) > BusyTime(where))
        {
            pace.Spoken.Dequeue();
        }

        // Once some are held, the rest are too, until they are summed up. Otherwise the order is lost.
        if (pace.Held == 0 && pace.Spoken.Count < where.Network.Preferences.BusyCount)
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
