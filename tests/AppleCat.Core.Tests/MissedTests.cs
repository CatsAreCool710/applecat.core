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

namespace AppleCat.Core.Tests;

/// <summary>What was said while AppleCat was away, and how it is found again.</summary>
public sealed class MissedTests
{
    private const string History = "batch message-tags server-time draft/chathistory";
    private static readonly DateTimeOffset Start = DateTimeOffset.UtcNow.AddHours(-2);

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

    private static async Task Enter(ScriptedServer server)
    {
        await server.Accept(History);
        await server.Send(":s 005 me CHATHISTORY=100 MSGREFTYPES=timestamp,msgid :ok");
        await server.Expect("JOIN #a");
        await server.Send(":me!u@h JOIN #a", ":s 353 me = #a :me ann", ":s 366 me #a :End");
    }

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
