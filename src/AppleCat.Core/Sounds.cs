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

namespace AppleCat.Core;

/// <summary>Everything that has a sound. The name is also the name of its file.</summary>
public enum SoundEvent
{
    Message,
    OwnMessage,
    Action,
    OwnAction,
    Notice,
    OwnNotice,
    Private,
    OwnPrivate,
    Mention,
    HighlightWord,
    Reacted,
    OwnReaction,
    Typing,
    Away,
    Ctcp,
    GoneAway,
    Back,
    OwnAway,
    OwnBack,
    Join,
    Part,
    Quit,
    Netsplit,
    Kick,
    OwnKick,
    OwnBan,
    OwnUnban,
    OwnOp,
    OwnDeop,
    OwnVoice,
    OwnDevoice,
    OwnTopic,
    OwnInvite,
    OwnNick,
    Nick,
    Topic,
    Knock,
    Kicked,
    Banned,
    Locked,
    Invite,
    Op,
    Deop,
    Voice,
    Devoice,
    Identify,
    Identified,
    IdentifyFailed,
    Memo,
    Connected,
    Disconnected,
    ConnectFailed,
    SendFailed,
    LagHigh,
    LagOk,
    NotifyOnline,
    NotifyOffline,
    DccOffer,
    DccDone,
    DccFailed,
    Encrypted,
    Unencrypted,
    SnoteConnect,
    SnoteExit,
    SnoteAlert,
    Snote,
    Wallops,
    BufferOpened,
    BufferClosed,
    OwnJoin,
    OwnPart,
    CommandFailed,
    UploadDone,
    Switched,
    Copied,
    Edge,
    Reminder,
    SwitchedPrivate,
    SwitchedChannel,
    SwitchedBack,
    SwitchedShared,
    SwitchedItem,
    SwitchedStatus,
    SwitchedWindow,
    SwitchedEncrypted,
    SwitchedSplit,
}

/// <summary>The conversations whose messages and events have a sound.</summary>
public enum SoundPlace
{
    /// <summary>The one that is open.</summary>
    Current,
    All,
}

/// <summary>How a sound is held back when many come at once.</summary>
internal enum SoundRule
{
    /// <summary>Never held back.</summary>
    Free,
    Usual,

    /// <summary>A mention or private message, which has a pace of its own.</summary>
    Personal,
    Important,
}

/// <summary>What is known about a sound. <paramref name="HasPlace"/>: it sounds only for some conversations.</summary>
public sealed record SoundInfo(SoundEvent Event, string Group, string Name, bool IsUsuallyOn, bool HasPlace)
{
    internal SoundRule Rule { get; init; } = SoundRule.Usual;

    /// <summary>The name of its file, without the ending: "own_message" for OwnMessage.</summary>
    public string File { get; } = string.Concat(Event.ToString().Select((c, i) =>
        char.IsUpper(c) ? (i > 0 ? "_" : "") + char.ToLowerInvariant(c) : c.ToString()));
}

