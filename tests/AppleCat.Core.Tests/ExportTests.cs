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

using System.IO.Compression;
using System.Text.Json;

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
        Assert.Contains("<span style=\"color:#FF0000\">red</span>", page, StringComparison.Ordinal);
        Assert.Contains("<h2>Tuesday, 2026-12-01</h2>", page, StringComparison.Ordinal);
        Assert.EndsWith("</html>\n", page, StringComparison.Ordinal);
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
        Assert.True(File.Exists(Path.Combine(In("all"), "gone #lost", "2026-12-01.txt")));
        Assert.True(await Type($"/export -closed -network all -zip {In("closed")}"));
        await using (var zip = await ZipFile.OpenReadAsync(In("closed.zip"), TestContext.Current.CancellationToken))
        {
            Assert.Equal("gone #lost.txt", Assert.Single(zip.Entries).FullName);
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
