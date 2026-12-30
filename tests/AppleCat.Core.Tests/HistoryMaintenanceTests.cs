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