/// <summary>All sounds, in the order of the settings.</summary>
public static class Sounds
{
    public static ImmutableArray<SoundInfo> All { get; } =
    [
        In(SoundEvent.Message, "Messages", "Channel message"),
        Free(SoundEvent.OwnMessage, "Messages", "Your message"),
        In(SoundEvent.Action, "Messages", "Action"),
        Free(SoundEvent.OwnAction, "Messages", "Your action"),
        In(SoundEvent.Notice, "Messages", "Notice"),
        Free(SoundEvent.OwnNotice, "Messages", "Your notice"),
        new(SoundEvent.Private, "Messages", "Private message", true, false) { Rule = SoundRule.Personal },
        Free(SoundEvent.OwnPrivate, "Messages", "Your private message"),
        new(SoundEvent.Mention, "Messages", "Mention", true, false) { Rule = SoundRule.Personal },
        new(SoundEvent.HighlightWord, "Messages", "Highlight word", true, false) { Rule = SoundRule.Personal },
        Free(SoundEvent.Reacted, "Messages", "Reaction to you"),
        Free(SoundEvent.OwnReaction, "Messages", "Your reaction"),
        In(SoundEvent.Typing, "Messages", "Typing"),
        Free(SoundEvent.Reminder, "Messages", "Reminder of a missed mention") with { IsUsuallyOn = false },
        Anywhere(SoundEvent.Away, "Messages", "Away reply", isOn: false),
        Anywhere(SoundEvent.Ctcp, "Messages", "CTCP request", isOn: false),
        In(SoundEvent.Join, "Channels", "Join"),
        In(SoundEvent.Part, "Channels", "Part"),
        In(SoundEvent.Quit, "Channels", "Quit"),
        In(SoundEvent.Netsplit, "Channels", "Netsplit"),
        In(SoundEvent.Kick, "Channels", "Kick"),
        Free(SoundEvent.OwnKick, "Channels", "You kick someone"),
        Free(SoundEvent.OwnBan, "Channels", "You ban or mute someone"),
        Free(SoundEvent.OwnUnban, "Channels", "You lift a ban or mute"),
        Free(SoundEvent.OwnOp, "Channels", "You op someone"),
        Free(SoundEvent.OwnDeop, "Channels", "You deop someone"),
        Free(SoundEvent.OwnVoice, "Channels", "You voice someone"),
        Free(SoundEvent.OwnDevoice, "Channels", "You devoice someone"),
        Free(SoundEvent.OwnTopic, "Channels", "You change the topic"),
        Free(SoundEvent.OwnInvite, "Channels", "You invite someone"),
        In(SoundEvent.Nick, "Channels", "Nick change"),
        In(SoundEvent.Topic, "Channels", "Topic change"),
        Anywhere(SoundEvent.Knock, "Channels", "Knock"),
        In(SoundEvent.GoneAway, "Channels", "Someone goes away") with { IsUsuallyOn = false },
        In(SoundEvent.Back, "Channels", "Someone comes back") with { IsUsuallyOn = false },
        Free(SoundEvent.OwnJoin, "You", "You join a channel"),
        Free(SoundEvent.OwnPart, "You", "You leave a channel"),
        Important(SoundEvent.Kicked, "You", "You are kicked"),
        Important(SoundEvent.Banned, "You", "You are banned from a channel"),
        Important(SoundEvent.Locked, "You", "You can't join a channel"),
        Anywhere(SoundEvent.Invite, "You", "Invite"),
        Anywhere(SoundEvent.Op, "You", "You are opped"),
        Anywhere(SoundEvent.Deop, "You", "You are deopped"),
        Anywhere(SoundEvent.Voice, "You", "You are voiced"),
        Anywhere(SoundEvent.Devoice, "You", "You are devoiced"),
        Free(SoundEvent.OwnNick, "You", "You change your nick"),
        Anywhere(SoundEvent.OwnAway, "You", "You are marked away", isOn: false),
        Anywhere(SoundEvent.OwnBack, "You", "You are back from away", isOn: false),
        Anywhere(SoundEvent.Identify, "Account", "NickServ asks you to identify"),
        Important(SoundEvent.Identified, "Account", "Logged in"),
        Important(SoundEvent.IdentifyFailed, "Account", "Login failed"),
        Anywhere(SoundEvent.Memo, "Account", "Memo"),
        Free(SoundEvent.Connected, "Connection", "Connected"),
        Free(SoundEvent.Disconnected, "Connection", "Connection lost"),
        Important(SoundEvent.ConnectFailed, "Connection", "Couldn't connect", isOn: false),
        Important(SoundEvent.SendFailed, "Connection", "Message not sent", isOn: false),
        Anywhere(SoundEvent.LagHigh, "Connection", "High lag", isOn: false),
        Anywhere(SoundEvent.LagOk, "Connection", "Lag back to normal", isOn: false),
        Anywhere(SoundEvent.NotifyOnline, "Friends and files", "Friend online"),
        Anywhere(SoundEvent.NotifyOffline, "Friends and files", "Friend offline"),
        Anywhere(SoundEvent.DccOffer, "Friends and files", "File offered"),
        Free(SoundEvent.DccDone, "Friends and files", "File transfer complete"),
        Free(SoundEvent.DccFailed, "Friends and files", "File transfer failed"),
        Free(SoundEvent.UploadDone, "Friends and files", "Upload complete"),
        Free(SoundEvent.Encrypted, "Encryption", "Encryption turned on"),
        Free(SoundEvent.Unencrypted, "Encryption", "Encryption turned off"),
        Anywhere(SoundEvent.SnoteConnect, "Server notices", "Someone connects to the server"),
        Anywhere(SoundEvent.SnoteExit, "Server notices", "Someone leaves the server"),
        Anywhere(SoundEvent.SnoteAlert, "Server notices", "Kill, ban or flood"),
        Anywhere(SoundEvent.Snote, "Server notices", "Other server notice"),
        Anywhere(SoundEvent.Wallops, "Server notices", "Wallops", isOn: false),
        Free(SoundEvent.BufferOpened, "Buffers and commands", "You open a buffer"),
        Free(SoundEvent.BufferClosed, "Buffers and commands", "You close a buffer"),
        Free(SoundEvent.CommandFailed, "Buffers and commands", "A command didn't work"),
        Free(SoundEvent.Switched, "Buffers and commands", "You go to another buffer") with { IsUsuallyOn = false },
        Free(SoundEvent.SwitchedPrivate, "Buffers and commands", "You go to a private chat") with { IsUsuallyOn = false },
        Free(SoundEvent.SwitchedEncrypted, "Buffers and commands", "You go to an encrypted private chat") with { IsUsuallyOn = false },
        Free(SoundEvent.SwitchedChannel, "Buffers and commands", "You go to a channel") with { IsUsuallyOn = false },
        Free(SoundEvent.SwitchedShared, "Buffers and commands", "You go to a buffer with several channels") with { IsUsuallyOn = false },
        Free(SoundEvent.SwitchedItem, "Buffers and commands", "You go to another channel in the same buffer") with { IsUsuallyOn = false },
        Free(SoundEvent.SwitchedStatus, "Buffers and commands", "You go to a Status window") with { IsUsuallyOn = false },
        Free(SoundEvent.SwitchedWindow, "Buffers and commands", "You go to a buffer of your own without a channel") with { IsUsuallyOn = false },
        Free(SoundEvent.SwitchedSplit, "Buffers and commands", "You go to another split") with { IsUsuallyOn = false },
        Free(SoundEvent.SwitchedBack, "Buffers and commands", "You go back to where you were") with { IsUsuallyOn = false },
        Free(SoundEvent.Copied, "Buffers and commands", "Something is copied") with { IsUsuallyOn = false },
        Free(SoundEvent.Edge, "Buffers and commands", "First or last message") with { IsUsuallyOn = false },
    ];

