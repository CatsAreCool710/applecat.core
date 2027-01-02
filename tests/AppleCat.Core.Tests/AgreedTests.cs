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
using System.Globalization;
using AppleCat.Irc.Session;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;

namespace AppleCat.Core.Tests;

/// <summary>What the third audit of December 28, 2026 found, and opening closed buffers again.</summary>
public sealed class AgreedTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private readonly string _folder = Directory.CreateTempSubdirectory("applecat-tests-").FullName;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    private string In(string name) => Path.Combine(_folder, name);

    private static Task<bool> Type(TestApp t, string text) => Commands.TypedAsync(t.App, t.App.Current!, text);

    private static async Task<(ScriptedServer Server, TestApp App)> Join(string tokens = "", string capabilities = "", TimeProvider? clock = null)
    {
        var server = new ScriptedServer();
        var t = new TestApp(server.Config("#a"), clock: clock) { Server = server };
        await t.App.StartAsync();
        await server.Accept(capabilities, tokens);
        await server.Expect("JOIN #a");
        await server.Send(":me!u@h JOIN #a", ":s 353 me = #a :@me ann", ":s 366 me #a :End");
        await t.Until(() => t.Network.Find("#a") is { IsIn: true, IsOperator: true }, "in #a");
        t.App.Current = t.Conversation("#a");
        return (server, t);
    }

    [Fact]
    public void Parting_a_list_of_channels_never_closes_a_private_chat() => OneThread.Run(async () =>
    {
        var (server, t) = await Join();
        using var one = server;
        await using var two = t;
        var bob = t.Network.OpenChat("Bob");
        Assert.False(await Type(t, "/part #a,Bob"));
        await server.Expect("PART #a");
        Assert.Null(t.Network.Find("#a"));
        Assert.Contains(bob, t.Network.Conversations);
        Assert.Contains(t.Listener.Said, s => s.Contains("Bob isn't a channel", StringComparison.Ordinal));
    });

    [Theory]
    [InlineData("/part ")]
    [InlineData("/part -keep ")]
    [InlineData("/partall ")]
    public void A_channel_stays_when_the_server_cannot_be_told_that_we_part(string command) => OneThread.Run(async () =>
    {
        var (server, t) = await Join();
        using var one = server;
        await using var two = t;
        Assert.False(await Type(t, command + new string('x', 600)));
        Assert.True(t.Conversation("#a").IsIn);
        Assert.False(t.Network.Config.Channels[0].IsLeft);
        await server.Send(":ann!a@h PRIVMSG #a :still here");
        await t.Until(() => t.Conversation("#a").Lines.Any(l => l.Text == "still here"), "shown");
        Assert.DoesNotContain(await server.Rest(t), r => r.StartsWith("PART", StringComparison.Ordinal));

        // The usual reason of the user's own keeps nobody in.
        t.App.Preferences.PartMessage = new string('y', 600);
        await Type(t, "/part");
        Assert.Equal("PART #a", await server.Expect("PART"));
        Assert.Null(t.Network.Find("#a"));
    });

    [Fact]
    public void A_long_usual_part_message_gives_one_answer_when_we_leave() => OneThread.Run(async () =>
    {
        var (server, t) = await Join();
        using var one = server;
        await using var two = t;
        t.App.Preferences.PartMessage = new string('x', 600);
        t.Listener.Take();
        await t.Network.CloseAsync(t.Conversation("#a"));
        Assert.Equal("PART #a", await server.Expect("PART"));
        Assert.Null(t.Network.Find("#a"));
        Assert.Equal(["Left #a without your message, which is too long"], t.Listener.Take().Select(s => s.TrimStart('!', ' ')));
        Assert.Contains(t.Network.Server.Lines, line => line.Text == "Left #a without your message, which is too long");
    });

    [Fact]
    public void An_unanswered_ban_list_belongs_only_to_one_connection() => OneThread.Run(async () =>
    {
        var (server, t) = await Join(clock: new FakeTimeProvider(DateTimeOffset.UtcNow));
        using var one = server;
        await using var two = t;
        var old = t.Network.FetchListAsync(t.Conversation("#a"), 'b');
        await server.Expect("MODE #a +b");
        server.Hang();
        await t.Until(() => t.Network.State == Irc.Net.ConnectionState.WaitingToReconnect, "disconnected");
        t.Network.CheckNow();
        await server.Accept();
        await server.Expect("JOIN #a");
        await server.Send(":me!u@h JOIN #a", ":s 353 me = #a :@me ann", ":s 366 me #a :End");
        await t.Until(() => t.Conversation("#a").IsOperator, "back in #a");

        var since = server.Received.Count;
        var fresh = t.Network.FetchListAsync(t.Conversation("#a"), 'b');
        Assert.Single(await server.Rest(t, since), s => s == "MODE #a +b");
        await server.Send(":s 367 me #a x!*@* me!u@h 1500000000", ":s 368 me #a :End");
        var stop = TestContext.Current.CancellationToken;
        Assert.Equal("x!*@*", Assert.Single((await fresh.WaitAsync(TimeSpan.FromSeconds(10), stop))!).Mask);
        Assert.Null(await old.WaitAsync(TimeSpan.FromSeconds(10), stop));
    });

    [Fact]
    public void Three_bans_ending_together_ask_once_for_the_list() => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var (server, t) = await Join(clock: clock);
        using var one = server;
        await using var two = t;
        var masks = new[] { "x!*@*", "y!*@*", "z!*@*" };
        foreach (var mask in masks)
        {
            t.Network.TakeBackLater("#a", 'b', mask, clock.GetUtcNow());
        }

        var start = server.Received.Count;
        t.App.Tick();
        var questions = (await server.Rest(t, start)).Where(s => s == "MODE #a +b").ToArray();
        Assert.NotEmpty(questions);
        foreach (var _ in questions)
        {
            await server.Send([.. masks.Select(m => $":s 367 me #a {m} me!u@h {clock.GetUtcNow().ToUnixTimeSeconds()}"), ":s 368 me #a :End"]);
        }

        await server.Send(":ann!u@h PRIVMSG #a :afterwards");
        await t.Until(() => t.Conversation("#a").Lines.Any(l => l.Text == "afterwards"), "after the last list");
        await t.Until(() => t.Listener.Said.Count(s => s.StartsWith("The time is over", StringComparison.Ordinal)) == masks.Length, "all three bans ended");
        var sent = await server.Rest(t, start);
        Assert.Equal(masks.Select(m => "MODE #a -b " + m), sent.Where(s => s.StartsWith("MODE #a -b ", StringComparison.Ordinal)).Order());
        Assert.Single(questions);
        Assert.DoesNotContain(t.Conversation("#a").Lines, l => l.Text.Contains("3 bans", StringComparison.Ordinal) || l.Text.StartsWith("1. x!*@*", StringComparison.Ordinal));
    });

    [Fact]
    public void A_ban_for_a_time_that_was_sent_ends_even_if_the_next_one_could_not_be() => OneThread.Run(async () =>
    {
        var (server, t) = await Join("MODES=1 ");
        using var one = server;
        await using var two = t;
        await server.Send(":s 005 me MODES=1 :ok");
        await t.Until(() => t.Network.Rules.ModesPerLine == 1, "one at a time");
        Assert.False(await Type(t, "/ban -time 5m x!*@* *!*@" + new string('z', 600)));
        await server.Expect("MODE #a +b x!*@*");
        Assert.Equal("x!*@*", Assert.Single(t.Network.Config.TimedModes).Mask);
    });

    [Fact]
    public void A_ban_stays_until_the_list_says_whose_it_is() => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var (server, t) = await Join(clock: clock);
        using var one = server;
        await using var two = t;
        t.Network.TakeBackLater("#a", 'b', "x!*@*", clock.GetUtcNow());
        t.App.Tick();
        await server.Expect("MODE #a +b");
        // The server can get the request before the wait for its answer starts.
        await t.Until(() =>
        {
            clock.Advance(TimeSpan.FromSeconds(11));
            return !t.Conversation("#a").Asked.Contains('b');
        }, "the list timed out");
        Assert.Single(t.Network.Config.TimedModes);
        Assert.DoesNotContain(await server.Rest(t), r => r.Contains("-b", StringComparison.Ordinal));

        clock.Advance(TimeSpan.FromMinutes(2));
        t.App.Tick();
        await server.Expect("MODE #a +b");
        await server.Send($":s 367 me #a x!*@* me!u@h {clock.GetUtcNow().ToUnixTimeSeconds()}", ":s 368 me #a :End");
        await server.Expect("MODE #a -b x!*@*");
        Assert.Single(t.Listener.Said, s => s.StartsWith("The time is over", StringComparison.Ordinal));
    });

    [Fact]
    public void Letting_someone_talk_again_does_not_lift_a_ban() => OneThread.Run(async () =>
    {
        var (server, t) = await Join();
        using var one = server;
        await using var two = t;
        await server.Send(":s 005 me CHANMODES=beI,k,l,imnpst EXTBAN=~,acmnq :ok", ":ann!a@h PRIVMSG #a :hi");
        await t.Until(() => t.Network.Rules.QuietFor("x") is { Mode: 'b' }, "quiets are bans");
        async Task List()
        {
            await server.Expect("MODE #a +b");
            await server.Send(":s 367 me #a ann!*@* bob 1", ":s 367 me #a ~q:ann!*@* bob 1", ":s 368 me #a :End");
        }

        var quiets = Type(t, "/quiets");
        await List();
        Assert.True(await quiets);
        Assert.Contains(t.Conversation("#a").Lines, l => l.Text.StartsWith("1. ~q:ann!*@*", StringComparison.Ordinal));
        Assert.DoesNotContain(t.Conversation("#a").Lines, l => l.Text.Contains("2. ", StringComparison.Ordinal));

        t.Conversation("#a").Listings.Clear();
        var unmute = Type(t, "/unmute ann");
        await List();
        Assert.True(await unmute);
        Assert.Equal("MODE #a -b ~q:ann!*@*", await server.Expect("MODE #a -b"));
        await Type(t, "/unmute 1");
        Assert.Equal("MODE #a -b ~q:ann!*@*", await server.Expect("MODE #a -b"));
        var unban = Type(t, "/unban ann");
        await List();
        Assert.True(await unban);
        Assert.Equal("MODE #a -b ann!*@*", await server.Expect("MODE #a -b"));
    });

    [Theory]
    [InlineData("~q:ann!*@*", true)]
    [InlineData("~quiet:ann!*@*", true)]
    [InlineData("~t:5:~q:ann!*@*", true)]
    [InlineData("m:ann!*@*", true)]
    [InlineData("ann!*@*", false)]
    [InlineData("~a:ann", false)]
    [InlineData("*!q@home", false)]
    public void Quiets_are_told_from_bans(string mask, bool isQuiet) => Assert.Equal(isQuiet, BanMasks.IsQuiet(mask));

    [Fact]
    public void One_person_named_twice_is_one_person() => OneThread.Run(async () =>
    {
        var (server, t) = await Join();
        using var one = server;
        await using var two = t;
        (t.App.Preferences.HidesSpam, t.App.Preferences.SpamNames) = (true, 2);
        await server.Send(":new!n@h JOIN #a", ":new!n@h PRIVMSG #a :ann, @ann dinner");
        await t.Until(() => t.Conversation("#a").Lines.Any(l => l.Text.Contains("dinner", StringComparison.Ordinal)), "shown");
    });

    [Fact]
    public void Many_friends_are_asked_about_at_once() => OneThread.Run(async () =>
    {
        var (server, t) = await Join();
        using var one = server;
        await using var two = t;
        await Type(t, "/friend n1 n2 n3 n4 n5");
        await server.Send("PING x");
        await server.Expect("PONG");
        Assert.Contains("n1 n2 n3 n4 n5", Assert.Single(server.Received, r => r.StartsWith("ISON", StringComparison.Ordinal)), StringComparison.Ordinal);
    });

    [Fact]
    public void Two_bouncers_on_one_computer_are_two() => OneThread.Run(async () =>
    {
        NetworkConfig Soju(int port) => new() { Name = "s" + port, Host = "bnc.example", Port = port, Bouncer = BouncerKind.Soju, BouncerUser = "me", Nick = "me" };
        await using var t = new TestApp(new NetworkConfig { Name = "Direct", Host = "irc.example", Nick = "me" });
        var (first, second) = (t.App.AddNetwork(Soju(6697)), t.App.AddNetwork(Soju(6698)));
        Assert.False(first.IsOnSameBouncer(second));
        Assert.Equal(2, t.App.Bouncers.Count);
        Assert.Contains("more than one bouncer", t.App.BouncerFor(t.Network).Problem, StringComparison.Ordinal);

        // The network of one user isn't there already because another user has one of the same name.
        var its = new BouncerNetwork("1", ImmutableSortedDictionary<string, string>.Empty.Add("name", "libera"));
        _ = t.App.AddBouncerNetwork(first, its);
        Assert.NotNull(NetworkEdits.FindBouncerNetwork(t.App, first, its));
        Assert.Null(NetworkEdits.FindBouncerNetwork(t.App, second, its));
    });

    [Fact]
    public async Task A_message_and_an_action_of_the_same_moment_are_both_kept()
    {
        // As an earlier AppleCat made it.
        await using (var history = new HistoryStore(In("history.db")))
        {
            history.Add("n", "#a", new StoredLine(Start, LineKind.Message, "ann", "hi"));
            await history.ReadyAsync();
        }

        SqliteConnection.ClearAllPools();
        using (var db = new SqliteConnection($"Data Source={In("history.db")};Pooling=False"))
        {
            db.Open();
            using var older = db.CreateCommand();
            older.CommandText = "DROP INDEX once_by_text; CREATE UNIQUE INDEX once_by_text ON lines (network, conversation, time, sender, text) WHERE message_id IS NULL;";
            older.ExecuteNonQuery();
        }

        await using var again = new HistoryStore(In("history.db"));
        again.Add("n", "#a", new StoredLine(Start, LineKind.Action, "ann", "hi"));
        again.Add("n", "#a", new StoredLine(Start, LineKind.Action, "ann", "hi"));
        Assert.Equal([LineKind.Message, LineKind.Action], (await again.LatestAsync("n", "#a", 10)).Select(l => l.Kind));
        Assert.Null(again.Problem);
    }

    [Fact]
    public void Deleting_history_says_so_only_when_it_is_done() => OneThread.Run(async () =>
    {
        var history = new HistoryStore(In("history.db"));
        await using var t = new TestApp(new NetworkConfig { Name = "Net", Host = "irc.example", Nick = "me" }, history);
        history.Add(t.Network.Config.Id, "#a", new StoredLine(Start, LineKind.Message, "ann", "hi"));
        await history.ReadyAsync();
        t.App.Current = t.Network.Server;
        using (var db = new SqliteConnection($"Data Source={In("history.db")};Pooling=False"))
        {
            db.Open();
            using var no = db.CreateCommand();
            no.CommandText = "CREATE TRIGGER no BEFORE DELETE ON lines BEGIN SELECT RAISE(ABORT, 'full'); END";
            no.ExecuteNonQuery();
            Assert.False(await Type(t, "/deletehistory #a -yes"));
            Assert.Contains(t.Listener.Said, s => s.Contains("couldn't be deleted", StringComparison.Ordinal));
            no.CommandText = "DROP TRIGGER no";
            no.ExecuteNonQuery();
        }

        Assert.True(await Type(t, "/deletehistory #a -yes"));
        Assert.Empty(await t.App.KeptAsync());
    });

    [Fact]
    public void Keeping_history_for_less_time_asks_before_anything_is_deleted() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(new NetworkConfig { Name = "Net", Host = "irc.example", Nick = "me" });
        t.App.Current = t.Network.Server;
        var (id, now) = (t.Network.Config.Id, t.App.Clock.GetUtcNow());
        t.App.History.Add(id, "#a", new StoredLine(now.AddDays(-40), LineKind.Message, "ann", "old"));
        t.App.History.Add(id, "#a", new StoredLine(now.AddDays(-20), LineKind.Traffic, "", "bob joined"));
        t.App.History.Add(id, "#a", new StoredLine(now, LineKind.Message, "ann", "new"));
        async Task<int> Kept() => (await t.App.KeptAsync()).Sum(s => s.Count);

        Assert.True(await Type(t, "/set history_days 60"));
        Assert.False(await Type(t, "/set history_days 3"));
        Assert.Contains(t.App.Current.Lines, l => l.Text == "That deletes 2 lines of history for good. /set history_days 3 -yes does it");
        Assert.False(await Type(t, "/set event_days 10"));
        Assert.Equal((60, 0, 3), (t.App.Preferences.HistoryDays, t.App.Preferences.EventDays, await Kept()));

        Assert.True(await Type(t, "/set event_days 10 -yes"));
        Assert.Equal((10, 2), (t.App.Preferences.EventDays, await Kept()));
        Assert.Equal(1, await t.App.WouldForgetAsync(30, 10, 0));
        Assert.Equal(0, await t.App.WouldForgetAsync(50, 10, 0));
        Assert.True(await Type(t, "/set history_days 30 -yes"));
        Assert.Equal(1, await Kept());
        Assert.True(await Type(t, "/set history_days 0"));
    });

    [Fact]
    public void Closing_a_buffer_can_ask_what_becomes_of_its_history() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(new NetworkConfig { Name = "Net", Host = "irc.example", Nick = "me" });
        var client = new ExtensionWindowTests.Program();
        t.App.Client = client;
        t.App.Preferences.ClosedHistory = ClosedHistory.Ask;
        async Task CloseAsync(params string[]? answers)
        {
            var before = client.Asked;
            client.Answers = answers;
            t.App.History.Add(t.Network.Config.Id, "ann", new StoredLine(t.App.Clock.GetUtcNow(), LineKind.Message, "ann", "hello"));
            await t.Network.CloseAsync(t.Network.OpenChat("ann"));
            await t.Until(() => client.Asked != before, "the question");
        }

        async Task<int> Kept() => (await t.App.KeptAsync()).Sum(s => s.Count);

        await CloseAsync(null);
        Assert.Equal(1, await Kept());
        await CloseAsync("keep", "off");
        Assert.Equal((2, ClosedHistory.Ask), (await Kept(), t.App.Preferences.ClosedHistory));

        // The second export doesn't take the place of the first, which is all that is left of it.
        await CloseAsync("export", "off");
        await t.Until(() => t.Network.Server.Lines.Any(l => l.Text.StartsWith("3 lines of ann exported to ", StringComparison.Ordinal)), "the export");
        await CloseAsync("export", "off");
        await t.Until(() => t.Network.Server.Lines.Any(l => l.Text.StartsWith("1 line of ann exported to ", StringComparison.Ordinal)), "the export");
        Assert.Equal(0, await Kept());
        Assert.Equal(["Net ann 2.txt", "Net ann.txt"], Directory.GetFiles(t.App.LogFolder, "*.txt").Select(Path.GetFileName).Order(StringComparer.Ordinal));

        await CloseAsync("delete", "on");
        await t.Until(() => t.App.Preferences.ClosedHistory == ClosedHistory.Delete, "the setting");
        Assert.Equal(0, await Kept());
    });

    [Fact]
    public void A_long_history_is_exported_whole_and_in_order() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(new NetworkConfig { Name = "Net", Host = "irc.example", Nick = "me" });
        var id = t.Network.Config.Id;
        for (var i = 0; i < 5000; i++)
        {
            // Several at one time, across the ends of pages.
            t.App.History.Add(id, "#a", new StoredLine(Start.AddSeconds(i / 7), i % 10 == 0 ? LineKind.Traffic : LineKind.Message, "ann", $"line {i}"));
        }

        Assert.Equal((5000, null), await t.App.ExportAsync(id, "#a", In("all.txt")));
        Assert.Equal(Enumerable.Range(0, 5000), File.ReadLines(In("all.txt")).Select(l => int.Parse(l[(l.LastIndexOf(' ') + 1)..], CultureInfo.InvariantCulture)));
        Assert.Equal((4500, null), await t.App.ExportAsync(id, "#a", In("said.txt"), new ExportChoice { IsOnlyMessages = true }));
        Assert.Equal(5000 - 700, (await t.App.ExportAsync(id, "#a", In("late.txt"), new ExportChoice { Since = Start.AddSeconds(100) })).Count);
        Assert.Equal(0, (await t.App.ExportAsync(id, "#b", In("none.txt"))).Count);
        Assert.False(File.Exists(In("none.txt")));
    });

    [Fact]
    public void A_closed_channel_can_be_read_again_without_joining_it() => OneThread.Run(async () =>
    {
        var (server, t) = await Join();
        using var one = server;
        await using var two = t;
        t.App.History.Add(t.Network.Config.Id, "#old", new StoredLine(Start, LineKind.Message, "ann", "long ago"));
        t.App.History.Add("gone", "#lost", new StoredLine(Start, LineKind.Message, "ann", "lost"));
        await Type(t, "/history list -closed");
        Assert.Contains(t.Conversation("#a").Lines, l => l.Text.StartsWith("#old on Net, 1 line", StringComparison.Ordinal));
        Assert.DoesNotContain(t.Conversation("#a").Lines, l => l.Text.StartsWith("#a on Net", StringComparison.Ordinal));

        Assert.True(await Type(t, "/history open #old"));
        var old = t.App.Current!;
        await old.Loading;
        Assert.Equal(("#old", false, "long ago"), (old.Name, old.IsIn, old.Lines.Last(l => l.IsChat).Text));
        await server.Send("PING x");
        await server.Expect("PONG");
        Assert.DoesNotContain(server.Received, r => r.StartsWith("JOIN #old", StringComparison.Ordinal));
        Assert.DoesNotContain(t.Network.Config.Channels, c => c.Name == "#old");

        await Type(t, "/close");
        Assert.Null(t.Network.Find("#old"));
        Assert.False(await Type(t, "/history open -network removed #lost"));
        Assert.False(await Type(t, "/history open #nothing"));
    });

    [Fact]
    public void Everything_that_a_backup_replaces_is_told()
    {
        using (var zip = System.IO.Compression.ZipFile.Open(In("b.zip"), System.IO.Compression.ZipArchiveMode.Create))
        {
            foreach (var name in new[] { "settings.json", "plugins/x/package.json", "sounds/a.wav", "themes/t/theme.json", "history.db" })
            {
                zip.CreateEntry(name);
            }
        }

        Assert.StartsWith("This replaces: settings, plugins, people sounds, sound themes, history.", Backup.Look(In("b.zip")).Replaces, StringComparison.Ordinal);
    }
}
