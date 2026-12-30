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
using AppleCat.Irc.Session;

namespace AppleCat.Core;

/// <summary>Whom to answer when they want an Off-the-Record conversation. An answer shows them our key.</summary>
public enum OtrAnswer
{
    /// <summary>Those whose key was verified. Others ask first.</summary>
    Verified,
    Everyone,
    NoOne,
}

/// <summary>How far an Off-the-Record conversation is.</summary>
public enum OtrState
{
    Off,

    /// <summary>We asked for one, and nothing is sent until it starts.</summary>
    Waiting,
    On,

    /// <summary>The other side ended it. Nothing is sent until we end it too, or start again.</summary>
    Ended,
}

/// <summary>A key that somebody used with us on a network.</summary>
public sealed class OtrKnownKey
{
    public string Nick { get; set; } = "";

    public string Fingerprint { get; set; } = "";

    /// <summary>The user made sure that it is theirs.</summary>
    public bool IsVerified { get; set; }
}

/// <summary>Someone with whom there is a conversation, or was one that the user didn't end.</summary>
public sealed class OtrKeptChat
{
    public string Nick { get; set; } = "";

    /// <summary>The nick that their keys are remembered under, when they had another one before.</summary>
    public string FirstNick { get; set; } = "";
}

/// <summary>
/// Off-the-Record on one network: private chats that only the two programs can read, with proof of
/// who is there. It is for two people, so channels don't have it. A conversation outlives lost
/// connections and changed nicks, but not the program. After a start, nothing goes in plain text to
/// those who had one until the user says so.
/// </summary>
public sealed class Otr : IDisposable
{
    private const string ErrorMark = "?OTR Error:";
    private const string Action = "/me ";

    // What some programs hide at the end of ordinary messages, to say that they have OTR.
    private const string Tag = "\x20\x09\x20\x20\x09\x09\x09\x09\x20\x09\x20\x09\x20\x09\x20\x20";

    private static readonly TimeSpan WaitFor = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan AgreedFor = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan TellEvery = TimeSpan.FromMinutes(1);

    /// <summary>What someone else's program shows when it talks in a conversation that isn't there any more.</summary>
    private const string CantRead = ErrorMark + " Your encrypted message couldn't be read, because the Off-the-Record chat isn't there any more";

    /// <summary>How often someone may ask in a minute, and get an answer.</summary>
    private const int MostRequests = 5;

    /// <summary>How many people get to know in a minute that what they said couldn't be read.</summary>
    private const int MostComplaints = 10;

    /// <summary>How many long lines are waited for at once.</summary>
    private const int MostBegun = 100;

    /// <summary>How many of our own lines are remembered, which is more than the longest message has.</summary>
    private const int MostSent = 100;

    private readonly ChatNetwork _network;
    private readonly List<Person> _people = [];

    /// <summary>What came while the first key was made.</summary>
    private readonly List<(MessageEvent Event, OtrLine Line)> _held = [];
    private OtrEngine? _engine;
    private Task? _making;
    private int _lastId;
    private long _polledAt;
    private bool _isDisposed;

    internal Otr(ChatNetwork network)
    {
        (_network, _elsewhere, _missedUpTo) = (network, new(network.Names), new(network.Names));
        _complaints = new Few(network.App.Clock, MostComplaints, TellEvery);
        foreach (var kept in network.Config.OtrChats)
        {
            var person = PersonOf(kept.Nick, kept.FirstNick ?? "");
            (person.IsLost, person.EndedBy, person.IsFromBefore) = (true, OtrEnding.Closed, true);
        }
    }

    /// <summary>What ended a conversation, when it wasn't the other person.</summary>
    private enum OtrEnding
    {
        /// <summary>Someone else may have the nick now.</summary>
        Nick,
        NewKey,
        Closed,

        /// <summary>They think that it is still there, and we don't have it.</summary>
        Missing,
    }

    /// <summary>Someone we talk with, or did since the program started.</summary>
    private sealed class Person(string id, string nick, string firstNick)
    {
        /// <summary>What the engine calls them, whatever their nick becomes.</summary>
        public string Id { get; } = id;

        public string Nick { get; set; } = nick;

        /// <summary>The nick that their keys are remembered under.</summary>
        public string FirstNick { get; } = firstNick;

        /// <summary>Their keys as they were last read or saved, to know what is new.</summary>
        public HashSet<OtrFingerprint> SavedKeys { get; } = [];

        /// <summary>We asked them, or agreed to when they asked.</summary>
        public bool IsWanted { get; set; }

        /// <summary>When we did. They can still answer a while later, but not days after.</summary>
        public long? WantedAt { get; set; }

        /// <summary>
        /// There was a conversation under this nick, and there is none now. Nothing goes there as
        /// ordinary text until the user says so.
        /// </summary>
        public bool IsLost { get; set; }

        /// <summary>It was before this start, so someone else may have the nick by now.</summary>
        public bool IsFromBefore { get; set; }

        /// <summary>Why that is so.</summary>
        public OtrEnding EndedBy { get; set; }

        /// <summary>The user ended it here, so what is typed goes as it is, whatever still comes.</summary>
        public bool IsDone { get; set; }

        /// <summary>When the user was last told that they said something that can't be read.</summary>
        public long? MissedAt { get; set; }

        /// <summary>When their program was last told so.</summary>
        public long? ComplainedAt { get; set; }

        /// <summary>How often they asked lately.</summary>
        public Few? Requests { get; set; }

        public long? AskedAt { get; set; }

        /// <summary>It didn't start, and the user may be writing something that was meant to be secret.</summary>
        public bool HoldsNext { get; set; }

