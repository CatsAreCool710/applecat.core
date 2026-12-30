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
using System.Net;
using System.Net.Sockets;
using AppleCat.Core;
using AppleCat.Irc.Net;
using AppleCat.Irc.Protocol;
using AppleCat.Irc.Session;
using Microsoft.Extensions.Time.Testing;

namespace AppleCat.Core.Tests;

/// <summary>What was said while AppleCat was away, and how it is found again.</summary>
public sealed class MissedTests
{
    private const string History = "batch message-tags server-time draft/chathistory";

    /// <summary>In whole milliseconds, as messages say their time, so that both can be compared.</summary>
    private static readonly DateTimeOffset Start = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.AddHours(-2).ToUnixTimeMilliseconds());

    private static string Stamp(int second) => Start.AddSeconds(second).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    private static string[] Page(string id, string where, IEnumerable<(int Second, string Text)> said) =>
    [
        $":s BATCH +{id} chathistory {where}",
        .. said.Select(m => $"@batch={id};time={Stamp(m.Second)};msgid=m{m.Second} :ann!u@h PRIVMSG {where} :{m.Text}"),
        $":s BATCH -{id}",
    ];

    private static async Task<string> AskedAbout(ScriptedServer server, string what)
    {
        while (true)
        {
            var asked = await server.Expect("CHATHISTORY");
            if (asked.StartsWith("CHATHISTORY " + what, StringComparison.Ordinal))
            {
                return asked;
            }

            // Who wrote to us is another question.
            await server.Send(":s BATCH +t draft/chathistory-targets", ":s BATCH -t");
        }
    }

    private static async Task Enter(ScriptedServer server, string joinTags = "")
    {
        await server.Accept(History);
        await server.Send(":s 005 me CHATHISTORY=100 MSGREFTYPES=timestamp,msgid :ok");
        await server.Expect("JOIN #a");
        await server.Send(joinTags + ":me!u@h JOIN #a", ":s 353 me = #a :me ann", ":s 366 me #a :End");
    }

    private static async Task Targets(ScriptedServer server, params (string Nick, int At)[] chats)
    {
        await server.Expect("CHATHISTORY TARGETS");
        await server.Send([":s BATCH +t draft/chathistory-targets",
            .. chats.Select(c => $"@batch=t :s CHATHISTORY TARGETS {c.Nick} {Stamp(c.At)}"), ":s BATCH -t"]);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(5, false)]
    public void A_closed_chat_is_checked_beyond_a_page_of_our_own_messages(int pages, bool answered) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config();
        config.ChatsSeenUpTo = Start;
        config.Conversations.Add(new() { Name = "ann", ClosedAt = Start });
        await using var t = new TestApp(config) { Server = server };
        await t.App.StartAsync();
        await server.Accept(History, "CHATHISTORY=2 MSGREFTYPES=timestamp,msgid ");
        await Targets(server, ("ann", 11));
        for (var i = 1; i <= pages; i++)
        {
            await server.Expect("CHATHISTORY AFTER ann");
            await server.Send(":s BATCH +p chathistory ann",
                $"@batch=p;time={Stamp((2 * i) - 1)};msgid=p{i} :me!u@h PRIVMSG ann :from me",
                $"@batch=p;time={Stamp(2 * i)};msgid=q{i} :me!u@h PRIVMSG ann :still me", ":s BATCH -p");
        }

        if (answered)
        {
            await server.Expect("CHATHISTORY AFTER ann");
            await server.Send(":s BATCH +a chathistory ann", $"@batch=a;time={Stamp(11)};msgid=a :ann!u@h PRIVMSG me :back", ":s BATCH -a");
        }

        await server.Expect("CHATHISTORY LATEST ann");
        await server.Send(":s BATCH +p chathistory ann", $"@batch=p;time={Stamp(11)};msgid=a :ann!u@h PRIVMSG me :back", ":s BATCH -p");
        await t.Until(() => config.ChatsSeenUpTo > Start, "all chats checked");
        Assert.Contains(t.Conversation("ann").Lines, l => l.Text == "back");
    });

    [Fact]
    public void An_own_message_played_after_a_chat_closed_is_saved_without_opening_it() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var config = t.Network.Config;
        config.ChatsSeenUpTo = Start;
        config.Conversations.Add(new() { Name = "ann", ClosedAt = Start });
        t.Network.Handle(Said("from elsewhere", 5) with { IsOwn = true, Sender = new IrcSource("me") });
        Assert.Null(t.Network.Find("ann"));
        Assert.Equal("from elsewhere", Assert.Single(await t.App.History.LatestAsync(config.Id, "ann", 10)).Text);
        Assert.Equal(Start, config.ChatsSeenUpTo);
    });

    [Fact]
    public void An_older_name_for_read_markers_keeps_a_read_chat_closed() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config();
        config.ChatsSeenUpTo = Start;
        config.Conversations.Add(new() { Name = "ann", ClosedAt = Start });
        await using var t = new TestApp(config) { Server = server };
        await t.App.StartAsync();
        await server.Accept(History + " soju.im/read");
        await Targets(server, ("ann", 10));
        await server.Expect("READ ann");
        await server.Send($":s READ ann timestamp={Stamp(12)}");
        await t.Until(() => config.ChatsSeenUpTo > Start, "read on another device");
        Assert.Null(t.Network.Find("ann"));
        t.Network.OpenChat("bob");
        await server.Expect("READ bob");
    });

    [Theory]
    [InlineData("INVALID_TARGET", true)]
    [InlineData("TEMPORARILY_UNAVAILABLE", false)]
    public void A_refused_history_does_not_hide_the_next_chat(string code, bool complete) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config();
        config.ChatsSeenUpTo = Start;
        await using var t = new TestApp(config) { Server = server };
        await t.App.StartAsync();
        await server.Accept(History);
        await Targets(server, ("ann", 10), ("bob", 11));
        await server.Expect("CHATHISTORY AFTER ann");
        await server.Send($":s FAIL CHATHISTORY {code} ann :No history");
        await server.Expect("CHATHISTORY AFTER bob");
        await server.Send(":s BATCH +b chathistory bob", $"@batch=b;time={Stamp(11)};msgid=b :bob!u@h PRIVMSG me :hello", ":s BATCH -b");
        await server.Expect("CHATHISTORY LATEST bob");
        await server.Send(":s BATCH +b chathistory bob", $"@batch=b;time={Stamp(11)};msgid=b :bob!u@h PRIVMSG me :hello", ":s BATCH -b");
        await t.Until(() => t.Network.Find("bob")?.IsCaughtUp == true, "Bob's history");
        Assert.Equal(complete, config.ChatsSeenUpTo > Start);
        Assert.Null(t.Network.Find("ann"));
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_server_limit_is_reported_once_only_if_chats_were_left_out(bool sameTime) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config();
        config.ChatsSeenUpTo = Start;
        var all = Enumerable.Range(1, 5).Select(i => (Nick: $"person{i}", At: Stamp(sameTime ? 10 : 10 * i))).ToArray();
        await using var t = new TestApp(config) { Server = server };
        var open = t.Network.OpenChat("friend");
        await t.App.StartAsync();
        await server.Accept(History, "CHATHISTORY=2 ");
        for (var i = 0; ; i++)
        {
            Assert.True(i < 20);
            var words = (await server.Expect("CHATHISTORY")).Split(' ');
            if (words[1] == "TARGETS")
            {
                var from = words[3]["timestamp=".Length..];
                var to = words[2]["timestamp=".Length..];
                var page = all.Where(c => string.CompareOrdinal(c.At, from) >= 0 && string.CompareOrdinal(c.At, to) <= 0).Take(2);
                await server.Send([":s BATCH +t draft/chathistory-targets",
                    .. page.Select(c => $"@batch=t :s CHATHISTORY TARGETS {c.Nick} {c.At}"), ":s BATCH -t"]);
            }
            else
            {
                await server.Send($":s BATCH +a chathistory {words[2]}", ":s BATCH -a");
                if (words[2] == "friend")
                {
                    break;
                }
            }
        }

        await t.Until(() => open.IsCaughtUp, "finished looking for private chats");
        Assert.Equal(sameTime ? 2 : 5, server.Received.Count(l => l.StartsWith("CHATHISTORY AFTER person", StringComparison.Ordinal)));
        Assert.Equal(sameTime ? 1 : 0, t.Network.Server.Lines.Count(l => l.Text.Contains("/query NICK", StringComparison.Ordinal)));
        Assert.Equal(!sameTime, config.ChatsSeenUpTo > Start);
    });

    [Theory]
    [InlineData(300, false)]
    [InlineData(1, true)]
    public void Small_pages_do_not_limit_the_number_of_missed_messages(int count, bool repeats) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config("#a");
        config.Conversations.Add(new() { Name = "#a", CaughtUpTo = Start });
        await using var t = new TestApp(config) { Server = server };
        t.App.Preferences.HistoryFetch = 1000;
        await t.App.StartAsync();
        await server.Accept(History, "CHATHISTORY=1 MSGREFTYPES=timestamp,msgid ");
        await Targets(server);
        await server.Send(":me!u@h JOIN #a", ":s 366 me #a :End");
        for (var i = 1; i <= count; i++)
        {
            var request = await server.Expect("CHATHISTORY");
            Assert.StartsWith("CHATHISTORY AFTER #a ", request, StringComparison.Ordinal);
            await server.Send(Page("m", "#a", [(i, $"line {i}")]));
        }

        await server.Expect("CHATHISTORY AFTER #a");
        await server.Send(Page("m", "#a", repeats ? [(1, "line 1")] : []));
        if (!repeats)
        {
            // An empty answer by message id is checked by time as well.
            await server.Expect("CHATHISTORY AFTER #a timestamp=");
            await server.Send(Page("n", "#a", []));
        }

        await t.Until(() => t.Conversation("#a").IsCaughtUp, "the last page", seconds: 5);
        var lines = t.Conversation("#a").Lines;
        Assert.Equal(Enumerable.Range(1, count).Select(i => $"line {i}"), lines.Where(l => l.IsChat).Select(l => l.Text));
        Assert.DoesNotContain(lines, l => l.Text.Contains("Some messages are missing", StringComparison.Ordinal));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Turning_on_history_asks_from_before_the_connection(bool refused) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config("#a");
        config.Conversations.Add(new() { Name = "#a", CaughtUpTo = Start });
        await using var t = new TestApp(config) { Server = server };
        await t.App.StartAsync();
        await server.Accept("batch message-tags server-time");
        await server.Expect("JOIN #a");
        await server.Send(":me!u@h JOIN #a", ":s 366 me #a :End", ":ann!u@h PRIVMSG #a :here now");
        await t.Until(() => t.Conversation("#a").Lines.Any(l => l.Text == "here now"), "live message");
        await server.Send(":s CAP me NEW :draft/chathistory");
        await server.Expect("CAP REQ draft/chathistory");
        await server.Send(":s CAP me ACK :draft/chathistory");
        var request = await server.Expect("CHATHISTORY AFTER #a");
        var from = Start.AddSeconds(-1).UtcDateTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        Assert.Contains(from, request, StringComparison.Ordinal);
        if (refused)
        {
            await server.Send(":s FAIL CHATHISTORY TEMPORARILY_UNAVAILABLE #a :Try again");
            await Targets(server);
            server.Hang();
            await t.Until(() => t.Network.State == ConnectionState.WaitingToReconnect, "notices the loss");
            t.Network.CheckNow();
            await server.Accept(History);
            await Targets(server);
            await server.Send(":me!u@h JOIN #a", ":s 366 me #a :End");
            Assert.Contains(from, await server.Expect("CHATHISTORY AFTER #a"), StringComparison.Ordinal);
        }

        await server.Send("@draft/chathistory-end :s BATCH +p chathistory #a", $"@batch=p;time={Stamp(5)} :ann!u@h PRIVMSG #a :missed", ":s BATCH -p");
        if (!refused)
        {
            await Targets(server);
        }

        await t.Until(() => t.Conversation("#a").IsCaughtUp, "the gap is filled");
        await t.Until(() => t.Network.Config.ChatsSeenUpTo is not null, "private chats checked too");
        Assert.Contains(t.Conversation("#a").Lines, l => l.Text == "missed");
    });

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    public void Without_a_connection_time_catching_up_uses_the_clock(int days) => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(Start);
        await using var t = new TestApp(clock: clock);
        var chat = t.Network.OpenChat("ann");
        t.Network.Handle(new ReadyEvent { Time = DateTimeOffset.MinValue.AddDays(days) });
        Assert.True(chat.IsCaughtUp);
        Assert.Equal(clock.GetUtcNow(), chat.Config?.CaughtUpTo);
    });

    [Fact]
    public void An_unfinished_list_of_chats_is_asked_for_again_after_reconnecting() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config();
        config.ChatsSeenUpTo = Start;
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var t = new TestApp(config, clock: clock) { Server = server };
        t.App.ConnectionClock = clock;
        var open = t.Network.OpenChat("friend");
        await t.App.StartAsync();
        await server.Accept(History);
        await server.Expect("CHATHISTORY TARGETS");
        await server.Send(":s BATCH +t draft/chathistory-targets", "PING :started");
        await server.Expect("PONG");
        clock.Advance(TimeSpan.FromSeconds(31));
        await server.Expect("CHATHISTORY LATEST friend");
        await server.Send(Page("p", "friend", []));
        await t.Until(() => open.IsCaughtUp, "the search ended");
        Assert.Equal(Start, config.ChatsSeenUpTo);

        server.Hang();
        await t.Until(() => t.Network.State == ConnectionState.WaitingToReconnect, "notices the loss");
        t.Network.CheckNow();
        await server.Accept(History);
        await Targets(server, ("ann", 10));
        await server.Expect("CHATHISTORY AFTER ann");
        await server.Send(":s BATCH +a chathistory ann", $"@batch=a;time={Stamp(10)};msgid=a :ann!u@h PRIVMSG me :hello", ":s BATCH -a");
        await server.Expect("CHATHISTORY AFTER friend");
        await server.Send(Page("p", "friend", []));
        await server.Expect("CHATHISTORY LATEST ann");
        await server.Send(":s BATCH +a chathistory ann", $"@batch=a;time={Stamp(10)};msgid=a :ann!u@h PRIVMSG me :hello", ":s BATCH -a");
        await t.Until(() => config.ChatsSeenUpTo > Start, "the whole answer");
        Assert.Contains(t.Conversation("ann").Lines, l => l.Text == "hello");
    });

    [Fact]
    public void Catching_up_goes_on_where_the_connection_broke() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config("#a");
        config.Conversations = [new ConversationConfig { Name = "#a", CaughtUpTo = Start, ReadUpTo = Start }];
        await using var t = new TestApp(config) { Server = server };
        await t.App.StartAsync();
        await Enter(server);
        await AskedAbout(server, "AFTER #a");

        // A message that comes meanwhile says nothing about those before it.
        await server.Send($"@time={Stamp(5000)};msgid=m5000 :ann!u@h PRIVMSG #a :live");
        await server.Send(Page("1", "#a", Enumerable.Range(1, 100).Select(i => (i, $"said {i}"))));
        await AskedAbout(server, "AFTER #a");
        server.Hang();
        await t.Until(() => t.Network.State == ConnectionState.WaitingToReconnect, "notices the loss");
        Assert.Equal(Stamp(100), config.Conversations[0].CaughtUpTo?.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture));

        t.Network.CheckNow();
        await Enter(server);
        Assert.Contains(Start.AddSeconds(99).UtcDateTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture), await AskedAbout(server, "AFTER #a"), StringComparison.Ordinal);
        await server.Send(Page("2", "#a", [(100, "said 100"), (101, "said 101"), (5000, "live")]));
        await AskedAbout(server, "AFTER #a");
        await server.Send(Page("3", "#a", []));

        // It asks once more by time, in case the server had only forgotten that message.
        Assert.Contains("timestamp=", await AskedAbout(server, "AFTER #a"), StringComparison.Ordinal);
        await server.Send(Page("4", "#a", []));
        await t.Until(() => t.Conversation("#a").IsCaughtUp, "caught up");
        Assert.Equal(
            Enumerable.Range(1, 101).Select(i => $"said {i}").Append("live"),
            t.Conversation("#a").Lines.Where(l => l.IsChat).Select(l => l.Text));
        Assert.True(config.Conversations[0].CaughtUpTo > Start.AddSeconds(5000));
        Assert.Equal(102, t.Conversation("#a").Unread);
    });

    [Theory]
    [InlineData(90)]
    [InlineData(6)]
    [InlineData(-90)]
    public void A_wrong_clock_skips_no_message_and_shows_none_twice(int ahead) => OneThread.Run(async () =>
    {
        // This computer's clock is wrong, and this server has history but sends no echo.
        using var server = new ScriptedServer();
        var config = server.Config("#a");
        var here = new FakeTimeProvider(DateTimeOffset.UtcNow.AddSeconds(ahead)) { AutoAdvanceAmount = TimeSpan.Zero };
        static string At(DateTimeOffset time) => time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
        await using var t = new TestApp(config, clock: here) { Server = server };
        await t.App.StartAsync();
        await Enter(server, $"@time={At(DateTimeOffset.UtcNow)} ");
        await AskedAbout(server, "LATEST #a");
        await server.Send(Page("1", "#a", []));
        await server.Send($"@time={At(DateTimeOffset.UtcNow)};msgid=x1 :ann!u@h PRIVMSG #a :hello");
        await t.Until(() => t.Conversation("#a").Lines.Any(l => l.Text == "hello"), "hello");
        Assert.True(await Commands.TypedAsync(t.App, t.Conversation("#a"), "hi ann"));
        Assert.Equal("PRIVMSG #a :hi ann", await server.Expect("PRIVMSG"));
        await t.Until(() => t.Conversation("#a").Lines.Any(l => l is { Text: "hi ann", SendState: SendState.Done }), "sent");
        var now = DateTimeOffset.UtcNow;
        Assert.InRange(config.Conversations[0].CaughtUpTo!.Value, now.AddMinutes(-1), now.AddSeconds(1));

        await server.Send($"@time={At(now)};msgid=x0 :bob!u@h PRIVMSG #a :morning");
        await t.Until(() => t.Conversation("#a").Lines.Any(l => l.Text == "morning"), "morning");

        // The answer came a second later, when we were gone.
        server.Hang();
        await t.Until(() => t.Network.State == ConnectionState.WaitingToReconnect, "notices the loss");

        // Later it counts as sent, though nothing ever confirms it.
        t.Conversation("#a").Lines.First(l => l.Text == "hi ann").SetSendState(SendState.Done);
        t.Network.CheckNow();
        await Enter(server, $"@time={At(DateTimeOffset.UtcNow)} ");
        await AskedAbout(server, "AFTER #a");
        await server.Send(":s BATCH +2 chathistory #a", $"@batch=2;time={At(now)};msgid=x2 :me!u@h PRIVMSG #a :hi ann", $"@batch=2;time={At(now.AddSeconds(1))};msgid=x3 :ann!u@h PRIVMSG #a :how are you", ":s BATCH -2");
        await t.Until(() => t.Conversation("#a").Lines.Any(l => l.Text == "how are you"), "the answer");
        Assert.Equal(["hello", "hi ann", "morning", "how are you"], t.Conversation("#a").Lines.Where(l => l.IsChat).Select(l => l.Text));

        // The history has it once too, with the server's time, which is what is shown after a restart.
        var kept = await t.App.History.LatestAsync(config.Id, "#a", 100);
        Assert.Equal(["x2"], kept.Where(l => l.Text == "hi ann").Select(l => l.MessageId));
        Assert.InRange(kept.Single(l => l.Text == "hi ann").Time, now.AddSeconds(-1), now.AddSeconds(1));
    });

    private static MessageEvent Said(string text, int second, bool isHistory = true) => new()
    {
        Sender = new IrcSource("ann", "u", "h"),
        Conversation = "ann",
        Text = text,
        Kind = MessageKind.Message,
        Time = Start.AddSeconds(second),
        IsHistory = isHistory,
    };

    [Fact]
    public void The_same_words_twice_are_two_messages_and_a_replay_adds_none() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var ann = t.Network.OpenChat("ann");
        for (var i = 0; i < 2; i++)
        {
            ann.ForgetReplayed();
            t.Network.Handle(Said("lol", 1));
            t.Network.Handle(Said("lol", 2));
            t.Network.Handle(Said("no", 3));
        }

        Assert.Equal(["lol", "lol", "no"], ann.Lines.Where(l => l.IsChat).Select(l => l.Text));
    });

    [Fact]
    public void Read_markers_and_receipts_wait_for_the_dialog_to_close() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        t.App.Preferences.SendsReadReceipts = true;
        await t.App.StartAsync();
        await server.Accept("message-tags echo-message server-time draft/read-marker");
        await t.Until(() => t.Network.IsConnected, "connected");
        var ann = t.Network.OpenChat("ann");
        t.App.Current = ann;
        t.App.HasDialog = true;
        await server.Send("@msgid=m1 :ann!a@h PRIVMSG me :hello");
        await t.Until(() => ann.Find("m1") is not null, "hello");
        t.App.Tick();

        // The library sends the markers together every few seconds.
        t.Network.TellRead(t.Network.OpenChat("bob"), t.Network.ServerTime);
        await server.Expect("MARKREAD bob timestamp=");
        Assert.DoesNotContain(server.Received, l => l.StartsWith("MARKREAD ann timestamp=", StringComparison.Ordinal) || l.Contains("/read=m1 ", StringComparison.Ordinal));
        Assert.Equal(1, ann.Unread);
        t.App.HasDialog = false;
        t.App.LookedAgain();
        t.App.Tick();
        await server.Expect("MARKREAD ann timestamp=");
        Assert.Contains("@+hexdroid.org/read=m1 TAGMSG ann", server.Received);
        Assert.Equal(0, ann.Unread);
    });

    [Fact]
    public void What_was_not_read_still_counts_after_a_restart() => OneThread.Run(async () =>
    {
        var history = new HistoryStore(null);
        for (var i = 0; i < 5; i++)
        {
            history.Add("net", "ann", new StoredLine(Start.AddMinutes(i), LineKind.Message, "ann", $"{i}", Level: Levels.Msgs));
        }

        var config = new NetworkConfig
        {
            Id = "net",
            Name = "Net",
            Host = "irc.test",
            Nick = "me",
            Conversations = [new ConversationConfig { Name = "ann", IsOpenChat = true, ReadUpTo = Start.AddMinutes(2) }],
        };
        await using var t = new TestApp(config, history);
        await t.Conversation("ann").Loading;
        Assert.Equal((2, 2, "3"), (t.Conversation("ann").Unread, t.Conversation("ann").Mentions, t.Conversation("ann").FirstUnread?.Text));
    });

    [Fact]
    public void Names_with_brackets_have_their_history_before_connecting() => OneThread.Run(async () =>
    {
        var history = new HistoryStore(null);
        history.Add("net", "#a[b]", new StoredLine(Start, LineKind.Message, "ann", "kept", Level: Levels.Public));
        NetworkConfig Config(string mapping) => new()
        {
            Id = "net",
            Name = "Net",
            Host = "irc.test",
            Nick = "me",
            CaseMapping = mapping,
            Channels = [new ChannelConfig { Name = "#A[b]" }],
        };
        await using var t = new TestApp(Config("ascii"), history);
        await t.Conversation("#a[b]").Loading;
        Assert.Contains(t.Conversation("#a[b]").Lines, l => l.Text == "kept");
    });

    [Fact]
    public void Answers_that_nobody_asked_for_do_not_interrupt() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var reply = new CtcpReplyEvent(new IrcSource("bob", "u", "h"), "VERSION", "something loud");
        t.Network.Handle(reply);
        Assert.DoesNotContain(t.Listener.Take(), s => s.StartsWith("! ", StringComparison.Ordinal));
        Assert.Contains(t.Network.Server.Lines, l => l.PlainText.Contains("loud", StringComparison.Ordinal));
        t.Network.SetIgnored("bob!*@*", true);
        t.Network.Handle(reply);
        Assert.Single(t.Network.Server.Lines, l => l.PlainText.Contains("loud", StringComparison.Ordinal));
    });

    [Fact]
    public void A_script_may_wait_long_for_the_web() => OneThread.Run(async () =>
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var folder = Directory.CreateTempSubdirectory("applecat").FullName;
        try
        {
            await using var t = new TestApp(folder: folder);
            Directory.CreateDirectory(t.App.Extensions.ScriptFolder);
            await File.WriteAllTextAsync(Path.Combine(t.App.Extensions.ScriptFolder, "slow.js"),
                $"fetch('http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/').then(async a => {{ let n = 0; for (let i = 0; i < 20000; i++) n += i; applecat.speak('got ' + await a.text()); }});");
            Assert.Null(t.App.Extensions.Load("slow", isPlugin: false));
            using var client = await listener.AcceptTcpClientAsync();
            await Task.Delay(2500);
            await client.GetStream().WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nhi"u8.ToArray());
            await t.Until(() => t.Listener.Said.Contains("got hi"), "the answer");
            Assert.NotNull(t.App.Extensions.Find("slow"));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    });
}
