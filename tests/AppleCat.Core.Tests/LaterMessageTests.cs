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

using System.Globalization;
using Microsoft.Extensions.Time.Testing;

namespace AppleCat.Core.Tests;

/// <summary>Messages that go out at a time.</summary>
public sealed class LaterMessageTests
{
    // A Tuesday.
    private static readonly DateTimeOffset Noon = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("10m hello", "12-29 12:10", "hello")]
    [InlineData("in 10 minutes hello there", "12-29 12:10", "hello there")]
    [InlineData("1h30m hello", "12-29 13:30", "hello")]
    [InlineData("10 2 cats", "12-29 12:10", "2 cats")]
    [InlineData("1h 30 cats", "12-29 13:00", "30 cats")]
    [InlineData("18:30 hello", "12-29 18:30", "hello")]
    [InlineData("at 9 hello", "12-30 09:00", "hello")]
    [InlineData("at 21 hello", "12-29 21:00", "hello")]
    [InlineData("at 0 hello", "12-30 00:00", "hello")]
    [InlineData("at 9pm hello", "12-29 21:00", "hello")]
    [InlineData("in 9 hello", "12-29 12:09", "hello")]
    [InlineData("9 hello", "12-29 12:09", "hello")]
    [InlineData("at 30 hello", null, "")]
    [InlineData("at 10m hello", null, "")]
    [InlineData("at 9 pm hello", "12-29 21:00", "hello")]
    [InlineData("9pm hello", "12-29 21:00", "hello")]
    [InlineData("8:00 hello", "12-30 08:00", "hello")]
    [InlineData("tomorrow 9:00 hello", "12-30 09:00", "hello")]
    [InlineData("friday 18:00 hello", "01-01 18:00", "hello")]
    [InlineData("tuesday 11:00 hello", "01-05 11:00", "hello")]
    [InlineData("tue 13:00 hello", "12-29 13:00", "hello")]
    [InlineData("2026-12-31 6:15 pm hello", "12-31 18:15", "hello")]
    [InlineData("1-2 18:00 hello", "01-02 18:00", "hello")]
    [InlineData("10m", "12-29 12:10", "")]
    [InlineData("today 8:00 hello", null, "")]
    [InlineData("2026-12-01 8:00 hello", null, "")]
    [InlineData("tomorrow hello", null, "")]
    [InlineData("hello 10m", null, "")]
    [InlineData("0 hello", null, "")]
    [InlineData("", null, "")]
    public void A_time_comes_first(string typed, string? at, string text)
    {
        var read = LaterMessages.Read(typed, Noon, TimeZoneInfo.Utc);
        Assert.Equal(at, read?.At.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture));
        Assert.Equal(text, read?.Text ?? "");
    }

    [Fact]
    public void A_message_goes_out_at_its_time() => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(Noon);
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config("#a"), clock: clock) { Server = server };
        _ = t.Network.ConnectAsync();
        await server.Accept();
        await server.Send(":me!u@h JOIN #a");
        await t.Until(() => t.Network.Find("#a")?.IsIn == true, "in #a");
        var a = t.Conversation("#a");
        Assert.True(await Commands.TypedAsync(t.App, a, "/schedule 10m hello all"));
        Assert.StartsWith("Goes to #a ", a.Lines[^1].Text, StringComparison.Ordinal);
        Assert.True(await Commands.TypedAsync(t.App, a, "/schedule 20m /me waves"));
        Assert.True(await Commands.TypedAsync(t.App, a, "/schedule 30m third"));
        t.App.Later.Tick();
        Assert.Equal(3, t.App.Later.All.Count);
        clock.Advance(TimeSpan.FromMinutes(10));
        t.App.Later.Tick();
        Assert.Equal("PRIVMSG #a :hello all", await server.Expect("PRIVMSG"));
        Assert.True(await Commands.TypedAsync(t.App, a, "/schedule edit 2 Good evening"));
        Assert.True(await Commands.TypedAsync(t.App, a, "/schedule send 2"));
        Assert.Equal("PRIVMSG #a :Good evening", await server.Expect("PRIVMSG"));
        Assert.True(await Commands.TypedAsync(t.App, a, "/schedule move 1 5m"));
        clock.Advance(TimeSpan.FromMinutes(5));
        t.App.Later.Tick();
        Assert.Equal("PRIVMSG #a :\u0001ACTION waves\u0001", await server.Expect("PRIVMSG"));
        Assert.Empty(t.App.Settings.Later);

        // What can't be kept or isn't a message.
        foreach (var typed in new[] { "/schedule hello", "/schedule 10m /quit", "/schedule 10m", "/schedule remove 1", "/schedule move 1" })
        {
            Assert.False(await Commands.TypedAsync(t.App, a, typed));
        }

        Assert.False(await Commands.TypedAsync(t.App, t.Network.Server, "/schedule 10m hello"));
        Assert.Empty(t.App.Settings.Later);
    });

    [Theory]
    [InlineData(600)]
    [InlineData(601)]
    public void One_can_go_out_up_to_ten_minutes_late(int seconds) => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(Noon);
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config(), clock: clock) { Server = server };
        _ = t.Network.ConnectAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");
        Assert.Null(t.App.Later.Add(t.Network.OpenChat("ann"), "hello", Noon.AddMinutes(1)));
        clock.Advance(TimeSpan.FromSeconds(60 + seconds));
        t.App.Later.Tick();
        if (seconds == 600)
        {
            Assert.Empty(t.App.Later.All);
            Assert.Equal("PRIVMSG ann hello", await server.Expect("PRIVMSG"));
        }
        else
        {
            Assert.True(Assert.Single(t.App.Later.All).IsLate);
            Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/raw END"));
            await server.Expect("END");
            Assert.DoesNotContain(server.Received, l => l.StartsWith("PRIVMSG", StringComparison.Ordinal));
        }
    });

    [Fact]
    public void A_message_cannot_be_changed_as_it_goes_out_or_afterwards() => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(Noon);
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config(), clock: clock) { Server = server };
        _ = t.Network.ConnectAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");
        var later = t.App.Later;
        Assert.Null(later.Add(t.Network.OpenChat("ann"), "hello", Noon.AddMinutes(1)));
        var sent = Assert.Single(later.All);
        var changes = 0;
        string? reason = null;
        later.Changed += () =>
        {
            if (++changes == 1)
            {
                reason = later.Edit(sent, "changed");
            }
        };

        clock.Advance(TimeSpan.FromMinutes(1));
        later.Tick();
        Assert.Equal("It was sent or removed meanwhile", reason);
        Assert.Equal("PRIVMSG ann hello", await server.Expect("PRIVMSG"));
        Assert.Equal(reason, later.Edit(sent, "again"));
        Assert.Equal(reason, later.Move(sent, Noon.AddHours(1)));
        Assert.False(later.Remove(sent));
        Assert.Equal(1, changes);
        Assert.Equal(("hello", Noon.AddMinutes(1)), (sent.Text, sent.At));
    });

    [Fact]
    public void Moving_or_removing_one_as_another_goes_out_takes_effect_at_once() => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(Noon);
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config(), clock: clock) { Server = server };
        _ = t.Network.ConnectAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");
        var later = t.App.Later;
        var where = t.Network.OpenChat("ann");
        foreach (var text in new[] { "first", "second", "third" })
        {
            Assert.Null(later.Add(where, text, Noon.AddMinutes(1)));
        }

        var all = later.All;
        void Change()
        {
            later.Changed -= Change;
            later.Move(all[1], Noon.AddDays(1));
            later.Remove(all[2]);
        }

        later.Changed += Change;
        clock.Advance(TimeSpan.FromMinutes(1));
        later.Tick();
        Assert.Equal("PRIVMSG ann first", await server.Expect("PRIVMSG"));
        await t.Until(() => t.Listener.Said.Any(l => l.Contains("Sent to ann", StringComparison.Ordinal)), "sent");
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/raw END"));
        await server.Expect("END");
        Assert.Single(server.Received, l => l.StartsWith("PRIVMSG", StringComparison.Ordinal));
        Assert.Same(all[1], Assert.Single(later.All));
        Assert.DoesNotContain(t.Listener.Take(), l => l.Contains("wasn't sent", StringComparison.Ordinal));
    });

    [Theory]
    [InlineData("remove")]
    [InlineData("send")]
    public void Numbers_stay_as_they_were_when_listed(string command) => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(Noon);
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config(), clock: clock) { Server = server };
        _ = t.Network.ConnectAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");
        var chat = t.Network.OpenChat("ann");
        var later = t.App.Later;
        Assert.Null(later.Add(chat, "first", Noon.AddMinutes(1)));
        Assert.Null(later.Add(chat, "second", Noon.AddMinutes(2)));
        Assert.Null(later.Add(chat, "third", Noon.AddMinutes(3)));
        Assert.True(await Commands.TypedAsync(t.App, chat, "/schedule"));
        clock.Advance(TimeSpan.FromMinutes(1));
        later.Tick();
        Assert.Equal("PRIVMSG ann first", await server.Expect("PRIVMSG"));
        Assert.True(await Commands.TypedAsync(t.App, chat, $"/schedule {command} 2"));
        if (command == "send")
        {
            Assert.Equal("PRIVMSG ann second", await server.Expect("PRIVMSG"));
        }

        Assert.Equal("third", Assert.Single(later.All).Text);
        Assert.False(await Commands.TypedAsync(t.App, chat, "/schedule remove 1"));
        Assert.Contains("Message 1 was sent already", chat.Lines[^1].Text, StringComparison.Ordinal);
        Assert.True(await Commands.TypedAsync(t.App, chat, "/schedule list"));
        Assert.True(await Commands.TypedAsync(t.App, chat, "/schedule remove 1"));
        Assert.Empty(later.All);
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void A_private_message_follows_the_person_when_their_nick_changes(bool closes, bool taken) => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(Noon);
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config("#a"), clock: clock) { Server = server };
        _ = t.Network.ConnectAsync();
        await server.Accept("extended-join");
        await server.Send(":me!u@h JOIN #a", ":ann!u@h JOIN #a friend :Ann", ":eve!e@h JOIN #a other :Eve");
        await t.Until(() => t.Network.Find("#a")?.FindPerson("ann")?.Member.User.Account == "friend", "in #a");
        var ann = t.Network.OpenChat("Ann");
        if (taken)
        {
            t.Network.OpenChat("anna");
        }

        Assert.True(await Commands.TypedAsync(t.App, ann, "/schedule 1m hello"));
        if (closes)
        {
            await t.Network.CloseAsync(ann);
        }

        await server.Send(":ann!u@h NICK anna", ":eve!e@h NICK ann");
        await t.Until(() => t.Conversation("#a").FindPerson("ann")?.Member.User.Account == "other", "the old nick is taken");
        var message = Assert.Single(t.App.Later.All);
        Assert.Equal("anna", message.Name);
        Assert.Contains("to anna on Net", t.App.Later.Describe(message), StringComparison.Ordinal);
        clock.Advance(TimeSpan.FromMinutes(1));
        t.App.Later.Tick();
        Assert.Equal("PRIVMSG anna hello", await server.Expect("PRIVMSG"));
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/raw END"));
        await server.Expect("END");
        Assert.Single(server.Received, l => l.StartsWith("PRIVMSG", StringComparison.Ordinal));
    });

    [Theory]
    [InlineData("friend", "friend", true)]
    [InlineData("friend", "another", false)]
    [InlineData("*", "*", false)]
    public void A_message_waits_if_somebody_else_comes_back_with_the_same_nick(string first, string now, bool sends) => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(Noon);
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config("#a"), clock: clock) { Server = server };
        _ = t.Network.ConnectAsync();
        await server.Accept("extended-join");
        await server.Send(":me!u@h JOIN #a", $":ann!u@h JOIN #a {first} :Ann");
        await t.Until(() => t.Network.Find("#a")?.FindPerson("ann") is not null, "in #a");
        var chat = t.Network.OpenChat("ann");
        Assert.Null(t.App.Later.Add(chat, "hello", Noon.AddMinutes(1)));
        await server.Send(":ann!u@h QUIT :Bye", $":ann!u@new JOIN #a {now} :Ann");
        await t.Until(() => t.Conversation("#a").FindPerson("ann")?.Member.User.Host == "new", "back");
        clock.Advance(TimeSpan.FromMinutes(1));
        t.App.Later.Tick();
        if (!sends)
        {
            var message = Assert.Single(t.App.Later.All);
            Assert.True(message.IsLate);
            const string reason = "ann isn't the same person as before";
            Assert.Contains(reason, t.App.Later.Describe(message), StringComparison.Ordinal);
            Assert.Contains(t.Listener.Take(), l => l.Contains(reason, StringComparison.Ordinal));
            Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/raw END"));
            await server.Expect("END");
            Assert.DoesNotContain(server.Received, l => l.StartsWith("PRIVMSG", StringComparison.Ordinal));
            Assert.True(await Commands.TypedAsync(t.App, chat, "/schedule send 1"));
        }

        Assert.Equal("PRIVMSG ann hello", await server.Expect("PRIVMSG"));
        Assert.Empty(t.App.Later.All);
    });

    private sealed class LookupClock() : FakeTimeProvider(Noon)
    {
        public int Waits { get; private set; }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            if (dueTime == TimeSpan.FromSeconds(10) && period == Timeout.InfiniteTimeSpan)
            {
                Waits++;
            }

            return timer;
        }
    }

    [Theory]
    [InlineData("same")]
    [InlineData("gone")]
    [InlineData("timeout")]
    [InlineData("moved")]
    [InlineData("removed")]
    public void A_person_out_of_sight_is_looked_up_before_sending(string answer) => OneThread.Run(async () =>
    {
        var clock = new LookupClock();
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config(), clock: clock) { Server = server };
        _ = t.Network.ConnectAsync();
        await server.Accept("account-tag draft/channel-rename");
        var chat = t.Network.OpenChat("ann");
        await server.Send("@account=friend :ann!u@h PRIVMSG me :hi");
        await t.Until(() => chat.CameFrom?.Account == "friend", "a private message");
        var later = t.App.Later;
        Assert.Null(later.Add(chat, "hello", Noon.AddMinutes(1)));
        var message = Assert.Single(later.All);
        var changes = answer is "moved" or "removed";
        if (changes)
        {
            // A second due message tells us that the answer to the lookup was handled.
            await server.Send(":me!u@h JOIN #a");
            await t.Until(() => t.Network.Find("#a")?.IsIn == true, "in #a");
            Assert.Null(later.Add(t.Conversation("#a"), "next", Noon.AddMinutes(1)));
        }

        clock.Advance(TimeSpan.FromMinutes(1));
        var before = clock.Waits;
        later.Tick();
        Assert.Equal(changes ? 2 : 1, later.All.Count);
        Assert.Same(message, later.All[0]);
        await server.Expect("WHOIS ann");
        if (answer == "gone")
        {
            await server.Send(":s 401 me ann :No such nick");
        }
        else if (answer == "timeout")
        {
            // The server can see WHOIS before the sender has started waiting for the answer.
            await t.Until(() => clock.Waits > before, "the wait for WHOIS");
            clock.Advance(TimeSpan.FromSeconds(11));
        }
        else
        {
            if (answer == "moved")
            {
                Assert.Null(later.Move(message, Noon.AddDays(1)));
            }
            else if (answer == "removed")
            {
                Assert.True(later.Remove(message));
            }

            if (changes)
            {
                await server.Send(":s RENAME #a #b :moved");
            }

            await server.Send(":s 311 me ann u new * :Ann", ":s 330 me ann friend :logged in", ":s 318 me ann :End");
        }

        if (answer == "same")
        {
            Assert.Equal("PRIVMSG ann hello", await server.Expect("PRIVMSG"));
            Assert.Empty(later.All);
            return;
        }

        if (answer is "gone" or "timeout")
        {
            await t.Until(() => message.IsLate, "the message waits");
            Assert.Contains("ann isn't there", later.Describe(message), StringComparison.Ordinal);
        }

        if (changes)
        {
            Assert.Equal("PRIVMSG #b next", await server.Expect("PRIVMSG"));
        }

        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/raw END"));
        await server.Expect("END");
        var sent = server.Received.Where(l => l.StartsWith("PRIVMSG", StringComparison.Ordinal));
        if (changes)
        {
            Assert.Equal("PRIVMSG #b next", Assert.Single(sent));
        }
        else
        {
            Assert.Empty(sent);
        }

        Assert.Equal(answer is "gone" or "timeout", message.IsLate);
        Assert.Equal(answer != "removed", later.All.Contains(message));
    });

    [Fact]
    public void A_message_follows_a_renamed_channel() => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(Noon);
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config("#a"), clock: clock) { Server = server };
        _ = t.Network.ConnectAsync();
        await server.Accept("draft/channel-rename");
        await server.Send(":me!u@h JOIN #a");
        await t.Until(() => t.Network.Find("#a")?.IsIn == true, "in #a");
        var here = t.Conversation("#a");
        Assert.Null(t.App.Later.Add(here, "hello", Noon.AddMinutes(1)));
        await server.Send(":s RENAME #a #b :moved");
        await t.Until(() => here.Name == "#b", "renamed");
        Assert.Equal("#b", Assert.Single(t.App.Later.All).Name);
        clock.Advance(TimeSpan.FromMinutes(1));
        t.App.Later.Tick();
        Assert.Equal("PRIVMSG #b hello", await server.Expect("PRIVMSG"));
    });

    [Fact]
    public void A_nick_learned_after_scheduling_still_belongs_to_the_same_person() => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(Noon);
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config("#a"), clock: clock) { Server = server };
        _ = t.Network.ConnectAsync();
        await server.Accept("extended-join");
        await server.Send(":me!u@h JOIN #a");
        await t.Until(() => t.Network.Find("#a")?.IsIn == true, "in #a");
        var later = t.App.Later;
        Assert.Null(later.Add(t.Network.OpenChat("ann"), "hello", Noon.AddMinutes(1)));
        await server.Send(":ann!u@h JOIN #a friend :Ann", ":ann!u@h QUIT :Bye", ":ann!x@h JOIN #a other :Eve");
        await t.Until(() => t.Conversation("#a").FindPerson("ann")?.Member.User.Account == "other", "someone else");
        clock.Advance(TimeSpan.FromMinutes(1));
        later.Tick();
        var held = Assert.Single(later.All);
        Assert.True(held.IsLate);
        Assert.Contains("ann isn't the same person as before", later.Describe(held), StringComparison.Ordinal);
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/raw END"));
        await server.Expect("END");
        Assert.DoesNotContain(server.Received, l => l.StartsWith("PRIVMSG", StringComparison.Ordinal));
    });

    [Fact]
    public void A_message_that_was_not_sent_says_when_it_was_due() => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(Noon);
        await using var t = new TestApp(clock: clock);
        var a = t.Network.Open("#a", ConversationKind.Channel);
        Assert.True(await Commands.TypedAsync(t.App, a, "/schedule 10m hello"));
        t.Listener.Take();
        clock.Advance(TimeSpan.FromMinutes(21));
        t.App.Later.Tick();
        var message = Assert.Single(t.App.Later.All);
        var when = Wording.Coming(message.At, clock.GetUtcNow());
        Assert.Equal($"The message to #a on Net that was to go out {when} wasn't sent, as Net isn't connected: hello. /schedule has it", Assert.Single(t.Listener.Take()));
        Assert.Equal($"Not sent, as Net isn't connected. It was to go out {when}, to #a on Net: hello", t.App.Later.Describe(message));
    });

    [Fact]
    public void One_that_is_late_waits_for_the_user() => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(Noon);
        await using var t = new TestApp(clock: clock);
        var a = t.Network.Open("#a", ConversationKind.Channel);
        Assert.True(await Commands.TypedAsync(t.App, a, "/schedule 10m good morning"));
        t.Listener.Take();

        // The connection can still come back.
        clock.Advance(TimeSpan.FromMinutes(15));
        t.App.Later.Tick();
        Assert.Empty(t.Listener.Take());
        clock.Advance(TimeSpan.FromMinutes(6));
        t.App.Later.Tick();
        t.App.Later.Tick();
        Assert.Contains("wasn't sent, as ", Assert.Single(t.Listener.Take()), StringComparison.Ordinal);
        Assert.True(Assert.Single(t.App.Later.All).IsLate);
        Assert.False(await Commands.TypedAsync(t.App, a, "/schedule send 1"));
        Assert.True(await Commands.TypedAsync(t.App, a, "/schedule move 1 1h"));
        Assert.False(Assert.Single(t.App.Later.All).IsLate);

        // They are in the settings, and go with their network.
        Assert.Equal("good morning", Assert.Single(t.App.Settings.Later).Text);
        await t.App.RemoveNetworkAsync(t.Network, forgetsHistory: false);
        Assert.Empty(t.App.Settings.Later);
    });
}