        /// <summary>When that was held back. The lines after it belong to it.</summary>
        public long? HeldAt { get; set; }

        /// <summary>When their program last said something that ours answered by itself. Starting takes a few lines each way.</summary>
        public long? AnsweredAt { get; set; }

        /// <summary>What they asked to verify us, empty for only a secret, or null.</summary>
        public string? Question { get; set; }

        /// <summary>When the user was last told that they want to talk, so that nobody can flood with it.</summary>
        public long? ToldAt { get; set; }
    }

    /// <summary>libotr is there. Without it there is no Off-the-Record.</summary>
    public static bool IsAvailable => LibOtr.IsAvailable;

    /// <summary>The fingerprint of our key on this network, or empty when it has none yet.</summary>
    public string Fingerprint => _engine?.Fingerprint ?? _network.Config.OtrFingerprint;

    public OtrState StateOf(string? nick) => Find(nick) is not { } person ? OtrState.Off
        : (_engine?.StateOf(person.Id) ?? LibOtr.MessageState.Plain) switch
        {
            LibOtr.MessageState.Encrypted => OtrState.On,
            _ when person.AskedAt is not null => OtrState.Waiting,
            LibOtr.MessageState.Finished => OtrState.Ended,
            _ when person.IsLost => OtrState.Ended,
            _ => OtrState.Off,
        };

    /// <summary>The key they use in this conversation, and whether it is verified. Null when there is none.</summary>
    public OtrFingerprint? KeyOf(string nick) => Find(nick) is { } person ? _engine?.Current(person.Id) : null;

    /// <summary>What they asked to verify us: their question, empty when they only want the secret, or null.</summary>
    public string? QuestionOf(string nick) => Find(nick) is { } person && _engine?.IsAsked(person.Id) == true ? person.Question ?? "" : null;

    /// <summary>Asks someone for an Off-the-Record conversation, or agrees to theirs.</summary>
    public async Task<bool> StartAsync(string nick)
    {
        if (!Can(nick))
        {
            return false;
        }

        if (!await PrepareAsync())
        {
            // What is typed next was probably meant to be encrypted.
            var unready = PersonOf(nick);
            (unready.HoldsNext, unready.HeldAt) = (true, null);
            return false;
        }

        var person = PersonOf(nick);
        person.IsWanted = true;
        person.HoldsNext = person.IsDone = false;
        person.AskedAt = person.WantedAt = _network.App.Clock.GetTimestamp();
        person.ToldAt = null;
        if (!await SendAsync(nick, ["?OTRv23?"]))
        {
            person.AskedAt = null;
            return false;
        }

        Tell(person, $"Asked {nick} for Off-the-Record. Nothing you type is sent until it starts{(StateOf(nick) == OtrState.On ? " again" : "")}");
        return true;
    }

    /// <summary>Ends it, so that what is said is ordinary again.</summary>
    public async Task<bool> EndAsync(string nick)
    {
        if (Find(nick) is not { } person || StateOf(nick) == OtrState.Off)
        {
            // That is an answer too, to whether the next message may go without it.
            Find(nick)?.HoldsNext = false;
            Find(nick)?.IsDone = true;
            _network.App.Announcer.Answer($"Off-the-Record isn't on with {nick}");
            return false;
        }

        var lines = _engine?.End(person.Id) ?? [];
        person.IsWanted = false;
        person.IsLost = false;
        person.IsDone = true;
        person.AskedAt = null;
        person.Question = null;
        NoteChats();
        Tell(person, $"Off-the-Record with {nick} is off. What you say isn't encrypted any more", SoundEvent.Unencrypted);
        return lines.IsEmpty || !_network.IsConnected || await SendAsync(nick, lines);
    }

    /// <summary>Ends them all, as the program closes. Otherwise others would talk to nobody.</summary>
    internal async Task EndAllAsync()
    {
        foreach (var person in _people.Where(p => _engine?.StateOf(p.Id) == LibOtr.MessageState.Encrypted).ToList())
        {
            var lines = _engine!.End(person.Id);
            (person.IsLost, person.EndedBy) = (true, OtrEnding.Closed);
            if (_network.IsConnected)
            {
                await SendAsync(person.Nick, lines);
            }
        }
    }

    /// <summary>Remembers that a key is theirs, or that it isn't sure.</summary>
    public bool SetVerified(string nick, bool isVerified)
    {
        if (Find(nick) is not { } person || _engine?.SetVerified(person.Id, isVerified) != true)
        {
            _network.App.Announcer.Answer($"Off-the-Record isn't on with {nick}");
            return false;
        }

        Save(person);
        Tell(person, isVerified ? $"The key of {nick} is verified" : $"The key of {nick} isn't verified any more");
        return true;
    }

    /// <summary>
    /// Has both programs compare a secret, without telling it to anyone who doesn't know it.
    /// Answers them if they asked for it.
    /// </summary>
    public async Task<bool> VerifyAsync(string nick, string? question, string secret)
    {
        if (Find(nick) is not { } person || _engine?.Verify(person.Id, question, secret) is not { } sent)
        {
            _network.App.Announcer.Answer($"Off-the-Record isn't on with {nick}");
            return false;
        }

        person.Question = null;
        _network.App.Announcer.Answer(sent.IsAnswer ? "Answered" : $"Asked {nick}");
        return await SendAsync(nick, sent.Lines);
    }

    public Task<bool> StopVerifyingAsync(string nick) =>
        Find(nick) is { } person && _engine is { } engine ? SendAsync(nick, engine.StopVerifying(person.Id)) : Task.FromResult(false);

