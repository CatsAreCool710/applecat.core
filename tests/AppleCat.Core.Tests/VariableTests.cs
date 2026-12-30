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
using AppleCat.Irc.Protocol;
using AppleCat.Irc.Session;

namespace AppleCat.Core.Tests;

public sealed class VariableTests
{
    private static MessageEvent From(string nick, string where, string text) => new()
    {
        Sender = new IrcSource(nick, "u", "h"),
        Conversation = where,
        Text = text,
        Kind = MessageKind.Message,
    };

    private sealed class SleepingClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 1, 16, 18, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;

        public override long GetTimestamp() => 0;
    }

    [Fact]
    public void The_start_time_stays_the_same_after_sleep() => OneThread.Run(async () =>
    {
        var clock = new SleepingClock();
        await using var t = new TestApp(clock: clock);
        var started = Variables.Fill("$F", t.Network);
        var formatted = Variables.Fill("${F:yyyy-MM-dd HH:mm}", t.Network);
        clock.Now = clock.Now.AddMonths(6);
        Assert.Equal(started, Variables.Fill("$F", t.Network));
        Assert.Equal(formatted, Variables.Fill("${F:yyyy-MM-dd HH:mm}", t.Network));
    });

    [Theory]
    [InlineData("th-TH")]
    [InlineData("fa-IR")]
    [InlineData("ar-SA")]
    public void A_formatted_date_uses_the_same_calendar_as_the_plain_one(string culture) => OneThread.Run(async () =>
    {
        await using var t = new TestApp(clock: new SleepingClock());
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
        Assert.Equal(Variables.Fill("$date", t.Network), Variables.Fill("${date:yyyy-MM-dd}", t.Network));
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
        Assert.Equal(t.App.Clock.GetLocalNow().ToString("MMMM", CultureInfo.CurrentCulture), Variables.Fill("${date:MMMM}", t.Network));
    });

    [Fact]
    public void A_length_applies_even_to_a_number_or_date() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var a = t.Network.Open("#a", ConversationKind.Channel);
        string Fill(string text) => Variables.Fill(text, t.Network, a);
        a.Topic = "2026";
        Assert.Equal("2026", Fill("${topic:40}"));
        Assert.Equal(Wording.Shorten("2026", 2), Fill("${topic:2}"));
        Assert.Equal("2026", Fill("${topic:F0}"));
        a.Topic = "cat";
        Assert.Equal("cat", Fill("${topic:40}"));
        Assert.Equal("CAT", Fill("${topic:upper}"));
        Assert.Equal(Fill("$date"), Fill("${date:40}"));
        Assert.Equal(Fill("$date")[..4], Fill("${date:yyyy}"));
    });

    [Fact]
    public void Variables_know_the_conversation_and_what_happened() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.Network.Handle(new JoinedEvent("#a", new UserInfo("me", "u", "home.test"), IsSelf: true));
        t.Network.Handle(new MembersEvent("#a", [new ChannelMember(new UserInfo("me", "u", "home.test"), "@"), new ChannelMember(new UserInfo("bob"), "")]));
        t.Network.Handle(From("bob", "#a", "hello"));
        t.Network.Handle(From("ann", "ann", "psst"));
        t.Network.Handle(new JoinedEvent("#a", new UserInfo("cat"), IsSelf: false));
        var a = t.Conversation("#a");
        string Fill(string text, Conversation? where = null) => Variables.Fill(text, t.Network, where ?? a);
        Assert.Equal("#a 3 @ bob ann cat", Fill("$C $users $P $lastspoke $lastmsg $lastjoin"));
        Assert.Equal("u@home.test", Fill("$address"));
        Assert.Equal("ann", Fill("$Q", t.Conversation("ann")));
        Assert.Equal("", Fill("$Q"));

        // A letter can follow in braces, and what isn't a variable stays.
        Assert.Equal("meow $5 $nothing $", Fill("${N}ow $5 $nothing $$"));

        // CTCP replies have no conversation, and nothing about others gets out in them.
        Assert.Equal("$C $lastmsg me", Variables.Fill("$C $lastmsg $N", t.Network));
        Assert.All(Variables.All, v => Assert.NotNull(Variables.ValueOf(v.Name, t.Network, a)));
        Assert.All(Variables.All, v => Assert.Equal(v.NeedsPlace, Variables.ValueOf(v.Name, t.Network) is null));
    });

    [Fact]
    public void Programs_add_variables_of_their_own() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.App.AddVariable("song", "what is playing", () => "Cats");
        Assert.Equal("Cats", Variables.Fill("$song", t.Network));
        Assert.Throws<ArgumentException>(() => t.App.AddVariable("topic", "", () => ""));
        Assert.Throws<ArgumentException>(() => t.App.AddVariable("x1", "", () => ""));
        t.App.RemoveVariable("song");
        Assert.Equal("$song", Variables.Fill("$song", t.Network));
    });

    [Fact]
    public void New_commands_answer() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.Network.Handle(new JoinedEvent("#a", new UserInfo("me"), IsSelf: true));
        var a = t.Conversation("#a");
        t.App.Current = a;
        async Task<string> Type(string text)
        {
            await Commands.TypedAsync(t.App, a, text);
            return t.App.Announcer.Last;
        }

        Assert.Equal("cap A, n, n, underscore, 1", await Type("/spell Ann_1"));
        Assert.Contains("not connected", await Type("/lag"), StringComparison.Ordinal);
        Assert.Equal("All cleared", await Type("/clear all"));
        Assert.Equal("No network is reconnecting", await Type("/rmreconns"));
        await Type("/alias where /echo ${C}!");
        Assert.True(await Commands.TypedAsync(t.App, a, "/where"));
        Assert.Contains(a.Lines, l => l.Text == "#a!");
        await Type("/partall");
        Assert.Null(t.Network.Find("#a"));
    });

    [Fact]
    public void Lag_is_measured_when_asked() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");
        var asking = Commands.TypedAsync(t.App, t.Network.Server, "/lag");
        var ping = await server.Expect("PING");
        await server.Send(":s PONG s " + ping[(ping.IndexOf("PING ", StringComparison.Ordinal) + 5)..]);
        Assert.True(await asking);
        Assert.StartsWith("Lag to ", t.App.Announcer.Last, StringComparison.Ordinal);
        Assert.DoesNotContain("lag", Wording.StateOf(t.Network), StringComparison.Ordinal);
        t.App.Preferences.LeastLag = 0;
        Assert.Contains("lag ", Wording.StateOf(t.Network), StringComparison.Ordinal);
    });
}
