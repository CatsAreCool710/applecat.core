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

using AppleCat.Irc.Protocol;
using AppleCat.Irc.Session;

namespace AppleCat.Core.Tests;

public sealed class NewChatTests
{
    [Theory]
    [InlineData(ClosedHistory.Keep)]
    [InlineData(ClosedHistory.Delete)]
    public void An_echo_does_not_open_a_chat_that_was_closed(ClosedHistory history) => OneThread.Run(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("applecat-chat-");
        try
        {
            await using var t = new TestApp(history: new HistoryStore(Path.Combine(folder.FullName, "history.db")));
            t.App.Preferences.ClosedHistory = history;
            var chat = t.Network.OpenChat("ann");
            await chat.Loading.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            t.Network.Handle(new MessageQueuedEvent(1, "ann", "bye", MessageKind.Message));
            var waiting = Assert.Single(chat.Lines, l => l.SendState == SendState.Sending);
            await t.Network.CloseAsync(chat).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.Null(t.Network.Find("ann"));
            var echo = ModelTests.Said("me", "bye", "ann", "one", isOwn: true) with { SendId = waiting.SendId };
            t.Network.Handle(echo);
            Assert.Null(t.Network.Find("ann"));
            var lines = await t.App.History.LatestAsync(t.Network.Config.Id, "ann", 10).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            if (history == ClosedHistory.Keep)
            {
                var line = Assert.Single(lines);
                Assert.Equal(("bye", "one", echo.Time), (line.Text, line.MessageId, line.Time));
            }
            else
            {
                Assert.Empty(lines);
            }
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    });

    private static MessageEvent From(string nick, string text, bool isHistory = false) => new()
    {
        Sender = new IrcSource(nick, "u", "example.org"),
        Conversation = nick,
        Text = text,
        Kind = MessageKind.Message,
        IsHistory = isHistory,
    };