    /// <summary>Makes a new key for this network. Everyone has to verify it again.</summary>
    public async Task<bool> MakeNewKeyAsync()
    {
        await EndAllAsync();
        var before = _people.Where(p => StateOf(p.Nick) != OtrState.Off).Select(p => (p.Nick, p.FirstNick)).ToList();
        _engine?.Dispose();
        _engine = null;
        _people.Clear();
        foreach (var (nick, firstNick) in before)
        {
            // What is typed there next was meant to be encrypted. Their keys are the same as before.
            var person = PersonOf(nick, firstNick);
            (person.IsLost, person.EndedBy) = (true, OtrEnding.NewKey);
            Tell(person, $"Off-the-Record with {nick} ended, because you have a new key. Nothing you type is sent until you type /otr init to start again, or /otr finish to go on without it", SoundEvent.Unencrypted);
        }

        // The old one stays until there is another.
        NoteChats();
        var old = _network.App.Secrets.Find(Secrets.OtrKey(_network.Config.Id));
        await (_making ??= MakeAsync(isAsked: true));
        if (_engine is null)
        {
            return false;
        }

        if (old is not null && _network.App.Secrets.Find(Secrets.OtrKey(_network.Config.Id)) == old)
        {
            _network.App.Announcer.Answer("The new key couldn't be saved, so you still have the old one: " + Fingerprint);
            return false;
        }

        _network.App.Announcer.Answer("Your new key is " + Fingerprint);
        return true;
    }

    /// <summary>What ended the conversation with someone, in words that go on a sentence.</summary>
    internal string WhyEnded(string nick) => Find(nick) is not { IsLost: true } person ? $"{nick} ended Off-the-Record" : person.EndedBy switch
    {
        OtrEnding.NewKey => $"Off-the-Record with {nick} ended when you made a new key",
        OtrEnding.Closed => $"Off-the-Record with {nick} ended when AppleCat closed",
        OtrEnding.Missing => $"the Off-the-Record chat with {nick} isn't there any more",
        _ => $"the nick {nick} changed hands during Off-the-Record",
    };

    /// <summary>Says something in a conversation that isn't <see cref="OtrState.Off"/>.</summary>
    internal async Task<bool> SayAsync(string nick, string text, MessageKind kind)
    {
        var state = StateOf(nick);
        var trouble = state switch
        {
            OtrState.Waiting => $"Not sent, because Off-the-Record with {nick} hasn't started yet. To send it without, type /otr finish first",
            OtrState.Ended => $"Not sent, because {WhyEnded(nick)}. Type /otr finish to go on without it, or /otr init to start again",

            // The keys that there are may be of no use to them any more, or the user wouldn't have asked.
            OtrState.On when Find(nick) is { AskedAt: not null } => $"Not sent, because Off-the-Record with {nick} hasn't started again yet",
            _ when kind == MessageKind.Notice => "Not sent, because Off-the-Record has no notices",

            // libotr would take it for a wish to start, and send that in its place.
            _ when LibOtr.TypeOf(text) == LibOtr.MessageType.Query => "Not sent, because a message with ?OTR? or ?OTRv in it can't be encrypted. Write it another way",
            _ when !_network.IsConnected => "Not connected",
            _ => null,
        };
        text = text.Replace("\0", "", StringComparison.Ordinal).Replace("\x01", "", StringComparison.Ordinal);
        if (trouble is null && Holds(nick))
        {
            return false;
        }

        if (trouble is null)
        {
            var lines = _engine!.Encrypt(PersonOf(nick).Id, kind == MessageKind.Action ? Action + text : text);
            if (lines.IsEmpty)
            {
                trouble = "Not sent, because it couldn't be encrypted";
            }
            else if (!await SendAsync(nick, lines))
            {
                return false;
            }
        }

        if (trouble is not null)
        {
            _network.App.Announcer.Answer(trouble);
            return false;
        }

        _network.ShowOwn(nick, text, kind);
        return true;
    }

    internal bool WouldHold(string nick) => Find(nick) is { HoldsNext: true } person
        && (person.HeldAt is not { } at || _network.App.Clock.GetElapsedTime(at) < TimeSpan.FromSeconds(1));

    /// <summary>
    /// Stops the first thing said after it didn't start: it was probably written for a chat that is
    /// encrypted, or that both can read.
    /// </summary>
    internal bool Holds(string nick)
    {
        if (Find(nick) is not { HoldsNext: true } person)
        {
            return false;
        }

        if (!WouldHold(nick))
        {
            person.HoldsNext = false;
            return false;
        }

        if (person.HeldAt is null)
        {
            person.HeldAt = _network.App.Clock.GetTimestamp();
            _network.App.Announcer.Answer(StateOf(nick) == OtrState.On
                ? $"Not sent, because Off-the-Record with {person.Nick} didn't start again, and {person.Nick} may not be able to read it. Send it again to send it with the old keys"
                : $"Not sent, because Off-the-Record with {person.Nick} didn't start. Send it again to send it without encryption");
        }

        return true;
    }

