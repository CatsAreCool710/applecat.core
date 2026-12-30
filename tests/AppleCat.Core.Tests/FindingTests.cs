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

namespace AppleCat.Core.Tests;

/// <summary>Mentions, links, first unread, messages by number, and going to a server by its address.</summary>
public sealed class FindingTests
{
    private static async Task<(ScriptedServer Server, TestApp App)> Start(string capabilities = "")
    {
        var server = new ScriptedServer();
        var t = new TestApp(server.Config("#a")) { Server = server };
        var connecting = t.Network.ConnectAsync();
        await server.Accept(capabilities);
        await connecting;
        await server.Expect("JOIN");
        await server.Send(":me!u@h JOIN #a", ":s 353 me = #a :me @ann", ":s 366 me #a :End");
        await t.Until(() => t.Network.Find("#a")?.IsIn == true, "joined");
        return (server, t);
    }

    private static Task<bool> Type(TestApp t, string text) => Commands.TypedAsync(t.App, t.Conversation("#a"), text);

    [Fact]
    public void Mentions_and_links_come_from_every_conversation_once() => OneThread.Run(async () =>
    {
        var (server, t) = await Start();
        using var one = server;
        await using var two = t;
        await server.Send(
            ":ann!u@h PRIVMSG #a :me: look at https://example.org/a and https://example.org/b",
            ":ann!u@h PRIVMSG #a :nothing here",
            ":bob!u@h PRIVMSG me :see https://example.org/c");
        await t.Until(() => t.Network.Find("bob")?.Lines.Any(l => l.Sender == "bob") == true, "bob");
        var mentions = await t.App.Finding.MentionsAsync();
        Assert.Single(mentions, m => m.Conversation == "#a" && m.Line.Sender == "ann");

        var links = await t.App.Finding.LinksAsync();
        Assert.Equal(["https://example.org/c", "https://example.org/b", "https://example.org/a"], links.Select(l => l.Target));
        Assert.Equal(2, (await t.App.Finding.LinksAsync(t.Conversation("#a"))).Length);

        // What isn't kept is found as long as it is open.
        t.App.History.Forget(t.Network.Config.Id, null);
        Assert.Equal(3, (await t.App.Finding.LinksAsync()).Length);
        Assert.Equal(mentions[0].Line.Text, (await t.App.OpenAsync(mentions[0]))?.Text);
    });

    [Theory]
    [InlineData("again")]
    [InlineData("found")]
    [InlineData("/mentions goto 1")]
    [InlineData("/bookmarks goto 1")]
    public void An_older_message_leaves_the_user_where_they_went(string what) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var a = t.Network.Open("#a", ConversationKind.Channel);
        t.App.Current = a;
        await a.Loading;
        t.Network.Handle(ModelTests.Said("ann", "me: cats", "#a", id: "one"));
        var line = a.Find("one")!;
        Assert.Null(t.App.Bookmarks.Add(a, line));
        var found = Assert.Single(await t.App.Finding.MentionsAsync());

        // Hold the history back on the way to the message.
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        a.Loading = ready.Task;
        List<ChatLine> asked = [];
        t.App.LineAsked += (_, l) => asked.Add(l);
        async Task Find()
        {
            if (what == "again")
            {
                a.Clear();
                Finding.Start(a, "cats");
                Assert.Null(await t.App.Finding.AgainAsync(a));
            }
            else if (what == "found")
            {
                Assert.Equal("one", (await t.App.OpenAsync(found))?.MessageId);
            }
            else
            {
                Assert.True(await Type(t, what));
            }
        }

