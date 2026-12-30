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
using System.IO.Compression;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace AppleCat.Core.Tests;

public sealed class ExportTests : IDisposable
{
    private static readonly DateTimeOffset Noon = new(new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Local));

    private readonly string _folder = Directory.CreateTempSubdirectory("applecat-tests-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string In(string name) => Path.Combine(_folder, name);

    private static StoredLine Said(string who, string text, DateTimeOffset? at = null, LineKind kind = LineKind.Message) =>
        new(at ?? Noon, kind, who, text, Level: Levels.Public);

    private static StoredLine Event(string text, Levels level, DateTimeOffset? at = null) => new(at ?? Noon, LineKind.Traffic, "", text, Level: level);

    private static TestApp With(params StoredLine[] lines)
    {
        var t = new TestApp(new NetworkConfig { Name = "Net", Host = "irc.example", Nick = "me", Channels = [new ChannelConfig { Name = "#cats" }] });
        foreach (var line in lines)
        {
            t.App.History.Add(t.Network.Config.Id, "#cats", line);
        }

        return t;
    }

    private static async Task<SavedConversation> Only(TestApp t) => Assert.Single(await t.App.KeptAsync());

    private async Task<string> Text(TestApp t, ExportChoice choice)
    {
        var path = In(Guid.NewGuid().ToString("N"));
        var result = await t.App.ExportAsync([await Only(t)], path, choice);
        Assert.Null(result.Problem);
        return (await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken)).ReplaceLineEndings("\n");
    }

    [Theory]
    [InlineData("bob[away]", ConversationKind.Chat)]
    [InlineData("#c[1]", ConversationKind.Channel)]
    public void A_closed_buffer_keeps_its_spelling_in_the_list_and_the_file_name(string name, ConversationKind kind) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var where = t.Network.Open(name, kind);
        where.Remember();
        t.App.History.Add(t.Network.Config.Id, t.Network.HistoryKey(name), Said("ann", "hello"));
        await t.Network.CloseAsync(where);
        Assert.Null(t.Network.Find(name));
        var saved = await Only(t);
        Assert.StartsWith(name + " on Net", t.App.Describe(saved), StringComparison.Ordinal);
        Assert.Equal("Net " + name + ".txt", Path.GetFileName(t.App.ExportPath([saved], new())));
    });

    [Fact]
    public void Kinds_and_days_decide_what_is_written() => OneThread.Run(async () =>
    {
        await using var t = With(Said("ann", "early", Noon.AddDays(-1)), Said("ann", "waves", kind: LineKind.Action), Event("bob joined", Levels.Joins), Event("bob quit", Levels.Quits),
            Event("bob changed the topic: hi", Levels.Topics), Said("ann", "late", Noon.AddDays(1)));
        var none = new ExportChoice { Time = "" };

        Assert.Equal("<ann> early\n<ann> late\n", await Text(t, none with { Kinds = ExportKinds.Messages }));
        Assert.Equal("* ann waves\n-!- bob quit\n", await Text(t, none with { Kinds = ExportKinds.Actions | ExportKinds.Quits }));
        Assert.Equal("-!- bob joined\n-!- bob changed the topic: hi\n", await Text(t, none with { Kinds = ExportKinds.Joins | ExportKinds.Other }));
        Assert.Equal("* ann waves\n", await Text(t, none with { Kinds = ExportKinds.Said, Since = Noon.AddHours(-1), Until = Noon.AddHours(1) }));
    });

    [Fact]
    public void Times_are_written_as_chosen_and_days_are_told_when_they_have_none() => OneThread.Run(async () =>
    {
        await using var t = With(Said("ann", "a"), Said("ann", "b", Noon.AddDays(1)));

        Assert.Equal("--- Day changed Tue Dec 01 2026\n[12:00] <ann> a\n--- Day changed Wed Dec 02 2026\n[12:00] <ann> b\n", await Text(t, new ExportChoice { Time = "[HH:mm]" }));
        Assert.Equal("2026-12-01 12:00:00 <ann> a\n--- Day changed Wed Dec 02 2026\n2026-12-02 12:00:00 <ann> b\n", await Text(t, new ExportChoice { MarksDays = true }));
        Assert.StartsWith($"{Noon.ToUnixTimeSeconds()} <ann> a\n", await Text(t, new ExportChoice { Time = ExportChoice.Unix }), StringComparison.Ordinal);
        Assert.StartsWith(Noon.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss", null) + "+00:00 <ann> a\n", await Text(t, new ExportChoice { Time = ExportChoice.Iso, IsUtc = true }), StringComparison.Ordinal);
        Assert.StartsWith("--- #cats on Net, exported ", await Text(t, new ExportChoice { HasHeader = true }), StringComparison.Ordinal);
        Assert.All(ExportChoice.Times, time => Assert.Null(ExportChoice.WhyNotTime(time)));
        Assert.NotNull(ExportChoice.WhyNotTime("%"));
    });

    [Fact]
    public void An_export_name_and_the_example_day_use_the_ordinary_year() => OneThread.Run(async () =>
    {
        var now = new DateTimeOffset(2026, 12, 28, 15, 0, 0, TimeSpan.Zero);
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(now);
        await using var t = new TestApp(clock: clock);
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("th-TH");
        var choice = new ExportChoice { IsUtc = true };
        Assert.Equal("Export 2026-12-28 15.00", Path.GetFileName(t.App.ExportPath([], choice)));
        Assert.Equal("Type a day such as 2026-12-28.", choice.In(ExportRange.Between, "never", "today", now).Problem);
        Assert.False(await Commands.TypedAsync(t.App, t.Network.Server, $"/export -from never {In("wrong.txt")}"));
        Assert.Contains(t.Listener.Said, s => s.Contains("-from takes a day such as 2026-12-28", StringComparison.Ordinal));
    });

    [Theory]
    [InlineData("9pm", 21)]
    [InlineData("9 pm", 21)]
    [InlineData("12am", 0)]
    [InlineData("21:00", 21)]
    public void An_hour_at_the_end_of_an_export_is_not_a_whole_day(string time, int hour)
    {
        var expected = new DateTimeOffset(2026, 12, 1, hour, 0, 0, TimeSpan.Zero);
        Assert.Equal(expected, ExportChoice.DayOf("2026-12-01 " + time, isEnd: true, isUtc: true, Noon));
    }

    [Fact]
    public void The_file_and_page_name_say_the_network_is_gone() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var id = Guid.NewGuid().ToString("N");
        t.App.History.Add(id, "#cats", Said("ann", "hello"));
        var result = await t.App.ExportAllAsync(id, _folder, new ExportChoice { Format = ExportFormat.Html });
        Assert.Null(result.Problem);
        var path = Assert.Single(Directory.GetFiles(_folder));
        Assert.Contains("a removed network", Path.GetFileName(path), StringComparison.Ordinal);
        var page = await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken);
        Assert.Contains("on a removed network", page, StringComparison.Ordinal);
        Assert.DoesNotContain(id, page, StringComparison.Ordinal);
    });

    [Fact]
    public void A_range_begins_and_ends_with_whole_days()
    {
        var now = new DateTimeOffset(2026, 12, 28, 15, 0, 0, TimeSpan.Zero);
        var utc = new ExportChoice { IsUtc = true };
        (DateTimeOffset?, DateTimeOffset?) Of(ExportRange range, string from = "", string to = "") => utc.In(range, from, to, now) is (var made, null, _) ? (made.Since, made.Until) : throw new InvalidOperationException();
        DateTimeOffset Day(int year, int month, int day) => new(year, month, day, 0, 0, 0, TimeSpan.Zero);

        Assert.Equal((null, null), Of(ExportRange.All));
        Assert.Equal((Day(2026, 12, 28), null), Of(ExportRange.Today));
        Assert.Equal((now.AddDays(-7), null), Of(ExportRange.Week));
        Assert.Equal((Day(2026, 1, 1), null), Of(ExportRange.Year));
        Assert.Equal((Day(2026, 12, 1), Day(2026, 12, 25)), Of(ExportRange.Between, "2026-12-01", "2026-12-24"));
        Assert.Equal((Day(2026, 12, 1), Day(2026, 12, 2)), Of(ExportRange.Between, "2026-12-01", "2026-12-01"));
        Assert.Equal((false, true, true), (utc.In(ExportRange.Between, "x", "2026-12-24", now).IsEnd, utc.In(ExportRange.Between, "2026-12-01", "x", now).IsEnd, utc.In(ExportRange.Between, "2026-12-02", "2026-12-01", now).IsEnd));
        Assert.Equal((Enum.GetValues<ExportRange>().Length, Enum.GetValues<ExportFormat>().Length, Enum.GetValues<ExportFiles>().Length), (ExportTitles.Ranges.Length, ExportTitles.Formats.Length, ExportTitles.Files.Length));
        Assert.All(ExportChoice.Times, t => Assert.NotEqual("", ExportTitles.OfTime(t, now)));
    }

    [Fact]
    public void Nicks_can_be_hidden_everywhere() => OneThread.Run(async () =>
    {
        await using var t = With(Said("bob", "Ann: is carl-paul here?"), Event("ann (a@home.example) joined, account ann1, Ann Smith", Levels.Joins), Said("ann", "bob, no"),
            Event("ann is now anna", Levels.Nicks), Event("dora was kicked by anna: go home by bus", Levels.Kicks), Event("anna gave voice to emil, banned *!*@home.example", Levels.Modes));

        Assert.Equal(
            """
            <nick1> nick2: is carl-paul here?
            -!- nick2 joined
            <nick2> nick1, no
            -!- nick2 is now nick3
            -!- nick4 was kicked by nick3: go home by bus
            -!- nick3 gave voice to nick5, banned [address]

            """.ReplaceLineEndings("\n"), await Text(t, new ExportChoice { Time = "", HidesNicks = true }));

        // The name of a private chat is a nick too.
        t.App.History.Add(t.Network.Config.Id, "zoe", Said("zoe", "hi"));
        var all = await t.App.ExportAsync(await t.App.KeptAsync(), In("out"), new ExportChoice { HidesNicks = true, HasHeader = true });
        Assert.Equal((2, 2, null), (all.Files, all.Buffers, all.Problem));
        Assert.Equal(["Net #cats.txt", "Net nick6.txt"], Directory.GetFiles(In("out")).Select(Path.GetFileName).Order());
        Assert.DoesNotContain("zoe", await File.ReadAllTextAsync(Path.Combine(In("out"), "Net nick6.txt"), TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.DoesNotContain("zoe", t.App.ExportPath([(await t.App.KeptAsync()).Single(s => s.Name == "zoe")], new ExportChoice { HidesNicks = true }), StringComparison.Ordinal);
    });

    [Fact]
    public void A_web_page_runs_nothing_that_someone_wrote() => OneThread.Run(async () =>
    {
        await using var t = With(Said("<b>", "<script>alert(1)</script> https://example.org/?a=1&b=\"x"), Said("ann", "\u0002bold\u0002 \u000304red"), Said("ann", "javascript:alert(1)//example.org"));

        var page = await Text(t, new ExportChoice { Format = ExportFormat.Html, KeepsFormatting = true });
        Assert.DoesNotContain("<script", page, StringComparison.Ordinal);
        Assert.DoesNotContain("href=\"javascript", page, StringComparison.Ordinal);
        Assert.Contains("<b>&lt;b&gt;:</b> &lt;script&gt;", page, StringComparison.Ordinal);
        Assert.Contains("<a href=\"https://example.org/?a=1&amp;b=&quot;x\"", page, StringComparison.Ordinal);
        Assert.Contains("<span style=\"font-weight:bold\">bold</span>", page, StringComparison.Ordinal);
        Assert.Contains("<span style=\"color:#E60000\">red</span>", page, StringComparison.Ordinal);
        Assert.Contains("<h2>Tuesday, 2026-12-01</h2>", page, StringComparison.Ordinal);
        Assert.EndsWith("</html>\n", page, StringComparison.Ordinal);
    });

    [Fact]
    public void The_page_says_its_language_and_shows_reversed_and_hidden_words() => OneThread.Run(async () =>
    {
        await using var t = With(Said("ann", "\u0016backwards\u000F \u000304,04hidden\u000F"));
        var page = await Text(t, new ExportChoice { Format = ExportFormat.Html, KeepsFormatting = true });
        Assert.Contains("<html lang=\"en\">", page, StringComparison.Ordinal);
        Assert.Contains("background:#FFFFFF", page, StringComparison.Ordinal);
        Assert.Contains("color:#FFFFFF;background:#000000\">backwards</span>", page, StringComparison.Ordinal);
        Assert.Contains("title=\"Hidden text\"", page, StringComparison.Ordinal);
    });

    [Fact]
    public void All_message_colors_can_be_read_on_the_exported_page() => OneThread.Run(async () =>
    {
        var range = Enumerable.Range(0, 99);
        await using var t = With([.. range.Select(back => Said("ann", string.Concat(range.Select(front => $"\u0003{front:D2},{back:D2}x\u000F"))))]);
        var page = await Text(t, new ExportChoice { Format = ExportFormat.Html, KeepsFormatting = true });
        var spans = page.Split("style=\"color:#", StringSplitOptions.None).Skip(1).ToList();
        Assert.Equal(99 * 99, spans.Count);
        foreach (var span in spans)
        {
            var front = ChatColors.Parse(span[..6])!.Value;
            var back = ChatColors.Parse(span.Split("background:#", StringSplitOptions.None)[1][..6])!.Value;
            Assert.True(ReadableColors.Contrast(front, back) >= ReadableColors.Enough, $"{front} on {back}");
        }
    });

    [Fact]
    public void Tables_and_data_can_be_read_by_other_programs() => OneThread.Run(async () =>
    {
        await using var t = With(Said("ann", "=1+1, \"two\""), Event("bob quit", Levels.Quits));

        Assert.Equal("time,kind,nick,text\n2026-12-01 12:00:00,message,ann,\"'=1+1, \"\"two\"\"\"\n2026-12-01 12:00:00,quits,,bob quit\n", await Text(t, new ExportChoice { Format = ExportFormat.Csv }));
        var lines = (await Text(t, new ExportChoice { Format = ExportFormat.Json })).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonElement.Parse(l)).ToList();
        Assert.Equal("=1+1, \"two\"", lines[0].GetProperty("text").GetString());
        Assert.Equal(Noon, lines[0].GetProperty("time").GetDateTimeOffset());
        Assert.Equal("quits", lines[1].GetProperty("kind").GetString());
    });

    [Fact]
    public void Each_day_or_month_can_have_a_file() => OneThread.Run(async () =>
    {
        await using var t = With(Said("ann", "a"), Said("ann", "b", Noon.AddDays(1)), Said("ann", "c", Noon.AddMonths(1)));
        var one = await Only(t);

        Assert.Equal(new ExportResult(3, 1, 3, null), await t.App.ExportAsync([one], In("days"), new ExportChoice { Files = ExportFiles.Day }));
        Assert.Equal(["2026-12-01.txt", "2026-12-02.txt", "2027-01-01.txt"], Directory.GetFiles(In("days")).Select(Path.GetFileName).Order());

        // What is there stays, and the others go on.
        File.Delete(Path.Combine(In("days"), "2026-12-02.txt"));
        var again = await t.App.ExportAsync([one], In("days"), new ExportChoice { Files = ExportFiles.Day });
        Assert.Equal((1, 1), (again.Files, again.Lines));
        Assert.StartsWith("There is a file ", again.Problem, StringComparison.Ordinal);

        t.App.History.Add(t.Network.Config.Id, "#dogs", Said("ann", "d"));
        Assert.Equal(new ExportResult(3, 2, 4, null), await t.App.ExportAsync(await t.App.KeptAsync(), In("months"), new ExportChoice { Files = ExportFiles.Month }));
        Assert.True(File.Exists(Path.Combine(In("months"), "Net #cats", "2027-01.txt")));
        Assert.Empty(Directory.GetFiles(_folder, "*.part", SearchOption.AllDirectories));
    });

    [Fact]
    public void A_zip_file_can_have_a_password() => OneThread.Run(async () =>
    {
        await using var t = With(Said("ann", "secret"));
        t.App.History.Add(t.Network.Config.Id, "#dogs", Said("ann", "more"));
        var result = await t.App.ExportAsync(await t.App.KeptAsync(), In("a.zip"), new ExportChoice { Password = "wuff" });

        Assert.Equal(new ExportResult(2, 2, 2, null), result);
        await using var zip = await ZipFile.OpenReadAsync(In("a.zip"), TestContext.Current.CancellationToken);
        Assert.Equal(["Net #cats.txt", "Net #dogs.txt"], zip.Entries.Select(e => e.FullName).Order());
        Assert.All(zip.Entries, e => Assert.Equal((true, ZipEncryptionMethod.Aes256), (e.IsEncrypted, e.EncryptionMethod)));
        using var reader = new StreamReader(zip.GetEntry("Net #cats.txt")!.Open("wuff"));
        Assert.EndsWith("<ann> secret", (await reader.ReadToEndAsync(TestContext.Current.CancellationToken)).TrimEnd(), StringComparison.Ordinal);
        Assert.DoesNotContain("wuff", new ExportChoice { Password = "wuff" }.ToString(), StringComparison.Ordinal);
        t.App.LastExport = new ExportChoice { Password = "wuff", IsUtc = true };
        Assert.Equal(new ExportChoice { IsUtc = true }, t.App.LastExport);
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Another_file_beside_an_export_stays_whole(bool zip, bool fails) => OneThread.Run(async () =>
    {
        await using var t = With(Said("ann", "a"));
        var path = In(zip ? "chat.zip" : "chat.txt");
        if (fails)
        {
            Directory.CreateDirectory(path);
        }

        var other = path + ".part";
        await File.WriteAllTextAsync(other, "keep me", TestContext.Current.CancellationToken);
        var result = await t.App.ExportAsync([await Only(t)], path, new ExportChoice { IsZip = zip });
        Assert.Equal(fails, result.Problem is not null);
        Assert.True(File.Exists(other));
        Assert.Equal("keep me", await File.ReadAllTextAsync(other, TestContext.Current.CancellationToken));
        Assert.Equal(fails ? 1 : 2, Directory.GetFiles(_folder).Length);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_export_reads_all_pages_even_when_the_clock_is_behind(bool hide) => OneThread.Run(async () =>
    {
        await using var t = With();
        var tomorrow = t.App.Clock.GetUtcNow().AddDays(1);
        for (var i = 0; i < 2001; i++)
        {
            t.App.History.Add(t.Network.Config.Id, "#cats", Said("ann", $"line {i}", tomorrow));
        }

        var path = In("tomorrow.txt");
        var result = await t.App.ExportAsync([await Only(t)], path, new ExportChoice { HidesNicks = hide });
        Assert.Null(result.Problem);
        Assert.Equal(2001, result.Lines);
        Assert.Contains("line 2000", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken), StringComparison.Ordinal);
    });

    private sealed class AfterPage(Action change) : IProgress<int>
    {
        private bool _done;

        public void Report(int value)
        {
            if (!_done)
            {
                _done = true;
                change();
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_export_stops_at_the_lines_it_found_at_the_start(bool delete) => OneThread.Run(async () =>
    {
        await using var t = With();
        var network = t.Network.Config.Id;
        var history = t.App.History;
        for (var i = 0; i < 2001; i++)
        {
            history.Add(network, "#cats", Said("ann", $"line {i}", DateTimeOffset.UnixEpoch));
        }

        var path = In("together.txt");
        await File.WriteAllTextAsync(path, "earlier file", TestContext.Current.CancellationToken);
        var progress = new AfterPage(() =>
        {
            if (delete)
            {
                history.Forget(network, "#cats");
            }

            history.Add(network, "#cats", Said("ann", "just arrived", DateTimeOffset.UnixEpoch));
        });
        var result = await t.App.ExportAsync([await Only(t)], path, progress: progress);
        var written = await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken);
        if (delete)
        {
            Assert.NotNull(result.Problem);
            Assert.Equal("earlier file", written);
        }
        else
        {
            Assert.Null(result.Problem);
            Assert.Equal(2001, result.Lines);
            Assert.Contains("line 2000", written, StringComparison.Ordinal);
            Assert.DoesNotContain("just arrived", written, StringComparison.Ordinal);
        }

        Assert.Equal(delete ? 1 : 2002, (await Only(t)).Count);
        var latest = await history.LatestAsync(network, "#cats", 1);
        Assert.Equal("just arrived", latest[^1].Text);
    });

    [Fact]
    public void An_export_counts_and_reads_only_the_times_in_the_chosen_range() => OneThread.Run(async () =>
    {
        await using var t = With(Said("ann", "before"), Said("ann", "wanted", Noon.AddMilliseconds(1)), Said("ann", "outside", Noon.AddMilliseconds(2)));
        var history = t.App.History;
        var network = t.Network.Config.Id;
        var since = Noon.AddTicks(1);
        var until = Noon.AddMilliseconds(2);
        var end = await history.EndAsync(network, "#cats", since, until);
        Assert.Equal(1, end.Count);
        var page = await history.PageAsync(network, "#cats", since, until, end.LastId, null, 10);
        Assert.Equal("wanted", Assert.Single(page).Text);
    });

    [Fact]
    public void A_late_confirmation_cannot_replace_one_exported_line_with_another() => OneThread.Run(async () =>
    {
        await using var t = With();
        var network = t.Network.Config.Id;
        var history = t.App.History;
        StoredLine Mine(int i) => Said("me", $"line {i}") with { IsOwn = true };
        for (var i = 0; i < 2001; i++)
        {
            history.Add(network, "#cats", Mine(i));
        }

        var progress = new AfterPage(() =>
        {
            history.Confirm(network, "#cats", Mine(0), Noon.AddMinutes(1), "a");
            history.Confirm(network, "#cats", Mine(2000), Noon.AddMinutes(-1), "b");
        });
        var path = In("late.txt");
        var result = await t.App.ExportAsync([await Only(t)], path, progress: progress);
        Assert.NotNull(result.Problem);
        Assert.False(File.Exists(path));
    });

    [Theory]
    [InlineData(1, false, false)]
    [InlineData(2001, false, false)]
    [InlineData(2001, true, false)]
    [InlineData(3, false, true)]
    [InlineData(3, true, true)]
    public void An_unreadable_page_does_not_replace_the_last_export(int count, bool zip, bool badText) => OneThread.Run(async () =>
    {
        var path = In("history.db");
        var network = new NetworkConfig { Name = "Net", Host = "irc.example", Nick = "me" };
        await using (var history = new HistoryStore(path))
        {
            for (var i = 0; i < count; i++)
            {
                history.Add(network.Id, "#cats", Said("ann", $"line {i}", DateTimeOffset.UnixEpoch));
            }
        }

        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()))
        {
            db.Open();
            using var change = db.CreateCommand();
            change.CommandText = badText ? "UPDATE lines SET time = 'unreadable' WHERE id = 2"
                : "UPDATE lines SET time = 9223372036854775807 WHERE id = (SELECT MAX(id) FROM lines)";
            Assert.Equal(1, change.ExecuteNonQuery());
        }

        await using var t = new TestApp(network, history: new HistoryStore(path), folder: _folder);
        var previous = In("previous");
        await File.WriteAllTextAsync(previous, "complete", TestContext.Current.CancellationToken);
        var result = await t.App.ExportAsync([new SavedConversation(network.Id, "#cats", count, default, default)], previous, new ExportChoice { IsZip = zip, Until = badText && zip ? Noon : null });
        Assert.NotNull(result.Problem);
        Assert.Contains("#cats", result.Problem, StringComparison.Ordinal);
        Assert.Contains("can't be read", result.Problem, StringComparison.Ordinal);
        Assert.Equal((0, 0), (result.Files, result.Lines));
        Assert.Equal("complete", await File.ReadAllTextAsync(previous, TestContext.Current.CancellationToken));
        Assert.NotNull(t.App.History.Problem);
    });

    [Fact]
    public void A_failed_read_must_not_remove_the_network_or_export_an_empty_list() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(history: new HistoryStore(_folder), folder: _folder);
        await t.App.History.ReadyAsync();
        Assert.NotNull(t.App.History.Problem);
        var network = t.Network;
        var question = await t.App.AskBeforeRemovingAsync(network);
        Assert.False(question.HasHistory);
        Assert.Contains("history can't be read", question.Question, StringComparison.Ordinal);
        Assert.Contains("history can't be read", (await t.App.ExportAllAsync(null, In("all"))).Problem, StringComparison.Ordinal);
        foreach (var yes in new[] { "", "-yes " })
        {
            Assert.False(await Commands.TypedAsync(t.App, network.Server, $"/network remove -history {yes}Net"));
            Assert.Contains(network, t.App.Networks);
            Assert.Contains("history can't be read", network.Server.Lines[^1].Text, StringComparison.Ordinal);
        }
    });

    [Theory]
    [InlineData("/network remove -history Net")]
    [InlineData("/network remove -history -yes Net")]
    [InlineData("/history list")]
    [InlineData("/deletehistory ann -yes")]
    public void History_commands_distinguish_a_failed_read_from_an_empty_history(string command) => OneThread.Run(async () =>
    {
        await using var t = new TestApp(history: new HistoryStore(_folder), folder: _folder);
        var network = t.Network;
        Assert.False(await Commands.TypedAsync(t.App, network.Server, command));
        Assert.Contains(network, t.App.Networks);
        Assert.Contains("history can't be read", network.Server.Lines[^1].Text, StringComparison.Ordinal);
    });

    [Theory]
    [InlineData("/history")]
    [InlineData("/scrollback older")]
    [InlineData("/scrollback home")]
    [InlineData("/scrollback goto 2025-11-30")]
    [InlineData("find")]
    public void Asking_again_after_a_read_problem_still_gets_an_answer(string command) => OneThread.Run(async () =>
    {
        await using var t = new TestApp(history: new HistoryStore(_folder), folder: _folder);
        var chat = t.Network.OpenChat("ann");
        await chat.Loading.WaitAsync(TimeSpan.FromSeconds(10));
        for (var i = 0; i < 2; i++)
        {
            t.Listener.Said.Clear();
            if (command == "find")
            {
                Finding.Start(chat, "unreadable");
                Assert.Contains("Older messages can't be read", await t.App.Finding.AgainAsync(chat), StringComparison.Ordinal);
            }
            else
            {
                Assert.False(await Commands.TypedAsync(t.App, chat, command));
                Assert.Contains("Older messages can't be read", Assert.Single(t.Listener.Said), StringComparison.Ordinal);
            }

            Assert.False(chat.HasAllStored);
        }
    });

    [Fact]
    public void Older_messages_can_be_read_again_after_a_read_error() => OneThread.Run(async () =>
    {
        var path = In("history.db");
        var network = new NetworkConfig { Name = "Net", Host = "irc.example", Nick = "me" };
        await using (var history = new HistoryStore(path))
        {
            history.Add(network.Id, "ann", Said("ann", "earlier"));
        }

        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        db.Open();
        void SetTime(long time)
        {
            using var command = db.CreateCommand();
            command.CommandText = "UPDATE lines SET time = $time";
            command.Parameters.AddWithValue("$time", time);
            Assert.Equal(1, command.ExecuteNonQuery());
        }

        SetTime(long.MinValue);
        await using var t = new TestApp(network, history: new HistoryStore(path), folder: _folder);
        var chat = t.Network.OpenChat("ann");
        await chat.Loading.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.NotNull(t.App.History.Problem);
        Assert.False(chat.HasAllStored);
        await t.Network.LoadBackToAsync(chat, Noon.AddDays(-2)).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(chat.HasAllStored);
        Assert.Single(t.Listener.Said, s => s.Contains("Older messages can't be read", StringComparison.Ordinal));
        SetTime(Noon.ToUnixTimeMilliseconds());
        Assert.Equal(1, await t.Network.LoadStoredAsync(chat));
        Assert.Contains(chat.Lines, l => l.Text == "earlier");
    });

    [Fact]
    public void What_is_stopped_or_fails_leaves_no_half_file() => OneThread.Run(async () =>
    {
        await using var t = With(Said("ann", "a"));
        var one = await Only(t);
        foreach (var choice in new[] { new ExportChoice(), new ExportChoice { IsZip = true } })
        {
            var stopped = await t.App.ExportAsync([one], In("stopped"), choice, stop: new CancellationToken(true));
            Assert.Equal(new ExportResult(0, 0, 0, "Stopped. Nothing was written"), stopped);
        }

        // A folder has the name of the file.
        Directory.CreateDirectory(In("taken"));
        foreach (var choice in new[] { new ExportChoice(), new ExportChoice { IsZip = true } })
        {
            var failed = await t.App.ExportAsync([one], In("taken"), choice);
            Assert.NotNull(failed.Problem);
            Assert.Equal((0, 0), (failed.Files, failed.Lines));
        }

        Assert.Empty(Directory.GetFiles(_folder));
        Assert.Equal(Exporter.NothingKept, (await t.App.ExportAsync([one], In("none"), new ExportChoice { Kinds = ExportKinds.Joins, IsZip = true })).Problem);
        Assert.Empty(Directory.GetFiles(_folder));
    });

    [Fact]
    public void The_command_takes_all_of_that() => OneThread.Run(async () =>
    {
        await using var t = With(Said("ann", "a"), Event("bob joined", Levels.Joins), Said("ann", "b", Noon.AddDays(1)));
        t.App.History.Add("gone", "#lost", Said("ann", "lost"));
        t.App.Current = t.Conversation("#cats");
        Task<bool> Type(string text) => Commands.TypedAsync(t.App, t.App.Current, text);

        Assert.True(await Type($"/export -from 2026-12-01 -to 2026-12-01 -only messages,joins -time HH:mm -utc -format html {In("my page.html")}"));
        var page = await File.ReadAllTextAsync(In("my page.html"), TestContext.Current.CancellationToken);
        Assert.Contains("bob joined", page, StringComparison.Ordinal);
        Assert.DoesNotContain("</b> b</p>", page, StringComparison.Ordinal);

        Assert.True(await Type($"/export -all -network all -files day -nonicks {In("all")}"));
        Assert.True(File.Exists(Path.Combine(In("all"), "a removed network #lost", "2026-12-01.txt")));
        Assert.True(await Type($"/export -closed -network all -zip {In("closed")}"));
        await using (var zip = await ZipFile.OpenReadAsync(In("closed.zip"), TestContext.Current.CancellationToken))
        {
            Assert.Equal("a removed network #lost.txt", Assert.Single(zip.Entries).FullName);
        }

        // Nothing is written when something in it is wrong.
        foreach (var wrong in new[] { "-from never", "-only cats", "-format 1", "-files week", "-days 0", "-time %", "-bogus" })
        {
            Assert.False(await Type($"/export {wrong} {In("wrong.txt")}"));
        }

        Assert.False(File.Exists(In("wrong.txt")));
        Assert.True(Commands.HasSecret("/export -zip -password wuff cats.zip"));
        Assert.True(Commands.HasSecret("/export -pass wuff"));
        Assert.False(Commands.HasSecret("/export -zip cats.zip"));
    });
}
