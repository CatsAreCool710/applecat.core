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

using AppleCat.Irc.Session;
using Microsoft.Extensions.Time.Testing;

namespace AppleCat.Core.Tests;

public sealed class AwayNickTests
{
    private static async Task<TestApp> Connect(ScriptedServer server, string all, string own = "")
    {
        var config = server.Config();
        config.AwayNick = own;
        var settings = new Settings { Networks = [config] };
        settings.Preferences.AwayNick = all;
        var t = new TestApp(settings: settings) { Server = server };
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => t.Listener.Said.Contains("Net: Connected"), "connected");
        await server.Send(":me!u@h JOIN #a", ":s 353 me = #a :me ann", ":s 366 me #a :End");
        await t.Until(() => t.Network.Find("#a")?.People.Count == 2, "in the channel");
        return t;
    }

    private static Task<bool> Type(TestApp t, string text) => Commands.TypedAsync(t.App, t.Conversation("#a"), text);

    [Theory]
    [InlineData("$N|away", "", "me|away")]
    [InlineData("$N|away", "$N_afk", "me_afk")]
    [InlineData("", "asleep", "asleep")]
    public void Has_another_nick_while_away(string all, string own, string expected) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server, all, own);
        await Type(t, "/away lunch");
        await server.Expect("AWAY");
        await server.Send(":s 306 me :Away");
        await server.Expect("NICK " + expected);
        await server.Send($":me!u@h NICK {expected}");
        await t.Until(() => t.Network.Nick == expected, "another nick");

        // Others know us by the usual one, unless somebody has it now.
        await server.Send(":ann!a@h PRIVMSG #a :me: are you there?");
        await t.Until(() => t.Conversation("#a").Lines.Any(l => l.Text.Contains("are you there", StringComparison.Ordinal)), "a message");
        Assert.True(t.Conversation("#a").Lines.Last(l => l.Text.Contains("are you there", StringComparison.Ordinal)).IsMention);
        await server.Send(":me!x@y JOIN #a", ":ann!a@h PRIVMSG #a :me: hello you");
        await t.Until(() => t.Conversation("#a").Lines.Any(l => l.Text.Contains("hello you", StringComparison.Ordinal)), "another");
        Assert.False(t.Conversation("#a").Lines.Last(l => l.Text.Contains("hello you", StringComparison.Ordinal)).IsMention);
        await server.Send(":me!x@y QUIT");

        // Another reason doesn't change it again.
        await Type(t, "/away dinner");
        await server.Send($":s 306 {expected} :Away");
        await Type(t, "/back");
        await server.Send($":s 305 {expected} :Back");
        await server.Expect("NICK me");
        await server.Send($":{expected}!u@h NICK me");
        await t.Until(() => t.Network.Nick == "me", "the usual nick");
        Assert.Equal(2, (await server.Rest(t)).Count(l => l.StartsWith("NICK ", StringComparison.Ordinal)) - 1);
    });

    [Theory]
    [InlineData("", "")]
    [InlineData("$N|away", "$N")]
    public void Keeps_the_nick(string all, string own) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server, all, own);
        await Type(t, "/away lunch");
        await server.Send(":s 306 me :Away");
        await t.Until(() => t.Network.IsAway, "away");
        await Type(t, "/back");
        await server.Send(":s 305 me :Back");
        await t.Until(() => !t.Network.IsAway, "back");
        Assert.Single(await server.Rest(t), l => l.StartsWith("NICK ", StringComparison.Ordinal));
    });

    [Fact]
    public void Leaves_a_nick_that_was_taken_in_between_and_one_that_was_refused() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server, "$N|away");
        await Type(t, "/away");
        await server.Send(":s 306 me :Away");
        await server.Expect("NICK me|away");
        await server.Send(":s 433 me me|away :In use");
        await t.Until(() => t.Listener.Said.Any(s => s.Contains("me|away was refused", StringComparison.Ordinal)), "refused");
        await Type(t, "/back");
        await server.Send(":s 305 me :Back");
        await t.Until(() => !t.Network.IsAway, "back");

        await Type(t, "/away");
        await server.Send(":s 306 me :Away");
        await server.Expect("NICK me|away");
        await server.Send(":me!u@h NICK me|away");
        await t.Until(() => t.Network.Nick == "me|away", "another nick");
        await Type(t, "/nick zoe");
        await server.Expect("NICK zoe");
        await server.Send(":me|away!u@h NICK zoe");
        await t.Until(() => t.Network.Nick == "zoe", "one of our own");
        await Type(t, "/back");
        await server.Send(":s 305 zoe :Back");
        await t.Until(() => !t.Network.IsAway, "back");
        Assert.DoesNotContain("NICK me", (await server.Rest(t)).SkipWhile(l => !l.StartsWith("USER", StringComparison.Ordinal)));
    });

    [Fact]
    public void Is_back_even_when_it_was_only_for_a_moment() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server, "$N|away");
        await Type(t, "/away");
        await Type(t, "/back");
        await server.Send(":s 306 me :Away", ":s 305 me :Back", ":me!u@h NICK me|away");
        await server.Expect("NICK me|away");
        await server.Expect("NICK me");
        await server.Send(":me|away!u@h NICK me");
        await t.Until(() => t.Network.Nick == "me" && !t.Network.IsAway, "as before");
    });

    [Fact]
    public void A_variable_that_changed_cannot_give_us_a_bad_nick() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server, "");
        var suffix = "out";
        t.App.AddVariable("suffix", "After the nick", () => suffix);
        Assert.True(await Type(t, "/set away_nick $N|$suffix"));
        Assert.Equal("me|out", t.Network.AwayNick.Of("me"));
        suffix = "out:today";
        await Type(t, "/away");
        await server.Expect("AWAY");
        var start = server.Received.Count;
        await server.Send(":s 306 me :Away");
        await t.Until(() => t.Network.IsAway, "away");
        Assert.DoesNotContain(await server.Rest(t, start), l => l.StartsWith("NICK ", StringComparison.Ordinal));
        Assert.Contains(t.Listener.Said, s => s.Contains("away nick", StringComparison.Ordinal));
        Assert.Equal("me", t.Network.Nick);
    });

    [Fact]
    public void Fits_what_the_server_takes() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server, "$N|away");
        await server.Send(":s 005 me NICKLEN=9 :are supported by this server");
        await t.Until(() => t.Network.Rules.NickLength == 9, "the limit");
        Assert.Equal("jere|away", t.Network.AwayNick.Of("jeremiah"));
        Assert.Equal("ann|away", t.Network.AwayNick.Of("ann"));
        Assert.False(await Type(t, "/set away_nick two words"));
        Assert.True(await Type(t, "/network set away_nick $N_afk"));
        Assert.Equal("$N_afk", t.Network.Config.AwayNick);
    });
}