    /// <summary>
    /// Takes the lines of OTR out of what arrives. Returns what someone said, or null when it was
    /// only for the programs.
    /// </summary>
    internal MessageEvent? Take(MessageEvent e)
    {
        if (e.Kind != MessageKind.Message || e.Conversation is not { } nick || _network.Rules.IsChannel(nick) || e.Sender.IsServer)
        {
            return e;
        }

        // Only at the start, and only what programs write: people also write about it.
        if (OtrLine.Read(e.Text) is not { } line)
        {
            var tag = e.Text.IndexOf(Tag, StringComparison.Ordinal);
            return tag < 0 ? e : e with { Text = e.Text[..tag] + WithoutTag(e.Text[(tag + Tag.Length)..]) };
        }

        // Our own come back from the server, and from other programs of ours that have their own keys.
        if (e.IsOwn)
        {
            if (e.SendId is not null)
            {
                return e;
            }

            Saw(nick, e, line);
            return null;
        }

        line = WithKind(nick, line, e.IsHistory);
        if (IsForAnother(nick, line) || _network.IsIgnored(e.Sender, Levels.Msgs))
        {
            return null;
        }

        // Someone the user doesn't know waits with these too. They get no answer, and open no chat.
        // With whom there was a conversation is no stranger, though the chat may be closed.
        if (StateOf(nick) == OtrState.Off && _network.Strangers.Holds(e))
        {
            var isAbout = line.Kind is OtrLineKind.Data or OtrLineKind.Error || _network.App.Preferences.OtrAnswer != OtrAnswer.NoOne;
            if (isAbout && line.Kind != OtrLineKind.KeyExchange && !line.IsUnimportant)
            {
                _network.Strangers.Hold(e);
            }

            return null;
        }

        // The keys for old ones are gone, which is what OTR is for.
        if (e.IsHistory)
        {
            if (line is { Kind: OtrLineKind.Data, IsUnimportant: false })
            {
                MissBefore(nick, e.Time);
            }

            return null;
        }

        var person = PersonOf(nick);
        if (!IsAvailable || (!person.IsWanted && !MayAnswer(person)))
        {
            Refuse(person, e.Text, line);
            return null;
        }

        if (_engine is null && !Load())
        {
            if (IsKeyHidden || _held.Count >= MostBegun)
            {
                Refuse(person, e.Text, line);
                return null;
            }

            _held.Add((e, line));
            _ = PrepareAsync();
            return null;
        }

        if (line is { Kind: OtrLineKind.Request or OtrLineKind.Answer, IsLast: true } && !(person.Requests ??= new Few(_network.App.Clock, MostRequests, TellEvery)).Take())
        {
            return null;
        }

        if (line.Kind is not (OtrLineKind.Data or OtrLineKind.Error))
        {
            person.AnsweredAt = _network.App.Clock.GetTimestamp();
        }

        var (text, lines, news) = _engine!.Receive(person.Id, e.Text, isSaid: line is { Kind: OtrLineKind.Data, IsUnimportant: false });
        lines = [.. lines.Where(l => !l.StartsWith(ErrorMark, StringComparison.Ordinal) || MayComplain(person))];
        if (!lines.IsEmpty)
        {
            _ = SendAsync(nick, lines);
        }

        Save(person);
        foreach (var happened in news)
        {
            if (happened.News == OtrNews.Missed)
            {
                Miss(person, line);
                continue;
            }

            Handle(person, happened, isNewKey: news.Any(n => n.News == OtrNews.NewFingerprint));
        }

        if (text is null)
        {
            return null;
        }

        // Pieces that aren't Off-the-Record at all come back as they were.
        if (StateOf(nick) != OtrState.On || news.Any(n => n.News == OtrNews.NotEncrypted))
        {
            return e;
        }

        return text.StartsWith(Action, StringComparison.Ordinal) ? e with { Text = text[Action.Length..], Kind = MessageKind.Action, IsEncrypted = true }
            : e with { Text = text, IsEncrypted = true };
    }

    /// <summary>
    /// The person is still the same, so the conversation goes along. Not when the new nick was
    /// somebody else's (<paramref name="isTaken"/>): what is typed there is for that person.
    /// </summary>
    internal void Rename(string from, string to, bool isTaken)
    {
        if (_network.Names.Equals(from, to))
        {
            return;
        }

        Move(from, to, isTaken);
        NoteChats();
    }

    private void Move(string from, string to, bool isTaken)
    {
        // Whoever had that nick before is someone else. If we were talking, the user has to know.
        if (Find(to) is not null && StateOf(to) != OtrState.Off)
        {
            Lose(to);
            isTaken = true;
        }
        else if (Find(to) is { } other)
        {
            _people.Remove(other);
        }

        if (Find(from) is not { } person)
        {
            return;
        }

        if (StateOf(from) == OtrState.Off)
        {
            _people.Remove(person);
        }
        else if (isTaken)
        {
            Lose(from);
        }
        else
        {
            person.Nick = to;
            if (person.IsFromBefore)
            {
                // Nobody can tell whether it was them, so nothing goes to the old nick in plain text either.
                person.IsFromBefore = false;
                var left = PersonOf(from, person.FirstNick);
                (left.IsLost, left.EndedBy) = (true, person.EndedBy);
            }
        }
    }

    /// <summary>Ends what we had under a nick, and keeps ordinary text from going there unnoticed.</summary>
    private void Lose(string nick)
    {
        var person = Find(nick)!;
        if (!person.IsLost)
        {
            _engine?.End(person.Id);
            _people.Remove(person);
            person = PersonOf(nick);
            (person.IsLost, person.EndedBy) = (true, OtrEnding.Nick);
            Tell(person, $"Off-the-Record with {nick} ended, because the nick {nick} changed hands. Nothing you type is sent until you type /otr finish to go on without it, or /otr init to start again", SoundEvent.Unencrypted);
        }
    }

    /// <summary>Other programs may not know that we are still the same.</summary>
    internal void Renamed(string to)
    {
        foreach (var person in _people.Where(p => StateOf(p.Nick) == OtrState.On).ToList())
        {
            Tell(person, $"The program of {person.Nick} may not know that you are {to} now. If {person.Nick} can't read you, type /otr init");
        }
    }