    private static readonly ImmutableDictionary<SoundEvent, SoundInfo> ByEvent = All.ToImmutableDictionary(s => s.Event);

    public static SoundInfo Of(SoundEvent sound) => ByEvent[sound];

    public static bool IsOn(Preferences preferences, SoundEvent sound) =>
        SoundProfiles.IsOn(preferences, sound);

    /// <summary>Turns a sound on or off, and forgets the choice when it is the usual one.</summary>
    public static void Switch(IDictionary<SoundEvent, bool> switches, SoundEvent sound, bool isOn)
    {
        if (isOn == Of(sound).IsUsuallyOn)
        {
            switches.Remove(sound);
        }
        else
        {
            switches[sound] = isOn;
        }
    }

    private static SoundInfo In(SoundEvent sound, string group, string name) => new(sound, group, name, true, true);

    private static SoundInfo Anywhere(SoundEvent sound, string group, string name, bool isOn = true) => new(sound, group, name, isOn, false);

    private static SoundInfo Free(SoundEvent sound, string group, string name) => new(sound, group, name, true, false) { Rule = SoundRule.Free };

    private static SoundInfo Important(SoundEvent sound, string group, string name, bool isOn = true) =>
        new(sound, group, name, isOn, false) { Rule = SoundRule.Important };
}

/// <summary>Keeps sounds from piling up. Asked for each one that would play.</summary>
internal sealed class SoundGate(Func<Preferences> preferences, TimeProvider clock)
{
    private static readonly TimeSpan SameGap = TimeSpan.FromMilliseconds(250);

    /// <summary>Catching up is over when nothing missed has come for this long.</summary>
    private static readonly TimeSpan CatchUpEnd = TimeSpan.FromSeconds(30);

    private readonly Dictionary<SoundEvent, long> _lastOf = [];
    private readonly Queue<long> _personal = new();
    private readonly Queue<long> _usual = new();
    private long? _lastPersonal;
    private long? _lastPersonalSeen;
    private long? _lastMissed;
    private bool _isFlooded;

