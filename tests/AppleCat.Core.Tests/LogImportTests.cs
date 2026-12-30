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
using System.Text;

namespace AppleCat.Core.Tests;

/// <summary>/import_log: old text logs, all of them made up here, come into the history.</summary>
public sealed class LogImportTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("applecat-test-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private TestApp App()
    {
        var history = new HistoryStore(Path.Combine(_folder, "history.db"));
        return new(history: history, folder: Path.Combine(_folder, "data"), settings: new Settings
        {
            Networks = [new() { Name = "Example", Host = "irc.test", Nick = "me" }, new() { Name = "Other net", Host = "irc2.test", Nick = "me" }],
        });
    }

    private static Task<bool> Type(TestApp t, string text) => Commands.TypedAsync(t.App, t.Network.Server, text);

    private static string Last(TestApp t) => t.Network.Server.Lines[^1].Text;

    private string Log(string name, string text, Encoding? encoding = null)
    {
        var path = Path.Combine([_folder, .. name.Split('/')]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text, encoding ?? new UTF8Encoding(false));
        return path;
    }

    private static async Task<List<StoredLine>> Kept(TestApp t, string conversation = "#cats", int network = 0) =>
        [.. await t.App.History.LatestAsync(t.App.Networks[network].Config.Id, conversation, 100_000)];

    private static string When(StoredLine line) => line.Time.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    private const string Small = """
        --- Log opened Thu Dec 24 23:50:00 2020
        [23:58] <@ann> me: look at https://example.org/cat
        [23:58] <me> nice
        [23:58] <me> nice
        [23:59] * bob waves
        [00:01] *** carl (c@example.org) has joined #cats
        nothing that has a time
        """;

    [Fact]
    public void Importing_reports_the_lines_whose_day_was_lost() => OneThread.Run(async () =>
    {
        await using var t = App();
        var path = Log("logs/Example/#cats.log", "--- Day changed Sa Nov 28 2026\n20:00 <ann> one\n"
            + "--- Day changed Tu Xyz 01 2026\n20:01 <bob> missing\n"
            + "--- Day changed Mi Dez 02 2026\n20:02\tann\ttwo\n20:03\t\tthree\n");
        Assert.True(await Type(t, $"/import_log {path}"));
        Assert.Contains("2 other lines can't be imported", Last(t), StringComparison.Ordinal);
        Assert.True(await Type(t, $"/import_log -yes {path}"));
        var lines = await Kept(t);
        Assert.Equal(["one", "two", "three"], lines.Select(l => l.Text));
        Assert.Equal(["2026-11-28 20:00:00", "2026-12-02 20:02:00", "2026-12-02 20:03:00"], lines.Select(When));
    });

    [Fact]
    public void A_log_is_looked_at_first_and_then_imported_once() => OneThread.Run(async () =>
    {
        await using var t = App();
        await t.App.History.ReadyAsync();
        var path = Log("logs/Example/#cats.log", Small);
        Assert.True(await Type(t, $"/import_log {path}"));
        Assert.StartsWith("#cats.log has 5 lines, with 1 event such as joins among them, from ", Last(t), StringComparison.Ordinal);
        Assert.Contains("for #cats on Example. 1 other line can't be imported. Nothing was changed yet.", Last(t), StringComparison.Ordinal);
        Assert.EndsWith($"type /import_log -network Example -buffer #cats {path} -yes", Last(t), StringComparison.Ordinal);
        Assert.Contains("#cats.log has 5 lines", t.Listener.Said[^1], StringComparison.Ordinal);
        Assert.Empty(await Kept(t));

        Assert.True(await Type(t, Last(t)[Last(t).IndexOf("/import_log", StringComparison.Ordinal)..]));
        Assert.Equal("5 lines added to the history of #cats on Example", Last(t));
        var lines = await Kept(t);
        Assert.Equal(["me: look at https://example.org/cat", "nice", "nice", "waves", "carl (c@example.org) has joined #cats"], lines.Select(l => l.Text));
        Assert.Equal(["2020-12-24 23:58:00", "2020-12-24 23:58:00", "2020-12-24 23:58:00", "2020-12-24 23:59:00", "2020-12-25 00:01:00"], lines.Select(When));
        Assert.Equal([false, true, true, false, false], lines.Select(l => l.IsOwn));
        Assert.Equal([true, false, false, false, false], lines.Select(l => l.IsMention));

        Assert.True(await Type(t, $"/import_log -yes {path}"));
        Assert.Equal("0 lines added to the history of #cats on Example, 5 lines were there already", Last(t));
        Assert.Equal(5, (await Kept(t)).Count);
        Assert.Equal("me: look at https://example.org/cat", Assert.Single(await t.App.Finding.SearchAsync("has:link mentions:me during:2020-12-24", null, null, null, asksBouncer: false)).Line.Text);
        Assert.Empty(t.Alerts);
        Assert.Empty(t.Sounds);
        Assert.False(Directory.Exists(t.App.LogFolder) && Directory.EnumerateFiles(t.App.LogFolder, "*", SearchOption.AllDirectories).Any());
    });

    [Fact]
    public void Lines_that_overlap_are_not_added_twice_and_stay_in_order() => OneThread.Run(async () =>
    {
        await using var t = App();
        await t.App.History.ReadyAsync();
        var id = t.App.Networks[0].Config.Id;
        var start = TypedTime.First(new DateTime(2021, 5, 1, 12, 0, 30), TimeZoneInfo.Local);
        t.App.History.Add(id, "#cats", new(start.AddMilliseconds(400), LineKind.Message, "ann", "\u0002two\u0002", "id2"));
        t.App.History.Add(id, "#cats", new(start.AddSeconds(5), LineKind.Message, "ann", "four", "id4"));
        var one = Log("one.txt", "2021-05-01 12:00 <ann> one\n2021-05-01 12:00 <ann> two\n2021-05-01 12:00 <bob> three\n2021-05-01 12:00 <ann> four\n2021-05-01 12:01 <ann> five\n");
        var two = Log("two.txt", "2021-05-01 12:00 <bob> three\n2021-05-01 12:00 <ann> four\n2021-05-01 12:01 <ann> five\n2021-05-01 12:01 <ann> five\n2021-05-01 12:02 <ann> six\n");
        Assert.True(await Type(t, $"/import_log -yes -network Example -buffer #cats {one}"));
        Assert.Equal("3 lines added to the history of #cats on Example, 2 lines were there already", Last(t));
        Assert.True(await Type(t, $"/import_log -yes -network Example -buffer #cats {two}"));
        Assert.Equal("2 lines added to the history of #cats on Example, 3 lines were there already", Last(t));
        Assert.Equal(["one", "\u0002two\u0002", "three", "four", "five", "five", "six"], (await Kept(t)).Select(l => l.Text));
    });

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void A_replay_matches_each_imported_line_only_once(bool hasIds, bool hasSeconds) => OneThread.Run(async () =>
    {
        var limit = TimeSpan.FromSeconds(20);
        await using var t = App();
        var at = TypedTime.First(new DateTime(2021, 5, 1, 12, 0, 0), TimeZoneInfo.Local);
        var log = string.Concat(new[] { 31, 59 }.Select(s => $"2021-05-01 12:00{(hasSeconds ? $":{s}" : "")} <ann> again\n"));
        var found = await t.App.LookAtLogAsync(Log("Example #cats.txt", log)).WaitAsync(limit, TestContext.Current.CancellationToken);
        Assert.Equal(new LogImported(2, 0), await t.App.ImportLogAsync(found).WaitAsync(limit, TestContext.Current.CancellationToken));
        var here = t.Network.Open("#cats", ConversationKind.Channel);
        await here.Loading.WaitAsync(limit, TestContext.Current.CancellationToken);
        Assert.Equal(2, here.Lines.Count(l => l.IsChat));
        foreach (var second in new[] { 31, 59 })
        {
            t.Network.Handle(ModelTests.Said("ann", "again", "#cats", hasIds ? $"id{second}" : null, isHistory: true) with { Time = at.AddSeconds(second) });
        }

        var lines = here.Lines.Where(l => l.IsChat).ToList();
        var kept = await Kept(t).WaitAsync(limit, TestContext.Current.CancellationToken);
        Assert.Equal(2, lines.Count);
        Assert.Equal(2, kept.Count);
        if (hasIds)
        {
            Assert.Equal(["id31", "id59"], kept.Select(l => l.MessageId));
            Assert.Equal([at.AddSeconds(31), at.AddSeconds(59)], kept.Select(l => l.Time));
            Assert.Equal(kept.Select(l => (l.MessageId, l.Time)), lines.Select(l => (l.MessageId, l.Time)));
        }

        Assert.Equal(new LogImported(0, 2), await t.App.ImportLogAsync(found).WaitAsync(limit, TestContext.Current.CancellationToken));
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_page_from_the_server_also_matches_older_imported_lines(bool hasId) => OneThread.Run(async () =>
    {
        var limit = TimeSpan.FromSeconds(15);
        using var server = new ScriptedServer();
        var config = server.Config();
        var at = TypedTime.First(new DateTime(2021, 5, 1, 12, 0, 0), TimeZoneInfo.Local);
        config.Conversations.Add(new() { Name = "#cats", CaughtUpTo = at.AddMinutes(-1) });
        await using var t = new TestApp(config, history: new HistoryStore(Path.Combine(_folder, "history.db"))) { Server = server };
        var found = await t.App.LookAtLogAsync(Log("Net #cats.txt", "2021-05-01 12:00 <ann> old\n")).WaitAsync(limit, TestContext.Current.CancellationToken);
        Assert.Equal(new LogImported(1, 0), await t.App.ImportLogAsync(found).WaitAsync(limit, TestContext.Current.CancellationToken));
        for (var i = 0; i < 210; i++)
        {
            t.App.History.Add(config.Id, "#cats", new(at.AddMinutes(2).AddSeconds(i), LineKind.Message, "bob", $"newer {i}"));
        }

        config.Channels.Add(new() { Name = "#cats" });
        var opened = t.Network.Open("#cats", ConversationKind.Channel);
        await opened.Loading.WaitAsync(limit, TestContext.Current.CancellationToken);
        Assert.Equal(200, opened.Lines.Count(l => l.IsChat));
        await t.App.StartAsync();
        await server.Accept("batch message-tags server-time draft/chathistory");
        await server.Expect("CHATHISTORY TARGETS");
        await server.Send(":s BATCH +t draft/chathistory-targets", ":s BATCH -t", ":me!u@h JOIN #cats", ":s 366 me #cats :End");
        await server.Expect("CHATHISTORY AFTER #cats");
        var here = t.Conversation("#cats");
        Assert.DoesNotContain(here.Lines, l => l.Text == "old");
        var stamp = at.AddSeconds(59).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
        await server.Send("@draft/chathistory-end :s BATCH +b chathistory #cats", $"@batch=b;time={stamp}{(hasId ? ";msgid=one" : "")} :ann!u@h PRIVMSG #cats :old", ":s BATCH -b");
        await t.Until(() => here.IsCaughtUp, "the page", 10);
        Assert.Single(here.Lines, l => l.Text == "old");
        var kept = Assert.Single(await Kept(t).WaitAsync(limit, TestContext.Current.CancellationToken), l => l.Text == "old");
        if (hasId)
        {
            Assert.Equal(("one", at.AddSeconds(59)), (kept.MessageId, kept.Time));
        }
    });

    [Fact]
    public void Too_many_identical_lines_are_not_reported_as_known() => OneThread.Run(async () =>
    {
        var limit = TimeSpan.FromSeconds(30);
        await using var t = App();
        var text = string.Concat(Enumerable.Repeat("2021-05-01 12:00:01 <ann> again\n", 1001));
        var found = await t.App.LookAtLogAsync(Log("Example #cats.txt", text)).WaitAsync(limit, TestContext.Current.CancellationToken);
        var first = await t.App.ImportLogAsync(found).WaitAsync(limit, TestContext.Current.CancellationToken);
        Assert.Equal((1000, 0), (first.Added, first.Known));
        Assert.Contains("1 line", first.Problem, StringComparison.Ordinal);
        var again = await t.App.ImportLogAsync(found).WaitAsync(limit, TestContext.Current.CancellationToken);
        Assert.Equal((0, 1000), (again.Added, again.Known));
        Assert.Equal(first.Problem, again.Problem);
    });

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(20_001)]
    public void The_first_lines_of_a_log_do_not_take_the_place_of_later_ones(int count) => OneThread.Run(async () =>
    {
        var limit = TimeSpan.FromSeconds(60);
        await using var t = App();
        var text = count switch
        {
            2 => "2021-05-01 12:00:01 <ann> again\n2021-05-01 12:00 <ann> again\n",
            3 => "2021-11-07 01:30 <ann> again\n2021-11-07 01:50 <bob> hi\n2021-11-07 01:30 <ann> again\n",
            _ => string.Concat(Enumerable.Repeat("2021-05-01 12:00 <ann> again\n", count)),
        };
        var found = await t.App.LookAtLogAsync(Log("Example #cats.txt", text)).WaitAsync(limit, TestContext.Current.CancellationToken);
        Assert.Equal(new LogImported(count, 0), await t.App.ImportLogAsync(found).WaitAsync(limit, TestContext.Current.CancellationToken));
        Assert.Equal(new LogImported(0, count), await t.App.ImportLogAsync(found).WaitAsync(limit, TestContext.Current.CancellationToken));
        Assert.Equal(count, (await Kept(t).WaitAsync(limit, TestContext.Current.CancellationToken)).Count);
    });

    [Fact]
    public void An_export_of_our_own_adds_nothing() => OneThread.Run(async () =>
    {
        await using var t = App();
        await t.App.History.ReadyAsync();
        var id = t.App.Networks[0].Config.Id;
        var start = TypedTime.First(new DateTime(2021, 5, 1, 12, 0, 30), TimeZoneInfo.Local);
        StoredLine[] all =
        [
            new(start, LineKind.Message, "ann", "one\u0003", "a"), new(start, LineKind.Message, "ann", "for ops", OnlyFor: "@"), new(start, LineKind.Action, "bob", "waves "),
            new(start, LineKind.Notice, "", "from the server"), new(start, LineKind.Message, "ann k", "hi", RelayedBy: "bridge"), new(start, LineKind.Message, "ann", ""),
            new(start, LineKind.Traffic, "", "carl (c@example.org) joined", Level: Levels.Joins), new(start.AddSeconds(1), LineKind.Channel, "", "ann set the topic to: cats", Level: Levels.Topics),
            new(start.AddSeconds(2), LineKind.Message, "ann", "a secret", "b"), new(start.AddSeconds(3), LineKind.Channel, "", "ann set mode +b *!*@example.org", Level: Levels.Modes),
        ];
        foreach (var line in all)
        {
            t.App.History.Add(id, "#cats", line);
        }

        // Every time that is offered, other than none.
        foreach (var (time, isUtc) in ExportChoice.Times.Where(c => c.Length > 0).SelectMany(c => new[] { (c, false), (c, true) }))
        {
            var path = Path.Combine(_folder, "times.txt");
            var choice = new ExportChoice { Time = time, IsUtc = isUtc, HasHeader = true, MarksDays = true, KeepsFormatting = isUtc };
            Assert.Null((await t.App.ExportAsync(id, "#cats", path, choice)).Problem);
            Assert.True(await Type(t, $"/import_log -yes -network Example -buffer #cats -year 2021 {path}"));
            Assert.True(Last(t) == "0 lines added to the history of #cats on Example, 10 lines were there already", $"{time} {isUtc}: {Last(t)}");
            File.Delete(path);
        }

        foreach (var hides in new[] { false, true })
        {
            var path = Path.Combine(_folder, $"Example #cats {hides}.txt");
            await t.App.ExportAsync(id, "#cats", path, new ExportChoice { HidesAddresses = hides });
            t.App.History.Delete(id, "#cats", "b");
            Assert.True(await Type(t, $"/import_log -yes -network Example -buffer #cats {path}"));

            // What was deleted is only in the first one.
            Assert.Equal($"0 lines added to the history of #cats on Example, {(hides ? 9 : 10)} lines were there already", Last(t));
        }

        Assert.DoesNotContain(await Kept(t), l => l.Text == "a secret");
    });

    [Theory]
    [InlineData("logs/Example/#cats.log", "Example", "#cats")]
    [InlineData("logs/Example/#cats/2020-12-24.log", "Example", "#cats")]
    [InlineData("logs/example/#cats_20201224.log", "Example", "#cats")]
    [InlineData("logs/Other net/ann.txt", "Other net", "ann")]
    [InlineData("logs/Example #cats (2).txt", "Example", "#cats")]
    [InlineData("logs/Example #cats 2.txt", "Example", "#cats")]
    [InlineData("logs/#cats.Example.log", "Example", "#cats")]
    [InlineData("logs/Other net/Other net_#cats_20201224.log", "Other net", "#cats")]
    [InlineData("logs/#cats.log", null, "#cats")]
    [InlineData("logs/old.txt", null, "")]
    [InlineData("logs/Example/2020-12-24.log", "Example", "")]
    public void The_name_of_a_log_says_where_it_belongs(string name, string? network, string buffer) => OneThread.Run(async () =>
    {
        await using var t = App();
        var place = t.App.PlaceOfLog(Path.Combine(_folder, name), new LogChoice());
        Assert.Equal((network, buffer), (place.Network?.Title, place.Buffer));
        var chosen = t.App.PlaceOfLog(Path.Combine(_folder, name), new LogChoice(t.App.Networks[1], "#dogs"));
        Assert.Equal(("Other net", "#dogs"), (chosen.Network?.Title, chosen.Buffer));
    });

    [Fact]
    public void What_is_missing_is_asked_for() => OneThread.Run(async () =>
    {
        await using var t = App();
        await t.App.History.ReadyAsync();
        async Task Fails(string typed, string wanted)
        {
            Assert.False(await Type(t, typed));
            Assert.Contains(wanted, Last(t), StringComparison.Ordinal);
        }

        var old = Log("old.txt", "Dec 24 12:00:00 <ann> one\nJan 02 12:00:00 <ann> two\n");
        await Fails($"/import_log {old}", "To import old.txt, add -network with the network it is from, and -buffer with the channel or nick it is from, and -year with the year of its first line");
        await Fails($"/import_log -yes -network Example -buffer #cats {old}", "To import old.txt, add -year");
        Assert.True(await Type(t, $"/import_log -network Example -buffer #cats -year 2019 {old} -yes"));
        Assert.Equal(["2019-12-24 12:00:00", "2020-01-02 12:00:00"], (await Kept(t)).Select(When));

        await Fails("/import_log", "/import_log [-network NAME]");
        await Fails("/import_log -nonsense x", "/import_log [-network NAME]");
        await Fails($"/import_log -network Nowhere {old}", "There is no network Nowhere");
        await Fails($"/import_log -year 3000 {old}", "3000 isn't a year");
        await Fails($"/import_log -year x {old}", "x isn't a year");
        await Fails($"/import_log -network Example -buffer \"a b\" {old}", "a b can't be the name");
        await Fails($"/import_log {Path.Combine(_folder, "none.txt")}", "none.txt");
        await Fails($"/import_log {Log("Example #cats.txt", "")}", "Example #cats.txt is empty");
        await Fails($"/import_log {Log("letter.txt", "Dear ann,\nthis is no log.\n")}", "letter.txt has no lines of a chat with their times");
        await Fails($"/import_log -network Example -buffer #cats {Log("times.txt", "12:00 <ann> hi\n")}", "nothing says which day");
        await Fails("/import_log -stop", "No log is being imported");
        Assert.Equal(2, (await Kept(t)).Count);

        // A day in the name helps.
        Assert.True(await Type(t, $"/import_log -yes -network Example -buffer #dogs {Log("2020-12-24.txt", "12:00 <ann> hi\n")}"));
        Assert.Equal("2020-12-24 12:00:00", When(Assert.Single(await Kept(t, "#dogs"))));
    });

    [Fact]
    public void One_buffer_at_a_time_comes_out_of_a_shared_log() => OneThread.Run(async () =>
    {
        await using var t = App();
        await t.App.History.ReadyAsync();
        var path = Log("all.log", "2020-12-24 12:00:00 Example/#cats <ann> one\n2020-12-24 12:00:01 Example/#dogs <ann> two\n2020-12-24 12:00:02 Example/#cats <ann> three\n");
        Assert.False(await Type(t, $"/import_log {path}"));
        Assert.EndsWith("add -buffer with one of #cats, #dogs", Last(t), StringComparison.Ordinal);
        Assert.True(await Type(t, $"/import_log -buffer #cats -yes {path}"));
        Assert.Equal("2 lines added to the history of #cats on Example", Last(t));
        Assert.False(await Type(t, $"/import_log -buffer #birds -yes {path}"));
        Assert.Equal("There is nothing from #birds in all.log", Last(t));
        Assert.Empty(await Kept(t, "#dogs"));
    });

    [Fact]
    public void Old_encodings_and_huge_lines_are_read() => OneThread.Run(async () =>
    {
        await using var t = App();
        await t.App.History.ReadyAsync();
        var path = Log("Example #cats.txt", $"2020-12-24 12:00:00 <ann> grüße\n2020-12-24 12:00:01 <ann> {new string('x', 600_000)}\n2020-12-24 12:00:02 <ann> schön\n", Encoding.Latin1);
        Assert.True(await Type(t, $"/import_log -yes {path}"));
        Assert.Equal(["grüße", "schön"], (await Kept(t)).Select(l => l.Text));
    });

    [Fact]
    public void Imported_lines_are_not_unread_and_show_in_an_open_buffer() => OneThread.Run(async () =>
    {
        await using var t = App();
        await t.App.History.ReadyAsync();
        var network = t.App.Networks[0];
        var before = new DateTimeOffset(2021, 5, 1, 12, 0, 0, TimeSpan.Zero);
        t.App.History.Add(network.Config.Id, "#cats", new(before, LineKind.Message, "ann", "there before"));
        var here = network.OpenLeft("#cats");
        await here.Loading;
        var path = Log("Example #cats.txt", "2020-12-24 12:00:00 <ann> me: old\n2022-12-24 12:00:00 <ann> me: newer\n2022-12-24 12:00:01 *** bob has joined #cats\n");
        Assert.True(await Type(t, $"/import_log -yes {path}"));
        Assert.Equal(["me: old", "there before", "me: newer", "bob has joined #cats"], here.Lines.Where(l => !l.IsSeparator).Select(l => l.Text));
        Assert.Equal(0, here.Unread);
        Assert.False(t.App.IsImportingLog);

        // A bouncer is asked for what came after the newest that was really seen.
        Assert.Equal(before, await t.App.History.NewestAsync(network.Config.Id));
        Assert.Equal(2022, (await t.App.History.NewestAsync(network.Config.Id, hasImported: true))!.Value.Year);
        Assert.Equal(Levels.Joins, here.Lines[^1].Level);
    });

    [Fact]
    public void What_is_too_old_to_be_kept_is_told() => OneThread.Run(async () =>
    {
        await using var t = App();
        await t.App.History.ReadyAsync();
        var path = Log("Example #cats.txt", "2020-12-24 12:00:00 <ann> old\n2020-12-24 12:00:01 *** bob has joined #cats\n");
        t.App.Preferences.HistoryDays = 30;
        Assert.True(await Type(t, $"/import_log {path}"));
        Assert.Contains("2 lines are older than what is kept, and would soon be deleted again. /set history_days 0 keeps everything.", Last(t), StringComparison.Ordinal);
        (t.App.Preferences.HistoryDays, t.App.Preferences.EventDays, t.App.Preferences.HistoryMegabytes) = (0, 30, 50);
        Assert.True(await Type(t, $"/import_log {path}"));
        Assert.Contains("1 line is older than what is kept, and would soon be deleted again. /set event_days 0 keeps everything. The history can take 50 MB", Last(t), StringComparison.Ordinal);
        t.App.Preferences.KeepsEvents = false;
        Assert.True(await Type(t, $"/import_log -yes {path}"));
        Assert.Equal("old", Assert.Single(await Kept(t)).Text);
    });

    [Fact]
    public void A_long_log_goes_in_pieces_and_can_be_stopped() => OneThread.Run(async () =>
    {
        await using var t = App();
        await t.App.History.ReadyAsync();
        var start = new DateTime(2020, 1, 1, 12, 0, 0);
        var path = Log("Example #cats.txt", string.Concat(Enumerable.Range(0, 30_000).Select(i => $"{start.AddSeconds(i / 3 * 7):yyyy-MM-dd HH:mm:ss} <ann> line {i}\n")));
        var found = await t.App.LookAtLogAsync(path);
        Assert.Equal((30_000, true), (found.Lines, found.CanBeImported));

        using var stop = new CancellationTokenSource();
        var said = new List<int>();
        var stopped = await t.App.ImportLogAsync(found, new Direct(p =>
        {
            said.Add(p);
            if (p >= 30)
            {
                stop.Cancel();
            }
        }), stop.Token);
        Assert.True(stopped.IsStopped);
        Assert.Null(stopped.Problem);
        Assert.InRange(stopped.Added, 1, 29_999);
        Assert.Equal(stopped.Added, (await Kept(t)).Count);

        said.Clear();
        var rest = t.App.ImportLogAsync(found, new Direct(said.Add), CancellationToken.None);
        Assert.True(t.App.IsImportingLog);
        Assert.Equal("Another log is being imported", (await t.App.ImportLogAsync(found)).Problem);
        Assert.Equal(new LogImported(30_000 - stopped.Added, stopped.Added), await rest);
        Assert.Equal(said.Order(), said);
        Assert.Equal(100, said[^1]);
        Assert.Equal(Enumerable.Range(0, 30_000).Select(i => $"line {i}"), (await Kept(t)).Select(l => l.Text));

        // From the command too.
        var typed = Type(t, $"/import_log -yes -buffer #dogs {path}");
        Assert.True(await Type(t, "/import_log -stop"));
        await typed;
        Assert.Contains("Stopped", Last(t), StringComparison.Ordinal);
    });

    [Fact]
    public void A_file_that_is_no_log_is_given_up_early() => OneThread.Run(async () =>
    {
        await using var t = App();
        var path = Log("big.txt", string.Concat(Enumerable.Repeat("just words\n", 200_000)));
        var said = new List<int>();
        var found = await t.App.LookAtLogAsync(path, progress: new Direct(said.Add));
        Assert.Equal("big.txt has no lines of a chat with their times", found.Problem);
        Assert.InRange(said.LastOrDefault(), 0, 50);
    });

    [Fact]
    public void What_is_typed_is_completed() => OneThread.Run(async () =>
    {
        await using var t = App();
        t.App.Networks[0].OpenLeft("#cats");
        Log("my logs/old.txt", "");
        string? Complete(string text)
        {
            var completion = Completion.Start(t.Network.Server, text, text.Length);
            completion?.Move(1);
            return completion?.Text;
        }

        Assert.Equal("/import_log -buffer ", Complete("/import_log -b"));
        Assert.Equal("/import_log -network \"Other net\" ", Complete("/import_log -network \"O"));
        Assert.Equal("/import_log -buffer #cats ", Complete("/import_log -buffer #c"));
        Assert.Equal($"/import_log -year 2020 {Path.Combine(_folder, "my logs", "old.txt")}", Complete($"/import_log -year 2020 {Path.Combine(_folder, "my logs", "ol")}")?.TrimEnd());
        await Task.CompletedTask;
    });

    /// <summary>Reports at once, where the reading is done.</summary>
    private sealed class Direct(Action<int> report) : IProgress<int>
    {
        public void Report(int value) => report(value);
    }
}
