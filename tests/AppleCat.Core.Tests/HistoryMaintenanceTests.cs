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
            // There is room for one page between each two requests.
            for (var i = 0; i < 5 && history.Problem is null; i++)
            {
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
        for (var i = 0; i < 5; i++)
        {
            await again.ReadyAsync().WaitAsync(limit);
        }

        var found = await again.SearchAsync("hello", limit: 3000).WaitAsync(limit);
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