    /// <summary>Whether a sound may play now. <paramref name="age"/> is how old the message is.</summary>
    public bool Lets(SoundEvent sound, TimeSpan age = default)
    {
        var p = preferences();
        var rule = Sounds.Of(sound).Rule;
        if (rule == SoundRule.Free)
        {
            return true;
        }

        if (rule == SoundRule.Personal && p.LimitsSounds && !LetsPersonal(p, age))
        {
            return false;
        }

        var isImportant = rule == SoundRule.Important && p.AlwaysPlaysImportant;
        var gap = TimeSpan.FromMilliseconds(p.SoundGap);
        while (_usual.TryPeek(out var oldest) && Since(oldest) >= gap)
        {
            _usual.Dequeue();
        }

        if (p.LimitsSounds && !isImportant)
        {
            var sameGap = rule != SoundRule.Personal && gap > SameGap ? gap : SameGap;
            if (Since(_lastOf.TryGetValue(sound, out var same) ? same : null) < sameGap
                || (rule != SoundRule.Personal && _usual.Count >= p.SoundsTogether))
            {
                return false;
            }
        }

        var now = clock.GetTimestamp();
        _lastOf[sound] = now;
        if (rule == SoundRule.Personal)
        {
            _lastPersonal = now;
            _personal.Enqueue(now);
        }
        else
        {
            _usual.Enqueue(now);
        }

        return true;
    }

    private bool LetsPersonal(Preferences p, TimeSpan age)
    {
        // Every one counts for the lull, heard or not.
        var hasLull = Since(_lastPersonalSeen) >= TimeSpan.FromSeconds(p.FloodLull);
        _lastPersonalSeen = clock.GetTimestamp();
        if (_isFlooded && hasLull)
        {
            _isFlooded = false;
            _personal.Clear();
        }

        if (age > TimeSpan.FromMinutes(p.MissedMinutes) && !p.PlaysEveryMissed)
        {
            var isFirst = Since(_lastMissed) >= CatchUpEnd;
            _lastMissed = clock.GetTimestamp();
            if (!isFirst || !p.PlaysMissedSound)
            {
                return false;
            }
        }

        while (_personal.TryPeek(out var oldest) && Since(oldest) >= TimeSpan.FromSeconds(p.FloodSeconds))
        {
            _personal.Dequeue();
        }

        if (p.QuietsFloods && (_isFlooded || _personal.Count >= Math.Max(1, p.FloodCount)))
        {
            _isFlooded = true;
            return false;
        }

        return Since(_lastPersonal) >= TimeSpan.FromMilliseconds(p.AlertGap);
    }

    private TimeSpan Since(long? time) => time is { } at ? clock.GetElapsedTime(at) : TimeSpan.MaxValue;
}

/// <summary>What services and servers mean by what they write.</summary>
internal static class Remarks
{
    private static readonly string[] Failed =
        ["invalid password", "password incorrect", "incorrect password", "wrong password", "authentication failed", "identify failed", "access denied"];

    private static readonly string[] Identified =
    [
        "now identified", "now logged in", "password accepted", "successfully identified", "automatically identified",
        "authentication successful", "i recognize you", "already identified",
    ];

    private static readonly string[] Wanted =
        ["nickname is registered", "nick is registered", "please identify", "identify via", "msg nickserv identify", "seconds to identify", "nick is owned"];

    private static readonly string[] Alarms =
        ["kill", "k-line", "kline", "g-line", "gline", "z-line", "zline", "d-line", "dline", "akill", "shun", "failed oper", "flood", "override", "banned"];

    private static readonly string[] Arrivals = ["client connecting", "connecting:", "connect:", "connected to the network"];

    private static readonly string[] Exits = ["client exiting", "exiting:", "quit:", "disconnected from the network"];

    /// <summary>What a service tells, or null when it has no sound of its own.</summary>
    public static SoundEvent? FromService(string sender, string text) => sender.ToUpperInvariant() switch
    {
        "MEMOSERV" when Has(text, ["new memo"]) && !Has(text, ["no new memo"]) => SoundEvent.Memo,
        "NICKSERV" or "X" or "Q" or "AUTHSERV" => Has(text, Failed) ? SoundEvent.IdentifyFailed
            : Has(text, Identified) && !Has(text, ["not identified", "not logged in"]) ? SoundEvent.Identified
            : Has(text, Wanted) ? SoundEvent.Identify : null,
        _ => null,
    };

    /// <summary>What a server notice for operators is about.</summary>
    public static SoundEvent FromServer(string text) => Has(text, Exits) ? SoundEvent.SnoteExit
        : Has(text, Arrivals) ? SoundEvent.SnoteConnect
        : Has(text, Alarms) ? SoundEvent.SnoteAlert : SoundEvent.Snote;

    private static bool Has(string text, string[] any) => any.Any(a => text.Contains(a, StringComparison.OrdinalIgnoreCase));
}
