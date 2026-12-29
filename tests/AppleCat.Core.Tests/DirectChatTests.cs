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

using System.Net;
using AppleCat.Irc.Dcc;

namespace AppleCat.Core.Tests;

/// <summary>Conversations straight between two people, of whom the other is played by the test.</summary>
public sealed class DirectChatTests
{
    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    private static async Task<TestApp> Connect(ScriptedServer server)
    {
        var t = new TestApp(server.Config()) { Server = server };
        t.App.Files.AllowsThisComputer = true;
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");
        return t;
    }

    private static string Ctcp(string text, string nick = "ann", string command = "PRIVMSG") => $":{nick}!u@h {command} me :\u0001DCC {text}\u0001";

    private static Task<bool> Type(TestApp t, string text) => Commands.TypedAsync(t.App, t.App.Current!, text);

    [Fact]
    public void Someone_asks_and_is_accepted() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server);
        using var listener = DccListener.Open(0, 0);
        await server.Send(Ctcp($"CHAT chat 2130706433 {listener.Port}"));
        await t.Until(() => t.App.DirectChats.Offered(t.Network, "ann") is not null, "offered");
        Assert.Contains(t.Listener.Said, s => s.Contains("ann asks for a direct chat", StringComparison.Ordinal));
        Assert.Null(t.Network.Find("=ann"));

        Assert.True(await Type(t, "/dcc get ann"));
        await using var ann = new DccChat(await listener.AcceptAsync(Stop));
        await t.Until(() => t.App.Current is { Kind: ConversationKind.Direct, Title: "ann (direct)", IsIn: true }, "open");
        var where = t.App.Current!;
        t.Listener.Said.Clear();
        await ann.SayAsync("hi", false, Stop);
        await t.Until(() => where.Lines.Any(l => l.Text == "hi"), "heard");
        Assert.Contains(t.Listener.Said, s => s.Contains("hi", StringComparison.Ordinal));
        Assert.True(await Type(t, "hello"));
        Assert.Equal(("hello", false), await ann.ReadAsync(Stop));
        Assert.Single(where.Lines, l => l is { IsOwn: true, Text: "hello" });

        // The server hears nothing of it, and someone who has another nick now is still the same person.
        await server.Send(":ann!u@h NICK anna");
        await t.Until(() => where.Name == "=anna", "renamed");
        Assert.True(await Type(t, "still you?"));
        Assert.Equal("still you?", (await ann.ReadAsync(Stop))!.Value.Text);
        Assert.DoesNotContain(server.Received, l => l.Contains("hello", StringComparison.Ordinal) || l.Contains("=ann", StringComparison.Ordinal));

        await ann.DisposeAsync();
        await t.Until(() => !where.IsIn, "ended");
        Assert.EndsWith(", ended", where.Spoken, StringComparison.Ordinal);
        Assert.False(await Type(t, "gone?"));
        Assert.Contains(t.Listener.Said, s => s.Contains("Not sent, because the direct chat isn't open", StringComparison.Ordinal));
    });

    [Theory]
    [InlineData("")]
    [InlineData("CHANTYPES==#")]
    public void Nothing_from_the_server_gets_into_it(string rules) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server);
        using var listener = DccListener.Open(0, 0);
        await server.Send(Ctcp($"CHAT chat 2130706433 {listener.Port}"));
        await t.Until(() => t.App.DirectChats.Offered(t.Network, "ann") is not null, "offered");
        Assert.True(await Type(t, "/dcc get ann"));
        await using var ann = new DccChat(await listener.AcceptAsync(Stop));
        await t.Until(() => t.Network.Find("=ann") is { IsIn: true }, "open");
        var where = t.Network.Find("=ann")!;
        await t.Until(() => where.Lines.Count > 0, "told");
        t.Network.OpenChat("bob");
        t.App.Current = t.Network.Server;
        var before = where.Lines.Select(l => l.Text).ToList();
        t.App.Preferences.HoldsStrangers = true;
        if (rules.Length > 0)
        {
            await server.Send($":irc.test 005 me {rules} :are supported by this server");
        }

        await server.Send(
            ":=ann!e@x PRIVMSG me :not ann",
            ":=ann!e@x NOTICE me :not ann either",
            ":me!u@h PRIVMSG =ann :never said",
            ":=ann!e@x TAGMSG me",
            ":bob!b@b NICK =ann",
            ":me!u@h JOIN =ann",
            ":irc.test 332 me =ann :a topic",
            ":zed!u@h JOIN =ann",
            ":zed!u@h PRIVMSG =ann :hello all",
            ":zed!u@h PART =ann :bye",
            ":=ann!e@x QUIT :gone",
            ":cat!u@h PRIVMSG me :last");
        await t.Until(() => t.Network.Strangers.Waiting.Any(h => h.Nick == "cat"), "all heard");
        Assert.Equal(before, where.Lines.Select(l => l.Text));
        Assert.Same(where, t.Network.Find("=ann"));
        Assert.Equal(("ann (direct)", ConversationKind.Direct, true), (where.Title, where.Kind, where.IsIn));
        Assert.Single(t.Network.Conversations, c => c.Name == "=ann");

        // The real one is still heard there, and gets what is written there.
        await ann.SayAsync("I am ann", false, Stop);
        await t.Until(() => where.Lines.Any(l => l.Text == "I am ann"), "heard");
        Assert.True(await Commands.TypedAsync(t.App, where, "to ann alone"));
        Assert.Equal("to ann alone", (await ann.ReadAsync(Stop))!.Value.Text);
        Assert.DoesNotContain(server.Received, l => l.Contains("to ann alone", StringComparison.Ordinal));
    });

    [Fact]
    public void Someone_whose_nick_looks_like_a_direct_chat_is_a_stranger_like_others() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server);
        t.App.Preferences.HoldsStrangers = true;
        await server.Send(":=ann!e@x PRIVMSG me :hi");
        await t.Until(() => t.Network.Strangers.Waiting is [{ Nick: "≡=ann" }], "held");
        Assert.True(await Type(t, "/requests accept ≡=ann"));
        var chat = t.Conversation("≡=ann");
        Assert.Equal(ConversationKind.Chat, chat.Kind);
        Assert.Contains(chat.Lines, l => l.Text == "hi");
        Assert.Null(t.Network.Find("=ann"));

        // An answer goes to the nick that the server knows, and comes back into the same chat.
        Assert.True(await Commands.TypedAsync(t.App, chat, "hello"));
        Assert.Equal("PRIVMSG =ann hello", await server.Expect("PRIVMSG"));
        await t.Until(() => chat.Lines.Any(l => l is { IsOwn: true, Text: "hello" }), "shown");
        Assert.Null(t.Network.Find("≡≡=ann"));
    });

    [Theory]
    [InlineData("=ann", "≡=ann")]
    [InlineData("≡=ann", "≡≡=ann")]
    [InlineData("==ann", "≡==ann")]
    [InlineData("ann", "ann")]
    [InlineData("≡ann", "≡ann")]
    [InlineData("#cats", "#cats")]
    public void Names_from_the_network_stay_apart(string name, string shown)
    {
        Assert.Equal(shown, NetworkNames.Shown(name));
        Assert.Equal(name, NetworkNames.OnServer(shown));
        Assert.False(DirectChats.IsName(shown));
    }

    [Fact]
    public void Someone_who_is_ignored_stays_so() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server);
        using var listener = DccListener.Open(0, 0);
        await server.Send(Ctcp($"CHAT chat 2130706433 {listener.Port}"));
        await t.Until(() => t.App.DirectChats.Offered(t.Network) is not null, "offered");
        Assert.True(await Type(t, "/dcc chat ann"));
        await using var ann = new DccChat(await listener.AcceptAsync(Stop));
        await t.Until(() => t.Network.Find("=ann") is { IsIn: true }, "open");
        Assert.True(await Type(t, "/ignore ann"));
        await ann.SayAsync("listen to me", false, Stop);
        Assert.True(await Type(t, "/unignore ann"));
        await ann.SayAsync("now", false, Stop);
        await t.Until(() => t.Conversation("=ann").Lines.Any(l => l.Text == "now"), "heard");
    });

    [Fact]
    public void Declines_and_is_declined() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server);
        await server.Send(Ctcp("CHAT chat 2130706433 5000"));
        await t.Until(() => t.App.DirectChats.Offered(t.Network) is not null, "offered");
        Assert.True(await Type(t, "/dcc close chat ann"));
        await server.Expect("NOTICE ann :\u0001DCC REJECT CHAT chat\u0001");
        Assert.Empty(t.App.DirectChats.All);

        t.App.Preferences.FileWay = FileWay.Connect;
        Assert.True(await Type(t, "/dcc chat -secure ann"));
        await server.Expect("PRIVMSG ann :\u0001DCC SCHAT chat 199 0 ");
        await server.Send(Ctcp("REJECT CHAT chat", command: "NOTICE"));
        await t.Until(() => t.App.DirectChats.All.Count == 0, "declined");
        Assert.Contains(t.Listener.Said, s => s.Contains("They declined", StringComparison.Ordinal));
    });

    [Fact]
    public void Too_many_who_ask_and_odd_ones_are_refused() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server);
        t.App.Files.AllowsThisComputer = false;
        for (var i = 0; i < 25; i++)
        {
            await server.Send(Ctcp("CHAT chat 2130706433 5000", "nick" + i));
        }

        await server.Send(Ctcp("CHAT wboard 2130706433 5000", "zoe"));
        await t.Until(() => t.Network.Server.Lines.Any(l => l.Text.Contains("zoe asked for a direct connection of a kind", StringComparison.Ordinal)), "the last");

        // So many are a flood, which the list has and nobody needs to hear.
        Assert.Equal(5, t.Listener.Said.Count(s => s.Contains(" asks for a direct chat", StringComparison.Ordinal)));
        Assert.Equal(20, t.App.DirectChats.All.Count);

        // Nobody makes us connect to this computer.
        Assert.True(await Type(t, "/dcc chat nick3"));
        await t.Until(() => t.Listener.Said.Exists(s => s.StartsWith("No direct chat with nick3", StringComparison.Ordinal)), "refused");
    });
}
