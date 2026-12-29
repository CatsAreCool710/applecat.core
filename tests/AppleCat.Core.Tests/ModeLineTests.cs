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
using AppleCat.Irc.Net;

namespace AppleCat.Core.Tests;

/// <summary>What the list shows of a channel's modes, and when.</summary>
public sealed class ModeLineTests
{
    private static async Task<TestApp> Connect(ScriptedServer server)
    {
        var t = new TestApp(server.Config()) { Server = server };
        await t.App.StartAsync();
        await server.Accept("server-time message-tags");
        await t.Until(() => t.Network.IsConnected, "connected");
        return t;
    }

    private static string At(int seconds) => $"@time={DateTimeOffset.UtcNow.AddSeconds(seconds):yyyy-MM-dd'T'HH:mm:ss.fff'Z'}";

    private static async Task Join(TestApp t, ScriptedServer server, int clock)
    {
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/join #new"));
        await server.Expect("JOIN #new");

        // The bouncer asked for the modes itself, and passes on what it got.
        var at = At(clock);
        await server.Send($"{at} :me!u@h JOIN #new", $"{at} :irc.example.org MODE #new +nt", ":s 353 me = #new :@me", ":s 366 me #new :End",
            ":s 324 me #new +nt", $":s 329 me #new {DateTimeOffset.UtcNow.ToUnixTimeSeconds()}");
        await t.Until(() => t.Network.Find("#new")?.Lines.Any(l => l.Text.StartsWith("Channel made ", StringComparison.Ordinal)) == true, "all of it");
    }

    private static string[] Shown(TestApp t) =>
        [.. t.Conversation("#new").Lines.Where(l => l.Kind != LineKind.Day).Select(l => l.Text.StartsWith("Channel made ", StringComparison.Ordinal) ? "Channel made" : l.Text)];

    [Theory]
    [InlineData(0)]
    [InlineData(30)]
    [InlineData(-30)]
    public void A_new_channel_tells_its_modes_once(int clock) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server);
        await Join(t, server, clock);
        string[] expected = ["You joined #new", "Modes: +nt by irc.example.org", "Channel made"];
        Assert.Equal(expected, Shown(t));

        // The history on this computer has the same lines, whatever the clocks say.
        await t.Network.LoadStoredAsync(t.Conversation("#new"));
        t.Conversation("#new").HasAllStored = false;
        t.Conversation("#new").OldestStored = null;
        await t.Network.LoadStoredAsync(t.Conversation("#new"));
        Assert.Equal(expected, Shown(t));
    });

    [Theory]
    [InlineData(6)]
    [InlineData(-90)]
    public void Own_lines_are_by_the_servers_clock(int clock) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server);
        await server.Send($"{At(clock)} PING :x");
        await server.Expect("PONG");
        await Join(t, server, clock);
        var channel = t.Conversation("#new");
        t.App.Write(channel, ["Something of AppleCat's own"]);
        Assert.True(await Commands.TypedAsync(t.App, channel, "hello"));
        await t.Until(() => channel.Lines[^1].Text == "hello", "the message");
        var there = DateTimeOffset.UtcNow.AddSeconds(clock);
        Assert.All(channel.Lines.Where(l => l.Kind != LineKind.Day), l => Assert.InRange((l.Time - there).Duration(), TimeSpan.Zero, TimeSpan.FromSeconds(4)));
    });

    [Fact]
    public void The_modes_come_when_the_user_asks() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server);
        await Join(t, server, 0);
        var channel = t.Conversation("#new");
        Assert.True(await Commands.TypedAsync(t.App, channel, "/mode"));
        Assert.Equal("MODE #new", await server.Expect("MODE"));
        await server.Send(":s 324 me #new +ntkl key 5", ":s NOTICE me :one");
        await t.Until(() => channel.Lines[^1].Text == "Modes: +ntkl key 5", "the answer");

        // For a window it is no line, also when the user asks right after.
        await t.Network.AskModesAsync(channel);
        Assert.Equal("MODE #new", await server.Expect("MODE"));
        Assert.True(await Commands.TypedAsync(t.App, channel, "/raw MODE #new"));
        Assert.Equal("MODE #new", await server.Expect("MODE"));
        await server.Send(":s 324 me #new +i", ":s 324 me #new +", ":s 324 me #new +s");
        await t.Until(() => channel.HasMode('s'), "all three");
        Assert.Equal("Modes: none", channel.Lines[^1].Text);
        Assert.DoesNotContain(channel.Lines, l => l.Text is "Modes: +i" or "Modes: +s");
    });

    [Fact]
    public void Modes_are_letters_or_words() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server);
        await Join(t, server, 0);
        var channel = t.Conversation("#new");
        await server.Send(":ann!a@h MODE #new +ov-t+k bob cat secret", ":s NOTICE me :one");
        await t.Until(() => channel.Lines[^1].Text == "Modes: +ov-t+k bob cat by ann", "letters");
        Assert.True(await Commands.TypedAsync(t.App, channel, "/set show_modes_in_words on"));
        await server.Send(":ann!a@h MODE #new +ov-t+k bob cat secret");
        await t.Until(() => channel.Lines[^1].Text == "ann made bob op, gave voice to cat, let everyone change the topic, set a channel key", "words");
    });
}