    internal void Tick()
    {
        var clock = _network.App.Clock;
        if (_engine is { PollEvery: { } every } && clock.GetElapsedTime(_polledAt) >= every)
        {
            _polledAt = clock.GetTimestamp();
            _engine.Poll();
        }

        ForgetOld();

        foreach (var person in _people.Where(p => p.AskedAt is { } at && clock.GetElapsedTime(at) > WaitFor).ToList())
        {
            // One that was lost stays so, or what is typed next would go out for all to read.
            person.AskedAt = null;
            var state = StateOf(person.Nick);
            (person.HoldsNext, person.HeldAt) = (state != OtrState.Ended, null);
            if (state == OtrState.On)
            {
                Tell(person, $"{person.Nick} didn't answer, so Off-the-Record goes on as before. What you say is encrypted with the old keys, which {person.Nick} may not have any more");
                continue;
            }

            Tell(person, state == OtrState.Ended
                ? $"{person.Nick} didn't answer. Off-the-Record is still ended"
                : $"{person.Nick} didn't answer, so Off-the-Record isn't on. What you say isn't encrypted", SoundEvent.Unencrypted);
        }
    }

    /// <summary>Forgets that we agreed, and those that nothing came of, or anyone could fill the memory.</summary>
    private void ForgetOld()
    {
        var clock = _network.App.Clock;
        foreach (var (nick, _) in _elsewhere.Where(o => clock.GetElapsedTime(o.Value.At) > AgreedFor).ToList())
        {
            _elsewhere.Remove(nick);
        }

        bool IsRecent(long? at) => at is { } since && clock.GetElapsedTime(since) <= TellEvery;
        foreach (var person in _people.Where(p => p.AskedAt is null && !p.IsLost && !p.HoldsNext && !p.IsDone && !IsRecent(p.MissedAt) && !IsRecent(p.ComplainedAt)).ToList())
        {
            if (person.WantedAt is { } at && clock.GetElapsedTime(at) > AgreedFor && StateOf(person.Nick) == OtrState.Off)
            {
                (person.IsWanted, person.WantedAt) = (false, null);
            }

            // Half started, so forgetting them would mean that it never starts.
            if (person.AnsweredAt is { } answered && clock.GetElapsedTime(answered) <= WaitFor)
            {
                continue;
            }

            if (!person.IsWanted && (person.ToldAt is not { } told || clock.GetElapsedTime(told) > TellEvery) && StateOf(person.Nick) == OtrState.Off)
            {
                _people.Remove(person);
            }
        }
    }

    public void Dispose()
    {
        _isDisposed = true;
        _engine?.Dispose();
        _engine = null;
    }

    private Person? Find(string? nick) => _people.Find(p => _network.Names.Equals(p.Nick, nick));

    private Person PersonOf(string nick, string firstNick = "")
    {
        if (Find(nick) is { } known)
        {
            return known;
        }

        var person = new Person((++_lastId).ToString(System.Globalization.CultureInfo.InvariantCulture), nick, firstNick.Length > 0 ? firstNick : nick);
        _people.Add(person);
        Know(person);
        return person;
    }

    /// <summary>Tells the engine which keys are theirs.</summary>
    private void Know(Person person)
    {
        if (_engine is not null)
        {
            person.SavedKeys.Clear();
            person.SavedKeys.UnionWith(KnownKeys(person.FirstNick));
            _engine.Know(person.Id, person.SavedKeys);
        }
    }

    private IEnumerable<OtrFingerprint> KnownKeys(string nick) => _network.Config.OtrKeys
        .Where(k => _network.Names.Equals(k.Nick, nick)).Select(k => new OtrFingerprint(k.Fingerprint, k.IsVerified));

    private bool Can(string nick)
    {
        var trouble = !IsAvailable ? "Off-the-Record needs the library libotr, which isn't there"
            : _network.Rules.IsChannel(nick) || LineRedactor.IsService(nick) || _network.Names.Equals(nick, _network.Nick) ? "Off-the-Record is for private chats with one person"
            : null;
        if (trouble is not null)
        {
            _network.App.Announcer.Answer(trouble);
        }

        return trouble is null;
    }

    private bool MayAnswer(Person person) => _network.App.Preferences.OtrAnswer switch
    {
        OtrAnswer.Everyone => true,
        OtrAnswer.Verified => KnownKeys(person.Nick).Any(k => k.IsVerified),
        _ => false,
    };

    // ---- What was said in a conversation that isn't there.

    /// <summary>What the pieces of a long line are of, by who sends them.</summary>
    private readonly Dictionary<(string Nick, uint From, bool IsHistory), OtrLine> _begun = [];

    /// <summary>How far the user knows that something was said by someone, by their nick, while we were away.</summary>
    private readonly Dictionary<string, (DateTimeOffset Time, long ToldAt)> _missedUpTo;

    private readonly Few _complaints;

    /// <summary>Only the first piece of a long line says what it is, and the others are the same. Without the first, it is taken for something that was said.</summary>
    private OtrLine WithKind(string nick, OtrLine line, bool isHistory)
    {
        var key = (nick, line.From, isHistory);
        if (line.Kind != OtrLineKind.Piece)
        {
            if (!line.IsLast)
            {
                if (_begun.Count >= MostBegun)
                {
                    _begun.Clear();
                }

                _begun[key] = line;
            }

            return line;
        }

        var isKnown = _begun.TryGetValue(key, out var first);
        if (line.IsLast)
        {
            _begun.Remove(key);
        }

        return isKnown ? line with { Kind = first.Kind, IsUnimportant = first.IsUnimportant } : line with { Kind = OtrLineKind.Data };
    }