        var finding = Find();
        Assert.False(finding.IsCompleted);
        var b = t.Network.Open("#b", ConversationKind.Channel);
        t.App.Current = b;
        t.Listener.Take();
        ready.SetResult();
        await finding.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Same(b, t.App.Current);
        Assert.Empty(asked);
        Assert.Equal("one", a.Search?.At?.MessageId);
        Assert.True(a.Found?.Fits(a.Find("one")!));
        Assert.Equal(["Found in #a. /goto #a goes there"], t.Listener.Take());
    });

    [Theory]
    [InlineData("/scrollback goto 2020-01-01")]
    [InlineData("/scrollback home")]
    public void Loading_scrollback_does_not_switch_back_to_the_channel(string command) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        await t.App.StartAsync();
        await server.Accept("batch message-tags server-time draft/chathistory");
        await server.Expect("CHATHISTORY TARGETS");
        await server.Send(":s BATCH +t draft/chathistory-targets", ":s BATCH -t");
        await t.Until(() => t.Network.Config.ChatsSeenUpTo is not null, "caught up");
        var a = t.Network.OpenLeft("#a");
        t.App.Current = a;
        List<ChatLine> asked = [];
        t.App.LineAsked += (_, l) => asked.Add(l);
        var loading = Type(t, command);
        await server.Expect("CHATHISTORY LATEST #a");
        t.App.Current = t.Network.Server;
        t.Listener.Take();
        await server.Send("@draft/chathistory-end :s BATCH +h chathistory #a",
            "@batch=h;time=2021-01-01T11:00:00Z;msgid=m1 :ann!u@h PRIVMSG #a :a cat", ":s BATCH -h");
        Assert.True(await loading);
        Assert.Same(t.Network.Server, t.App.Current);
        Assert.Empty(asked);
        var answer = command == "/scrollback home" ? "The beginning of #a is loaded" : "Found in #a. /goto #a goes there";
        Assert.Equal([answer], t.Listener.Take());
    });

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(true, true, true)]
    public void A_found_line_stays_in_its_own_buffer_while_the_user_types(bool same, bool writes, bool goes) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var a = t.Network.Open("#a", ConversationKind.Channel);
        var b = t.Network.Open("#b", ConversationKind.Channel);
        t.Network.Handle(ModelTests.Said("ann", "me: cats", "#a", id: "one"));
        var found = Assert.Single(await t.App.Finding.MentionsAsync());
        t.App.Current = same ? a : b;
        await a.Loading;
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        a.Loading = ready.Task;
        var text = "started";
        t.App.Written = () => text;
        t.App.MayOpen = () => false;
        var opening = t.App.OpenAsync(found, t.App.Ask());
        if (writes)
        {
            text += " here";
        }

        ready.SetResult();
        var opened = await opening.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.NotNull(opened);
        Assert.Equal(goes, opened.Value.Went);
        Assert.Same(a, opened.Value.Where);
        Assert.Same(a.Find("one"), opened.Value.Line);
        Assert.Same(goes ? a : b, t.App.Current);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_closed_chat_or_network_cannot_be_opened_by_a_late_answer(bool removesNetwork) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var network = t.Network;
        var other = t.App.AddNetwork(new NetworkConfig { Name = "Other", Host = "irc.test", Nick = "me" });
        var a = network.Open("#a", ConversationKind.Channel);
        t.App.Current = other.Server;
        network.Handle(ModelTests.Said("ann", "me: cats", "#a", id: "one"));
        var found = Assert.Single(await t.App.Finding.MentionsAsync());
        await a.Loading;
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        a.Loading = ready.Task;
        var opening = t.App.OpenAsync(found, t.App.Ask());
        if (removesNetwork)
        {
            await t.App.RemoveNetworkAsync(network, forgetsHistory: false);
        }
        else
        {
            await network.CloseAsync(a);
        }

        ready.SetResult();
        Assert.Null(await opening.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.Same(other.Server, t.App.Current);
    });

    [Fact]
    public void Writing_to_another_channel_in_the_same_buffer_stays_there() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var a = t.Network.Open("#a", ConversationKind.Channel);
        var b = t.Network.Open("#b", ConversationKind.Channel);
        a.IsIn = b.IsIn = true;
        t.App.Current = a;
        Assert.True(await Type(t, "/buffer new pets #a #b"));
        t.Network.Handle(ModelTests.Said("ann", "me: cats", "#a", id: "one"));
        var found = Assert.Single(await t.App.Finding.MentionsAsync());
        var asked = t.App.Ask();
        t.App.Current = b;
        Assert.Same(a.Buffer, b.Buffer);
        Assert.False((await t.App.OpenAsync(found, asked))?.Went);
        Assert.Same(b, t.App.Current);
    });

    [Fact]
    public void Finding_goes_both_ways() => OneThread.Run(async () =>
    {
        var (server, t) = await Start();
        using var one = server;
        await using var two = t;
        var found = new List<string>();
        t.App.LineAsked += (_, l) => found.Add(l.Text);
        Assert.NotNull(await t.App.Finding.AgainAsync(t.Conversation("#a")));
        await server.Send(":ann!u@h PRIVMSG #a :cat one", ":ann!u@h PRIVMSG #a :dog", ":ann!u@h PRIVMSG #a :cat two", ":ann!u@h PRIVMSG #a :cat three");
        await t.Until(() => t.Conversation("#a").Lines.Any(l => l.Text == "cat three"), "three");
        await Type(t, "/find cat");
        await Type(t, "/find -older");
        await Type(t, "/find -older");
        await Type(t, "/find -newer");
        await Type(t, "/find -newer cat");
        Assert.Equal(["cat three", "cat two", "cat one", "cat two", "cat three"], found);
        t.Listener.Take();
        await Type(t, "/find -newer");
        Assert.Contains(t.Listener.Take(), s => s.Contains("No newer one", StringComparison.Ordinal));
        Assert.Equal(5, found.Count);
    });

    [Fact]
    public void The_first_unread_message_can_be_gone_to() => OneThread.Run(async () =>
    {
        var (server, t) = await Start();
        using var one = server;
        await using var two = t;
        t.App.Current = t.Network.Server;
        await server.Send(":ann!u@h PRIVMSG #a :first", ":ann!u@h PRIVMSG #a :second");
        await t.Until(() => t.Conversation("#a").Unread == 2, "unread");
        t.App.Current = t.Conversation("#a");
        var found = new List<string>();
        t.App.LineAsked += (_, l) => found.Add(l.Text);
        await Type(t, "/scrollback unread");
        Assert.Equal(["first"], found);
        t.App.Current = t.Network.Server;
        Assert.False(t.App.Finding.GoToFirstUnread(t.Conversation("#a")));
    });

    [Fact]
    public void Messages_are_answered_reacted_to_and_deleted_by_number() => OneThread.Run(async () =>
    {
        var (server, t) = await Start("message-tags draft/message-redaction");
        using var one = server;
        await using var two = t;
        await server.Send("@msgid=m1 :ann!u@h PRIVMSG #a :one", "@msgid=m2 :bob!u@h PRIVMSG #a :two", "@msgid=m3 :me!u@h PRIVMSG #a :three");
        await t.Until(() => t.Conversation("#a").Lines.Any(l => l.Text == "three"), "three");
        await Type(t, "/reply -3 yes");
        Assert.Contains("+draft/reply=m1", await server.Expect("@"), StringComparison.Ordinal);
        await t.Until(() => t.Conversation("#a").Lines.Any(l => l.Text.EndsWith("yes", StringComparison.Ordinal)), "yes");
        await Type(t, "/react -3 👍");
        Assert.Contains("+draft/reply=m2", await server.Expect("@"), StringComparison.Ordinal);
        await Type(t, "/redact 2");
        Assert.StartsWith("REDACT #a m3", await server.Expect("REDACT"), StringComparison.Ordinal);
        t.Listener.Take();

        // Someone else's, without being an op.
        await Type(t, "/redact 3");
        await Type(t, "/reply -99 hello");
        Assert.Equal(2, t.Listener.Take().Count(s => s.Contains("can't be", StringComparison.Ordinal)));
    });

    [Fact]
    public void A_server_is_added_once_and_its_password_kept_safe() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp { Server = server };
        var here = t.Network.Server;
        var port = server.Config().Port;
        var connecting = Commands.TypedAsync(t.App, here, $"/server -notls 127.0.0.1 {port}");
        await server.Accept();
        await connecting;
        Assert.Equal(2, t.App.Networks.Count);
        await t.Until(() => t.App.Networks[1].IsConnected, "connected");
        Assert.Equal(("127.0.0.1", port, false, "me"), (t.App.Networks[1].Config.Host, t.App.Networks[1].Config.Port, t.App.Networks[1].Config.UseTls, t.App.Networks[1].Config.Nick));
        await Commands.TypedAsync(t.App, here, $"/server 127.0.0.1:{port}");
        Assert.Equal(2, t.App.Networks.Count);
        Assert.Same(t.App.Networks[1].Server, t.App.Current);

        t.Listener.Take();
        await Commands.TypedAsync(t.App, here, "/server irc.example.org 6667");
        Assert.Contains(t.Listener.Take(), s => s.Contains("-notls", StringComparison.Ordinal));
        Assert.Equal(2, t.App.Networks.Count);
        Assert.True(Commands.HasSecret(t.App, here, "/server irc.example.org 6697 hunter2"));
        Assert.True(Commands.HasSecret(t.App, here, "/server -notls irc.example.org hunter2"));
        Assert.False(Commands.HasSecret(t.App, here, "/server irc.example.org 6697"));
        Assert.False(Commands.HasSecret(t.App, here, "/server add Example irc.example.org 6697"));

        await Commands.TypedAsync(t.App, here, "/network move first 127.0.0.1");
        Assert.Equal("127.0.0.1", t.App.Settings.Networks[0].Name);
        Assert.Same(t.App.Settings.Networks[0], t.App.Networks[0].Config);
        await Commands.TypedAsync(t.App, here, "/network move up 127.0.0.1");
        Assert.Contains(t.Listener.Take(), s => s.Contains("first already", StringComparison.Ordinal));
    });

    [Fact]
    public void Lines_are_joined_with_single_spaces() => Assert.Equal("a b c", Uploads.JoinLines("a \r\n\n  b\nc\n"));
}