    [Fact]
    public void A_new_private_chat_opens_without_going_there() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.App.Current = t.Network.Server;
        t.Network.Handle(From("ann", "hello"));
        Assert.NotNull(t.Network.Find("ann"));
        Assert.Equal(t.Network.Server, t.App.Current);
    });

    [Fact]
    public void After_a_chat_opens_by_itself_the_last_chat_key_leads_back() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.App.Current = t.Network.Open("#cats", ConversationKind.Channel);
        t.Network.OpenChat("ann");
        t.App.Preferences.GoesToNewChats = true;
        t.Network.Handle(From("bob", "hello too") with { Time = t.Network.Present });
        Assert.Equal("bob", t.App.Current?.Name);
        t.App.Current = t.App.NextQuery();
        Assert.Equal("ann", t.App.Current?.Name);
        t.App.Current = t.App.NextQuery();
        Assert.Equal("#cats", t.App.Current?.Name);
        t.App.Current = t.App.NextQuery();
        Assert.Equal("bob", t.App.Current?.Name);
    });

    [Fact]
    public void It_can_go_to_a_private_chat_that_opens() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.App.Current = t.Network.Server;
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/set autofocus_query on"));
        t.Listener.Take();
        t.Network.Handle(From("ann", "hello"));
        Assert.Equal("ann", t.App.Current?.Name);
        Assert.Equal(["Private chat with ann", "ann: hello"], t.Listener.Take().Select(s => s.TrimStart('!', ' ')));

        // The next one there is nothing new, so whoever went on stays where they are.
        t.App.Current = t.Network.Server;
        t.Network.Handle(From("ann", "are you there"));
        Assert.Equal(t.Network.Server, t.App.Current);
    });

    [Fact]
    public void Nobody_is_taken_away_from_what_they_write_nor_by_old_messages() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.App.Current = t.Network.Server;
        t.App.Preferences.GoesToNewChats = true;
        t.Network.Handle(From("old", "said yesterday", isHistory: true));
        Assert.Equal(t.Network.Server, t.App.Current);

        t.App.MayOpen = () => false;
        t.Network.Handle(From("ann", "hello"));
        Assert.NotNull(t.Network.Find("ann"));
        Assert.Equal(t.Network.Server, t.App.Current);

        t.App.MayOpen = () => true;
        t.App.Preferences.HoldsStrangers = true;
        t.Network.Handle(From("bob", "buy this"));
        Assert.Equal(t.Network.Server, t.App.Current);
    });

    [Fact]
    public void A_channel_closed_before_the_server_allows_the_join_stays_closed() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config("#cats")) { Server = server };
        await t.App.StartAsync();
        await server.Accept();
        await server.Expect("JOIN #cats");
        await t.Network.CloseAsync(t.Conversation("#cats"));
        await server.Rest(t);
        t.Listener.Take();
        t.Sounds.Clear();
        await server.Send(":me!u@h JOIN #cats");
        await server.Expect("PART #cats");
        await server.Send(":me!u@h PART #cats", ":ann!u@h PRIVMSG me :after");
        await t.Until(() => t.Network.Find("ann") is not null, "a message after parting");
        Assert.Null(t.Network.Find("#cats"));
        Assert.Empty(t.Network.Config.Channels);
        Assert.DoesNotContain(t.Sounds, s => s is SoundEvent.OwnJoin or SoundEvent.OwnPart);
        Assert.DoesNotContain(t.Listener.Take(), line => line.Contains("#cats", StringComparison.Ordinal));
    });

    [Fact]
    public void Neither_a_join_nor_a_chat_opens_behind_a_dialog() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        t.App.Preferences.GoesToNewChats = true;
        t.App.Preferences.GoesToJoined = true;
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");
        t.App.Current = t.Network.Server;
        await t.App.JoinAsync(t.Network, "#cats");
        await server.Expect("JOIN #cats");
        t.App.HasDialog = true;
        await server.Send(":me!u@h JOIN #cats");
        await t.Until(() => t.Network.Find("#cats")?.IsIn == true, "joined");
        Assert.Same(t.Network.Server, t.App.Current);
        t.Network.Handle(From("ann", "hello"));
        Assert.NotNull(t.Network.Find("ann"));
        Assert.Same(t.Network.Server, t.App.Current);
    });

    [Fact]
    public void Joining_after_the_user_moved_on_does_not_take_them_back() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");
        t.App.Current = t.Network.Server;
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/join #cats"));
        await server.Expect("JOIN #cats");
        var ann = t.Network.OpenChat("ann");
        t.App.Current = ann;
        t.Listener.Take();
        await server.Send(":me!u@h JOIN #cats");
        await t.Until(() => t.Network.Find("#cats")?.IsIn == true, "joined");
        Assert.Same(ann, t.App.Current);
        Assert.Single(t.Listener.Take(), s => s.Contains("Joined #cats", StringComparison.Ordinal));
    });

    [Fact]
    public void A_network_can_have_its_own() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.App.Current = t.Network.Server;
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/network set autofocus_query on"));
        Assert.False(t.App.Preferences.GoesToNewChats);
        t.Network.Handle(From("ann", "hello"));
        Assert.Equal("ann", t.App.Current?.Name);
    });

    [Theory]
    [InlineData(true, true, "ann")]
    [InlineData(true, false, "")]
    [InlineData(false, true, "")]
    public void Writing_with_msg_goes_there_too_but_not_for_a_script(bool isOn, bool isTyped, string where) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        t.App.Preferences.GoesToNewChats = isOn;
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");
        t.App.Current = t.Network.Server;
        Assert.True(isTyped ? await Commands.TypedAsync(t.App, t.Network.Server, "/msg ann hi") : await Commands.DoAsync(t.App, t.Network.Server, "/msg ann hi"));
        await server.Expect("PRIVMSG ann hi");
        await t.Until(() => t.Network.Find("ann") is not null, "the chat");
        await t.Until(() => where.Length == 0 || t.App.Current?.Name == where, "to be there");
        Assert.Equal(where, t.App.Current is { Kind: ConversationKind.Chat } chat ? chat.Name : "");
    });

    /// <summary>A message that has to wait before it goes out opens the chat too, which can be after the command is done.</summary>
    [Fact]
    public void A_chat_that_opens_with_a_waiting_message_is_gone_to_as_well() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.App.Preferences.GoesToNewChats = true;
        t.App.Current = t.Network.Server;
        t.Network.Handle(new MessageQueuedEvent(1, "bob", "hello", MessageKind.Message));
        Assert.NotNull(t.Network.Find("bob"));
        Assert.Same(t.Network.Server, t.App.Current);

        t.Network.Wants("ann");
        t.Network.Handle(new MessageQueuedEvent(2, "ann", "hi", MessageKind.Message));
        Assert.Equal("ann", t.App.Current?.Name);
        Assert.Single(t.Conversation("ann").Lines, l => l.Text == "hi");
    });

    /// <summary>The chat opens with what the library says of the message, which can be after the command is done.</summary>
    [Fact]
    public void A_chat_that_opens_after_msg_is_done_is_gone_to_as_well() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        t.App.Preferences.GoesToNewChats = true;
        await t.App.StartAsync();
        await server.Accept("echo-message");
        await t.Until(() => t.Network.IsConnected, "connected");
        t.App.Current = t.Network.Server;
        t.Network.Wants("ann");
        await server.Send($":{t.Network.Nick}!u@h PRIVMSG ann :hi");
        await t.Until(() => t.App.Current?.Name == "ann", "the chat");

        // What another program of the user's sends through a bouncer takes nobody anywhere.
        await server.Send($":{t.Network.Nick}!u@h PRIVMSG bob :hello");
        await t.Until(() => t.Network.Find("bob") is not null, "the other chat");
        await server.Send($":{t.Network.Nick}!u@h PRIVMSG bob :again");
        await t.Until(() => t.Network.Find("bob")!.Lines.Any(l => l.Text.Contains("again", StringComparison.Ordinal)), "the second message");
        Assert.Equal("ann", t.App.Current?.Name);
    });
}
