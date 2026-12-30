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
using Xunit;

namespace AppleCat.Core.Tests;

public sealed class AlertTests
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);

    private static MessageEvent Said(string who, string text, string? where = "#a") => ModelTests.Said(who, text, where == "me" ? who : where, id: text);

    private static TestApp InChannel(out Conversation a, List<Alert> alerts, FakeTimeProvider? clock = null)
    {
        var t = new TestApp(clock: clock);
        a = t.Network.Open("#a", ConversationKind.Channel);
        a.SetPeople([new(new("ann"), "@"), new(new("bob") { IsServerOperator = true }, "+"), new(new("robo") { IsBot = true }, "")]);
        t.App.Current = t.Network.Server;
        t.App.IsActive = false;
        t.App.Alerted += alerts.Add;
        return t;
    }

    [Theory]
    [InlineData("")]
    [InlineData("half a sentence")]
    public void A_reply_that_cannot_be_sent_waits_beside_the_draft(string draft) => OneThread.Run(async () =>
    {
        await using var t = InChannel(out _, []);
        var ann = t.Network.OpenChat("ann");
        t.App.Current = ann;
        ann.Draft = draft;
        t.Network.Handle(Said("ann", "hello", "me"));
        var alert = Assert.Single(t.Alerts);
        Assert.False(await alert.ReplyAsync("one moment"));
        Assert.Equal(draft, ann.Draft);
        Assert.Equal("one moment", ann.TakeWaiting());
        Assert.Empty(ann.TakeWaiting());

        var box = draft;
        ann.TextWaiting += () => box = string.Join(' ', new[] { box, ann.TakeWaiting() }.Where(s => s.Length > 0));
        Assert.False(await alert.ReplyAsync("another"));
        Assert.Equal(draft.Length == 0 ? "another" : draft + " another", box);
        Assert.Empty(ann.TakeWaiting());
        Assert.Equal(draft, ann.Draft);
    });

    [Fact]
    public void The_box_takes_everything_waiting_for_it_once() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a, []);
        List<Conversation> waiting = [];
        t.App.TextWaiting += waiting.Add;
        a.Give("one");
        a.Give("two");
        t.Network.Server.Give("a command");
        Assert.Equal([a, a, t.Network.Server], waiting);
        Assert.Equal("a command", t.Network.Server.TakeWaiting());
        t.App.Current = a;
        a.Draft = "the box before switching";
        t.App.Current = t.Network.Server;
        Assert.Equal("one two", a.TakeWaiting());
        Assert.Empty(a.Waiting);
        Assert.Equal("the box before switching", a.Draft);
    });

    [Theory]
    [InlineData("ann")]
    [InlineData("#a")]
    public void A_reply_to_a_closed_buffer_waits_in_the_reopened_one(string name) => OneThread.Run(async () =>
    {
        await using var t = InChannel(out _, []);
        t.Network.Handle(Said("ann", "me: hello", name));
        var alert = Assert.Single(t.Alerts);
        await t.Network.CloseAsync(alert.Conversation);
        Assert.Null(t.Network.Find(name));
        Assert.False(await alert.ReplyAsync("one moment"));
        Assert.NotNull(t.Network.Find(name));
        Assert.NotSame(alert.Conversation, t.Network.Find(name));
        Assert.Equal("one moment", t.Conversation(name).TakeWaiting());
        Assert.Empty(alert.Conversation.Waiting);
    });

    [Fact]
    public void A_reply_marks_the_reopened_chat_read() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        t.App.IsActive = false;
        await t.App.StartAsync();
        await server.Accept();
        await server.Send(":ann!a@h PRIVMSG me :hello");
        await t.Until(() => t.Alerts.Any(a => a.Kind == AlertKind.PrivateMessage), "a notification");
        var alert = t.Alerts.Last(a => a.Kind == AlertKind.PrivateMessage);
        await t.Network.CloseAsync(alert.Conversation);
        Assert.Equal(1, alert.Conversation.Unread);
        var chat = t.Network.OpenChat("ann");
        chat.Draft = "something else";
        await server.Send(":ann!a@h PRIVMSG me :again");
        await t.Until(() => chat.Unread == 1, "another message");
        Assert.True(await alert.ReplyAsync("yes"));
        await server.Expect("PRIVMSG ann yes");
        Assert.Equal(0, chat.Unread);
        Assert.Equal(1, alert.Conversation.Unread);
        Assert.Equal("something else", chat.Draft);
        Assert.Empty(chat.Waiting);
    });

    [Fact]
    public void A_direct_reply_stays_with_the_direct_chat() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out _, []);
        var ordinary = t.Network.OpenChat("ann");
        var direct = t.Network.OpenChat("=ann");
        t.Network.HearDirect(Said("ann", "hello", "=ann"));
        var alert = Assert.Single(t.Alerts);
        Assert.Same(direct, alert.Conversation);
        await t.Network.CloseAsync(direct);
        var chat = t.Network.OpenChat("=ann");
        chat.Draft = "something else";
        Assert.False(await alert.ReplyAsync("one moment"));
        Assert.Equal("something else", chat.Draft);
        Assert.Equal("one moment", chat.TakeWaiting());
        Assert.Empty(direct.Waiting);
        Assert.Empty(ordinary.Waiting);
    });

    [Fact]
    public void A_waiting_reply_keeps_an_idle_chat_open() => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(Noon);
        await using var t = InChannel(out _, [], clock);
        t.App.Preferences.ChatsCloseAfter = 60;
        var ann = t.Network.OpenChat("ann");
        ann.Give("one moment");
        clock.Advance(TimeSpan.FromMinutes(61));
        t.App.Tick();
        Assert.Same(ann, t.Network.Find("ann"));
    });

    [Theory]
    [InlineData("", "one two")]
    [InlineData("a draft", "a draft one two")]
    public void What_waits_is_saved_like_a_draft(string draft, string both) => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var channel, []);
        var ann = t.Network.OpenChat("ann");
        ann.Draft = draft;
        ann.IsDraftTyped = true;
        ann.Give("one");
        ann.Give("two");
        t.Network.Remember();
        t.Network.Remember();
        Assert.Equal(both, ann.Config!.Draft);
        Assert.False(ann.Config.IsDraftTyped);
        Assert.Equal(draft, ann.Draft);
        Assert.Equal("one two", ann.TakeWaiting());
        t.Network.Remember();
        Assert.Equal(draft, ann.Config.Draft);

        channel.Give("in the channel");
        await t.Network.CloseAsync(channel);
        Assert.Equal("in the channel", t.Network.OpenLeft("#a").Draft);
        ann.IsKept = false;
        ann.Give("not kept");
        t.Network.Remember();
        Assert.Empty(ann.Config.Draft);
        Assert.Equal("not kept", ann.TakeWaiting());
    });

    [Fact]
    public void A_reply_to_a_removed_network_can_be_copied() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out _, []);
        var other = t.App.AddNetwork(new NetworkConfig { Name = "Other", Host = "irc.test", Nick = "me" });
        t.Network.Handle(Said("ann", "hello", "me"));
        var alert = Assert.Single(t.Alerts);
        await t.App.RemoveNetworkAsync(t.Network, forgetsHistory: false);
        t.Listener.Take();
        Assert.False(await alert.ReplyAsync("one moment"));
        Assert.Contains(other.Server.Lines, l => l.Text.Contains("one moment", StringComparison.Ordinal));
        Assert.Contains(t.Listener.Said, s => s.Contains("one moment", StringComparison.Ordinal));
        Assert.DoesNotContain(t.Listener.Said, s => s.Contains("message box", StringComparison.Ordinal));
    });

    [Fact]
    public void A_notification_ends_when_read_closed_or_removed_except_for_a_test() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a, []);
        t.Network.Handle(Said("ann", "me: hello"));
        var mention = Assert.Single(t.Alerts);
        Assert.False(mention.IsOver);
        a.MarkAllRead();
        Assert.True(mention.IsOver);
        Assert.False((mention with { Kind = AlertKind.Reaction }).IsOver);

        t.Network.Handle(Said("ann", "hello there", "me"));
        var closed = t.Alerts[^1];
        Assert.False(closed.IsOver);
        await t.Network.CloseAsync(closed.Conversation);
        Assert.True(closed.IsOver);
        Assert.False((closed with { Kind = AlertKind.Test }).IsOver);

        t.Network.Handle(Said("bob", "hello again", "me"));
        var gone = t.Alerts[^1];
        Assert.False(gone.IsOver);
        await t.App.RemoveNetworkAsync(t.Network, forgetsHistory: false);
        Assert.True(gone.IsOver);
        Assert.False((gone with { Kind = AlertKind.Test }).IsOver);
    });

    [Fact]
    public void Notifies_of_what_was_chosen_and_says_what_it_is() => OneThread.Run(async () =>
    {
        var alerts = new List<Alert>();
        await using var t = InChannel(out var a, alerts);
        t.Network.Handle(Said("ann", "hello all"));
        Assert.Empty(alerts);
        t.Network.Handle(Said("ann", "me: hi"));
        var mention = Assert.Single(alerts);
        Assert.Equal((AlertKind.Mention, "ann in #a", "me: hi", true), (mention.Kind, mention.Title, mention.Text, mention.CanReply));

        t.Network.Handle(Said("bob", "psst", "me"));
        Assert.Equal((AlertKind.PrivateMessage, "bob", "psst"), (alerts[^1].Kind, alerts[^1].Title, alerts[^1].Text));

        a.NotifiesAll = true;
        t.Network.Handle(Said("ann", "again"));
        Assert.Equal((AlertKind.Message, "ann in #a", 3), (alerts[^1].Kind, alerts[^1].Title, alerts.Count));
        a.NotificationsMutedUntil = DoNotDisturb.Always;
        t.Network.Handle(Said("ann", "me: quiet?"));
        Assert.Equal(3, alerts.Count);

        Assert.True(a.Unread > 0);
        await mention.ReplyAsync(" ");
        Assert.Equal(0, a.Unread);
    });

    [Fact]
    public void What_the_user_sends_from_another_device_is_heard_in_the_background() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a, []);
        var b = t.Network.Open("#b", ConversationKind.Channel);
        t.App.Current = a;
        string[] Heard(string text, string where = "#a", MessageKind kind = MessageKind.Message)
        {
            t.Listener.Take();
            t.Network.Handle(Said("me", text, where) with { IsOwn = true, Kind = kind });
            return t.Listener.Take();
        }

        Assert.Equal("me on #a: from my phone", Assert.Single(Heard("from my phone")));
        Assert.Equal("me on #a waves", Assert.Single(Heard("waves", kind: MessageKind.Action)));
        Assert.Equal("To ann, me: hi", Assert.Single(Heard("hi", "ann")));

        // Another channel is as quiet as when others write there.
        Assert.Empty(Heard("elsewhere", "#b"));
        t.App.IsActive = true;
        Assert.Empty(Heard("elsewhere too", "#b"));
        Assert.Equal("me: here", Assert.Single(Heard("here")));
        b.SpeaksWhenNotOpen = true;
        Assert.Equal("me on #b: now", Assert.Single(Heard("now", "#b")));
        t.App.IsActive = false;
        Assert.Single(Heard("now too", "#b"));

        t.App.Preferences.SpeaksOnlyPersonalInBackground = true;
        Assert.Empty(Heard("not for me"));
        t.App.Preferences.SpeaksOnlyPersonalInBackground = false;
        t.App.Preferences.SpeaksInBackground = false;
        Assert.Empty(Heard("quiet"));
        t.App.Preferences.SpeaksInBackground = true;
        t.App.Preferences.SpeaksOwnMessages = false;
        Assert.Empty(Heard("not my own"));
    });

    [Fact]
    public void One_can_be_tried_out_whatever_holds_them_back() => OneThread.Run(async () =>
    {
        List<Alert> alerts = [];
        var clock = new FakeTimeProvider(Noon);
        await using var t = InChannel(out var a, alerts, clock);
        alerts.Clear();
        a.IsMuted = true;
        t.App.Preferences.NotifiesPrivateMessages = false;
        t.App.Quiet.Set(DoNotDisturb.Always);
        Assert.True(await Commands.TypedAsync(t.App, a, "/notifications test"));
        Assert.StartsWith("A test notification comes in 5 seconds", a.Lines[^1].Text, StringComparison.Ordinal);
        clock.Advance(TimeSpan.FromSeconds(4));
        t.App.Tick();
        Assert.Empty(alerts);
        clock.Advance(TimeSpan.FromSeconds(1));
        t.App.Tick();
        t.App.Tick();
        var alert = Assert.Single(alerts);
        Assert.Equal((AlertKind.Test, "AppleCat", "This is a test notification", false, false), (alert.Kind, alert.Title, alert.Text, alert.IsSeen, alert.CanReply));

        t.App.Preferences.ShowsNotifications = false;
        Assert.False(await Commands.TypedAsync(t.App, a, "/notifications test"));
        Assert.StartsWith("Notifications are off", a.Lines[^1].Text, StringComparison.Ordinal);
        clock.Advance(TimeSpan.FromSeconds(9));
        t.App.Tick();
        Assert.Single(alerts);
    });

    [Fact]
    public void The_status_tells_what_is_told_and_what_holds_it_back() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a, []);
        var b = t.Network.Open("#b", ConversationKind.Channel);
        async Task<List<string>> Status()
        {
            var before = a.Lines.Count;
            t.Listener.Take();
            Assert.True(await Commands.TypedAsync(t.App, a, "/notifications status"));
            var lines = a.Lines.Skip(before).Where(l => !l.IsSeparator).Select(l => l.Text).ToList();
            Assert.Contains(lines[^1], Assert.Single(t.Listener.Take()), StringComparison.Ordinal);
            return lines;
        }

        var usual = await Status();
        Assert.Equal("Notifications are on", usual[0]);
        Assert.StartsWith("You are notified of: mentions, private messages", usual[1], StringComparison.Ordinal);
        Assert.Equal("Do not disturb is off", usual[^1]);

        t.App.Client = new ExtensionWindowTests.Program { Notifications = "They go to the desktop\nNone came yet\n" };
        b.NotificationsMutedUntil = DoNotDisturb.Always;
        a.NotifiesAll = true;
        t.App.Preferences.NotifiesMentions = false;
        t.App.Preferences.NotifiesInFront = true;
        t.App.Quiet.Set(DoNotDisturb.Always);
        var lines = await Status();
        Assert.StartsWith("You are notified of: private messages", lines[1], StringComparison.Ordinal);
        Assert.StartsWith("Not of: mentions", lines[2], StringComparison.Ordinal);
        Assert.Contains("Of every message in: #a", lines);
        Assert.Contains("They come while AppleCat is in front too, for buffers that aren't open", lines);
        Assert.Contains("Do not disturb is on, and holds them back", lines);
        Assert.Equal(["Turned off for: #b", "They go to the desktop", "None came yet"], lines[^3..]);

        // Someone called status can be meant all the same.
        var chat = t.Network.Open("status", ConversationKind.Chat);
        Assert.True(await Commands.TypedAsync(t.App, a, "/notifications status off"));
        Assert.Equal(DoNotDisturb.Always, chat.NotificationsMutedUntil);
        Assert.Contains("test", CommandCompletion.After(a, ["notifications"], "") ?? []);
    });

    [Fact]
    public void Connections_and_friends_are_not_personal() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a, []);
        t.App.Current = a;
        t.App.IsActive = false;
        string[] Heard()
        {
            t.Listener.Take();
            t.App.Announcer.Connection(t.Network, "Connected");
            t.App.Announcer.Friend(t.Network, "ann is online");
            return t.Listener.Take();
        }

        Assert.Equal(2, Heard().Length);
        t.App.Preferences.SpeaksOnlyPersonalInBackground = true;
        Assert.Empty(Heard());
        t.Network.Handle(Said("ann", "me: hello"));
        Assert.Contains("hello", Assert.Single(t.Listener.Take()), StringComparison.Ordinal);

        // It is about the background only.
        t.App.IsActive = true;
        Assert.Equal(2, Heard().Length);
    });

    [Fact]
    public void A_dialog_leaves_the_open_channel_unread_but_heard() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a, []);
        t.App.Current = a;
        t.App.IsActive = true;
        t.App.HasDialog = true;
        t.App.Preferences.PlaysWhenReading = false;
        t.Listener.Take();
        t.Sounds.Clear();
        t.Network.Handle(Said("ann", "me: hello"));
        var alert = Assert.Single(t.Alerts);
        Assert.False(alert.IsSeen);
        Assert.False(alert.IsOver);
        Assert.Equal(1, a.Unread);
        Assert.Contains(SoundEvent.Mention, t.Sounds);
        Assert.Contains("me: hello", Assert.Single(t.Listener.Take()), StringComparison.Ordinal);
        t.App.IsActive = false;
        t.App.IsActive = true;
        Assert.Equal(1, a.Unread);
        t.App.Current = t.Network.Server;
        t.App.Current = a;
        Assert.Equal(1, a.Unread);
        t.App.HasDialog = false;
        t.App.IsEndShown = () => false;
        t.App.LookedAgain();
        Assert.Equal(1, a.Unread);
        t.App.IsEndShown = () => true;
        t.App.LookedAgain();
        Assert.Equal(0, a.Unread);
        Assert.True(alert.IsOver);
    });

    [Fact]
    public void Messages_below_the_visible_lines_wait_for_the_user() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a, []);
        t.App.Current = a;
        t.App.IsEndShown = () => false;
        t.App.IsActive = true;
        t.Network.Handle(Said("ann", "me: hello"));
        Assert.False(Assert.Single(t.Alerts).IsSeen);
        Assert.Equal(1, a.Unread);
        t.App.IsActive = false;
        t.App.IsEndShown = () => true;
        t.App.LookedAgain();
        Assert.Equal(1, a.Unread);
        t.App.IsActive = true;
        Assert.Equal(0, a.Unread);
    });

    [Fact]
    public void What_belongs_to_messages_is_heard_where_they_are() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a, []);
        t.App.Current = a;
        List<SoundEvent> sounds = [];
        t.App.Sounded += sounds.Add;
        t.Network.Handle(Said("me", "mine") with { IsOwn = true });
        t.Network.Handle(Said("me", "waves") with { IsOwn = true, Kind = MessageKind.Action });
        Assert.Equal([SoundEvent.OwnMessage, SoundEvent.OwnAction], sounds);
        t.Network.Handle(Said("ann", "hers"));
        string[] Heard(IrcEvent what)
        {
            t.Listener.Take();
            t.Network.Handle(what);
            return t.Listener.Take();
        }

        ReactionEvent By(string nick, string to, bool isAdded = true) => new(new IrcSource(nick), "#a", to, "x", isAdded, nick == "me");
        Assert.Equal("#a: You reacted x", Assert.Single(Heard(By("me", "hers"))));
        Assert.Equal("#a: You removed the reaction x", Assert.Single(Heard(By("me", "hers", false))));
        Assert.Equal("#a: ann reacted x to mine", Assert.Single(Heard(By("ann", "mine"))));
        Assert.Equal("#a: A message from ann was deleted", Assert.Single(Heard(new RedactedEvent("#a", "hers", new IrcSource("ann"), ""))));

        // Another channel stays as quiet as its messages, and one with its speech off too.
        t.App.Current = t.Network.Server;
        Assert.Empty(Heard(By("bob", "mine")));
        t.App.Current = a;
        a.Speaks = false;
        Assert.Empty(Heard(By("robo", "mine")));
    });

    [Fact]
    public void Leaving_a_channel_is_heard_without_mentions_too() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out _, []);
        t.App.Preferences.SpeaksMentions = false;
        t.Listener.Take();
        t.Network.Handle(new PartedEvent("#a", new("me"), "", true) { Time = Noon });
        Assert.Contains(t.Listener.Take(), s => s.Contains("#a", StringComparison.Ordinal));
        t.App.Preferences.SpeaksInBackground = false;
        t.Network.Open("#b", ConversationKind.Channel);
        t.Network.Handle(new PartedEvent("#b", new("me"), "", true) { Time = Noon });
        Assert.Empty(t.Listener.Take());
    });

    [Fact]
    public void Friends_kicks_and_reactions_notify_when_wanted() => OneThread.Run(async () =>
    {
        var alerts = new List<Alert>();
        await using var t = InChannel(out var a, alerts);
        t.Network.Handle(new KickedEvent("#a", "me", new("ann"), "bye", true) { Time = Noon });
        Assert.Equal((AlertKind.Kick, "#a"), (alerts[^1].Kind, alerts[^1].Title));
        t.App.Preferences.NotifiesKicks = false;
        t.Network.Handle(new KickedEvent("#a", "me", new("ann"), "bye", true) { Time = Noon });
        Assert.Single(alerts);
    });

    [Fact]
    public void Roles_are_words_in_the_nick_list_and_in_speech_when_wanted() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a, []);
        Assert.Equal(["ann, op", "bob, voiced, server operator", "robo, bot"], a.People.Select(p => p.Spoken));
        t.App.Preferences.ReadsRolesFirst = true;
        Assert.Equal(["op, ann", "voiced, server operator, bob", "bot, robo"], a.People.Select(p => p.Spoken));

        t.App.IsActive = true;
        t.App.Current = a;
        t.Listener.Take();
        t.Network.Handle(Said("ann", "one"));
        t.App.Preferences.SpeaksRoles = true;
        t.Network.Handle(Said("ann", "two"));
        t.Network.Handle(Said("robo", "three"));
        t.App.Preferences.SpeechFormats.Message = "{nick}[, {role}]: {message}";
        t.Network.Handle(Said("ann", "four"));
        t.Network.Handle(Said("dan", "five"));
        Assert.Equal(["ann: one", "op ann: two", "bot robo: three", "ann, op: four", "dan: five"], t.Listener.Take());
    });

    [Fact]
    public void Waiting_mentions_sound_again_until_read() => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(Noon);
        await using var t = new TestApp(clock: clock);
        var sounds = new List<SoundEvent>();
        t.App.Sounded += sounds.Add;
        var a = t.Network.Open("#a", ConversationKind.Channel);
        t.App.IsActive = false;
        t.App.Preferences.RemindMinutes = 2;
        t.Network.Handle(Said("ann", "me: hi"));
        sounds.Clear();
        clock.Advance(TimeSpan.FromMinutes(1));
        t.App.Tick();
        Assert.Empty(sounds);
        clock.Advance(TimeSpan.FromMinutes(1));
        t.App.Tick();
        Assert.Equal([SoundEvent.Mention], sounds);
        a.MarkAllRead();
        clock.Advance(TimeSpan.FromMinutes(5));
        t.App.Tick();
        Assert.Single(sounds);
    });
}
