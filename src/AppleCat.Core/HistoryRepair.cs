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

using Microsoft.Data.Sqlite;

namespace AppleCat.Core;

public sealed partial class HistoryStore
{
    /// <summary>Copies what can be read into a new file, keeping the original beside it.</summary>
    public async Task<(bool Worked, string Answer)> RepairAsync()
    {
        try
        {
            return await AskOrFailAsync(Repair).ConfigureAwait(false);
        }
        catch (HistoryException e)
        {
            return (false, "The history couldn't be repaired: " + e.Message);
        }
    }

    private (bool Worked, string Answer) Repair(SqliteConnection db)
    {
        var path = db.DataSource;
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            return (false, "There is no history file to repair");
        }

        _transaction?.Commit();
        _transaction?.Dispose();
        _transaction = null;
        var beside = $"{path}.{Guid.NewGuid():N}";
        var original = NameForBroken(path);
        try
        {
            var (saved, lost) = CopyReadable(db, beside);
            if (saved == 0 && lost > 0)
            {
                return (false, "None of the messages could be read. The history file stays as it was");
            }

            if (Number(db, "PRAGMA wal_checkpoint(TRUNCATE)") != 0)
            {
                return (false, "The history file is in use. Try again later");
            }

            db.Close();
            try
            {
                if (File.Exists(path + "-wal") || File.Exists(path + "-shm"))
                {
                    return (false, "The history file is in use. Try again later");
                }

                File.Replace(beside, path, original);
            }
            finally
            {
                db.Open();
                Prepare(db);
            }

            _moreToForget = _isForgetting = _isShrinking = false;
            _finishedForgetting?.TrySetResult();
            _finishedForgetting = null;
            Problem = _news = null;
            _toldOfDamage = false;
            return (true, $"Saved {Wording.Count(saved, "line", "lines")}. {Wording.Count(lost, "line", "lines")} couldn't be read. The old file is kept as {Path.GetFileName(original)}");
        }
        finally
        {
            foreach (var suffix in new[] { "-shm", "-wal", "" })
            {
                File.Delete(beside + suffix);
            }
        }
    }

    private static (int Saved, int Lost) CopyReadable(SqliteConnection db, string path)
    {
        var source = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
        using var copy = Open(source, out var failure) ?? throw failure!;
        using var attach = Command(copy, "ATTACH DATABASE $from AS damaged", ("$from", db.DataSource));
        attach.ExecuteNonQuery();

        // A leaf in the table can be lost while the index still has all the numbers.
        // Don't bring back a message that was already marked for deletion.
        var saved = 0;
        var lost = 0;
        var ids = new long[1000];
        try
        {
            CopyFrom("INDEXED BY by_time");
        }
        catch (SqliteException e) when (e.SqliteErrorCode == 11 && saved == 0 && lost == 0)
        {
            // The table itself may be fine when only the index is damaged.
            CopyFrom("NOT INDEXED");
        }

        // Keep bookmarks even when the line they refer to is gone.
        using var bookmarks = Command(copy, """
            INSERT INTO bookmarks SELECT * FROM damaged.bookmarks;
            UPDATE indexed_lines SET last = COALESCE((SELECT MAX(id) FROM lines), 0);
            """);
        bookmarks.ExecuteNonQuery();

        // An outstanding question may still name a deleted row. Never give its number to a new message.
        using var keepNumbers = Command(copy, """
            DELETE FROM main.sqlite_sequence WHERE name IN ('lines', 'bookmarks');
            INSERT INTO main.sqlite_sequence (name, seq)
                SELECT name, seq FROM damaged.sqlite_sequence WHERE name IN ('lines', 'bookmarks');
            """);
        keepNumbers.ExecuteNonQuery();
        if (Number(copy, "PRAGMA main.wal_checkpoint(TRUNCATE)") != 0)
        {
            throw new IOException("The new history file is in use");
        }

        return (saved, lost);

        void CopyFrom(string scan)
        {
            using var numbers = Command(db, $"""
                SELECT id FROM lines {scan} WHERE id NOT IN (SELECT id FROM forgetting) ORDER BY id
                """);
            using var reader = numbers.ExecuteReader();
            while (reader.Read())
            {
                var count = 0;
                do
                {
                    ids[count++] = reader.GetInt64(0);
                }
                while (count < ids.Length && reader.Read());

                Copy(0, count);
            }
        }

        void Copy(int start, int count)
        {
            try
            {
                // Stop on the last expected row. Reading one further can step onto the damaged page.
                using var add = Command(copy, $"""
                    INSERT INTO lines (network, conversation, {Columns}, plain)
                    SELECT network, conversation, {Columns}, for_index(text) FROM damaged.lines NOT INDEXED
                    WHERE id BETWEEN $first AND $last AND id NOT IN (SELECT id FROM damaged.forgetting)
                    ORDER BY id LIMIT $count
                    """, ("$first", ids[start]), ("$last", ids[start + count - 1]), ("$count", count));
                saved += add.ExecuteNonQuery();
            }
            catch (SqliteException e) when (e.SqliteErrorCode == 11)
            {
                if (count == 1)
                {
                    lost++;
                    return;
                }

                var half = count / 2;
                Copy(start, half);
                Copy(start + half, count - half);
            }
        }
    }
}
