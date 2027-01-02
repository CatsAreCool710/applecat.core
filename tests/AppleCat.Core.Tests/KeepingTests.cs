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

using System.Collections.Immutable;
using System.Diagnostics;
using AppleCat.Core.Extensions;
using AppleCat.Irc.Net;
using AppleCat.Irc.Protocol;
using AppleCat.Irc.Session;
using Microsoft.Extensions.Time.Testing;

namespace AppleCat.Core.Tests;

/// <summary>What the user wrote, chose or is looking for isn't lost, said twice or given away.</summary>
public sealed class KeepingTests : IDisposable
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
    private readonly string _folder = Directory.CreateTempSubdirectory("applecat-test-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static async Task<(ScriptedServer Server, TestApp App)> In(string symbol = "@", FakeTimeProvider? clock = null, Action<NetworkConfig>? change = null)
    {
        var server = new ScriptedServer();
        var config = server.Config("#a");
        change?.Invoke(config);
        var t = new TestApp(config, clock: clock) { Server = server };
        await t.App.StartAsync();
        await server.Accept();
        await server.Send(":me!u@h JOIN #a", $":s 353 me = #a :{symbol}me ann", ":s 366 me #a :End");
        await t.Until(() => t.Network.Find("#a") is { IsIn: true, KnowsPeople: true }, "in");
        t.App.Current = t.Network.Find("#a");
        return (server, t);
    }

    private static MessageEvent From(string nick, string text, string where = "#a") => new()
    {
        Sender = new IrcSource(nick, "u", "h"),
        Conversation = where,
        Text = text,
        Kind = MessageKind.Message,
        Time = Noon,
    };

    [Fact]
    public void A_refused_registration_does_not_replace_a_password() => OneThread.Run(async () =>
    {
        var (server, t) = await In();
        using (server)
        {
            await using (t)
            {
                t.Secrets.Keep(Secrets.Account(t.Network.Config.Id), "good");
                await t.Network.AskNickServForAccountAsync("me@example.org", "new");
                await server.Expect("PRIVMSG NickServ");
                await server.Send(":NickServ!n@services NOTICE me :Nick me is already registered.");
                await t.Network.SayToAsync("NickServ", "IDENTIFY good", MessageKind.Message, null);
                await server.Expect("PRIVMSG NickServ");
                await server.Send(":s 900 me me!u@h me :You are now logged in as me");
                await t.Until(() => t.Network.Account == "me", "logged in");
                Assert.Equal("good", t.Secrets.Find(Secrets.Account(t.Network.Config.Id)));

                // One that worked is kept.
                await t.Network.AskNickServForAccountAsync("me@example.org", "new");
                await server.Expect("PRIVMSG NickServ");
                await server.Send(":s 901 me me!u@h :You are now logged out", ":s 900 me me!u@h me :You are now logged in as me");
                await t.Until(() => t.Secrets.Find(Secrets.Account(t.Network.Config.Id)) == "new", "kept");
            }
        }
    });

    [Fact]
    public void Passwords_in_keys_are_kept_as_secrets_and_never_shown() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: _folder);
        const string Command = "/msg NickServ IDENTIFY hunter2";
        Assert.True(Commands.HasSecret(t.App, t.Network.Server, "/bind F9 " + Command));
        Assert.True(Commands.HasSecret(t.App, t.Network.Server, "/network set commands " + Command));
        Assert.False(Commands.HasSecret(t.App, t.Network.Server, "/bind F9 /join #a"));
        t.App.Preferences.CommandKeys["F9"] = Command;
        t.Network.Config.CommandsOnConnect = [Command];
        await Commands.TypedAsync(t.App, t.Network.Server, "/network set commands");
        Assert.DoesNotContain(t.Listener.Said.Concat(t.Network.Server.Lines.Select(l => l.Text)), s => s.Contains("hunter", StringComparison.Ordinal));
        Assert.DoesNotContain("F9", t.App.WithoutSecrets().Preferences.CommandKeys.Keys);
        Assert.Equal("F9\t" + Command, t.Secrets.Find(Secrets.CommandKeys));
        Assert.Equal(Command, t.App.Preferences.CommandKeys["F9"]);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void History_keeps_unsent_messages_when_leaving(bool closes) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config("#a");
        var path = Path.Combine(_folder, "history.db");
        var messages = Enumerable.Range(1, 14).Select(i => $"line {i}").ToList();
        Task quit;
        await using (var t = new TestApp(config, history: new HistoryStore(path), pace: Irc.Net.SendPace.Usual))
        {
            await t.App.StartAsync();
            await server.Accept();
            await server.Expect("JOIN");
            await server.Send(":me!u@h JOIN #a", ":s 366 me #a :End");
            await t.Until(() => t.Conversation("#a").IsIn, "joined");
            foreach (var text in messages)
            {
                Assert.True(await Commands.TypedAsync(t.App, t.Conversation("#a"), text));
            }

            quit = WaitForQuit();
            if (!closes)
            {
                await t.Network.DisconnectAsync().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            }
        }

        await quit;
        var sent = server.Received.Where(l => l.StartsWith("PRIVMSG #a :", StringComparison.Ordinal)).Select(l => l["PRIVMSG #a :".Length..]).ToList();
        Assert.InRange(sent.Count, 1, messages.Count - 1);
        await using var again = new HistoryStore(path);
        var kept = await again.LatestAsync(config.Id, "#a", 100);
        Assert.Equal(messages.Select(m => sent.Contains(m) ? m : $"Not sent: {m}").Order(), kept.Where(l => l.IsOwn).Select(l => l.Text).Order());

        async Task WaitForQuit()
        {
            await server.Expect("QUIT");
            server.Hang();
        }
    });

    [Theory]
    [InlineData(ClosedHistory.Keep, true)]
    [InlineData(ClosedHistory.Keep, false)]
    [InlineData(ClosedHistory.Delete, true)]
    [InlineData(ClosedHistory.Delete, false)]
    public void A_channel_closed_before_the_echo_keeps_the_last_line_too(ClosedHistory history, bool arrives) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config("#a"), history: new HistoryStore(Path.Combine(_folder, "history.db"))) { Server = server };
        t.App.Preferences.ClosedHistory = history;
        await t.App.StartAsync();
        await server.Accept("message-tags echo-message");
        await server.Expect("JOIN");
        await server.Send(":me!u@h JOIN #a", ":s 366 me #a :End");
        await t.Until(() => t.Conversation("#a").IsIn, "joined");
        var channel = t.Conversation("#a");
        Assert.True(await Commands.TypedAsync(t.App, channel, "bye"));
        await server.Expect("PRIVMSG #a");
        await t.Until(() => channel.Lines.Any(l => l.SendState == SendState.Sending), "waiting");
        await t.Network.CloseAsync(channel).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await server.Expect("PART #a");
        if (arrives)
        {
            await server.Send("@msgid=one :me!u@h PRIVMSG #a :bye", ":ann!u@h PRIVMSG me :done");
            await t.Until(() => t.Network.Find("ann")?.Lines.Any(l => l.Text == "done") == true, "after the echo");
        }
        else
        {
            server.Hang();
            await t.Until(() => !t.Network.IsConnected, "connection lost");
        }

        Assert.Null(t.Network.Find("#a"));
        var kept = await t.App.History.LatestAsync(t.Network.Config.Id, "#a", 30).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        if (history == ClosedHistory.Keep)
        {
            var own = Assert.Single(kept, l => l.IsOwn);
            Assert.Equal(arrives ? "one" : null, own.MessageId);
            Assert.Equal(arrives ? "bye" : "May not have been sent: bye", own.Text);
        }
        else
        {
            Assert.DoesNotContain(kept, l => l.IsOwn);
        }
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void A_message_that_may_not_have_been_sent_is_kept_and_put_right_when_it_was(bool arrived, bool isRestarted) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var path = Path.Combine(_folder, "history.db");
        var config = server.Config("#a");
        const string Text = "bye \u0002now\u0002";
        await using (var t = new TestApp(config, history: new HistoryStore(path)) { Server = server })
        {
            await Join(t);
            Assert.True(await t.Network.SayAsync(t.Conversation("#a"), Text));
            await server.Expect("PRIVMSG #a");
            await t.Until(() => t.Conversation("#a").Lines.Any(l => l.SendState == SendState.Sending), "waiting");
            server.Hang();
            await t.Until(() => t.Conversation("#a").Lines.Any(l => l.SendState == SendState.Unknown), "not known");
            var unsure = Assert.Single(await Kept(t.App.History), l => l.IsOwn);
            Assert.Equal((LineKind.Error, "May not have been sent: " + Text), (unsure.Kind, unsure.Text));
            if (!isRestarted)
            {
                t.Network.CheckNow();
                await ComeBack(t);
                return;
            }
        }

        await using var again = new TestApp(config, history: new HistoryStore(path)) { Server = server };
        await ComeBack(again);

        Task<ImmutableArray<StoredLine>> Kept(HistoryStore history) => history.LatestAsync(config.Id, "#a", 30);

        async Task Join(TestApp t)
        {
            await t.App.StartAsync();
            await server.Accept("batch server-time message-tags echo-message");
            await server.Expect("JOIN");
            await server.Send(":me!u@h JOIN #a", ":s 366 me #a :End");
            await t.Until(() => t.Conversation("#a").IsIn, "joined");
        }

        async Task ComeBack(TestApp t)
        {
            if (isRestarted)
            {
                await Join(t);
                await t.Until(() => t.Conversation("#a").Lines.Any(l => l.Text.StartsWith("May not", StringComparison.Ordinal)), "the kept line");
            }
            else
            {
                await server.Accept("batch server-time message-tags echo-message");
                await server.Expect("JOIN");
                await server.Send(":me!u@h JOIN #a", ":s 366 me #a :End");
            }

            var time = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture);
            await server.Send(":s BATCH +1 chathistory #a", arrived ? $"@batch=1;time={time};msgid=one :me!u@h PRIVMSG #a :{Text}" : "", ":s BATCH -1", ":ann!u@h PRIVMSG me :done");
            await t.Until(() => t.Network.Find("ann") is { } ann && ann.Lines.Any(l => l.Text == "done"), "after the history");
            var own = Assert.Single(await Kept(t.App.History), l => l.IsOwn);
            Assert.Equal(arrived ? (LineKind.Message, Text, "one") : (LineKind.Error, "May not have been sent: " + Text, null), (own.Kind, own.Text, own.MessageId));
            var shown = Assert.Single(t.Conversation("#a").Lines, l => l.IsOwn);
            Assert.Equal(Text, shown.Text);
            Assert.Equal(arrived ? 1 : 0, (await t.App.History.SearchAsync("bye now", config.Id, "#a")).Length);
        }
    });

    [Fact]
    public void A_late_answer_only_forgets_messages_waiting_at_that_close() => OneThread.Run(async () =>
    {
        var limit = TimeSpan.FromSeconds(10);
        await using var t = new TestApp(history: new HistoryStore(Path.Combine(_folder, "history.db")));
        var reply = new TaskCompletionSource<IReadOnlyList<string>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = new ExtensionWindowTests.Program { Pending = reply.Task };
        t.App.Client = client;
        t.App.Preferences.ClosedHistory = ClosedHistory.Ask;
        var id = t.Network.Config.Id;
        t.App.History.Add(id, "ann", new(Noon, LineKind.Message, "ann", "earlier"));
        for (var i = 1; i <= 2; i++)
        {
            var ann = t.Network.OpenChat("ann");
            await ann.Loading.WaitAsync(limit, TestContext.Current.CancellationToken);
            t.Network.Handle(new MessageQueuedEvent(i, "ann", $"bye {i}", MessageKind.Message));
            await t.Network.CloseAsync(ann, isByUser: i == 1).WaitAsync(limit, TestContext.Current.CancellationToken);
            await t.Until(() => client.Asked is not null, "the question", 10);
        }

        reply.SetResult(["delete", "on"]);
        await t.Until(() => t.App.Preferences.ClosedHistory == ClosedHistory.Delete, "deleted", 10);
        for (var i = 1; i <= 2; i++)
        {
            t.Network.Handle(From("me", $"bye {i}", "ann") with { IsOwn = true, SendId = i, MessageId = $"id{i}" });
        }

        Assert.Null(t.Network.Find("ann"));
        var kept = Assert.Single(await t.App.History.LatestAsync(id, "ann", 10).WaitAsync(limit, TestContext.Current.CancellationToken));
        Assert.Equal("bye 2", kept.Text);
    });

    [Fact]
    public void Closing_one_chat_does_not_delete_a_message_to_someone_else() => OneThread.Run(async () =>
    {
        var limit = TimeSpan.FromSeconds(10);
        await using var t = new TestApp(history: new HistoryStore(Path.Combine(_folder, "history.db")));
        t.App.Preferences.ClosedHistory = ClosedHistory.Delete;
        t.App.Preferences.OpensOwnChats = false;
        var ann = t.Network.OpenChat("ann");
        t.App.Current = ann;
        await ann.Loading.WaitAsync(limit, TestContext.Current.CancellationToken);
        t.Network.Handle(new MessageQueuedEvent(1, "bob", "for bob", MessageKind.Message) { Time = Noon });
        Assert.Equal("bob", Assert.Single(ann.Lines, l => l.IsChat).Source?.Conversation);
        await t.Network.CloseAsync(ann).WaitAsync(limit, TestContext.Current.CancellationToken);
        t.Network.Handle(From("me", "for bob", "bob") with { SendId = 1, IsOwn = true, MessageId = "one" });
        var kept = Assert.Single(await t.App.History.LatestAsync(t.Network.Config.Id, "bob", 10).WaitAsync(limit, TestContext.Current.CancellationToken));
        Assert.Equal(("one", "for bob"), (kept.MessageId, kept.Text));
    });

    [Fact]
    public void An_own_line_kept_before_restart_gets_an_id_in_place() => OneThread.Run(async () =>
    {
        var limit = TimeSpan.FromSeconds(10);
        await using var t = new TestApp(history: new HistoryStore(Path.Combine(_folder, "history.db")));
        var id = t.Network.Config.Id;
        t.App.History.Add(id, "ann", new(Noon, LineKind.Message, "me", "again", IsOwn: true));
        var ann = t.Network.OpenChat("ann");
        await ann.Loading.WaitAsync(limit, TestContext.Current.CancellationToken);
        var before = Assert.Single(ann.Lines, l => l.IsChat);
        t.Network.Handle(From("me", "again", "ann") with { IsOwn = true, IsHistory = true, Time = Noon.AddSeconds(2), MessageId = "one" });
        Assert.Same(before, Assert.Single(ann.Lines, l => l.IsChat));
        var kept = Assert.Single(await t.App.History.LatestAsync(id, "ann", 10).WaitAsync(limit, TestContext.Current.CancellationToken));
        Assert.Equal(("one", Noon.AddSeconds(2)), (kept.MessageId, kept.Time));
    });

    [Fact]
    public void Our_message_played_after_an_interruption_is_only_kept_once() => OneThread.Run(async () =>
    {
        await using (var t = new TestApp(history: new HistoryStore(Path.Combine(_folder, "history.db"))))
        {
            var preferences = t.App.Preferences;
            (preferences.WritesLogs, preferences.LogFolder, preferences.LogsMarks) = (true, _folder, false);
            var ann = t.Network.OpenChat("ann");
            await ann.Loading.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            t.Network.Handle(new MessageQueuedEvent(1, "ann", "again", MessageKind.Message) { Time = Noon });
            t.Network.Handle(From("me", "again", "ann") with { IsOwn = true, SendId = 1 });
            t.Network.Handle(new SendFailedEvent(1, "ann", "again", "Lost", true));
            Assert.Equal(SendState.Unknown, Assert.Single(ann.Lines, l => l.IsChat).SendState);
            t.Network.Handle(From("me", "again", "ann") with { IsOwn = true, IsHistory = true, Time = Noon.AddSeconds(2), MessageId = "one" });
            Assert.Equal(SendState.Done, Assert.Single(ann.Lines, l => l.IsChat).SendState);
            var kept = await t.App.History.LatestAsync(t.Network.Config.Id, "ann", 10).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var line = Assert.Single(kept, l => l.IsOwn);
            Assert.Equal(("again", Noon.AddSeconds(2), "one"), (line.Text, line.Time, line.MessageId));
        }

        var lines = await File.ReadAllLinesAsync(Path.Combine(_folder, "Net", "ann.log"), TestContext.Current.CancellationToken);
        Assert.Single(lines, l => l.EndsWith("again", StringComparison.Ordinal));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_line_played_again_is_shown_and_logged_only_once(bool later) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using (var t = new TestApp(server.Config()) { Server = server })
        {
            var preferences = t.App.Preferences;
            (preferences.WritesLogs, preferences.LogFolder, preferences.LogsMarks) = (true, _folder, false);
            var ann = t.Network.OpenChat("ann");
            await t.App.StartAsync();
            await server.Accept("server-time znc.in/playback");
            await server.Expect("ZNC *playback PLAY *");
            var ping = await server.Expect("PING ");
            var at = DateTimeOffset.UtcNow.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture);
            var line = $"@time={at} :ann!u@h PRIVMSG me :one";
            await server.Send("PONG s " + ping[5..], line);
            await t.Until(() => ann.IsCaughtUp && ann.Lines.Any(l => l.Text == "one"), "the last line");
            server.Hang();
            await t.Until(() => !t.Network.IsConnected, "notices the loss");
            t.Network.CheckNow();
            await server.Accept("server-time znc.in/playback");
            await server.Expect("ZNC *playback PLAY *");
            ping = await server.Expect("PING ");
            if (later)
            {
                var now = DateTimeOffset.UtcNow.AddMinutes(20).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture);
                await server.Send($"@time={now} PING :now");
            }

            await server.Send(line, $"@time={at} :ann!u@h PRIVMSG me :two", "PONG s " + ping[5..]);
            await t.Until(() => ann.IsCaughtUp && ann.Lines.Any(l => l.Text == "two"), "another at the same time");
            Assert.Equal(["one", "two"], ann.Lines.Where(l => l.IsChat).Select(l => l.Text));
        }

        var lines = await File.ReadAllLinesAsync(Path.Combine(_folder, "Net", "ann.log"), TestContext.Current.CancellationToken);
        Assert.Single(lines, l => l.EndsWith("one", StringComparison.Ordinal));
        Assert.Single(lines, l => l.EndsWith("two", StringComparison.Ordinal));
    });

    [Fact]
    public void A_ban_stays_on_the_list_until_it_can_be_taken_off() => OneThread.Run(async () =>
    {
        var (server, t) = await In(symbol: "");
        using (server)
        {
            await using (t)
            {
                t.Network.Config.TimedModes.Add(new TimedMode { Channel = "#a", Mode = 'b', Mask = "x!*@*", At = t.App.Clock.GetUtcNow().AddMinutes(-1) });
                t.App.Tick();
                Assert.Single(t.Network.Config.TimedModes);
                await server.Send(":ann!u@h MODE #a +o me");
                await t.Until(() => t.Conversation("#a").IsOperator, "op");
                t.App.Tick();
                await server.Expect("MODE #a +b");
                await server.Send(":s 368 me #a :End");
                await server.Expect("MODE #a -b x!*@*");
                await t.Until(() => t.Network.Config.TimedModes.Count == 0, "done");
            }
        }
    });

    [Fact]
    public void What_was_typed_survives_closing_and_a_lost_connection() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: _folder);
        var where = t.Network.OpenChat("ann");
        where.Draft = "half a sentence";
        t.Network.OpenChat("NickServ").Draft = "IDENTIFY hunter2";
        t.Network.Remember();
        Assert.Equal("half a sentence", t.Network.Config.Conversations.Find(c => c.Name == "ann")!.Draft);
        Assert.DoesNotContain(t.Network.Config.Conversations, c => c.Draft.Contains("hunter", StringComparison.Ordinal));

        // A reply from a notification, without a connection, waits in the message box.
        t.App.IsActive = false;
        t.Network.Handle(From("bob", "psst", "bob"));
        Assert.False(await t.Alerts[^1].ReplyAsync("one moment"));
        Assert.Empty(t.Conversation("bob").Draft);
        Assert.Equal("one moment", t.Conversation("bob").TakeWaiting());
        Assert.True(t.Conversation("bob").Unread > 0);
    });

    [Fact]
    public void A_chat_goes_back_to_a_nick_that_returns() => OneThread.Run(async () =>
    {
        await using var history = new HistoryStore(null);
        await using var t = new TestApp(history: history);
        t.Network.Handle(From("ann", "hello", "ann"));
        t.Network.Handle(new NickChangedEvent("ann", "Guest12", ["#a"], false) { Time = Noon });
        Assert.NotNull(t.Network.Find("Guest12"));
        t.Network.Handle(new QuitEvent(new UserInfo("Guest12"), "ping timeout", ["#a"], false) { Time = Noon });
        t.Network.Handle(From("ann", "back", "ann"));
        Assert.Null(t.Network.Find("Guest12"));
        Assert.Contains(t.Conversation("ann").Lines, l => l.Text == "hello");

        // While the other is still there, it is someone else.
        t.Network.Handle(new NickChangedEvent("ann", "ann2", ["#a"], false) { Time = Noon });
        t.Network.Handle(From("ann", "who?", "ann"));
        Assert.Contains(t.Conversation("ann2").Lines, l => l.Text == "hello");
        Assert.DoesNotContain(t.Conversation("ann").Lines, l => l.Text == "hello");
    });

    [Fact]
    public void Invitations_can_be_read_again_and_wait_during_do_not_disturb() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        await Commands.TypedAsync(t.App, t.Network.Server, "/invite");
        Assert.StartsWith("! No invitations", t.Listener.Take()[^1], StringComparison.Ordinal);
        t.Network.Handle(new InvitedEvent("#cats", "me", new IrcSource("ann", "u", "h"), true) { Time = Noon });
        Assert.Contains(t.Listener.Take(), s => s.Contains("#cats", StringComparison.Ordinal));
        t.App.Quiet.Toggle();
        t.Network.Handle(new InvitedEvent("#dogs", "me", new IrcSource("bob", "u", "h"), true) { Time = Noon });
        Assert.DoesNotContain(t.Listener.Take(), s => s.Contains("#dogs", StringComparison.Ordinal));
        Assert.Equal("#dogs", t.Network.LastInvitation);
        await Commands.TypedAsync(t.App, t.Network.Server, "/invite");
        Assert.Contains(t.Network.Server.Lines, l => l.Text.StartsWith("#cats: invited by ann", StringComparison.Ordinal));
    });

    [Fact]
    public void What_a_command_lists_is_read_as_it_stands() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(clock: new FakeTimeProvider(Noon));
        t.App.Preferences.SkipsAnswerTimes = false;
        (t.App.Preferences.TimeFormat, t.App.Preferences.TimePattern) = (TimeFormat.Custom, "'at' yyyy");
        await Commands.TypedAsync(t.App, t.Network.Server, "/help levels");
        var said = t.Listener.Take()[^1];
        var rows = t.Network.Server.Lines.Where(l => l.Kind == LineKind.Info).ToList();
        Assert.Equal(rows.Count, said.Split("at 2026 ").Length - 1);
        Assert.StartsWith("! " + rows[0].Listed, said, StringComparison.Ordinal);

        await Commands.TypedAsync(t.App, t.Network.Server, "/set timestamp_skip_answers on");
        t.Listener.Take();
        await Commands.TypedAsync(t.App, t.Network.Server, "/help levels");
        Assert.DoesNotContain("2026", t.Listener.Take()[^1], StringComparison.Ordinal);
    });

    [Fact]
    public void A_short_reply_is_a_line_and_is_read_with_its_time() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(clock: new FakeTimeProvider(Noon));
        t.App.Preferences.SkipsAnswerTimes = false;
        (t.App.Preferences.TimeFormat, t.App.Preferences.TimePattern) = (TimeFormat.Custom, "'at' yyyy");
        var a = t.Network.Open("#a", ConversationKind.Channel);
        t.App.Current = a;
        foreach (var (typed, answer) in new[]
        {
            ("/whois", "/whois [SERVER OR NICK] NICK"), ("/whois ann", "Not connected"), ("/topic", "No topic"),
            ("/nonsense", "There is no command nonsense. To send it as a message, start with //"),
        })
        {
            t.Listener.Take();
            await Commands.TypedAsync(t.App, a, typed);
            Assert.Equal([$"! at 2026 {answer}"], t.Listener.Take());
            Assert.Equal(answer, a.Lines[^1].Text);
            Assert.Equal($"at 2026 {answer}", a.Lines[^1].Listed);
        }

        // The setting is for all of them.
        t.App.Preferences.SkipsAnswerTimes = true;
        await Commands.TypedAsync(t.App, a, "/whois");
        Assert.Equal(["! /whois [SERVER OR NICK] NICK"], t.Listener.Take());
    });

    [Fact]
    public void Search_finds_words_that_are_not_set_apart() => OneThread.Run(async () =>
    {
        await using var store = new HistoryStore(null);
        store.Add("n", "#a", new StoredLine(Noon, LineKind.Message, "ann", "今日は猫が好きです cats"));
        store.Add("n", "#a", new StoredLine(Noon.AddMinutes(1), LineKind.Message, "ann", "สวัสดีแมวครับ 100%"));
        Assert.Single(await store.SearchAsync("猫"));
        Assert.Single(await store.SearchAsync("猫 cat"));
        Assert.Empty(await store.SearchAsync("猫 dog"));
        Assert.Single(await store.SearchAsync("แมว"));
        Assert.Empty(await store.SearchAsync("猫% _"));
    });

    [Fact]
    public void An_old_message_is_found_fast_and_also_where_we_no_longer_are() => OneThread.Run(async () =>
    {
        await using var history = new HistoryStore(null);
        await using var t = new TestApp(history: history);
        var id = t.Network.Config.Id;
        for (var i = 0; i < 30_000; i++)
        {
            history.Add(id, "#old", new StoredLine(Noon.AddMinutes(i - 40_000), LineKind.Message, "ann", i == 50 ? "needle" : $"line {i}", $"i{i}"));
        }

        var found = Assert.Single(await history.SearchAsync("needle"));
        var watch = Stopwatch.StartNew();
        var line = await t.App.OpenAsync(found);
        watch.Stop();
        Assert.Equal("needle", line?.Text);
        Assert.Equal("#old", t.App.Current?.Name);
        Assert.False(t.App.Current!.IsIn);
        Assert.Contains("! Loading older messages", t.Listener.Said);
        var lines = t.App.Current.Lines.Where(l => l.IsChat).ToList();
        Assert.True(lines.Zip(lines.Skip(1)).All(p => p.First.Time <= p.Second.Time), "in order");
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(15), watch.Elapsed.ToString());
        TestContext.Current.TestOutputHelper?.WriteLine($"30,000 lines in {watch.Elapsed}");
    });

    [Fact]
    public void A_script_that_hides_what_it_uses_is_told()
    {
        var script = ScriptFacts.Of("this.fetch('https://example.org'); globalThis[['fe', 'tch'].join('')](''); a.fetch(1);");
        Assert.Equal([ScriptFacts.Web, ScriptFacts.Hidden], script.Uses.OrderByDescending(u => u == ScriptFacts.Web));
        Assert.Empty(ScriptFacts.Of("const a = { files: 1 }; a['files']++; a.secrets = 2;").Uses);
        Assert.Contains(ScriptFacts.Hidden, ScriptFacts.Of("(() => {}).constructor('return 1')();").Uses);
    }

    [Theory]
    [InlineData("const g = this; g.fetch('https://example.org');", ScriptFacts.Hidden)]
    [InlineData("class A { b() { return this.c; } }", "")]
    [InlineData("applecat['run']('/exec calc.exe');", ScriptFacts.Programs)]
    [InlineData("applecat.run('/timer cats 1 1 exec calc.exe');", ScriptFacts.Programs)]
    [InlineData("applecat.current.run('/foreach server /exec calc.exe');", ScriptFacts.Programs)]
    [InlineData("applecat.run('/say hi; exec calc.exe');", "")]
    [InlineData("applecat.run(`/${what} calc.exe`);", ScriptFacts.Hidden)]
    [InlineData("applecat.run(`/msg ${who} hello`);", "")]
    [InlineData("const r = applecat.run; r('/exec calc.exe');", ScriptFacts.Hidden)]
    [InlineData("const { run: r } = applecat; r('/exec calc.exe');", ScriptFacts.Hidden)]
    public void A_program_is_told_of_however_it_is_started(string script, string uses) =>
        Assert.Equal(uses, string.Join(' ', ScriptFacts.Of(script).Uses));

    [Theory]
    [InlineData(true, "saved")]
    [InlineData(false, "saved")]
    [InlineData(true, null)]
    [InlineData(false, null)]
    public void The_key_of_a_link_is_kept_once_it_worked(bool isRight, string? saved) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config("#A");
        config.ConnectAtStart = false;
        config.Channels[0].HasKey = saved is not null;
        await using var t = new TestApp(config) { Server = server };
        t.Secrets.Keep(Secrets.ChannelKey(config.Id, "#A"), saved);
        await t.App.StartAsync();
        string? Kept() => t.Secrets.Find(Secrets.ChannelKey(config.Id, "#a"));

        var link = IrcLink.Parse("irc://127.0.0.1/%23a?fromlink")!;
        Assert.Equal("fromlink", link.Key);
        var plan = LinkPlan.For(t.App, link);
        Assert.Equal(saved is null ? "Connect to Net and join #a?" : "Connect to Net and join #a with the key from the link, and not the one that is saved?", plan.Question);
        await plan.FollowAsync(link);
        Assert.Equal(saved, Kept());
        await server.Accept();
        Assert.Equal("JOIN #A fromlink", await server.Expect("JOIN"));
        await server.Send(isRight ? ":me!u@h JOIN #A" : ":s 475 me #A :Cannot join channel (+k)", ":s NOTICE me :mark");
        await t.Until(() => t.Network.Server.Lines.Any(l => l.Text == "mark"), "answered");
        Assert.Equal(isRight ? "fromlink" : saved, Kept());

        // And that one is used the next time, also when the connection comes back by itself.
        server.Hang();
        await t.Until(() => t.Network.State == ConnectionState.WaitingToReconnect, "lost");
        t.Network.CheckNow();
        await server.Accept();
        Assert.Equal(("JOIN #A " + (isRight ? "fromlink" : saved)).Trim(), await server.Expect("JOIN"));
    });

    [Fact]
    public void Another_key_than_that_of_the_link_can_be_typed() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config();
        config.ConnectAtStart = false;
        await using var t = new TestApp(config) { Server = server };
        await t.App.StartAsync();
        await t.App.ConnectToJoinAsync(t.Network, "#a", "fromlink");
        await server.Accept();
        await server.Expect("JOIN #a fromlink");
        await t.Until(() => t.Network.IsConnected, "connected");
        await Commands.TypedAsync(t.App, t.Network.Server, "/join #a typed");
        await server.Expect("JOIN #a typed");
        await server.Send(":me!u@h JOIN #a");
        await t.Until(() => t.Network.Find("#a") is { IsIn: true }, "in");
        Assert.Equal("typed", t.Secrets.Find(Secrets.ChannelKey(config.Id, "#a")));
        Assert.Equal("typed", Assert.Single(t.Network.BuildSettings(null).Channels).Key);
    });
}
