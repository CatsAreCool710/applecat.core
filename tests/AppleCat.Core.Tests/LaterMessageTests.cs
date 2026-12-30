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
            await server.Send("PING :after");
            await server.Expect("PONG");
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
        await server.Send("PING :after");
        await server.Expect("PONG");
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
