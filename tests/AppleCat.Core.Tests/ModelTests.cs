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

using AppleCat.Core;
using AppleCat.Irc.Protocol;
using AppleCat.Irc.Session;
using Microsoft.Extensions.Time.Testing;

namespace AppleCat.Core.Tests;

/// <summary>What events do to conversations, and what is said about them. No connection.</summary>
public sealed class ModelTests
{
    internal static readonly DateTimeOffset Noon = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);

    internal static MessageEvent Said(
        string who, string text, string? where = "#a", string? id = null, double second = 0, bool isHistory = false, bool isOwn = false) => new()
        {
            Sender = new IrcSource(who, "u", "host.test"),
            Text = text,
            Conversation = where,
            Kind = MessageKind.Message,
            MessageId = id,
            Time = Noon.AddSeconds(second),
            IsHistory = isHistory,
            IsOwn = isOwn,
        };

    internal static TestApp InChannel(out Conversation channel, FakeTimeProvider? clock = null)
    {
        var t = new TestApp(clock: clock ?? new FakeTimeProvider(Noon));
        channel = t.Network.Open("#a", ConversationKind.Channel);
        channel.IsIn = true;
        channel.SetPeople([new(new("me"), ""), new(new("ann", "u", "host.test"), "@")]);
        t.App.Current = channel;
        t.Listener.Take();
        return t;
    }

    private static string[] Texts(Conversation c) => [.. c.Lines.Where(l => !l.IsSeparator).Select(l => l.Spoken)];

    [Theory]
    [InlineData("<ann> hi there", "ann", "hi there")]
    [InlineData("[chat] <ann> hi", "ann", "hi")]
    [InlineData("\u000304<a\u200bnn>\u0003 a > b", "ann", "a > b")]
    [InlineData("\u0002<Ann Smith>\u0002  hi", "Ann Smith", "hi")]
    public void A_bridge_says_who_said_it(string line, string sender, string text)
    {
        var read = Irc.Text.RelayedText.Read(line);
        Assert.NotNull(read);
        Assert.Equal(sender, read.Value.Sender);
        Assert.Equal(text, Irc.Text.FormattedText.Strip(read.Value.Text).TrimStart());
    }

    [Theory]
    [InlineData("hello <ann> there")]
    [InlineData("ann joined")]
    [InlineData("<>")]
    [InlineData("1 < 2 > 1")]
    public void Other_lines_of_a_bridge_are_its_own(string line) => Assert.Null(Irc.Text.RelayedText.Read(line));

    [Fact]
    public void New_messages_and_days_are_separators_that_are_no_messages() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a);
        var b = t.Network.Open("#b", ConversationKind.Channel);
        t.Network.Handle(Said("ann", "one", "#b", second: 1));
        t.Network.Handle(Said("ann", "two", "#b", second: 2));
        string[] Kinds() => [.. b.Lines.Select(l => l.IsSeparator ? l.Kind.ToString() : l.PlainText)];
        Assert.Equal(["Day", "NewMessages", "one", "two"], Kinds());
        Assert.Equal("New messages", b.Lines[1].ToString());

        // Read up to the first one on another device, so it moves on.
        b.ReadUpTo(b.Lines[2].Time);
        Assert.Equal(["Day", "one", "NewMessages", "two"], Kinds());

        // What comes late goes where it belongs.
        t.Network.Handle(Said("ann", "zero", "#b", second: 0) with { IsHistory = true });
        Assert.Equal(["Day", "zero", "one", "NewMessages", "two"], Kinds());

        // Ctrl+1 and the like count only messages.
        Assert.Equal(["two", "one", "zero", null], new[] { 1, 2, 3, 4 }.Select(n => RecentMessages.At(b, n)?.PlainText));

        // It stays while the conversation is open, and goes when it is left.
        t.App.Current = b;
        Assert.Contains(b.Lines, l => l.Kind == LineKind.NewMessages);
        t.App.Current = a;
        Assert.Equal(["Day", "zero", "one", "two"], Kinds());
    });

    [Fact]
    public void Whoever_is_behind_a_bridge_is_shown_as_the_sender() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.Network.Handle(Said("relay", "<ann> hi"));
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/bridge relay"));
        t.Network.Handle(Said("relay", "<ann> hi me"));
        t.Network.Handle(Said("relay", "<me> talking about myself"));
        t.Network.Handle(Said("bob", "<ann> not a bridge"));
        t.Network.Handle(Said("carl/m", "over") with { RelayedBy = "matrix" });
        t.Network.SetIgnored("ann", true);
        t.Network.Handle(Said("relay", "<ann> hidden"));
        var lines = t.Conversation("#a").Lines.Where(l => l.IsChat).ToList();
        Assert.Equal(
            ["relay: <ann> hi", "ann via relay: hi me", "me via relay: talking about myself", "bob: <ann> not a bridge", "carl/m via matrix: over"],
            lines.Select(l => l.Spoken));
        Assert.Equal([false, true, false, false, false], lines.Select(l => l.IsMention));
    });

    [Theory]
    [InlineData(TimeWhen.Always, true, true)]
    [InlineData(TimeWhen.Foreground, true, false)]
    [InlineData(TimeWhen.Background, false, true)]
    public void The_time_is_spoken_where_the_user_wants_it(TimeWhen when, bool inFront, bool behind) => OneThread.Run(async () =>
    {
        await using var t = InChannel(out _);
        (t.App.Preferences.SpokenTime, t.App.Preferences.SpokenTimeWhen) = (TimePlace.Before, when);
        var time = t.App.Wording.Time(Noon) + " ";
        t.App.IsActive = true;
        t.Listener.Take();
        t.Network.Handle(Said("ann", "one"));
        Assert.Equal((inFront ? time : "") + "ann: one", Assert.Single(t.Listener.Take()));
        t.App.IsActive = false;
        t.Network.Handle(Said("ann", "two"));
        Assert.Equal((behind ? time : "") + "ann on #a: two", Assert.Single(t.Listener.Take()));
    });

    [Fact]
    public void Reads_lines_the_way_the_user_wants() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a);
        t.Network.Handle(Said("ann", "hi \u0002all\u0002", id: "1"));
        var line = a.Lines[^1];
        Assert.Equal("ann: hi all", line.Spoken);
        Assert.Equal($"{t.App.Wording.Time(Noon)} op ann: hi all", line.ToString());
        t.App.Preferences.ListTime = TimePlace.None;
        t.App.ApplyPreferences();
        Assert.Equal("op ann: hi all", line.ToString());
        t.App.Preferences.SpeechFormats.Message = "{message}, {nick}";
        t.App.Preferences.SpokenTime = TimePlace.After;
        t.App.ApplyPreferences();
        Assert.Equal($"hi all, ann, {t.App.Wording.Time(Noon)}", line.Spoken);
        t.App.Preferences.SpeechFormats.Message = "";
        t.App.Preferences.SpokenTime = TimePlace.None;
        t.App.ApplyPreferences();

        t.Network.Handle(Said("bob", "yes", id: "2") with { ReplyTo = "1" });
        Assert.Equal("bob replying to ann, hi all: yes", a.Lines[^1].Spoken);
        t.Network.Handle(new ReactionEvent(new IrcSource("bob"), "#a", "1", "👍", true, false));
        Assert.Equal("ann: hi all, 👍 from bob", line.Spoken);
        t.Network.Handle(new ReactionEvent(new IrcSource("BOB"), "#a", "1", "👍", false, false));
        t.Network.Handle(new RedactedEvent("#a", "1", null, ""));
        Assert.Equal("ann: deleted message", line.Spoken);
        t.Network.Handle(Said("ann", "waves") with { Kind = MessageKind.Action });
        Assert.Equal("ann waves", a.Lines[^1].Spoken);
        t.Network.Handle(Said("ann", "secret") with { OnlyFor = "@" });
        Assert.Equal("ann to @ only: secret", a.Lines[^1].Spoken);
    });

    [Fact]
    public void Puts_history_in_its_place_and_each_message_once() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a);
        t.Network.Handle(Said("ann", "three", id: "3", second: 30));
        t.Network.Handle(Said("ann", "lol", second: 40));
        t.Network.Handle(Said("ann", "lol", second: 41));
        t.Network.Handle(Said("ann", "one", id: "1", second: 10, isHistory: true));
        t.Network.Handle(Said("ann", "three", id: "3", second: 30, isHistory: true));
        t.Network.Handle(Said("ann", "lol", second: 40, isHistory: true));
        t.Network.Handle(Said("ann", "lol", second: 41, isHistory: true));
        t.Network.Handle(Said("ann", "lol", second: 42, isHistory: true));
        t.Network.Handle(Said("ann", "yesterday", id: "0", second: -86400, isHistory: true));
        Assert.Equal(["ann: yesterday", "ann: one", "ann: three", "ann: lol", "ann: lol", "ann: lol"], Texts(a));
        Assert.Equal(2, a.Lines.Count(l => l.Kind == LineKind.Day));
        Assert.Equal(LineKind.Day, a.Lines[0].Kind);
        Assert.DoesNotContain(t.Alerts, e => e.Line!.IsHistory);
    });

    [Fact]
    public void Keeps_people_in_order() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a);
        t.Network.Handle(new JoinedEvent("#a", new("Bob"), false));
        t.Network.Handle(new JoinedEvent("#a", new("al"), false));
        Assert.Equal("ann,al,Bob,me", string.Join(',', a.People.Select(p => p.Nick)));
        t.Network.Handle(new ChannelModeChangedEvent("#a", new("ann"), [new(true, 'o', ModeKind.Status, "Bob")], [new(new("Bob"), "@")]));
        Assert.Equal("Modes: +o Bob by ann", a.Lines[^1].Spoken);
        t.App.Preferences.ShowsModesInWords = true;
        t.Network.Handle(new ChannelModeChangedEvent("#a", new("ann"), [new(true, 'v', ModeKind.Status, "al"), new(true, 'n', ModeKind.Switch, null)], []));
        Assert.Equal("ann gave voice to al, stopped messages from outside", a.Lines[^1].Spoken);
        t.Network.Handle(new NickChangedEvent("ann", "zoe", ["#a"], false));
        Assert.Equal("Bob,zoe,al,me", string.Join(',', a.People.Select(p => p.Nick)));
        t.Network.Handle(new UserChangedEvent(new("al"), new("al", IsAway: true), null));
        Assert.Equal("al, away", a.People[2].Spoken);
        t.Network.Handle(new MembersEvent("#a", [new(new("me"), "+"), new(new("al"), ""), new(new("new"), "")]));
        Assert.Equal("me,al,new", string.Join(',', a.People.Select(p => p.Nick)));
        t.Network.Handle(new QuitEvent(new("al"), "bye", ["#a"], false));
        Assert.Equal("al quit: bye", a.Lines[^1].Spoken);
        Assert.Equal(2, a.People.Count);
    });

    [Fact]
    public void Counts_what_was_not_read() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a);
        var b = t.Network.Open("#b", ConversationKind.Channel);
        t.Network.Handle(Said("ann", "hi", "#b", second: 1));
        t.Network.Handle(Said("ann", "hi me", "#b", second: 2));
        t.Network.Handle(Said("bob", "psst", "bob", second: 3));
        Assert.Equal((2, 1), (b.Unread, b.Mentions));
        Assert.Equal("#b, not joined, 1 mention, 2 unread", b.Spoken);
        Assert.Equal(b, t.App.NextWithActivity());
        t.App.Current = b;
        Assert.Equal((0, 0), (b.Unread, b.Mentions));
        Assert.Equal("ann: hi", b.FirstUnread!.Spoken);
        Assert.Equal("bob", t.App.NextWithActivity()!.Name);

        // The window going to the back means nobody is reading.
        t.App.IsActive = false;
        t.Network.Handle(Said("ann", "more", "#b", second: 4));
        Assert.Equal((1, "ann: more"), (b.Unread, b.FirstUnread!.Spoken));
        t.App.IsActive = true;
        Assert.Equal(0, b.Unread);

        // Read on another device.
        t.App.Current = a;
        t.Network.Handle(Said("ann", "x", "#b", second: 5));
        t.Network.Handle(Said("ann", "y", "#b", second: 6));
        t.Network.Handle(new ReadMarkerEvent("#b", Noon.AddSeconds(5)));
        Assert.Equal(1, b.Unread);

        // Missed messages count, but only those after what was read.
        t.Network.Handle(Said("ann", "old", "#b", "h1", 2.5, isHistory: true));
        t.Network.Handle(Said("ann", "missed", "#b", "h2", 7, isHistory: true));
        Assert.Equal(2, b.Unread);
    });

    [Fact]
    public void Says_what_the_settings_ask_for() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a);
        var said = t.Listener;
        var b = t.Network.Open("#b", ConversationKind.Channel);
        t.App.Preferences.SpokenLevels &= ~Levels.Joins;
        t.Network.Handle(Said("ann", "hi"));
        t.Network.Handle(Said("ann", "hi", "#b"));
        t.Network.Handle(Said("ann", "me!", "#b"));
        t.Network.Handle(Said("bob", "psst", "bob"));
        t.Network.Handle(Said("ann", "old me", "#b", "9", -9, isHistory: true));
        t.Network.Handle(new JoinedEvent("#a", new("cy"), false));
        t.Network.Handle(new TopicEvent("#a", "Cats", "ann", true));
        Assert.Equal(["ann: hi", "ann on #b: me!", "Private message from bob: psst", "ann changed the topic: Cats"], said.Take());

        t.App.IsActive = false;
        t.Network.Handle(Said("ann", "hi"));
        t.Network.Handle(Said("ann", "hi me"));
        Assert.Equal(["ann on #a: hi", "ann on #a: hi me"], said.Take());
        a.SpeaksInBackground = false;
        t.Network.Handle(Said("ann", "hi me"));
        t.Network.Handle(Said("ann", "me!", "#b"));
        Assert.Equal(["ann on #b: me!"], said.Take());
        a.SpeaksInBackground = true;
        t.App.Preferences.SpeaksInBackground = false;
        t.Network.Handle(Said("ann", "hi me"));
        Assert.Empty(said.Take());
        t.App.IsActive = true;

        a.Speaks = false;
        b.SpeaksWhenNotOpen = true;
        t.Network.Handle(Said("ann", "hi"));
        t.Network.Handle(Said("ann", "hi", "#b"));
        t.Network.Handle(Said("ann", "me"));
        Assert.Equal(["ann on #b: hi", "ann: me"], said.Take());
        a.IsMuted = true;
        t.Network.Handle(Said("ann", "me"));
        t.App.Preferences.Speaks = false;
        t.Network.Handle(Said("ann", "me", "#b"));
        Assert.Empty(said.Take());
        t.App.Announcer.Answer("still");
        Assert.Equal(["! still"], said.Take());
    });

    [Fact]
    public void Sums_up_a_busy_channel_but_never_a_mention() => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(Noon);
        await using var t = InChannel(out _, clock);
        t.App.Preferences.SumsUpBusyChannels = true;
        for (var i = 0; i < 20; i++)
        {
            t.Network.Handle(Said("ann", $"m{i}", second: i));
        }

        t.Network.Handle(Said("ann", "me?", second: 21));
        Assert.Equal(["ann: m0", "ann: m1", "ann: m2", "ann: m3", "ann: m4", "ann: m5", "ann: me?"], t.Listener.Take());
        clock.Advance(TimeSpan.FromSeconds(4));
        t.App.Tick();
        Assert.Equal(["14 more lines in #a"], t.Listener.Take());
        t.App.Tick();
        Assert.Empty(t.Listener.Take());
        clock.Advance(TimeSpan.FromSeconds(10));
        t.App.Tick();
        t.Network.Handle(Said("ann", "calm", second: 60));
        Assert.Equal(["ann: calm"], t.Listener.Take());
    });

    [Fact]
    public void Answers_are_heard_in_full_in_a_busy_channel() => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(Noon);
        await using var t = InChannel(out var a, clock);
        t.App.Preferences.SumsUpBusyChannels = true;
        ChatLine Line(string text, LineKind kind = LineKind.Info) => new(t.App.Wording) { Kind = kind, Level = Levels.Crap, Text = text, Time = Noon };

        // Before it is busy, an answer of many lines doesn't make it so.
        var whois = Enumerable.Range(0, 12).Select(i => $"ann, line {i}").ToList();
        whois.ForEach(w => t.App.Announcer.Line(a, Line(w), isAnswer: true));
        Assert.Equal(whois, t.Listener.Take());
        t.Network.Handle(Said("ann", "m0"));
        Assert.Equal(["ann: m0"], t.Listener.Take());

        // Once it is, the answer is still read, and only what others say is summed up.
        for (var i = 1; i < 10; i++)
        {
            t.Network.Handle(Said("ann", $"m{i}", second: i));
        }

        t.Listener.Take();
        whois.ForEach(w => t.App.Announcer.Line(a, Line(w), isAnswer: true));
        t.App.Announcer.Line(a, Line("You are banned", LineKind.Error));
        Assert.Equal([.. whois, "You are banned"], t.Listener.Take().Select(s => s.TrimStart('!', ' ')));
        clock.Advance(TimeSpan.FromSeconds(4));
        t.App.Tick();
        Assert.Equal(["4 more lines in #a"], t.Listener.Take());
    });

    [Fact]
    public void Follows_our_own_messages() => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(Noon);
        await using var t = InChannel(out var a, clock);
        t.Network.Handle(new MessageQueuedEvent(1, "#a", "one", MessageKind.Message) { Time = Noon });
        t.Network.Handle(new MessageQueuedEvent(2, "#a", "two", MessageKind.Message) { Time = Noon });
        Assert.Equal(["me: one, sending", "me: two, sending"], Texts(a));
        t.Network.Handle(Said("me", "one", id: "1", isOwn: true) with { SendId = 1 });
        t.App.Preferences.SoundSwitches[SoundEvent.SendFailed] = true;
        t.Network.Handle(new SendFailedEvent(2, "#a", "two", "You are muted", false));
        Assert.Equal(["me: one", "Not sent: me: two, You are muted"], Texts(a));
        clock.Advance(TimeSpan.FromSeconds(1));
        t.App.Tick();
        Assert.Equal(["me: one", "Not sent: me: two, You are muted"], t.Listener.Take());
        Assert.Equal(1, t.Sounds.Count(e => e == SoundEvent.SendFailed));
        Assert.Equal("1", a.Lines[1].MessageId);

        // What services are told isn't shown or kept.
        t.Network.Handle(new MessageQueuedEvent(3, "NickServ", "IDENTIFY ann hunter2", MessageKind.Message) { Time = Noon });
        Assert.Equal("me: IDENTIFY [hidden], sending", a.Lines[^1].Spoken);
        Assert.Null(t.Network.Find("NickServ"));
        Assert.Equal("help set", LineRedactor.RedactMessage("NickServ", "help set"));
    });

    [Fact]
    public void Numbers_of_messages_that_begin_again_after_a_reconnect_find_the_new_ones() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a);
        var b = t.Network.Open("#b", ConversationKind.Channel);
        void Send(long id, string where, string text) => t.Network.Handle(new MessageQueuedEvent(id, where, text, MessageKind.Message) { Time = Noon });
        void Echo(long id, string where, string text, string name) => t.Network.Handle(Said("me", text, where, id: name, isOwn: true) with { SendId = id });
        Send(1, "#a", "old");
        Echo(1, "#a", "old", "x1");
        Send(2, "#a", "older");
        Echo(2, "#a", "older", "x2");
        t.App.Current = b;
        t.App.IsActive = true;
        t.Listener.Take();

        // Another connection counts from 1.
        Send(1, "#b", "new");
        Echo(1, "#b", "new", "y1");
        Assert.Equal(["me: new"], Texts(b));
        Assert.Equal(["me: old", "me: older"], Texts(a));
        Assert.Equal(["me: new"], t.Listener.Take());

        // An old line that goes from the buffer leaves the new one with its number alone.
        Send(2, "#a", "last");
        t.App.Preferences.ScrollbackLines = 1;
        t.App.Trim(a);
        Echo(2, "#a", "last", "y2");
        Assert.Equal(["me: last"], Texts(a));
    });

    [Fact]
    public void What_was_cleared_while_it_waited_only_comes_back_when_it_fails() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a);
        t.Network.Handle(new MessageQueuedEvent(1, "#a", "one", MessageKind.Message) { Time = Noon });
        t.Network.Handle(new MessageQueuedEvent(2, "#a", "two", MessageKind.Message) { Time = Noon });
        a.Clear();
        t.Network.Handle(Said("me", "one", id: "1", isOwn: true) with { SendId = 1 });
        Assert.Empty(Texts(a));
        t.Network.Handle(new SendFailedEvent(2, "#a", "two", "You are muted", false));
        Assert.Equal(["Not sent: me: two, You are muted"], Texts(a));
    });

    [Fact]
    public void Ignores_and_befriends() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a);
        t.Network.SetIgnored("*!*@host.test", true);
        t.Network.Handle(Said("ann", "hi"));
        t.Network.SetIgnored("*!*@host.test", false);
        t.Network.SetIgnored("BOB", true);
        t.Network.Handle(Said("bob", "hi"));
        t.Network.Handle(Said("ann", "ok"));
        Assert.Equal(["ann: ok"], Texts(a));
        t.Listener.Take();
        t.Network.Handle(new PresenceEvent("cy", true));
        t.Network.Handle(new PresenceEvent("cy", true));
        t.Network.Handle(new PresenceEvent("cy", false));
        t.Network.Handle(new PresenceEvent("dee", false));
        Assert.Equal(["cy is online", "cy is offline"], t.Listener.Take());
    });

    [Fact]
    public void A_chat_follows_someone_to_their_new_nick() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out _);
        t.Network.Handle(Said("bob", "hi", "bob", "1"));
        t.Network.Handle(new NickChangedEvent("bob", "rob", [], false));
        t.Network.Handle(Said("rob", "me again", "rob", "2"));
        Assert.Null(t.Network.Find("bob"));
        Assert.Equal(["bob: hi", "bob is now rob", "rob: me again"], Texts(t.Conversation("rob")));
        Assert.Equal("rob", t.Network.Config.Conversations.Single(c => c.IsOpenChat).Name);
        var kept = await t.App.History.LatestAsync(t.Network.Config.Id, "rob", 9);
        Assert.Equal(["hi", "me again"], kept.Where(l => l.Kind == LineKind.Message).Select(l => l.Text));
        Assert.Equal("bob is now rob", Assert.Single(kept, l => l.Kind == LineKind.Traffic).Text);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Long_conversations_lose_their_oldest_lines_unless_someone_reads_there(bool wasLoaded) => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a);
        if (wasLoaded)
        {
            await a.Loading;
        }

        t.App.Preferences.Speaks = false;
        t.App.IsBeingReadAbove = _ => true;
        for (var i = 0; i < new Preferences().ScrollbackLines + 50; i++)
        {
            t.Network.Handle(Said("ann", $"m{i}", id: $"{i}", second: i / 100.0));
        }

        Assert.True(a.Lines.Count > new Preferences().ScrollbackLines);
        t.App.IsBeingReadAbove = _ => false;
        t.Network.Handle(Said("ann", "last", id: "last", second: 100));
        Assert.Equal(new Preferences().ScrollbackLines, a.Lines.Count);
        Assert.Null(a.Find("1"));

        // They are still in the history file.
        var before = a.Lines[0];
        // That needs no connection.
        var count = await Commands.LoadOlderAsync(t.App, a);
        if (wasLoaded)
        {
            Assert.InRange(count, 50, 200);
        }

        // Otherwise the first loading, which was still going on, brought them.
        Assert.True(a.Lines.IndexOf(before) > 0);
        Assert.Equal("ann: m0", a.Lines.First(l => l.IsChat).Spoken);
    });

    [Fact]
    public void Every_event_can_come_at_any_time() => OneThread.Run(async () =>
    {
        // Nothing here has a conversation, a connection or the details one would expect.
        await using var t = new TestApp();
        var someone = new IrcSource("x");
        IrcEvent[] all =
        [
            Said("x", "", null), Said("x", "a", ""), new MessageQueuedEvent(9, "@#z", "x", MessageKind.Notice), new SendFailedEvent(77, "", "", "", true),
            new PartedEvent("#z", new("x"), "", true), new PartedEvent("#z", new("x"), "", false), new KickedEvent("#z", "x", null, "", true),
            new QuitEvent(new("x"), "", ["#z"], true), new NickChangedEvent("x", "y", ["#z"], false), new NickChangedEvent("me", "me2", [], true),
            new MembersEvent("#z", []), new UserChangedEvent(new("x"), new("x"), null), new ChannelModeChangedEvent("#z", null, [], []),
            new ChannelModesEvent("#z", []), new OwnModeChangedEvent([]), new TopicEvent("#z", null, null, true), new TopicSetByEvent("#z", "x", null),
            new ChannelRenamedEvent("#z", "#y", null, ""), new TypingEvent(someone, "#z", TypingState.Active),
            new ReactionEvent(someone, "#z", "1", "x", true, false), new RedactedEvent("#z", "1", null, ""), new ReadMarkerEvent("#z", null),
            new ReadMarkerEvent("#z", Noon), new PresenceEvent("x", false), new OwnAwayChangedEvent(true), new AwayReplyEvent("x", ""),
            new InvitedEvent("#z", "me", null, true), new InvitedEvent("#z", "x", null, false), new WhoisEvent { User = new("x") },
            new ListedChannelEvent("#z", 1, ""), new ListEndedEvent(), new MessageOfTheDayEvent([]), new JoinFailedEvent("#z", "471", ""),
            new CtcpRequestEvent(someone, "me", "VERSION", "", true), new CtcpReplyEvent(someone, "PING", ""), new PlaybackEndedEvent(),
            new ServerReplyEvent(ReplySeverity.Error, "X", [], ""), new ServerReplyEvent(ReplySeverity.Error, "X", ["#z"], "no"),
            new AccountCreatedEvent("x", true, ""), new AlwaysOnEvent("ON", true), new BouncerDoneEvent("X", "1"), new LineSkippedEvent("X", ""),
            new BouncerNetworkEvent(new("1", System.Collections.Immutable.ImmutableSortedDictionary<string, string>.Empty), false),
            new BouncerNetworkEvent(new("1", System.Collections.Immutable.ImmutableSortedDictionary<string, string>.Empty), true),
            new LoginSucceededEvent("x", "PLAIN"), new LoginFellBackEvent("x", "SCRAM-SHA-256"), new LoginFailedEvent(LoginFailure.Refused, ""), new NickRefusedEvent("x", null, ""), new Irc.Net.LagEvent(TimeSpan.Zero),
            new Irc.Net.DisconnectedEvent(Irc.Net.DisconnectReason.Lost, "", TimeSpan.FromSeconds(5), null),
        ];
        foreach (var happened in all)
        {
            t.Network.Handle(happened);
            t.Network.Handle(happened with { IsHistory = true, Time = Noon });
        }

        Assert.All(t.App.Conversations.SelectMany(c => c.Lines), l => Assert.NotNull(l.Spoken));
    });
}