    /// <summary>
    /// They said something in a conversation that we don't have, as after this program ended without
    /// telling them. Nobody can read it any more, so both people have to know.
    /// </summary>
    private void Miss(Person person, OtrLine line)
    {
        var (clock, nick) = (_network.App.Clock, person.Nick);
        var isNews = person.MissedAt is not { } at || clock.GetElapsedTime(at) >= TellEvery;

        // Their program knows our number, or we their key, so there was one. What is typed next is meant for it.
        if (!person.IsLost && !person.IsDone && _engine?.StateOf(person.Id) is null or LibOtr.MessageState.Plain && (line.To != 0 || KnownKeys(person.FirstNick).Any()))
        {
            (person.IsLost, person.EndedBy, isNews) = (true, OtrEnding.Missing, true);
            NoteChats();
        }

        if (isNews)
        {
            person.MissedAt = clock.GetTimestamp();
            Tell(person, $"{nick} said something Off-the-Record that can't be read, because that chat isn't there any more. " + (StateOf(nick) switch
            {
                OtrState.Ended => "Nothing you type is sent until you type /otr init to start again, or /otr finish to go on without it",
                OtrState.Off when IsAvailable => "To start a new one, type /otr init",
                OtrState.Off => "To start a new one, AppleCat needs libotr",
                _ => $"Ask {nick} to say it again",
            }), SoundEvent.Private);
        }

        // Who isn't to get an answer gets this one only when they have talked with us.
        if ((line.To != 0 || _network.App.Preferences.OtrAnswer != OtrAnswer.NoOne) && MayComplain(person))
        {
            _ = SendAsync(nick, [CantRead]);
        }
    }

    /// <summary>Whether someone's program may be told that we can't read it. Nobody can have us say so again and again.</summary>
    private bool MayComplain(Person person)
    {
        var clock = _network.App.Clock;
        if ((person.ComplainedAt is { } at && clock.GetElapsedTime(at) < TellEvery) || !_complaints.Take())
        {
            return false;
        }

        person.ComplainedAt = clock.GetTimestamp();
        return true;
    }

    /// <summary>
    /// Something was said while we weren't connected, and a bouncer or the server plays it now. It is
    /// told once, however often it is played, and their program isn't bothered with it.
    /// </summary>
    private void MissBefore(string nick, DateTimeOffset time)
    {
        var clock = _network.App.Clock;
        var its = _network.Config.Conversations.Find(c => _network.Names.Equals(c.Name, nick));
        var isKnown = _missedUpTo.TryGetValue(nick, out var known);
        time = time > _network.ServerTime ? _network.ServerTime : time;
        if (time <= its?.CaughtUpTo || time <= its?.ClosedAt || (isKnown && time <= known.Time))
        {
            return;
        }

        var isNews = !isKnown || clock.GetElapsedTime(known.ToldAt) >= TellEvery;
        _missedUpTo[nick] = (time, isNews ? clock.GetTimestamp() : known.ToldAt);
        if (isNews)
        {
            Tell(PersonOf(nick), $"{nick} said something Off-the-Record before you connected, which can't be read now. Ask {nick} to say it again");
        }
    }

    /// <summary>Keeps with whom there is a conversation, or was one that the user didn't end yet.</summary>
    private void NoteChats()
    {
        var nicks = _people.Where(p => p.IsLost || _engine?.StateOf(p.Id) is LibOtr.MessageState.Encrypted or LibOtr.MessageState.Finished).Select(p => (p.Nick, p.FirstNick)).ToList();
        if (!nicks.SequenceEqual(_network.Config.OtrChats.Select(c => (c.Nick, c.FirstNick))))
        {
            _network.Config.OtrChats = [.. nicks.Select(n => new OtrKeptChat { Nick = n.Nick, FirstNick = n.FirstNick })];
            _network.App.SaveSoon();
        }
    }

    // ---- Other programs of the same user, behind the same bouncer or with the same account.

    /// <summary>What another program of ours sent to someone, by their nick: its number, or 0 without one, and when.</summary>
    private readonly Dictionary<string, (uint Program, long At)> _elsewhere;

    /// <summary>The newest that we sent ourselves, as the server can say them back to us.</summary>
    private readonly Queue<string> _sent = [];

    /// <summary>
    /// A line that went out under our nick. When it isn't from here, another program of ours is
    /// talking with them, and what comes back is for that one.
    /// </summary>
    private void Saw(string nick, MessageEvent e, OtrLine line)
    {
        if (!e.IsHistory && line.Kind != OtrLineKind.Error && !_sent.Contains(e.Text))
        {
            _elsewhere[nick] = (line.From, _network.App.Clock.GetTimestamp());
        }
    }

    /// <summary>
    /// Whether a line is for another program of ours. Since version 3 they say which one they mean.
    /// The first answer to someone who asked doesn't, and neither does version 2.
    /// </summary>
    private bool IsForAnother(string nick, OtrLine line)
    {
        if (line.To != 0 && line.To != _network.Config.OtrInstance)
        {
            return true;
        }

        var person = Find(nick);
        return _elsewhere.TryGetValue(nick, out var other) && _network.App.Clock.GetElapsedTime(other.At) <= AgreedFor && StateOf(nick) != OtrState.On && line.Kind switch
        {
            OtrLineKind.Answer => person is not { IsWanted: true },
            OtrLineKind.Data => other.Program == line.To && person?.AskedAt is null
                && !(person?.AnsweredAt is { } at && _network.App.Clock.GetElapsedTime(at) <= WaitFor),
            _ => false,
        };
    }