/// <summary>Lists that the server keeps for the user.</summary>
public sealed class ServerListTests
{
    [Fact]
    public void They_are_read_without_lines_and_changed() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        var connecting = t.Network.ConnectAsync();
        await server.Accept();
        await connecting;
        Assert.False(t.Network.Lists.Has(ServerListKind.Silence));
        await server.Send(":s 005 me SILENCE=15 CALLERID=g :ok");
        await t.Until(() => t.Network.Lists.Has(ServerListKind.Silence) && t.Network.Lists.Has(ServerListKind.Accept), "both");
        var lines = t.Network.Server.Lines.Count;

        var asking = t.Network.Lists.AskAsync(ServerListKind.Silence);
        await server.Expect("SILENCE");
        await server.Send(":s 271 me me ann!*@*", ":s 271 me *!*@example.org", ":s 272 me :End of Silence List");
        Assert.Equal(["ann!*@*", "*!*@example.org"], (await asking)!);
        asking = t.Network.Lists.AskAsync(ServerListKind.Accept);
        await server.Expect("ACCEPT *");
        await server.Send(":s 281 me ann bob", ":s 281 me :eve", ":s 282 me :End of /ACCEPT list");
        Assert.Equal(["ann", "bob", "eve"], (await asking)!);
        Assert.Equal(lines, t.Network.Server.Lines.Count);

        await t.Network.Lists.ChangeAsync(ServerListKind.Silence, "ann!*@*", isAdded: false);
        Assert.Equal("SILENCE -ann!*@*", await server.Expect("SILENCE"));
        await t.Network.Lists.ChangeAsync(ServerListKind.Accept, "ann", isAdded: true);
        Assert.Equal("ACCEPT ann", await server.Expect("ACCEPT"));

        // What was typed is shown as it always was.
        await server.Send(":s 271 me me ann!*@*");
        await t.Until(() => t.Network.Server.Lines.Any(l => l.Text.Contains("ann!*@*", StringComparison.Ordinal)), "a line");
    });
}
