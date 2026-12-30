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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_crossed_offer_can_be_taken_or_closed(bool close) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server);
        t.App.Preferences.FileWay = FileWay.Connect;
        t.App.Preferences.FileAddress = "127.0.0.1";
        Assert.True(await Type(t, "/dcc chat ann"));
        await server.Expect("PRIVMSG ann :\u0001DCC CHAT chat 199 0 ");
        using var listener = DccListener.Open(0, 0);
        await server.Send(Ctcp($"CHAT chat 2130706433 {listener.Port}"));
        var chats = t.App.DirectChats;
        await t.Until(() => chats.Offered(t.Network, "ann") is not null, "both questions");
        Assert.Equal(2, chats.All.Count);
        if (close)
        {
            Assert.True(await Type(t, "/dcc close chat ann"));
            Assert.Null(chats.Offered(t.Network, "ann"));
            await server.Expect("NOTICE ann :\u0001DCC REJECT CHAT chat\u0001");
            await t.Until(() => chats.All.Count == 0, "both closed");
            return;
        }

        Assert.True(await Type(t, "/dcc chat ann"));
        Assert.Null(chats.Offered(t.Network, "ann"));
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Stop);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        await using var ann = new DccChat(await listener.AcceptAsync(limit.Token));
        await t.Until(() => t.Network.Find("=ann")?.IsIn == true, "open");
        Assert.Equal(DirectChatState.Open, Assert.Single(chats.All).State);
        Assert.True(await Commands.TypedAsync(t.App, t.Conversation("=ann"), "one chat"));
        Assert.Equal("one chat", (await ann.ReadAsync(limit.Token))?.Text);
    });

    [Theory]
    [InlineData(FileWay.Connect, FileWay.Connect)]
    [InlineData(FileWay.Listen, FileWay.Listen)]
    [InlineData(FileWay.Listen, FileWay.Connect)]
    [InlineData(FileWay.Connect, FileWay.Listen)]
    public void Two_people_can_ask_and_accept_at_the_same_time(FileWay firstWay, FileWay secondWay) => OneThread.Run(async () =>
    {
        using var first = new ScriptedServer();
        using var second = new ScriptedServer();
        await using var ann = await Connect(first);
        await using var bob = await Connect(second);

        async Task Ask(ScriptedServer server, TestApp t, string nick, string other, FileWay way)
        {
            await server.Send($":me!u@h NICK :{nick}");
            await t.Until(() => t.Network.Nick == nick, "own nick");
            t.App.Preferences.FileWay = way;
            t.App.Preferences.FileAddress = "127.0.0.1";
            Assert.True(await Type(t, "/dcc chat " + other));
        }

        async Task Relay(ScriptedServer server, ScriptedServer to, string nick, string other)
        {
            var sent = await server.Expect($"PRIVMSG {other} :\u0001DCC CHAT chat ");
            var body = sent[(sent.IndexOf('\u0001', StringComparison.Ordinal))..];
            Assert.True(body.StartsWith("\u0001DCC CHAT chat 2130706433 ", StringComparison.Ordinal)
                || body.StartsWith("\u0001DCC CHAT chat 199 0 ", StringComparison.Ordinal));
            await to.Send($":{nick}!u@h PRIVMSG {other} :{body}");
        }

        await Ask(first, ann, "ann", "bob", firstWay);
        await Ask(second, bob, "bob", "ann", secondWay);
        await Relay(first, second, "ann", "bob");
        await Relay(second, first, "bob", "ann");
        await ann.Until(() => ann.App.DirectChats.Offered(ann.Network, "bob") is not null
            && bob.App.DirectChats.Offered(bob.Network, "ann") is not null, "both questions");
        Assert.True(await Type(ann, "/dcc chat bob"));
        Assert.True(await Type(bob, "/dcc chat ann"));
        Assert.Null(ann.App.DirectChats.Offered(ann.Network, "bob"));
        Assert.Null(bob.App.DirectChats.Offered(bob.Network, "ann"));
        if (firstWay == FileWay.Connect && secondWay == FileWay.Connect)
        {
            await Relay(first, second, "ann", "bob");
            await Relay(second, first, "bob", "ann");
        }

        static bool Open(TestApp t) => t.App.DirectChats.All is [{ State: DirectChatState.Open }];
        await ann.Until(() => Open(ann) && Open(bob), "one open chat on each side", 12);
        Assert.True(await Commands.TypedAsync(ann.App, ann.Conversation("=bob"), "hello"));
        await bob.Until(() => bob.Conversation("=ann").Lines.Any(l => l.Text == "hello"), "heard by bob", 12);
        Assert.True(await Commands.TypedAsync(bob.App, bob.Conversation("=ann"), "hi"));
        await ann.Until(() => ann.Conversation("=bob").Lines.Any(l => l.Text == "hi"), "heard by ann", 12);
    });

    [Fact]
    public void Closing_during_a_crossed_offer_stops_both_attempts() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server);
        t.App.Preferences.FileWay = FileWay.Listen;
        t.App.Preferences.FileAddress = "127.0.0.1";
        Assert.True(await Type(t, "/dcc chat sam"));
        await server.Expect("PRIVMSG sam :\u0001DCC CHAT chat 2130706433 ");
        using var listener = DccListener.Open(0, 0);
        await server.Send($":sam!u@h PRIVMSG me :\u0001DCC CHAT chat 2130706433 {listener.Port}\u0001");
        var chats = t.App.DirectChats;
        await t.Until(() => chats.Offered(t.Network, "sam") is not null, "both questions");
        Assert.True(await Type(t, "/dcc chat sam"));
        Assert.True(await Type(t, "/dcc close chat sam"));
        await t.Until(() => chats.All.Count == 0, "both closed", 5);
        Assert.Null(t.Network.Find("=sam"));
    });

    [Fact]
    public void Accepting_a_direct_chat_leaves_the_user_where_they_went() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server);
        using var listener = DccListener.Open(0, 0);
        await server.Send(Ctcp($"CHAT chat 2130706433 {listener.Port}"));
        await t.Until(() => t.App.DirectChats.Offered(t.Network, "ann") is not null, "offered");
        var bob = t.Network.OpenChat("bob");
        t.App.DirectChats.Changed += () =>
        {
            if (t.App.DirectChats.With(t.Network, "ann") is { State: DirectChatState.Waiting })
            {
                t.App.Current = bob;
            }
        };
        Assert.True(await Type(t, "/dcc chat ann"));
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Stop);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        await using var ann = new DccChat(await listener.AcceptAsync(limit.Token));
        await t.Until(() => t.Network.Find("=ann")?.IsIn == true, "open");
        Assert.Same(bob, t.App.Current);
    });

    [Fact]
    public void Direct_chat_uses_the_networks_old_encoding_in_both_directions() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server);
        t.Network.Config.OldEncoding = "windows-1252";
        t.Network.Config.SendsOldEncoding = true;
        using var listener = DccListener.Open(0, 0);
        await server.Send(Ctcp($"CHAT chat 2130706433 {listener.Port}"));
        await t.Until(() => t.App.DirectChats.Offered(t.Network) is not null, "offered");
        Assert.True(await Type(t, "/dcc chat ann"));
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Stop);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        await using var ann = await listener.AcceptAsync(limit.Token);
        await t.Until(() => t.Network.Find("=ann")?.IsIn == true, "open");
        byte[] text = [99, 97, 102, 0xe9, 10];
        await ann.WriteAsync(text, limit.Token);
        var here = t.Conversation("=ann");
        await t.Until(() => here.Lines.Any(l => l.IsChat), "heard");
        Assert.Equal("café", Assert.Single(here.Lines, l => l.IsChat).Text);
        Assert.True(await Commands.TypedAsync(t.App, here, "café"));
        var sent = new byte[text.Length];
        await ann.ReadExactlyAsync(sent, limit.Token);
        Assert.Equal(text, sent);
    });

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
        Assert.DoesNotContain(await server.Rest(t),
            l => l.Contains("hello", StringComparison.Ordinal) || l.Contains("still you?", StringComparison.Ordinal) || l.Contains("=ann", StringComparison.Ordinal));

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