    /// <summary>Tells what a line was about that waited until the user took it. Whoever sent it may be gone by now, so they get no answer.</summary>
    internal void HearHeld(MessageEvent e, OtrLine line)
    {
        var person = PersonOf(e.Sender.Name);
        if (line.Kind is OtrLineKind.Data or OtrLineKind.Piece)
        {
            Tell(person, $"{person.Nick} said something Off-the-Record that can't be read, because there is no such chat here. To start one, type /otr init");
        }
        else
        {
            Refuse(person, e.Text, line);
        }
    }

    /// <summary>Someone wants to talk, or thinks we do already. They don't get an answer, as that would show our key.</summary>
    private void Refuse(Person person, string line, OtrLine about)
    {
        // Nobody said anything with these, and they are for whoever began.
        if (about.Kind == OtrLineKind.KeyExchange || about.IsUnimportant)
        {
            return;
        }

        if (about.Kind == OtrLineKind.Data)
        {
            Miss(person, about);
            return;
        }

        var clock = _network.App.Clock;
        if (_network.App.Preferences.OtrAnswer == OtrAnswer.NoOne || (person.ToldAt is { } at && clock.GetElapsedTime(at) < TellEvery))
        {
            return;
        }

        person.ToldAt = clock.GetTimestamp();
        if (about.Kind == OtrLineKind.Error)
        {
            Tell(person, $"The program of {person.Nick} says: {line[ErrorMark.Length..].Trim()}");
            return;
        }

        Tell(person, !IsAvailable ? $"{person.Nick} wants to start OTR, which needs libotr"
            : $"{person.Nick} wants to start OTR. Accept with /otr init", SoundEvent.Private);
    }

    private void Handle(Person person, OtrHappened happened, bool isNewKey)
    {
        var nick = person.Nick;
        switch (happened.News)
        {
            case OtrNews.Started:
                person.AskedAt = null;
                person.IsWanted = true;
                person.IsLost = person.IsFromBefore = person.HoldsNext = person.IsDone = false;
                NoteChats();
                var isVerified = _engine!.Current(person.Id) is { IsVerified: true };
                Tell(person, isVerified ? $"Off-the-Record with {nick} is on, and it is verified that it is {nick}"
                    : isNewKey && _engine.Known(person.Id).Length > 1 ? $"Off-the-Record with {nick} is on, but with another key than before. It may be someone else"
                    : $"Off-the-Record with {nick} is on. It isn't verified that it is {nick}", SoundEvent.Encrypted);
                break;
            case OtrNews.EndedByThem:
                person.IsWanted = false;
                person.Question = null;
                Tell(person, $"{nick} ended Off-the-Record. Nothing you type is sent until you type /otr finish to go on without it, or /otr init to start again", SoundEvent.Unencrypted);
                break;
            case OtrNews.NotEncrypted:
                Tell(person, $"The next message of {nick} wasn't encrypted");
                break;
            case OtrNews.Resent:
                Tell(person, $"Your last message to {nick} was sent again, encrypted");
                break;
            case OtrNews.Unreadable:
                Tell(person, $"An encrypted message of {nick} couldn't be read");
                break;
            case OtrNews.Error:
                var text = happened.Text.StartsWith(ErrorMark, StringComparison.Ordinal) ? happened.Text[ErrorMark.Length..] : happened.Text;
                Tell(person, text.Trim().Length == 0 ? $"Off-the-Record with {nick} couldn't be started"
                    : $"The program of {nick} says: {text.Trim()}" + (StateOf(nick) == OtrState.On ? $"{(text.TrimEnd().EndsWith('.') ? "" : ".")} If {nick} can't read you, type /otr init to start again" : ""));
                break;
            case OtrNews.AskedForAnswer:
                person.Question = happened.Text;
                Tell(person, $"{nick} asks, to make sure that it is you: {happened.Text} Answer with /otr auth ANSWER", SoundEvent.Private);
                break;
            case OtrNews.AskedForSecret:
                person.Question = "";
                Tell(person, $"{nick} wants to make sure that it is you, with a secret that you both know. Type /otr auth SECRET", SoundEvent.Private);
                break;
            case OtrNews.Verified:
                Tell(person, $"{nick} knows the secret, so it is verified that it is {nick}");
                break;
            case OtrNews.AnsweredThem:
                Tell(person, $"{nick} verified you");
                break;
            case OtrNews.NotVerified:
                Tell(person, $"The secrets were different, so it isn't verified that it is {nick}");
                break;
            case OtrNews.VerifyingStopped:
                person.Question = null;
                Tell(person, $"Verifying with {nick} was stopped");
                break;
            default:
                break;
        }
    }

    private void Tell(Person person, string text, SoundEvent? sound = null)
    {
        var chat = _network.OpenChat(person.Nick);
        _network.Tell(chat, LineKind.Info, Levels.ClientNotice, text, isSaid: false);
        chat.StateChanged();
        _network.App.Announcer.Encryption(chat, text);
        if (sound is { } made)
        {
            _network.App.Sound(made, chat);
        }
    }

    /// <summary>What goes out just now.</summary>
    private Task _sending = Task.CompletedTask;

    /// <summary>
    /// Sends lines after all that came before. The pieces of two lines must not mix: the other
    /// program would read neither, such as what is typed while the last line of starting still goes out.
    /// </summary>
    private Task<bool> SendAsync(string nick, IEnumerable<string> lines)
    {
        var sending = SendAfterAsync(_sending, nick, lines);
        _sending = sending;
        return sending;
    }

