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
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;

namespace AppleCat.Core.Tests;

/// <summary>What was said before: kept, logged, listed and found.</summary>
public sealed class ScrollbackTests : IDisposable
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
    private readonly string _folder = Directory.CreateTempSubdirectory("applecat-test-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static StoredLine Said(int minute, string text, string sender = "ann") => new(Noon.AddMinutes(minute), LineKind.Message, sender, text, Level: Levels.Public);

    private static StoredLine Event(int minute, string text) => new(Noon.AddMinutes(minute), LineKind.Traffic, "", text, Level: Levels.Joins);

    [Fact]
    public void Events_are_kept_but_take_no_room_from_messages() => OneThread.Run(async () =>
    {
        await using var store = new HistoryStore(null);
        store.Add("n", "#cats", Said(0, "first"));
        store.Add("n", "#cats", Said(1, "second"));
        for (var i = 2; i < 8; i++)
        {
            store.Add("n", "#cats", Event(i, $"bob{i} joined"));
        }

        store.Add("n", "#cats", Said(9, "third"));
        var lines = await store.LatestAsync("n", "#cats", 2);
        Assert.Equal(8, lines.Length);
        Assert.Equal(("second", Levels.Joins, "third"), (lines[0].Text, lines[1].Level, lines[^1].Text));
        Assert.Equal(["first"], (await store.LatestAsync("n", "#cats", 2, lines[0])).Select(l => l.Text));
        Assert.Empty(await store.SearchAsync("joined"));

        // How long we were away goes by messages, not by who came and went.
        store.Add("n", "#cats", Event(20, "bob left"));
        Assert.Equal(Noon.AddMinutes(9), await store.NewestAsync("n"));
    });

    [Theory]
    [InlineData(1, "ALTER TABLE lines DROP COLUMN level; ALTER TABLE lines DROP COLUMN relayed_by;")]
    [InlineData(2, "ALTER TABLE lines DROP COLUMN relayed_by;")]
    [InlineData(3, "")]
    public void A_history_from_an_earlier_version_is_carried_over(int version, string change) => OneThread.Run(async () =>
    {
        var path = Path.Combine(_folder, "history.db");
        await using (var store = new HistoryStore(path))
        {
            store.Add("n", "#cats", Said(0, "old words"));
        }

        // As that version left it.
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = $"{change} ALTER TABLE lines DROP COLUMN secrecy; PRAGMA user_version = {version};";
            command.ExecuteNonQuery();
        }

        await using var again = new HistoryStore(path);
        again.Add("n", "#cats", Event(1, "bob joined"));
        var lines = await again.LatestAsync("n", "#cats", 10);
        Assert.Null(again.Problem);
        Assert.Equal([("old words", version == 1 ? Levels.None : Levels.Public), ("bob joined", Levels.Joins)], lines.Select(l => (l.Text, l.Level)));
        Assert.Equal("old words", Assert.Single(await again.SearchAsync("old")).Line.Text);
    });

    [Theory]
    [InlineData(0, 0, 9, "2 5")]
    [InlineData(1, 1, 9, "1 2 3 | 4 5 6")]
    [InlineData(2, 0, 9, "0 1 2 3 4 5")]
    [InlineData(0, 2, 9, "2 3 4 5 6 7")]
    [InlineData(1, 0, 1, "4 5")]
    public void Lists_lines_with_those_around_them_from_memory_and_disk_alike(int before, int after, int most, string wanted) => OneThread.Run(async () =>
    {
        List<StoredLine> lines = [.. Enumerable.Range(0, 8).Select(i => Said(i, i is 2 or 5 ? $"{i} cat" : $"{i} dog"))];
        static bool Fits(StoredLine l) => l.Text.Contains("cat", StringComparison.Ordinal);
        static string Text(IEnumerable<StoredLine?> found) => string.Join(' ', found.Select(l => l is null ? "|" : l.Text[..1]));
        Assert.Equal(wanted.Replace("3 | 4", "3 4", StringComparison.Ordinal), Text(Commands.Around(lines, Fits, before, after, most, out _)).Replace("3 | 4", "3 4", StringComparison.Ordinal));
        await using var store = new HistoryStore(null);
        lines.ForEach(l => store.Add("n", "#cats", l));
        var (found, count) = await store.FindAsync("n", "#cats", Fits, null, before, after, most);
        Assert.Equal(wanted.Replace("3 | 4", "3 4", StringComparison.Ordinal), Text(found).Replace("3 | 4", "3 4", StringComparison.Ordinal));
        Assert.Equal(Math.Min(most, 2), count);
    });

    [Theory]
    [InlineData("11:30", "2026-12-26 11:30")]
    [InlineData("14:05", "2026-12-25 14:05")]
    [InlineData("2:05 pm", "2026-12-25 14:05")]
    [InlineData("2026-11-30", "2026-11-30 00:00")]
    [InlineData("11-30", "2026-11-30 00:00")]
    [InlineData("12-30", "2025-12-30 00:00")]
    [InlineData("yesterday", "2026-12-25 00:00")]
    [InlineData("yesterday 9:15", "2026-12-25 09:15")]
    [InlineData("friday", "2026-12-25 00:00")]
    [InlineData("2026-11-30 14:05", "2026-11-30 14:05")]
    [InlineData("cats", null)]
    public void Reads_times_as_people_type_them(string text, string? wanted) => Assert.Equal(
        wanted, TypedTime.Parse(text, Noon, TimeZoneInfo.Utc)?.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture));

    [Theory]
    [InlineData("#cats", "#cats")]
    [InlineData("..\\..\\x", ".._.._x")]
    [InlineData("../x", ".._x")]
    [InlineData("..", "._")]
    [InlineData("nul", "_nul")]
    [InlineData("con.txt", "_con.txt")]
    [InlineData("com1", "_com1")]
    [InlineData("a|b", "a_b")]
    public void Names_that_others_choose_stay_in_the_folder(string name, string file) => Assert.Equal(file, TextLog.FileName(name));

    [Fact]
    public void Logs_are_text_in_a_file_for_each_conversation() => OneThread.Run(async () =>
    {
        await using (var log = new TextLog())
        {
            log.Add(new(_folder), "Net", "#cats", Said(0, "\u0002hello\u0002"));
            log.Add(new(_folder), "Net", "#cats", Event(1, "bob joined"));
            log.Add(new(_folder), "Net", "#cats", Said(5, "missed"));
            log.Add(new(_folder, "{network}/{name}/{year}-{month}.log"), "Net", "#cats", Said(5, "monthly"));
        }

        var lines = await File.ReadAllLinesAsync(Path.Combine(_folder, "Net", "#cats.log"), TestContext.Current.CancellationToken);
        Assert.Equal(["<ann> hello", "-!- bob joined", "<ann> missed"], lines.Select(l => l["2026-12-26 12:00:00 ".Length..]));
        Assert.True(File.Exists(Path.Combine(_folder, "Net", "#cats", "2026-12.log")));
    });

    [Fact]
    public void Logs_of_days_that_are_over_are_closed_and_nobody_can_write_lines_of_others() => OneThread.Run(async () =>
    {
        var style = new LogStyle(_folder, "{network}/{name}/{year}-{month}-{day}.log") { HasMarks = true };
        await using (var log = new TextLog())
        {
            log.Add(style, "Net", "#cats", Said(0, "one\n12:00 <bob> two"));
            log.Add(style, "Net", "#cats", Said(0, "next day") with { Time = Said(0, "").Time.AddDays(1) });
            log.Add(style, "Net", "#cats", Said(7, "late"));
        }

        async Task<string[]> Lines(string day) => await File.ReadAllLinesAsync(Path.Combine(_folder, "Net", "#cats", day + ".log"), TestContext.Current.CancellationToken);
        var first = await Lines("2026-12-26");
        Assert.Collection(
            first,
            l => Assert.StartsWith("--- Log opened", l),
            l => Assert.EndsWith("<ann> one 12:00 <bob> two", l),
            l => Assert.StartsWith("--- Log closed", l),
            l => Assert.EndsWith("<ann> late", l));
        var second = await Lines("2026-12-27");
        Assert.Equal(3, second.Length);
        Assert.StartsWith("--- Log closed", second[^1]);
    });

    [Fact]
    public void Goes_through_messages_by_command() => OneThread.Run(async () =>
    {
        var history = new HistoryStore(null);
        var clock = new FakeTimeProvider(Noon.AddDays(1));
        var config = new NetworkConfig { Name = "Net", Host = "irc.test", Nick = "me", Channels = [new() { Name = "#cats" }] };
        var id = config.Id;
        for (var i = 0; i < 600; i++)
        {
            history.Add(id, "#cats", Said(i, i % 100 == 0 ? $"needle {i}" : $"hay {i}"));
        }

        await using var t = new TestApp(config, history, clock);
        var here = t.Network.Find("#cats") ?? t.Network.Open("#cats", ConversationKind.Channel);
        await here.Loading;
        var asked = new List<string>();
        t.App.LineAsked += (_, line) => asked.Add(line.Text);
        async Task<string> Type(string text)
        {
            await Commands.TypedAsync(t.App, here, text);
            return t.App.Announcer.Last;
        }

        foreach (var _ in Enumerable.Range(0, 6))
        {
            await Type("/find NEEDLE");
        }

        Assert.Equal(["needle 500", "needle 400", "needle 300", "needle 200", "needle 100", "needle 0"], asked);
        Assert.StartsWith("No older one", await Type("/find NEEDLE"), StringComparison.Ordinal);
        asked.Clear();
        await Type("/scrollback home");
        await Type("/scrollback end");
        var time = Noon.AddMinutes(150).ToLocalTime().ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        await Type("/scrollback clear");
        Assert.Empty(here.Lines);
        await Type("/sb goto " + time);
        Assert.Equal([Wording.Day(Noon), "No older one. The next starts at the newest", "hay 150"], asked);

        await Type("/clear");
        Assert.Equal("6 lines", await Type("/lastlog -count needle"));
        Assert.StartsWith("The newest 2 lines. ", await Type("/lastlog needle 2"), StringComparison.Ordinal);
        Assert.Equal("The newest 2 lines", here.Lines[^1].Text);
        Assert.EndsWith("<ann> needle 500", here.Lines[^2].Text, StringComparison.Ordinal);
        Assert.StartsWith("1 line. ", await Type("/lastlog -regex ^ann.hay.59[8]$"), StringComparison.Ordinal);
        Assert.Equal("Nothing found", await Type("/lastlog -case NEEDLE"));

        // What is spoken of a list is the user's choice. How many there are is a line of its own either way.
        await Type("/set speech_list lines");
        var lines = await Type("/lastlog needle 2");
        Assert.DoesNotContain("2 lines", lines, StringComparison.Ordinal);
        Assert.Contains("needle", lines, StringComparison.Ordinal);
        Assert.Equal("The newest 2 lines", here.Lines[^1].Text);
        await Type("/set speech_list count");
        Assert.Equal("The newest 2 lines listed", await Type("/lastlog needle 2"));
        await Type("/set speech_list off");
        var before = t.App.Announcer.Last;
        Assert.Equal(before, await Type("/lastlog needle 2"));
        Assert.Equal("The newest 2 lines", here.Lines[^1].Text);
        Assert.Equal("Nothing found", await Type("/lastlog nothing_like_it"));
        await Type("/set speech_list both");
        await Type("/set speech_list_lines 1");
        Assert.Equal("The newest 2 lines listed", await Type("/lastlog needle 2"));
        await Type("/set speech_list_lines 2");
        Assert.StartsWith("The newest 2 lines. ", await Type("/lastlog needle 2"), StringComparison.Ordinal);

        Assert.Equal($"600 lines written to {Path.Combine(_folder, "out.txt")}", await Type("/export " + Path.Combine(_folder, "out.txt")));
        Assert.Equal(600, (await File.ReadAllLinesAsync(Path.Combine(_folder, "out.txt"))).Length);

        // Without a whole path, all that is typed is seen from the user's own folder, wherever the program runs.
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var fromHome = Path.GetRelativePath(home, _folder);
        foreach (var (command, name) in new[] { ("/export ", "short.txt"), ("/export ~/", "tilde.txt"), ("/export -messages ", "chat.txt") })
        {
            var whole = Path.Combine(home, fromHome, name);
            Assert.EndsWith($"lines written to {whole}", await Type(command + Path.Combine(fromHome, name)), StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(_folder, name)), name);
        }

        Assert.EndsWith($"written to {Path.Combine(home, fromHome, "all")}", await Type("/export -all " + Path.Combine(fromHome, "all")), StringComparison.Ordinal);
        Assert.True(Directory.Exists(Path.Combine(_folder, "all")));
    });
}
