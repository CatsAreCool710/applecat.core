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

using System.Diagnostics;
using AppleCat.Core;
using Microsoft.Data.Sqlite;

namespace AppleCat.Core.Tests;

public sealed class HistoryMaintenanceTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("applecat-test-").FullName;
    private string FileName => Path.Combine(_folder, "history.db");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = FileName, Pooling = false }.ToString());
        db.Open();
        return db;
    }

    private static StoredLine Line(int minute, string text, string? id = null) =>
        new(DateTimeOffset.UnixEpoch.AddMinutes(minute), LineKind.Message, "ann", text, id);

    [Fact]
    public void An_older_copy_can_add_lines_and_the_index_continues_after_closing() => OneThread.Run(async () =>
    {
        const string Add = """
            INSERT INTO lines (network, conversation, time, kind, sender, text, is_own, is_mention, only_for, is_deleted)
            SELECT 'n', '#a', number, 0, 'ann', char(3) || '04hello world ' || number, 0, 0, '', 0 FROM numbers;
            """;
        using (var db = Open())
        {
            using var command = db.CreateCommand();
            command.CommandText = """
                PRAGMA user_version = 4;
                CREATE TABLE lines (
                    id INTEGER PRIMARY KEY AUTOINCREMENT, network TEXT NOT NULL, conversation TEXT NOT NULL,
                    time INTEGER NOT NULL, kind INTEGER NOT NULL, sender TEXT NOT NULL, text TEXT NOT NULL,
                    message_id TEXT, reply_to TEXT, is_own INTEGER NOT NULL, is_mention INTEGER NOT NULL,
                    only_for TEXT NOT NULL, is_deleted INTEGER NOT NULL, level INTEGER NOT NULL DEFAULT 0,
                    relayed_by TEXT NOT NULL DEFAULT '', secrecy INTEGER NOT NULL DEFAULT 0);
                CREATE VIRTUAL TABLE words USING fts5 (text, content = 'lines', content_rowid = 'id', tokenize = 'unicode61 remove_diacritics 2');
                CREATE TRIGGER line_added AFTER INSERT ON lines BEGIN
                    INSERT INTO words (rowid, text) VALUES (new.id, new.text);
                END;
                CREATE TABLE indexed_lines (first INTEGER, last INTEGER);
                CREATE TRIGGER interrupt_work BEFORE UPDATE ON lines WHEN old.id > 1000 BEGIN
                    SELECT RAISE(ABORT, 'interrupted');
                END;
                WITH RECURSIVE numbers(number) AS (VALUES(1) UNION ALL SELECT number + 1 FROM numbers WHERE number < 2000)
                """ + " " + Add;
            command.ExecuteNonQuery();
        }

        var limit = TimeSpan.FromSeconds(30);
        // A later part of setup fails. The earlier program must still find its table and trigger together.
        await using (var blocked = new HistoryStore(FileName))
        {
            await blocked.ReadyAsync().WaitAsync(limit);
            Assert.NotNull(blocked.Problem);
            Assert.Null(blocked.Repaired);
        }

        using (var db = Open())
        {
            using var command = db.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM pragma_table_info('lines') WHERE name = 'plain'";
            Assert.Equal(0L, command.ExecuteScalar());
            command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger' AND name = 'line_added'";
            Assert.Equal(1L, command.ExecuteScalar());
            command.CommandText = "DROP TABLE indexed_lines";
            command.ExecuteNonQuery();
        }

        await using (var history = new HistoryStore(FileName))
        {
            Assert.Equal(2000, (await history.SearchAsync("world", limit: 3000).WaitAsync(limit)).Length);
            // Pages come between requests, but several requests can be answered before the next page.
            var began = Stopwatch.GetTimestamp();
            while (history.Problem is null && Stopwatch.GetElapsedTime(began) < limit)
            {
                await Task.Delay(5);
                await history.ReadyAsync().WaitAsync(limit);
            }

            Assert.Contains("interrupted", history.Problem, StringComparison.Ordinal);
            Assert.Equal(1000, (await history.SearchAsync("hello", limit: 3000).WaitAsync(limit)).Length);
        }

        // An earlier version knows nothing of the new column or any of our functions.
        using (var db = Open())
        {
            using var command = db.CreateCommand();
            command.CommandText = "PRAGMA user_version";
            Assert.Equal(4L, command.ExecuteScalar());
            command.CommandText = "DROP TRIGGER interrupt_work; WITH numbers(number) AS (VALUES (2001)) " + Add;
            command.ExecuteNonQuery();
            command.CommandText = "UPDATE lines SET text = '', is_deleted = 1 WHERE id = 1";
            command.ExecuteNonQuery();
        }

        await using var again = new HistoryStore(FileName);
        var start = Stopwatch.GetTimestamp();
        var found = await again.SearchAsync("hello", limit: 3000).WaitAsync(limit);
        while (found.Length < 2000 && again.Problem is null && Stopwatch.GetElapsedTime(start) < limit)
        {
            await Task.Delay(5);
            found = await again.SearchAsync("hello", limit: 3000).WaitAsync(limit);
        }

        Assert.Null(again.Problem);
        Assert.Equal(2000, found.Length);
        Assert.Equal(2001, found[0].Line.Id);
        Assert.Equal(2, found[^1].Line.Id);
        Assert.Equal(2001, await again.ForgetAsync("n", "#a").WaitAsync(limit));
        await again.FinishForgettingAsync().WaitAsync(limit);
        Assert.Null(again.Problem);
        Assert.Empty(await again.SearchAsync("hello").WaitAsync(limit));
    });

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void Removing_a_network_says_whether_its_history_was_deleted(bool fails, bool fromThere) => OneThread.Run(async () =>
    {
        await using var t = new TestApp(history: new HistoryStore(FileName));
        var other = t.App.AddNetwork(new() { Name = "Other", Host = "irc.test", Nick = "me" });
        var history = t.App.History;
        history.Add(other.Config.Id, "#a", Line(1, "hello"));
        var limit = TimeSpan.FromSeconds(10);
        await history.ReadyAsync().WaitAsync(limit);
        if (fails)
        {
            using var db = Open();
            using var command = db.CreateCommand();
            command.CommandText = "CREATE TRIGGER full BEFORE DELETE ON lines BEGIN SELECT RAISE(ABORT, 'full'); END";
            command.ExecuteNonQuery();
        }

        var here = t.Network.Server;
        t.App.Current = fromThere ? other.Server : here;
        var worked = await Commands.TypedAsync(t.App, t.App.Current, "/network remove -history -yes Other").WaitAsync(limit);
        Assert.DoesNotContain(other, t.App.Networks);
        Assert.Same(here, t.App.Current);
        var reply = here.Lines[^1].Text;
        if (fails)
        {
            Assert.StartsWith("Removed Other. Its history couldn't be deleted", reply, StringComparison.Ordinal);
            Assert.Contains("full", reply, StringComparison.Ordinal);
            Assert.Contains("/deletehistory", reply, StringComparison.Ordinal);
            Assert.False(worked);
            Assert.Single(await history.ReadListAsync().WaitAsync(limit));
        }
        else
        {
            Assert.True(worked);
            Assert.Equal("Removed Other and its history", reply);
            Assert.Empty(await history.ReadListAsync().WaitAsync(limit));
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Repair_preserves_numbers_even_when_the_time_index_is_damaged(bool damageIndex) => OneThread.Run(async () =>
    {
        var limit = TimeSpan.FromSeconds(20);
        await using (var store = new HistoryStore(FileName))
        {
            store.Add("n", "#a", Line(1, "keep"));
            store.Add("n", "#b", Line(2, "gone"));
            Assert.Equal(1, await store.ForgetAsync("n", "#b").WaitAsync(limit));
            await store.FinishForgettingAsync().WaitAsync(limit);
        }

        if (damageIndex)
        {
            int page;
            using (var db = Open())
            {
                using var command = db.CreateCommand();
                command.CommandText = "SELECT rootpage FROM sqlite_master WHERE name = 'by_time'";
                page = (int)(long)command.ExecuteScalar()!;
            }

            var bytes = await File.ReadAllBytesAsync(FileName, TestContext.Current.CancellationToken);
            var size = (bytes[16] << 8) | bytes[17];
            Assert.True(page > 1);
            Array.Clear(bytes, (page - 1) * size, size);
            await File.WriteAllBytesAsync(FileName, bytes, TestContext.Current.CancellationToken);
        }

        await using var history = new HistoryStore(FileName);
        if (damageIndex)
        {
            await Assert.ThrowsAsync<HistoryException>(() => history.ReadListAsync().WaitAsync(limit, TestContext.Current.CancellationToken));
        }

        var (worked, answer) = await history.RepairAsync().WaitAsync(limit);
        Assert.True(worked, answer);
        Assert.Equal(1, Assert.Single(await history.ReadListAsync().WaitAsync(limit)).Count);
        Assert.True(await history.StoreAsync("n", "#a", Line(3, "new")).WaitAsync(limit) > 2);
        Assert.Equal(1, await history.ForgetAsync("n", "#a", 2).WaitAsync(limit));
        Assert.Equal("new", Assert.Single(await history.LatestAsync("n", "#a", 10).WaitAsync(limit)).Text);
    });

    [Fact]
    public void Each_unreadable_file_is_kept_under_its_own_name() => OneThread.Run(async () =>
    {
        for (var i = 1; i <= 2; i++)
        {
            var damaged = new string((char)('a' + i), 512);
            await File.WriteAllTextAsync(FileName, damaged, TestContext.Current.CancellationToken);
            await using var history = new HistoryStore(FileName);
            await history.ReadyAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Null(history.Problem);
            var name = i == 1 ? "history.db.broken" : "history.db.broken-2";
            Assert.EndsWith(name, history.Repaired, StringComparison.Ordinal);
            Assert.Equal(damaged, await File.ReadAllTextAsync(Path.Combine(_folder, name), TestContext.Current.CancellationToken));
        }

        Assert.Equal(new string('b', 512), await File.ReadAllTextAsync(FileName + ".broken", TestContext.Current.CancellationToken));
    });

    [Fact]
    public void A_damaged_page_only_costs_the_lines_on_that_page() => OneThread.Run(async () =>
    {
        var config = new NetworkConfig { Name = "Net", Host = "irc.test", Nick = "me" };
        var limit = TimeSpan.FromSeconds(30);
        await using (var store = new HistoryStore(FileName))
        {
            for (var i = 1; i <= 2400; i++)
            {
                store.Add(config.Id, "#a", Line(i, $"a line of words number {i} " + new string('x', 550), $"id{i}"));
            }

            store.AddBookmark(new(0, config.Id, "#a", "#a", Line(1200, "").Time, LineKind.Message, "ann", "kept", "note"));
            Assert.Equal(2400, Assert.Single(await store.ReadListAsync().WaitAsync(limit)).Count);
        }

        var bytes = await File.ReadAllBytesAsync(FileName, TestContext.Current.CancellationToken);
        var size = (bytes[16] << 8) | bytes[17];
        var at = bytes.AsSpan().IndexOf("a line of words number 1200 "u8);
        Assert.InRange(at, size, bytes.Length - size);
        var start = at / size * size;
        Assert.Equal(13, bytes[start]); // A leaf of the table.
        var lost = (bytes[start + 3] << 8) | bytes[start + 4];
        Assert.InRange(lost, 1, 20);
        Array.Clear(bytes, start, size);
        await File.WriteAllBytesAsync(FileName, bytes, TestContext.Current.CancellationToken);

        await using var t = new TestApp(config, new HistoryStore(FileName), folder: _folder);
        var history = t.App.History;
        await Assert.ThrowsAsync<HistoryException>(() => history.PageAsync(config.Id, "#a", null, null, long.MaxValue, null, 2400).WaitAsync(limit, TestContext.Current.CancellationToken));
        var problem = history.TakeProblem();
        Assert.Contains("read", problem, StringComparison.Ordinal);
        Assert.Contains("new messages", problem, StringComparison.Ordinal);
        Assert.Contains("/history repair", problem, StringComparison.Ordinal);
        Assert.Null(history.Repaired);
        await Assert.ThrowsAsync<HistoryException>(() => history.PageAsync(config.Id, "#a", null, null, long.MaxValue, null, 2400).WaitAsync(limit, TestContext.Current.CancellationToken));
        Assert.Null(history.TakeProblem());
        Assert.True(await history.StoreAsync(config.Id, "#a", Line(2401, "later", "new")).WaitAsync(limit) > 2400);
        Assert.Equal("later", Assert.Single(await history.LatestAsync(config.Id, "#a", 1).WaitAsync(limit)).Text);
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/history repair").WaitAsync(limit));
        Assert.True(File.Exists(FileName + ".broken"));
        var answer = t.Network.Server.Lines[^1].Text;
        Assert.Contains(Wording.Count(lost, "line", "lines"), answer, StringComparison.Ordinal);
        var kept = Assert.Single(await history.ReadListAsync().WaitAsync(limit));
        Assert.Equal(2401 - lost, kept.Count);
        Assert.Contains(Wording.Count(kept.Count, "line", "lines"), answer, StringComparison.Ordinal);
        Assert.Equal("note", Assert.Single(await history.BookmarksAsync().WaitAsync(limit)).Note);
        Assert.Equal(kept.Count - 1, (await history.SearchAsync("words", limit: 2500).WaitAsync(limit)).Length);
        var result = await t.App.ExportAsync([kept], Path.Combine(_folder, "kept.txt"), new ExportChoice()).WaitAsync(limit);
        Assert.Null(result.Problem);
        Assert.Equal(kept.Count, result.Lines);
        Assert.Equal(kept.Count, await history.ForgetAsync(config.Id, "#a").WaitAsync(limit));
        await history.FinishForgettingAsync().WaitAsync(limit);
        Assert.Empty(await history.ReadListAsync().WaitAsync(limit));
        Assert.Null(history.Problem);
    });

    [Fact]
    public void The_list_only_counts_lines_still_there_and_uses_the_indexes() => OneThread.Run(async () =>
    {
        await using (var history = new HistoryStore(FileName))
        {
            foreach (var name in new[] { "#a", "#b", "#c" })
            {
                history.Add("n", name, Line(1, "first", "one"));
                history.Add("n", name, Line(2, "second", "two"));
                history.Add("n", name, Line(3, "third", "three"));
            }

            history.Delete("n", "#a", "one");
            history.Delete("n", "#b", "three");
            foreach (var id in new[] { "one", "two", "three" })
            {
                history.Delete("n", "#c", id);
            }

            var list = await history.ReadListAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(["#a", "#b"], list.Select(c => c.Name));
            Assert.Equal((2, Line(2, "").Time, Line(3, "").Time, new HistoryEnd(3, 2)), (list[0].Count, list[0].First, list[0].Last, list[0].End));
            Assert.Equal((2, Line(1, "").Time, Line(2, "").Time, new HistoryEnd(5, 2)), (list[1].Count, list[1].First, list[1].Last, list[1].End));
        }

        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = "CREATE TEMP VIEW kept_lines AS SELECT * FROM lines WHERE id NOT IN (SELECT id FROM forgetting)";
        command.ExecuteNonQuery();
        command.CommandText = "EXPLAIN QUERY PLAN " + HistoryStore.ListQuery;
        using var reader = command.ExecuteReader();
        var plan = new List<string>();
        while (reader.Read())
        {
            plan.Add(reader.GetString(3));
        }

        Assert.Contains(plan, step => step.Contains("COVERING INDEX by_time", StringComparison.Ordinal));
        Assert.Contains(plan, step => step.Contains("INDEX gone", StringComparison.Ordinal));
    });
}