    private async Task<bool> SendAfterAsync(Task before, string nick, IEnumerable<string> lines)
    {
        await before.ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
        foreach (var line in lines)
        {
            _sent.Enqueue(line);
            if (_sent.Count > MostSent)
            {
                _sent.Dequeue();
            }

            if (!await _network.SendAsync("PRIVMSG", NetworkNames.OnServer(nick), line))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>What fits in a line, whatever the server puts before it when it passes it on.</summary>
    private int LongestTo(string id)
    {
        const int LongestUser = 20;
        const int LongestHost = 64;
        var nick = _people.Find(p => p.Id == id)?.Nick ?? "";
        var used = ":!@ PRIVMSG  :\r\n".Length + _network.Nick.Length + LongestUser + LongestHost + System.Text.Encoding.UTF8.GetByteCount(nick);
        return Math.Max(_network.Rules.LineLength - used, 200);
    }

    // ---- Keys.

    private static string WithoutTag(string rest)
    {
        const int Version = 8;
        while (rest.Length >= Version && rest.AsSpan(0, Version).IndexOfAnyExcept(' ', '\t') < 0)
        {
            rest = rest[Version..];
        }

        return rest;
    }

    /// <summary>Gets everything ready, which takes a moment when there is no key yet.</summary>
    private async Task<bool> PrepareAsync()
    {
        if (_engine is not null || Load())
        {
            return true;
        }

        if (_making is null && IsKeyHidden)
        {
            _network.App.Announcer.Answer("Your Off-the-Record key can't be read now, so Off-the-Record can't start. If this computer's keyring is locked, unlock it and start AppleCat again. "
                + "If the key is gone for good, /otr newkey makes another, and others have to verify you again");
            return false;
        }

        await (_making ??= MakeAsync(isAsked: false));
        return _engine is not null;
    }

    /// <summary>
    /// There was a key, or may be one, and it can't be read. With another one in its place, others would
    /// learn to take changed keys for something usual.
    /// </summary>
    private bool IsKeyHidden => Secrets.OtrKey(_network.Config.Id) is var name && _network.App.Secrets is var all && all.Find(name) is null
        && all.MayHave(name) && (_network.Config.OtrFingerprint.Length > 0 || all.Names.Contains(name));

    /// <summary>Makes a key. When the user asked for another one (<paramref name="isAsked"/>), nothing was lost.</summary>
    private async Task MakeAsync(bool isAsked)
    {
        try
        {
            // So that this isn't over before it is known that it runs.
            await Task.Yield();
            var key = await Task.Run(OtrEngine.MakeKey);
            if (_isDisposed)
            {
                return;
            }

            var name = Secrets.OtrKey(_network.Config.Id);
            _network.App.Secrets.Keep(name, key);
            if (!Load(isMade: true, isAsked))
            {
                _network.App.Announcer.Answer("The new Off-the-Record key couldn't be saved, so Off-the-Record can't start");
            }
            else if (!_network.App.Secrets.IsKept(name))
            {
                _network.Tell(null, LineKind.Error, Levels.ClientError, "Your new Off-the-Record key can't be saved, so it is forgotten when AppleCat closes. Others would have to verify you again then");
            }
        }
        catch (InvalidOperationException e)
        {
            _network.App.Announcer.Answer(e.Message);
        }
        finally
        {
            _making = null;
            var held = _held.ToList();
            _held.Clear();
            foreach (var (happened, line) in _isDisposed ? [] : held)
            {
                if (_engine is not null)
                {
                    _network.HandleNamed(happened);
                }
                else
                {
                    Refuse(PersonOf(happened.Conversation!), happened.Text, line);
                }
            }
        }
    }

    private bool Load(bool isMade = false, bool isAsked = false)
    {
        var config = _network.Config;

        // While another one is made, the old one isn't to be used any more.
        if (!IsAvailable || _isDisposed || (_making is not null && !isMade) || _network.App.Secrets.Find(Secrets.OtrKey(config.Id)) is not { } key)
        {
            return false;
        }

        if (config.OtrInstance == 0)
        {
            config.OtrInstance = LibOtr.NewInstance();
        }

        try
        {
            _engine = new OtrEngine(key, config.OtrInstance, LongestTo);
        }
        catch (InvalidOperationException)
        {
            // It is of no use to anyone. The next one gets said below.
            return false;
        }

        foreach (var person in _people)
        {
            Know(person);
        }

        var fingerprint = _engine.Fingerprint ?? "";
        if (!isAsked && config.OtrFingerprint.Length > 0 && config.OtrFingerprint != fingerprint)
        {
            _network.Tell(null, LineKind.Error, Levels.ClientError, "Your Off-the-Record key was lost or damaged, so you have a new one. Others have to verify you again");
        }

        // One that is forgotten soon isn't what the next one is compared with.
        if (_network.App.Secrets.IsKept(Secrets.OtrKey(config.Id)))
        {
            config.OtrFingerprint = fingerprint;
        }

        _network.App.SaveSoon();
        return true;
    }

    private void Save(Person person)
    {
        // Someone else can have had the same nick at first. Only what is new here is written, or what the
        // user said of a key in one chat would be undone by the other.
        var news = _engine!.Known(person.Id).Where(k => !person.SavedKeys.Contains(k)).ToList();
        if (news.Count == 0)
        {
            return;
        }

        var saved = _network.Config.OtrKeys;
        saved.RemoveAll(k => _network.Names.Equals(k.Nick, person.FirstNick) && news.Exists(n => n.Fingerprint == k.Fingerprint));
        saved.AddRange(news.Select(k => new OtrKnownKey { Nick = person.FirstNick, Fingerprint = k.Fingerprint, IsVerified = k.IsVerified }));
        foreach (var same in _people.Where(p => _network.Names.Equals(p.FirstNick, person.FirstNick)))
        {
            Know(same);
        }

        _network.App.SaveSoon();
    }
}
