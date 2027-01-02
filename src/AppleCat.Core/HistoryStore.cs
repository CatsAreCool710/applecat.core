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
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Data.Sqlite;

namespace AppleCat.Core;

/// <summary>Whether a kept message was encrypted, or should have been.</summary>
public enum Secrecy
{
    None,
    Encrypted,
    NotEncrypted,
}

/// <summary>A message or an event as it is kept.</summary>
public sealed record StoredLine(
    DateTimeOffset Time,
    LineKind Kind,
    string Sender,
    string Text,
    string? MessageId = null,
    string? ReplyTo = null,
    bool IsOwn = false,
    bool IsMention = false,
    string OnlyFor = "",
    bool IsDeleted = false,
    Levels Level = Levels.None,
    string RelayedBy = "",
    Secrecy Secrecy = Secrecy.None)
{
    internal const string MaybeSent = "May not have been sent: ";

    /// <summary>A line as it is kept, which says so when it was not sent, or maybe not.</summary>
    internal static StoredLine Kept(ChatLine line) => line.SendState switch
    {
        SendState.Failed => Of(line) with { Kind = LineKind.Error, Text = $"Not sent: {line.Text}" },
        SendState.Unknown => Of(line) with { Kind = LineKind.Error, Text = MaybeSent + line.Text },
        _ => Of(line),
    };

    internal static StoredLine Of(ChatLine line) => new(
        line.Time, line.Kind, line.Sender, line.Text, line.MessageId, line.ReplyTo, line.IsOwn, line.IsMention, line.OnlyFor, line.IsDeleted, line.Level, line.RelayedBy,
        line.IsEncrypted ? Secrecy.Encrypted : line.IsNotEncrypted ? Secrecy.NotEncrypted : Secrecy.None);

    /// <summary>Its number in the store, which grows. 0 when it isn't stored yet.</summary>
    public long Id { get; init; }
}

/// <summary>The end of what the person was shown, even if more arrives before they answer.</summary>
internal readonly record struct HistoryEnd(long LastId, int Count);

/// <summary>A read that must finish before anything can be replaced or deleted.</summary>
internal sealed class HistoryException(string message) : Exception(message);

/// <summary>A conversation that something is kept from.</summary>
public sealed record SavedConversation(string NetworkId, string Name, int Count, DateTimeOffset First, DateTimeOffset Last)
{
    /// <summary>The last line counted for the question.</summary>
    internal HistoryEnd? End { get; init; }
}

/// <summary>A message found by searching, and where it was.</summary>
public sealed record FoundLine(string NetworkId, string Conversation, StoredLine Line);

/// <summary>
/// Keeps messages in a SQLite file. One thread does all the work, so nothing waits for the disk
/// and what was added is there for whoever asks next.
/// </summary>
public sealed partial class HistoryStore : IAsyncDisposable
{
    private const string Columns = "id, time, kind, sender, text, message_id, reply_to, is_own, is_mention, only_for, is_deleted, level, relayed_by, secrecy";

    private readonly Channel<Action<SqliteConnection>> _work = Channel.CreateUnbounded<Action<SqliteConnection>>();
    private readonly Task _worker;

    /// <summary>What is being written. Only the worker uses it.</summary>
    private SqliteTransaction? _transaction;

    private bool _isForgetting;
    private bool _isShrinking;
    private bool _canSearch;
    private readonly Action? _opening;
    private const string NoSearch = "Searching the history for words needs SQLite with FTS5.";

    /// <summary>Opens the file, or makes it. With null, keeps everything in memory.</summary>
    public HistoryStore(string? path) : this(path, canSearch: true)
    {
    }

    /// <param name="path">The file.</param>
    /// <param name="canSearch">SQLite can search for words.</param>
    /// <param name="opening">Done first when it is opened, for tests of what can go wrong there.</param>
    internal HistoryStore(string? path, bool canSearch, Action? opening = null)
    {
        (_canSearch, _opening) = (canSearch, opening);
        var source = new SqliteConnectionStringBuilder { DataSource = path ?? ":memory:", Pooling = false }.ToString();
        _worker = Task.Factory.StartNew(() => Work(source), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    /// <summary>Set when the file can't be used, to tell the user. History then isn't kept.</summary>
    public string? Problem { get; private set; }

    private string? _news;
    private bool _toldOfDamage;
    private const string Writing = "Messages can't be kept";
    private const string Reading = "Older messages can't be read";
    private const string Deleting = "Messages couldn't be deleted";

    /// <summary>What went wrong since this was asked last, or null.</summary>
    public string? TakeProblem() => Interlocked.Exchange(ref _news, null);

    /// <summary>What to tell the user when the file was damaged and a new one was started, or null.</summary>
    public string? Repaired { get; private set; }

    /// <summary>Finishes when the file is open, or can't be opened.</summary>
    public Task ReadyAsync() => Ask(static _ => true, false);

    /// <summary>Writes all of it to a new file, while this one stays in use.</summary>
    public async Task CopyToAsync(string path)
    {
        var isDone = await Ask(
            db =>
            {
                // SQLite copies nothing in the middle of writing.
                _transaction?.Commit();
                _transaction?.Dispose();
                _transaction = null;
                PrivateFile.Prepare(path);
                using var copy = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
                copy.Open();
                db.BackupDatabase(copy);
                return true;
            }, false, problem: "The history couldn't be copied").ConfigureAwait(false);
        if (!isDone)
        {
            throw new IOException("The history couldn't be copied" + (Problem is null ? "" : ": " + Problem));
        }
    }

    private const string Adding = """
        INSERT OR IGNORE INTO lines
            (network, conversation, time, kind, sender, text, message_id, reply_to, is_own, is_mention, only_for, is_deleted, level, relayed_by, secrecy, plain)
        VALUES ($network, $conversation, $time, $kind, $sender, $text, $id, $reply, $own, $mention, $only, $deleted, $level, $relayed, $secrecy, $plain)
        """;

    private static (string, object?)[] Values(string networkId, string conversation, StoredLine line) =>
    [
        ("$network", networkId), ("$conversation", conversation), ("$time", line.Time.ToUnixTimeMilliseconds()),
        ("$kind", (int)line.Kind), ("$sender", line.Sender), ("$text", line.Text), ("$id", line.MessageId),
        ("$reply", line.ReplyTo), ("$own", line.IsOwn), ("$mention", line.IsMention), ("$only", line.OnlyFor),
        ("$deleted", line.IsDeleted), ("$level", (int)line.Level), ("$relayed", line.RelayedBy), ("$secrecy", (int)line.Secrecy), ("$plain", ForIndex(line.Text)),
    ];

    // Keep a second copy only where it differs. An earlier version can still write the original alone.
    private static string? ForIndex(string text)
    {
        var plain = Irc.Text.FormattedText.Strip(text);
        return plain == text ? null : plain;
    }

    /// <summary>Keeps a message, unless it is there already.</summary>
    public void Add(string networkId, string conversation, StoredLine line) => Do(db =>
    {
        using var command = Command(db, Adding, Values(networkId, conversation, line));
        command.ExecuteNonQuery();
    });

    internal Task<long> StoreAsync(string networkId, string conversation, StoredLine line) => Ask(db =>
    {
        using var command = Command(db, Adding + " RETURNING id", Values(networkId, conversation, line));
        return command.ExecuteScalar() is long id ? id : 0;
    }, 0L, problem: Writing);

    /// <summary>Gives a message of ours the time and the identifier that the server has for it.</summary>
    /// <param name="arrived">What it is now, when it was kept as one that may not have been sent.</param>
    internal void Confirm(string networkId, string conversation, StoredLine line, DateTimeOffset time, string? messageId, StoredLine? arrived = null) => Do(db =>
    {
        const string Same = "network = $network AND conversation = $conversation AND time = $time AND kind = $kind AND sender = $sender AND text = $text AND message_id IS NULL AND id NOT IN (SELECT id FROM forgetting)";
        (string, object?)[] values =
        [
            ("$network", networkId), ("$conversation", conversation), ("$time", line.Time.ToUnixTimeMilliseconds()), ("$kind", (int)line.Kind),
            ("$sender", line.Sender), ("$text", line.Text),
        ];
        var text = arrived is null ? "" : ", kind = $newkind, text = $newtext";
        using var change = Command(db, $"UPDATE OR IGNORE lines SET time = $new, message_id = $id{text} WHERE {Same} RETURNING id",
            [.. values, ("$new", time.ToUnixTimeMilliseconds()), ("$id", messageId), ("$newkind", (int)(arrived?.Kind ?? default)), ("$newtext", arrived?.Text)]);
        if (change.ExecuteScalar() is long row)
        {
            if (arrived is not null && ForIndex(arrived.Text) is { } plain)
            {
                // A changed text loses the copy that is searched.
                using var index = Command(db, "UPDATE lines SET plain = $plain WHERE id = $row", ("$plain", plain), ("$row", row));
                index.ExecuteNonQuery();
            }
        }
        else
        {
            // The server's is there already.
            using var remove = Command(db, $"DELETE FROM lines WHERE {Same} AND EXISTS (SELECT 1 FROM kept_lines WHERE network = $network AND conversation = $conversation AND message_id = $id)",
                [.. values, ("$id", messageId)]);
            remove.ExecuteNonQuery();
        }
    });

    /// <summary>
    /// Marks the level of a line that came from a log. It doesn't count as unread, and isn't the newest
    /// that was seen on the network, or a bouncer would no longer be asked for what came before it.
    /// </summary>
    internal const Levels Imported = Levels.NoAct;

    /// <summary>Possible matches from a log, once for the whole page from the server.</summary>
    internal Task<List<StoredLine>> ImportedAsync(string networkId, string conversation, DateTimeOffset first, DateTimeOffset last) => Ask(db =>
    {
        using var look = Command(db, $"""
            SELECT {Columns} FROM kept_lines
            WHERE network = $network AND conversation = $conversation AND time >= $start AND time < $end
                AND kind <= 2 AND message_id IS NULL AND is_deleted = 0 AND (level & $imported) != 0
            ORDER BY time, id
            """, ("$network", networkId), ("$conversation", conversation), ("$start", first.ToUnixTimeMilliseconds() - 60_000),
            ("$end", last.ToUnixTimeMilliseconds() + 1000), ("$imported", (int)Imported));
        using var reader = look.ExecuteReader();
        var lines = new List<StoredLine>();
        while (reader.Read())
        {
            lines.Add(Read(reader, 0));
        }

        return lines;
    }, []);

    /// <summary>How long a moment is, in milliseconds, as exact as a log has its times.</summary>
    private static long LengthOf(LogLine line) => line.HasSeconds ? 1000 : 60_000;

    private static long StartOf(LogLine line) => Math.DivRem(line.Line.Time.ToUnixTimeMilliseconds(), LengthOf(line)).Quotient * LengthOf(line);

    internal static bool IsSameMoment(LogLine one, LogLine other) => one.HasSeconds == other.HasSeconds && StartOf(one) == StartOf(other);

    /// <summary>One file may come in several pieces, or cover the same moment more than once.</summary>
    internal sealed class LogImport
    {
        public long? LastBefore { get; set; }
        public HashSet<long> Used { get; } = [];
        public int Known { get; set; }
        public int Missed { get; set; }
    }

    /// <summary>
    /// Adds the lines of a log, in the order they have there, without those that are kept already: from
    /// the same second or minute, as exact as the log is, and with the same <paramref name="keyOf"/>. Of
    /// two that are the same in the log, each needs one of its own. Gives how many are new, or null when
    /// it couldn't be done.
    /// </summary>
    internal Task<int?> ImportAsync(string networkId, string conversation, IReadOnlyList<LogLine> lines, Func<StoredLine, string> keyOf, LogImport file) => Ask<int?>(db =>
    {
        if (file.LastBefore is null)
        {
            using var end = Command(db, "SELECT COALESCE(MAX(id), 0) FROM lines");
            file.LastBefore = (long)end.ExecuteScalar()!;
        }

        using var look = Command(db, $"""
            SELECT {Columns} FROM kept_lines
            WHERE network = $network AND conversation = $conversation AND time >= $start AND time < $end
            ORDER BY time, id
            """, ("$network", networkId), ("$conversation", conversation), ("$start", 0L), ("$end", 0L));
        using var add = Command(db, Adding, Values(networkId, conversation, new(default, LineKind.Message, "", "")));
        var count = 0;
        for (var i = 0; i < lines.Count;)
        {
            var (start, length, first) = (StartOf(lines[i]), LengthOf(lines[i]), lines[i]);

            // In the hour that comes twice when the clocks go back, a log can't say which one it was.
            var local = TimeZoneInfo.ConvertTime(first.Line.Time, TimeZoneInfo.Local);
            long[] starts = !TimeZoneInfo.Local.IsAmbiguousTime(local) ? [start]
                : [start, start + (long)(local.Offset - TimeZoneInfo.Local.GetAmbiguousTimeOffsets(local).First(o => o != local.Offset)).TotalMilliseconds];
            var known = new Dictionary<string, Queue<(long Id, long Time)>>();
            var last = long.MinValue;
            foreach (var from in starts)
            {
                (look.Parameters["$start"].Value, look.Parameters["$end"].Value) = (from, from + length);
                using var reader = look.ExecuteReader();
                while (reader.Read())
                {
                    var id = reader.GetInt64(0);
                    var time = reader.GetInt64(1);
                    if (id > file.LastBefore || file.Used.Contains(id))
                    {
                        // Continue after an earlier piece, without matching against it.
                        if (from == start)
                        {
                            last = Math.Max(last, time);
                        }

                        continue;
                    }

                    var line = Read(reader, 0);
                    var key = line.IsDeleted ? Deleted(line) : keyOf(line);
                    (known.TryGetValue(key, out var times) ? times : known[key] = new()).Enqueue((id, time));
                }
            }

            // New ones go after the one that is before them in the log, whether that was there or not.
            for (; i < lines.Count && IsSameMoment(first, lines[i]); i++)
            {
                var line = lines[i].Line;
                if ((known.TryGetValue(keyOf(line), out var times) && times.TryDequeue(out var match))
                    || (known.TryGetValue(Deleted(line), out times) && times.TryDequeue(out match)))
                {
                    file.Used.Add(match.Id);
                    file.Known++;
                    last = match.Time >= start && match.Time < start + length ? Math.Max(last, match.Time) : last;
                    continue;
                }

                last = Math.Max(line.Time.ToUnixTimeMilliseconds(), Math.Min(last + 1, start + length - 1));
                foreach (var (name, value) in Values(networkId, conversation, line with { Time = DateTimeOffset.FromUnixTimeMilliseconds(last) }))
                {
                    add.Parameters[name].Value = value ?? DBNull.Value;
                }

                if (add.ExecuteNonQuery() > 0)
                {
                    count++;
                }
                else
                {
                    // Identical lines need different milliseconds. A second in the file can run out of them.
                    file.Missed++;
                }
            }
        }

        return count;

        // What was deleted doesn't come back from a log, though nothing is left to know it by but who said it, and when.
        static string Deleted(StoredLine line) => "\0" + line.Sender;
    }, null, problem: Writing);

    /// <summary>Takes away what a deleted message said.</summary>
    public void Delete(string networkId, string conversation, string messageId) => Do(db =>
    {
        using var command = Command(db, """
            UPDATE lines SET text = '', is_deleted = 1
            WHERE network = $network AND conversation = $conversation AND message_id = $id
            """, ("$network", networkId), ("$conversation", conversation), ("$id", messageId));
        _isForgetting |= command.ExecuteNonQuery() > 0;
    });

    /// <summary>
    /// The newest messages before a line, oldest first, with the events between them. Events don't
    /// count, up to a point, or a busy channel would show nothing but people coming and going.
    /// </summary>
    public Task<ImmutableArray<StoredLine>> LatestAsync(
        string networkId, string conversation, int limit, StoredLine? before = null) =>
        ReadLatestAsync(networkId, conversation, limit, before, mustFinish: false);

    internal Task<ImmutableArray<StoredLine>> ReadLatestAsync(
        string networkId, string conversation, int limit, StoredLine? before, bool mustFinish = true) => Ask(db =>
    {
        using var start = Command(db, """
            SELECT time FROM kept_lines
            WHERE network = $network AND conversation = $conversation AND kind <= 2 AND (time < $time OR (time = $time AND id < $id))
            ORDER BY time DESC, id DESC LIMIT 1 OFFSET $skipped
            """,
            ("$network", networkId), ("$conversation", conversation), ("$skipped", limit - 1),
            ("$time", before?.Time.ToUnixTimeMilliseconds() ?? long.MaxValue), ("$id", before?.Id ?? long.MaxValue));
        var from = start.ExecuteScalar() as long? ?? long.MinValue;

        // By time, and then in the order they came.
        using var command = Command(db, $"""
            SELECT {Columns} FROM kept_lines
            WHERE network = $network AND conversation = $conversation AND (time < $time OR (time = $time AND id < $id))
                AND time >= $from
            ORDER BY time DESC, id DESC LIMIT $limit
            """,
            ("$network", networkId), ("$conversation", conversation), ("$limit", limit * 5), ("$from", from),
            ("$time", before?.Time.ToUnixTimeMilliseconds() ?? long.MaxValue), ("$id", before?.Id ?? long.MaxValue));
        using var reader = command.ExecuteReader();
        var lines = new List<StoredLine>();
        while (reader.Read())
        {
            lines.Add(Read(reader, 0));
        }

        lines.Reverse();
        return lines.ToImmutableArray();
    }, [], mustFinish);

    internal Task<DateTimeOffset?> LastTimeAsync() => AskOrFailAsync<DateTimeOffset?>(db =>
    {
        using var command = Command(db, "SELECT MAX(time) FROM kept_lines");
        return command.ExecuteScalar() switch
        {
            long time => DateTimeOffset.FromUnixTimeMilliseconds(time),
            DBNull => null,
            _ => throw new InvalidDataException("A line has no readable time"),
        };
    });

    /// <summary>The time of the newest message from a network that wasn't ours, or null. What was imported from logs only counts when that is wanted.</summary>
    public Task<DateTimeOffset?> NewestAsync(string networkId, bool hasImported = false) => Ask<DateTimeOffset?>(db =>
    {
        using var command = Command(db, "SELECT time FROM kept_lines WHERE network = $network AND is_own = 0 AND kind <= 2 AND ($all OR level & $imported = 0) ORDER BY time DESC LIMIT 1",
            ("$network", networkId), ("$all", hasImported), ("$imported", (int)Imported));
        return command.ExecuteScalar() is long time ? DateTimeOffset.FromUnixTimeMilliseconds(time) : null;
    }, null);

    /// <summary>How what is typed to search for is read. An app knows the names of networks too, which are only IDs here.</summary>
    internal Func<string, SearchWords> Reads { get; set; } = text => SearchWords.Read(text, DateTimeOffset.UtcNow);

    /// <summary>
    /// Messages with all of these words, newest first. The last word can be the start of one. The
    /// words are those of <see cref="SearchWords"/>. What can't be read finds nothing.
    /// </summary>
    public Task<ImmutableArray<FoundLine>> SearchAsync(
        string text, string? networkId = null, string? conversation = null, string? sender = null, int limit = 500) => SearchAsync(Reads(text), networkId, conversation, sender, limit);

    internal Task<ImmutableArray<FoundLine>> SearchAsync(SearchWords words, string? networkId, string? conversation, string? sender, int limit) => Ask<ImmutableArray<FoundLine>>(db =>
    {
        // The index only knows the beginnings of what stands between spaces, which some languages don't use.
        var typed = words.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var unspaced = typed.Where(w => w.Any(SearchWords.IsUnspaced)).ToList();
        var query = Query(string.Join(' ', typed.Except(unspaced)), words.Exact.Where(e => !e.Any(SearchWords.IsUnspaced)));
        if (!_canSearch && query.Length > 0)
        {
            Interlocked.CompareExchange(ref _news, NoSearch, null);
            return [];
        }

        if (words.Problem is not null || (words.IsEmpty && conversation is null && sender is null))
        {
            return [];
        }

        var values = new List<(string, object?)>();
        string Value(object value)
        {
            values.Add(($"$v{values.Count}", value));
            return values[^1].Item1;
        }

        List<string> parts = [];
        if (words.Until is { } until)
        {
            parts.Add($"l.time < {Value(until.ToUnixTimeMilliseconds())}");
        }

        if (sender is not null)
        {
            parts.Add($"l.sender = {Value(sender)} COLLATE NOCASE");
        }

        if (!words.Senders.IsEmpty)
        {
            parts.Add($"({string.Join(" OR ", words.Senders.Select(s => $"l.sender = {Value(s)} COLLATE NOCASE"))})");
        }

        parts.AddRange(unspaced.Select(w => $"COALESCE(l.plain, l.text) LIKE {Value("%" + w.Replace(@"\", @"\\", StringComparison.Ordinal)
            .Replace("%", @"\%", StringComparison.Ordinal).Replace("_", @"\_", StringComparison.Ordinal) + "%")} ESCAPE '\\'"));
        // Punctuation and emoji have no word in the index. Look for the sign itself, even beside an ordinary word.
        var exact = words.Exact.Concat(typed.Where(w => !w.Any(char.IsLetterOrDigit)));
        parts.AddRange(exact.Select(e => $"has_exact(l.text, {Value(e)})"));
        parts.AddRange(words.HasLink ? ["(l.text LIKE '%://%' OR l.text LIKE '%www.%')"] : []);
        parts.AddRange(words.IsMention ? ["l.is_mention = 1 AND l.is_own = 0"] : []);
        var where = string.Concat(parts.Select(p => " AND " + p));
        var since = words.Since?.ToUnixTimeMilliseconds() ?? long.MinValue;

        // Only what is asked for by its name needs the list of all that there are.
        var hasPlaces = networkId is not null || conversation is not null || words.Takes is not null || !words.Buffers.IsEmpty || !words.Networks.IsEmpty;

        // Each conversation has its lines by time in an index. That is quick for a part of the history.
        // For all of it, going through the file once is quicker than looking up each line.
        var isByPlace = query.Length == 0 && !words.IsMention && (hasPlaces || words.Since is not null || words.Until is not null);
        var places = hasPlaces || isByPlace ? Places(db).Where(p => (networkId is null || p.Network == networkId) && (conversation is null || p.Conversation == conversation)
            && (words.Takes?.Invoke(p.Network, p.Conversation) ?? Has(words, p.Network, p.Conversation))).ToList() : [];
        if (!isByPlace)
        {
            var isPlace = hasPlaces ? $" AND (l.network, l.conversation) IN (SELECT value ->> 0, value ->> 1 FROM json_each({Value(JsonSerializer.Serialize(places.Select(p => new[] { p.Network, p.Conversation })))}))" : "";
            return hasPlaces && places.Count == 0 ? [] : [.. Found(db, query.Length > 0 ? "words JOIN lines l ON l.id = words.rowid" : words.IsMention ? "lines l INDEXED BY mentions" : "lines l",
                $"{(query.Length > 0 ? $"words MATCH {Value(query)}" : "1")} AND l.time >= {Value(since)}{where}{isPlace}", limit, [.. values])];
        }

        // Once there are enough, only what is newer than the oldest of them counts.
        var found = new List<FoundLine>();
        foreach (var place in places.OrderByDescending(p => p.Newest).TakeWhile(p => p.Newest >= since))
        {
            found.AddRange(Found(db, "lines l", "l.network = $network AND l.conversation = $conversation AND l.time >= $since" + where, limit,
                [.. values, ("$network", place.Network), ("$conversation", place.Conversation), ("$since", since)]));
            if (found.Count >= limit)
            {
                found = [.. found.OrderByDescending(f => f.Line.Time).ThenByDescending(f => f.Line.Id).Take(limit)];
                since = Math.Max(since, found[^1].Line.Time.ToUnixTimeMilliseconds());
            }
        }

        return [.. found.OrderByDescending(f => f.Line.Time).ThenByDescending(f => f.Line.Id)];
    }, []);

    /// <summary>Whether a conversation is meant, by the names that it has in the file.</summary>
    private static bool Has(SearchWords words, string network, string conversation) =>
        (words.Networks.IsEmpty || words.Networks.Contains(network, StringComparer.OrdinalIgnoreCase)) && (words.Buffers.IsEmpty || words.Buffers.Contains(conversation, StringComparer.OrdinalIgnoreCase));

    /// <summary>Every conversation, and when something was last said in it. Goes from one to the next in the index, without the lines between.</summary>
    private static List<(string Network, string Conversation, long Newest)> Places(SqliteConnection db)
    {
        // Bytes come after every text.
        using var next = Command(db, """
            SELECT network, conversation, time FROM kept_lines WHERE (network, conversation) < ($network, $conversation)
            ORDER BY network DESC, conversation DESC, time DESC LIMIT 1
            """, ("$network", Array.Empty<byte>()), ("$conversation", Array.Empty<byte>()));
        var all = new List<(string, string, long)>();
        while (true)
        {
            using var reader = next.ExecuteReader();
            if (!reader.Read())
            {
                return all;
            }

            all.Add((reader.GetString(0), reader.GetString(1), reader.GetInt64(2)));
            (next.Parameters["$network"].Value, next.Parameters["$conversation"].Value) = (reader.GetString(0), reader.GetString(1));
        }
    }

    /// <summary>Keeps a message apart from the history. One that is kept already gets the new note.</summary>
    internal void AddBookmark(Bookmark bookmark) => Do(db =>
    {
        using var command = Command(db, """
            INSERT INTO bookmarks (network, conversation, place, time, kind, sender, text, note)
            VALUES ($network, $conversation, $place, $time, $kind, $sender, $text, $note)
            ON CONFLICT DO UPDATE SET note = excluded.note WHERE excluded.note <> ''
            """,
            ("$network", bookmark.NetworkId), ("$conversation", bookmark.Conversation), ("$place", bookmark.Place), ("$time", bookmark.Time.ToUnixTimeMilliseconds()),
            ("$kind", (int)bookmark.Kind), ("$sender", bookmark.Sender), ("$text", bookmark.Text), ("$note", bookmark.Note));
        command.ExecuteNonQuery();
    });

    internal void NoteBookmark(long id, string note) => Do(db =>
    {
        using var command = Command(db, "UPDATE bookmarks SET note = $note WHERE id = $id", ("$note", note), ("$id", id));
        command.ExecuteNonQuery();
    });

    internal void RemoveBookmark(long id) => Do(db =>
    {
        using var command = Command(db, "DELETE FROM bookmarks WHERE id = $id", ("$id", id));
        _isForgetting |= command.ExecuteNonQuery() > 0;
    });

    /// <summary>All of them, the newest first.</summary>
    internal Task<ImmutableArray<Bookmark>> BookmarksAsync() => Ask(db =>
    {
        using var command = Command(db, "SELECT id, network, conversation, place, time, kind, sender, text, note FROM bookmarks ORDER BY id DESC");
        using var reader = command.ExecuteReader();
        var all = ImmutableArray.CreateBuilder<Bookmark>();
        while (reader.Read())
        {
            all.Add(new(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(4)),
                (LineKind)reader.GetInt32(5), reader.GetString(6), reader.GetString(7), reader.GetString(8)));
        }

        return all.ToImmutable();
    }, []);

    /// <summary>The newest messages that mention the user, newest first.</summary>
    public Task<ImmutableArray<FoundLine>> MentionsAsync(int limit = 500) =>
        Ask(db => Found(db, "lines l", "l.is_mention = 1 AND l.is_own = 0", limit, []), []);

    /// <summary>What people said that fits, newest first.</summary>
    private static ImmutableArray<FoundLine> Found(SqliteConnection db, string from, string where, int limit, (string, object?)[] values)
    {
        var columns = string.Join(", ", Columns.Split(", ").Select(c => "l." + c));
        using var command = Command(db, $"""
            SELECT l.network, l.conversation, {columns} FROM {from}
            WHERE l.id NOT IN (SELECT id FROM forgetting) AND l.is_deleted = 0 AND l.kind <= 2 AND {where}
            ORDER BY l.time DESC, l.id DESC LIMIT $limit
            """, [.. values, ("$limit", limit)]);
        using var reader = command.ExecuteReader();
        var found = ImmutableArray.CreateBuilder<FoundLine>();
        while (reader.Read())
        {
            found.Add(new FoundLine(reader.GetString(0), reader.GetString(1), Read(reader, 2)));
        }

        return found.ToImmutable();
    }

    /// <summary>
    /// Goes through everything kept from a conversation, or what is before a line, and gives the
    /// newest lines that fit with those around them, oldest first. Null stands between groups.
    /// </summary>
    internal Task<(List<StoredLine?> Lines, int Count)> FindAsync(
        string networkId, string conversation, Func<StoredLine, bool> fits, StoredLine? before, int linesBefore, int linesAfter, int limit) => Ask(db =>
    {
        using var command = Command(db, $"""
            SELECT {Columns} FROM kept_lines
            WHERE network = $network AND conversation = $conversation AND (time < $time OR (time = $time AND id < $id))
            ORDER BY time DESC, id DESC
            """,
            ("$network", networkId), ("$conversation", conversation),
            ("$time", before?.Time.ToUnixTimeMilliseconds() ?? long.MaxValue), ("$id", before?.Id ?? long.MaxValue));
        using var reader = command.ExecuteReader();

        // Newest first, so what comes after a line was read already. Only that many are held on to.
        var found = new List<StoredLine?>();
        var newer = new Queue<StoredLine>();
        int count = 0, wanted = 0;
        var isApart = false;
        while (reader.Read() && (count < limit || wanted > 0))
        {
            var line = Read(reader, 0);
            if (count < limit && fits(line))
            {
                if (isApart && found.Count > 0 && linesBefore + linesAfter > 0)
                {
                    found.Add(null);
                }

                found.AddRange(newer);
                newer.Clear();
                found.Add(line);
                count++;
                wanted = linesBefore;
                isApart = false;
            }
            else if (wanted > 0)
            {
                found.Add(line);
                wanted--;
            }
            else
            {
                newer.Enqueue(line);
                if (newer.Count > linesAfter)
                {
                    newer.Dequeue();
                    isApart = true;
                }
            }
        }

        found.Reverse();
        return (found, count);
    }, ([], 0));

    /// <summary>Gives a conversation's messages to its new name.</summary>
    public void Rename(string networkId, string from, string to) => Rename(networkId, from, to, null);

    internal void Rename(string networkId, string from, string to, string? place) => Do(db =>
    {
        using var command = Command(db,
            "UPDATE OR IGNORE lines SET conversation = $to WHERE network = $network AND conversation = $from AND id NOT IN (SELECT id FROM forgetting)",
            ("$network", networkId), ("$from", from), ("$to", to));
        command.ExecuteNonQuery();
        using var kept = Command(db,
            "UPDATE OR IGNORE bookmarks SET conversation = $to, place = COALESCE($place, place) WHERE network = $network AND conversation = $from",
            ("$network", networkId), ("$from", from), ("$to", to), ("$place", place));
        kept.ExecuteNonQuery();
    });

    internal const string ListQuery = """
        SELECT network, conversation, COUNT(*), MIN(time), MAX(time), MAX(id)
        FROM kept_lines WHERE id NOT IN (SELECT id FROM lines INDEXED BY gone WHERE is_deleted <> 0)
        GROUP BY network, conversation ORDER BY MAX(time) DESC
        """;

    /// <summary>Every conversation that something is kept from, with how much, the latest first.</summary>
    public Task<ImmutableArray<SavedConversation>> ListAsync() => ReadListAsync(mustFinish: false);

    internal Task<ImmutableArray<SavedConversation>> ReadListAsync(bool mustFinish = true) => Ask(db =>
    {
        using var command = Command(db, ListQuery);
        using var reader = command.ExecuteReader();
        var found = ImmutableArray.CreateBuilder<SavedConversation>();
        while (reader.Read())
        {
            found.Add(new SavedConversation(reader.GetString(0), reader.GetString(1), reader.GetInt32(2),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(3)), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(4)))
            {
                End = new HistoryEnd(reader.GetInt64(5), reader.GetInt32(2)),
            });
        }

        return found.ToImmutable();
    }, [], mustFinish);

    // Times are whole milliseconds. The first included time and the first excluded one both round up.
    private static long? Boundary(DateTimeOffset? value) => value is { } time
        ? time.ToUnixTimeMilliseconds() + (time.Ticks % TimeSpan.TicksPerMillisecond == 0 ? 0 : 1) : null;

    /// <summary>Counts the lines and marks where to stop in the same read.</summary>
    internal Task<HistoryEnd> EndAsync(string networkId, string conversation, DateTimeOffset? since = null, DateTimeOffset? until = null) => AskOrFailAsync(db =>
    {
        using var command = Command(db, """
            SELECT COALESCE(MAX(id), 0), COUNT(*), COUNT(*) FILTER (WHERE typeof(time) <> 'integer') FROM kept_lines
            WHERE network = $network AND conversation = $conversation AND is_deleted = 0
                AND (typeof(time) <> 'integer' OR (time >= $since AND ($until IS NULL OR time < $until)))
            """, ("$network", networkId), ("$conversation", conversation),
            ("$since", Boundary(since) ?? long.MinValue), ("$until", Boundary(until)));
        using var reader = command.ExecuteReader();
        reader.Read();
        if (reader.GetInt32(2) != 0)
        {
            throw new InvalidDataException("A line has no readable time");
        }

        return new HistoryEnd(reader.GetInt64(0), reader.GetInt32(1));
    });

    /// <summary>Forgets a conversation, or a whole network when that is null.</summary>
    public void Forget(string networkId, string? conversation) => _ = ForgetAsync(networkId, conversation);

    /// <summary>The same, and gives how many lines are gone from the file, or null when it couldn't be done.</summary>
    public Task<int?> ForgetAsync(string networkId, string? conversation) => ForgetAsync(networkId, conversation, long.MaxValue);

    internal Task<int?> ForgetAsync(string networkId, string? conversation, long lastId) => Ask<int?>(db =>
        BeginForgetting(db, "network = $network AND ($conversation IS NULL OR conversation = $conversation) AND id <= $last",
            [("$network", networkId), ("$conversation", conversation), ("$last", lastId)]), null, problem: Deleting);

    internal Task<int?> ForgetAsync(Plan plan) => Ask<int?>(db => BeginForgetting(db, Plan.Condition, plan.Values, plan.SizeId > 0, plan.Count), null, problem: Deleting);

    // Save the exact rows, so that neither a change of time nor a new line can bring
    // something else into the deletion when it continues after a restart.
    private int BeginForgetting(SqliteConnection db, string condition, (string, object?)[] values, bool packs = false, int? expected = null)
    {
        _transaction?.Commit();
        _transaction?.Dispose();
        _transaction = null;
        using var transaction = db.BeginTransaction();
        using var mark = Command(db, $"INSERT INTO forgetting (id) SELECT id FROM kept_lines WHERE {condition}", values);
        var count = mark.ExecuteNonQuery();
        if (expected is not null && count != expected)
        {
            throw new InvalidDataException("The history changed after it was counted");
        }

        if (count == 0)
        {
            return 0;
        }

        // A failure to delete must still be known before answering.
        var shouldPack = packs || count > Number(db, "SELECT COUNT(*) FROM lines") / 10;
        var more = ForgetSome(db);
        if ((_isShrinking || shouldPack) && more)
        {
            using var later = Command(db, "UPDATE forgetting SET pack = 1 WHERE id = (SELECT MAX(id) FROM forgetting)");
            later.ExecuteNonQuery();
        }

        transaction.Commit();
        _moreToForget = more;
        _isForgetting = true;
        _isShrinking |= shouldPack;
        return count;
    }

    private static bool ForgetSome(SqliteConnection db)
    {
        using var delete = Command(db, """
            DELETE FROM lines WHERE id IN (SELECT id FROM forgetting ORDER BY id LIMIT 1000);
            DELETE FROM forgetting WHERE id IN (SELECT id FROM forgetting ORDER BY id LIMIT 1000);
            """);
        delete.ExecuteNonQuery();
        return Number(db, "SELECT EXISTS(SELECT 1 FROM forgetting)") != 0;
    }

    private bool _moreToForget;
    private bool SizeIsChanging => _isForgetting || _moreToForget;
    private volatile bool _leaving;
    private TaskCompletionSource? _finishedForgetting;

    internal Task FinishForgettingAsync() => Ask(db => _isForgetting
        ? (_finishedForgetting ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task : Task.CompletedTask, Task.CompletedTask).Unwrap();

    /// <summary>
    /// What is kept from a conversation since a time, oldest first and some at a time, so that a long
    /// one never has to be in memory whole. Each page begins after the last line of the one before it.
    /// </summary>
    internal Task<ImmutableArray<StoredLine>> PageAsync(
        string networkId, string conversation, DateTimeOffset? since, DateTimeOffset? until, long lastId, StoredLine? after, int limit) => AskOrFailAsync(db =>
    {
        using var command = Command(db, $"""
            SELECT {Columns} FROM kept_lines
            WHERE network = $network AND conversation = $conversation AND is_deleted = 0 AND id <= $last
                AND time >= $time AND ($until IS NULL OR time < $until) AND (time > $time OR id > $id)
            ORDER BY time, id LIMIT $limit
            """,
            ("$network", networkId), ("$conversation", conversation), ("$limit", limit),
            ("$time", after?.Time.ToUnixTimeMilliseconds() ?? Boundary(since) ?? long.MinValue), ("$id", after?.Id ?? 0),
            ("$until", Boundary(until)), ("$last", lastId));
        using var reader = command.ExecuteReader();
        var lines = ImmutableArray.CreateBuilder<StoredLine>();
        while (reader.Read())
        {
            lines.Add(Read(reader, 0));
        }

        return lines.ToImmutable();
    });

    /// <summary>Forgets everything from before a time, or only what nobody said, such as joins.</summary>
    public void ForgetBefore(DateTimeOffset time, bool onlyEvents = false) => Do(db =>
    {
        var plan = ToForget(db, onlyEvents ? null : time, onlyEvents ? time : null, 0);
        BeginForgetting(db, Plan.Condition, plan.Values);
    });

    /// <summary>The rows counted for one question, including the last row on disk then.</summary>
    internal sealed record Plan(long LastId, long Before, long EventsBefore, long SizeTime, long SizeId, int Count = 0)
    {
        internal static string Condition => $"""
            id <= $last AND (time < $before
                OR (time < $events AND kind NOT IN ({(int)LineKind.Message}, {(int)LineKind.Action}, {(int)LineKind.Notice}))
                OR (time, id) < ($sizeTime, $sizeId))
            """;

        internal (string, object?)[] Values =>
        [
            ("$last", LastId), ("$before", Before), ("$events", EventsBefore), ("$sizeTime", SizeTime), ("$sizeId", SizeId),
        ];
    }

    internal async Task<int> CountForgottenAsync(DateTimeOffset? before, DateTimeOffset? eventsBefore, long bytes) =>
        (await PlanAsync(before, eventsBefore, bytes).ConfigureAwait(false)).Count;

    internal Task<Plan> PlanAsync(DateTimeOffset? before, DateTimeOffset? eventsBefore, long bytes, bool regular = false) =>
        AskOrFailAsync(db =>
        {
            // Until packing finishes the size still includes rows that are on their way out.
            if (bytes > 0 && SizeIsChanging && !regular)
            {
                throw new InvalidOperationException("Try again when the earlier deletion is finished");
            }

            return ToForget(db, before, eventsBefore, SizeIsChanging ? 0 : bytes);
        });

    private static Plan ToForget(SqliteConnection db, DateTimeOffset? before, DateTimeOffset? eventsBefore, long bytes)
    {
        var last = Number(db, "SELECT COALESCE(MAX(id), 0) FROM kept_lines");
        var plan = new Plan(last, before?.ToUnixTimeMilliseconds() ?? long.MinValue, eventsBefore?.ToUnixTimeMilliseconds() ?? long.MinValue, long.MinValue, 0);
        if (bytes > 0 && Used(db) is var used && used > bytes && last > 0)
        {
            // The text is also in the index of messages without an identifier.
            // A row taking more than half a page gets a page of its own.
            var page = Number(db, "PRAGMA page_size");
            db.CreateFunction("row_space", (long length, bool inIndex) => Space(page, length, inIndex), isDeterministic: true);
            const string Weights = """
                SELECT id, time, 80 + row_space(36 + names + body + COALESCE(tag, 0) + other, 0)
                    + row_space(18 + names + COALESCE(tag, body), 1) AS weight FROM (
                    SELECT id, time, length(CAST(text AS BLOB)) AS body, length(CAST(message_id AS BLOB)) AS tag,
                        length(CAST(sender AS BLOB)) + length(CAST(conversation AS BLOB)) + length(CAST(network AS BLOB)) AS names,
                        COALESCE(length(CAST(reply_to AS BLOB)), 0) + length(CAST(only_for AS BLOB)) + length(CAST(relayed_by AS BLOB))
                            + COALESCE(length(CAST(plain AS BLOB)), 0) AS other
                    FROM kept_lines)
                """;
            var total = Number(db, $"SELECT COALESCE(SUM(weight), 0) FROM ({Weights})");
            // Even an empty history needs a page for the schema and each table and index.
            var fixedSpace = page * (1 + Number(db, "SELECT COUNT(*) FROM sqlite_schema WHERE rootpage > 0"));
            var room = (long)(total * ((double)Math.Max(0, bytes - fixedSpace) / Math.Max(1, used - fixedSpace)) * 0.98);
            using var newest = Command(db, Weights + " ORDER BY time DESC, id DESC");
            using var reader = newest.ExecuteReader();
            while (reader.Read())
            {
                room -= reader.GetInt64(2);
                plan = plan with { SizeTime = reader.GetInt64(1), SizeId = reader.GetInt64(0) };
                if (room <= 0)
                {
                    break;
                }
            }
        }

        using var count = Command(db, $"SELECT COUNT(*) FROM kept_lines WHERE {Plan.Condition}", plan.Values);
        return plan with { Count = Convert.ToInt32(count.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) };
    }

    // Estimate the space taken up by one record, including any overflow pages.
    private static long Space(long page, long length, bool inIndex)
    {
        var most = inIndex ? (page - 12) * 64 / 255 - 23 : page - 35;
        var extra = 0L;
        if (length > most)
        {
            var least = (page - 12) * 32 / 255 - 23;
            var here = least + ((length - least) % (page - 4));
            if (here > most)
            {
                here = least;
            }

            extra = page * ((length - here + page - 5) / (page - 4));
            length = here;
        }

        return extra + (page / Math.Max(1, (page - 8) / (length + 4)));
    }

    private static long Number(SqliteConnection db, string what)
    {
        using var command = Command(db, what);
        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static long Used(SqliteConnection db) => (Number(db, "PRAGMA page_count") - Number(db, "PRAGMA freelist_count")) * Number(db, "PRAGMA page_size");

    /// <summary>Forgets just the oldest lines counted for the size limit.</summary>
    public void ShrinkTo(long bytes) => Do(db =>
    {
        if (SizeIsChanging)
        {
            return;
        }

        var plan = ToForget(db, null, null, bytes);
        BeginForgetting(db, Plan.Condition, plan.Values, packs: true);
    });

    /// <summary>Finishes what was asked for, then closes the file.</summary>
    public async ValueTask DisposeAsync()
    {
        _leaving = true;
        _work.Writer.TryComplete();
        await _worker.ConfigureAwait(false);
    }

    /// <summary>What was typed, as FTS5 wants it: every word quoted, so that none is taken for a command, and each part that has to stand together as one.</summary>
    internal static string Query(string text, IEnumerable<string>? together = null)
    {
        static string Quoted(string words) => $"\"{words.Replace("\0", "", StringComparison.Ordinal)}\"";
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(w => w.Replace("\"", "", StringComparison.Ordinal))
            .Where(w => w.Any(char.IsLetterOrDigit)).Select(Quoted).ToList();
        var parts = (together ?? []).Select(p => p.Replace('"', ' ')).Where(p => p.Any(char.IsLetterOrDigit)).Select(Quoted);
        return string.Join(' ', parts.Concat(words)) + (words.Count == 0 ? "" : "*");
    }

    // A page between requests, also for lines added by an older version since the last start.
    // Keep the new words and the place reached in one transaction so it can stop at any time.
    private static bool IndexSome(SqliteConnection db)
    {
        var after = Number(db, "SELECT last FROM indexed_lines");
        using var end = Command(db, "SELECT MAX(id) FROM (SELECT id FROM lines WHERE id > $after ORDER BY id LIMIT 1000)", ("$after", after));
        if (end.ExecuteScalar() is not long last)
        {
            return false;
        }

        using var part = db.BeginTransaction();
        using var change = Command(db, """
            UPDATE lines SET plain = for_index(text)
            WHERE id > $after AND id <= $last AND plain IS NULL AND for_index(text) IS NOT NULL;
            UPDATE indexed_lines SET last = $last;
            """, ("$after", after), ("$last", last));
        change.ExecuteNonQuery();
        part.Commit();
        return true;
    }

    private void Work(string source)
    {
        var db = Open(source, out var failure);
        if (failure is SqliteException { SqliteErrorCode: 11 or 26 } && MoveAway(source) is { } original)
        {
            // Damaged, or no database at all.
            db = Open(source, out failure);
            Repaired = failure is null ? $"The history file was damaged, so a new one was started. The old one is kept as {Path.GetFileName(original)}" : null;
        }

        // What kept SQLite itself from loading is wrapped in errors that only say that something did.
        Problem = failure?.GetBaseException().Message;
        _news = failure is not null ? $"{Writing}: {Problem}" : _canSearch ? null : NoSearch;

        var reader = _work.Reader;
        if (db is not null)
        {
            Try(() =>
            {
                _isForgetting = _moreToForget = Number(db, "SELECT EXISTS(SELECT 1 FROM forgetting)") != 0;
                _isShrinking = _moreToForget && Number(db, "SELECT EXISTS(SELECT 1 FROM forgetting WHERE pack = 1)") != 0;
            });
        }

        var isIndexing = db is not null && _canSearch;
        while ((!_leaving && (_isForgetting || isIndexing)) || reader.WaitToReadAsync().AsTask().GetAwaiter().GetResult())
        {
            if (db is null)
            {
                while (reader.TryRead(out var action))
                {
                    action(null!);
                }

                continue;
            }

            if (reader.TryPeek(out _))
            {
                // New messages and questions go before the next part of a deletion.
                Try(() => _transaction = db.BeginTransaction());
                for (var i = 0; i < 1000 && reader.TryRead(out var action); i++)
                {
                    action(db);
                }

                Try(() => _transaction?.Commit());
                Try(() => _transaction?.Dispose());
                _transaction = null;
            }

            if (isIndexing && !_isForgetting && !_leaving)
            {
                if (!Try(() => isIndexing = IndexSome(db), Reading))
                {
                    isIndexing = false;
                }
            }

            if (!_isForgetting || _leaving)
            {
                continue;
            }

            if (_moreToForget)
            {
                if (!Try(() =>
                {
                    using var next = db.BeginTransaction();
                    var more = ForgetSome(db);
                    next.Commit();
                    _moreToForget = more;
                }))
                {
                    // Keep the remaining rows for the next start, without retrying in a loop.
                    _isForgetting = false;
                    _finishedForgetting?.TrySetException(new HistoryException(Problem!));
                    _finishedForgetting = null;
                }

                continue;
            }

            if (!reader.TryPeek(out _))
            {
                if (_isShrinking)
                {
                    _isShrinking = false;
                    Try(() =>
                    {
                        using var pack = Command(db, "VACUUM");
                        pack.ExecuteNonQuery();
                    });
                }

                _isForgetting = false;
                Try(() =>
                {
                    using var empty = Command(db, "PRAGMA wal_checkpoint(TRUNCATE)");
                    empty.ExecuteNonQuery();
                });
                _finishedForgetting?.TrySetResult();
                _finishedForgetting = null;
            }
        }

        _finishedForgetting?.TrySetCanceled();
        db?.Dispose();
    }

    /// <summary>Opens the file. Whatever goes wrong is a failure, also when SQLite can't be loaded: the start of AppleCat waits for this.</summary>
    private SqliteConnection? Open(string source, out Exception? failure)
    {
        SqliteConnection? db = null;
        try
        {
            _opening?.Invoke();
            db = new SqliteConnection(source);
            if (new SqliteConnectionStringBuilder(source).DataSource is var path && path != ":memory:")
            {
                try
                {
                    PrivateFile.Prepare(path);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // SQLite says what is wrong with the place, if anything is.
                }
            }

            db.Open();
            db.CreateFunction("for_index", (string text) => ForIndex(text), isDeterministic: true);
            db.CreateFunction("has_exact", (string text, string words) => SearchWords.HasExact(Irc.Text.FormattedText.Strip(text), words), isDeterministic: true);
            Prepare(db);
            failure = null;
            return db;
        }
#pragma warning disable CA1031 // The user is told, and AppleCat works without a history.
        catch (Exception e)
#pragma warning restore CA1031
        {
            db?.Dispose();
            failure = e;
            return null;
        }
    }

    private static string NameForBroken(string path)
    {
        var name = path + ".broken";
        for (var next = 2; Path.Exists(name) || Path.Exists(name + "-wal") || Path.Exists(name + "-shm"); next++)
        {
            name = $"{path}.broken-{next}";
        }

        return name;
    }

    /// <summary>Keeps a damaged file under another name, with what SQLite had beside it.</summary>
    private static string? MoveAway(string source)
    {
        var path = new SqliteConnectionStringBuilder(source).DataSource;
        var name = NameForBroken(path);
        var moved = new Stack<string>();
        try
        {
            foreach (var end in new[] { "-wal", "-shm", "" })
            {
                if (File.Exists(path + end))
                {
                    File.Move(path + end, name + end);
                    moved.Push(end);
                }
            }

            return name;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            while (moved.TryPop(out var part))
            {
                try
                {
                    File.Move(name + part, path + part);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // It stays under the other name.
                }
            }

            return null;
        }
    }

    /// <summary>One thread does all of this for as long as AppleCat runs, so nothing may end it.</summary>
    private bool Try(Action action, string? problem = null)
    {
        try
        {
            action();
            return true;
        }
#pragma warning disable CA1031 // The user is told, and it goes on.
        catch (Exception e)
#pragma warning restore CA1031
        {
            Problem = e.Message;
            if (e is SqliteException { SqliteErrorCode: 11 })
            {
                if (!_toldOfDamage)
                {
                    _toldOfDamage = true;
                    var keeping = problem == Reading ? " AppleCat still saves new messages." : "";
                    _news = $"{problem ?? Writing}. The history file is damaged.{keeping} /history repair saves what can still be read";
                }
                else if (problem == Writing)
                {
                    // A later failed write matters too. Don't replace the instructions for repair.
                    Interlocked.CompareExchange(ref _news, $"{Writing}: {e.Message}", null);
                }
            }
            else
            {
                _news = $"{problem ?? Writing}: {e.Message}";
            }

            return false;
        }
    }

    private void Prepare(SqliteConnection db)
    {
        using var version = Command(db, "PRAGMA user_version");
        var made = (long)version.ExecuteScalar()!;
        if (made > 4)
        {
            throw new SqliteException("This history was made by a newer AppleCat.", 1);
        }

        using (var mode = Command(db, "PRAGMA journal_mode = WAL; PRAGMA secure_delete = ON; PRAGMA synchronous = NORMAL;"))
        {
            mode.ExecuteNonQuery();
        }

        // All of it or nothing: half of it would never be finished by the next start.
        using var changes = db.BeginTransaction();
        if (made == 1)
        {
            // The first version kept no events, and so no levels.
            using var change = Command(db, "ALTER TABLE lines ADD COLUMN level INTEGER NOT NULL DEFAULT 0");
            change.ExecuteNonQuery();
        }

        if (made is 1 or 2)
        {
            using var change = Command(db, "ALTER TABLE lines ADD COLUMN relayed_by TEXT NOT NULL DEFAULT ''");
            change.ExecuteNonQuery();
        }

        if (made is > 0 and < 4)
        {
            using var change = Command(db, "ALTER TABLE lines ADD COLUMN secrecy INTEGER NOT NULL DEFAULT 0; PRAGMA user_version = 4");
            change.ExecuteNonQuery();
        }

        if (made > 0 && Number(db, "SELECT COUNT(*) FROM pragma_table_info('lines') WHERE name = 'plain'") == 0)
        {
            using var change = Command(db, """
                ALTER TABLE lines ADD COLUMN plain TEXT;
                DROP TRIGGER IF EXISTS line_added;
                DROP TRIGGER IF EXISTS line_removed;
                DROP TRIGGER IF EXISTS line_changed;
                """);
            change.ExecuteNonQuery();
        }

        using (var index = Command(db, "SELECT sql FROM sqlite_master WHERE name = 'once_by_text'"))
        {
            // It left out what kind of line it is, so a message and an action with one text were one. An older AppleCat can use the new one too.
            if (index.ExecuteScalar() is string before && !before.Contains("kind", StringComparison.Ordinal))
            {
                using var change = Command(db, "DROP INDEX once_by_text");
                change.ExecuteNonQuery();
            }
        }

        using var command = Command(db, """
            CREATE TABLE IF NOT EXISTS lines (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                network TEXT NOT NULL,
                conversation TEXT NOT NULL,
                time INTEGER NOT NULL,
                kind INTEGER NOT NULL,
                sender TEXT NOT NULL,
                text TEXT NOT NULL,
                message_id TEXT,
                reply_to TEXT,
                is_own INTEGER NOT NULL,
                is_mention INTEGER NOT NULL,
                only_for TEXT NOT NULL,
                is_deleted INTEGER NOT NULL,
                level INTEGER NOT NULL DEFAULT 0,
                relayed_by TEXT NOT NULL DEFAULT '',
                secrecy INTEGER NOT NULL DEFAULT 0,
                plain TEXT
            );
            CREATE TABLE IF NOT EXISTS indexed_lines (last INTEGER NOT NULL);
            INSERT INTO indexed_lines SELECT 0 WHERE NOT EXISTS (SELECT 1 FROM indexed_lines);
            CREATE TABLE IF NOT EXISTS forgetting (id INTEGER PRIMARY KEY, pack INTEGER NOT NULL DEFAULT 0);
            CREATE TEMP VIEW IF NOT EXISTS kept_lines AS
                SELECT * FROM lines WHERE id NOT IN (SELECT id FROM forgetting);
            CREATE TABLE IF NOT EXISTS bookmarks (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                network TEXT NOT NULL,
                conversation TEXT NOT NULL,
                place TEXT NOT NULL,
                time INTEGER NOT NULL,
                kind INTEGER NOT NULL,
                sender TEXT NOT NULL,
                text TEXT NOT NULL,
                note TEXT NOT NULL,
                UNIQUE (network, conversation, time, sender, text)
            );
            CREATE INDEX IF NOT EXISTS by_time ON lines (network, conversation, time);
            CREATE INDEX IF NOT EXISTS gone ON lines (network, conversation) WHERE is_deleted <> 0;
            CREATE INDEX IF NOT EXISTS newest ON lines (network, time) WHERE is_own = 0 AND kind <= 2;
            CREATE INDEX IF NOT EXISTS mentions ON lines (time) WHERE is_mention = 1;
            CREATE UNIQUE INDEX IF NOT EXISTS once_by_id ON lines (network, conversation, message_id) WHERE message_id IS NOT NULL;
            CREATE UNIQUE INDEX IF NOT EXISTS once_by_text ON lines (network, conversation, time, sender, text, kind) WHERE message_id IS NULL;
            PRAGMA user_version = 4;
            """);
        command.ExecuteNonQuery();

        _canSearch = _canSearch && Number(db, "SELECT sqlite_compileoption_used('ENABLE_FTS5')") != 0;
        PrepareSearch(db, _canSearch);

        // The unique indexes still see a line that is waiting to be deleted. If the
        // same message comes again, finish deleting just that row before storing it.
        const string MakeRoom = """
            WHEN EXISTS (SELECT 1 FROM forgetting) BEGIN
                DELETE FROM lines WHERE id = (
                    SELECT id FROM lines WHERE network = new.network AND conversation = new.conversation
                        AND message_id = new.message_id) AND id IN (SELECT id FROM forgetting);
                DELETE FROM lines WHERE new.message_id IS NULL AND id = (
                    SELECT id FROM lines WHERE network = new.network AND conversation = new.conversation
                        AND time = new.time AND sender = new.sender AND text = new.text AND kind = new.kind
                        AND message_id IS NULL) AND id IN (SELECT id FROM forgetting);
            END;
            """;
        using var room = Command(db, $"""
            CREATE TEMP TRIGGER room_for_line BEFORE INSERT ON lines {MakeRoom}
            CREATE TEMP TRIGGER room_for_echo BEFORE UPDATE OF message_id, conversation ON lines {MakeRoom}
            """);
        room.ExecuteNonQuery();
        changes.Commit();
    }

    private static void PrepareSearch(SqliteConnection db, bool canSearch)
    {
        if (!canSearch)
        {
            // On an existing history even adding a line would otherwise try to use the missing module.
            using var pause = Command(db, """
                DROP TRIGGER IF EXISTS line_added;
                DROP TRIGGER IF EXISTS line_removed;
                DROP TRIGGER IF EXISTS line_changed;
                DROP TRIGGER IF EXISTS line_indexed;
                CREATE TRIGGER IF NOT EXISTS line_without_index AFTER UPDATE OF text ON lines BEGIN
                    UPDATE lines SET plain = NULL WHERE id = new.id AND new.plain IS NOT NULL;
                END;
                """);
            pause.ExecuteNonQuery();
            return;
        }

        using var search = Command(db, """
            CREATE VIRTUAL TABLE IF NOT EXISTS words USING fts5 (
                text, content = 'lines', content_rowid = 'id', tokenize = 'unicode61 remove_diacritics 2');
            CREATE TRIGGER IF NOT EXISTS line_added AFTER INSERT ON lines BEGIN
                INSERT INTO words (rowid, text) VALUES (new.id, COALESCE(new.plain, new.text));
            END;
            CREATE TRIGGER IF NOT EXISTS line_removed AFTER DELETE ON lines BEGIN
                INSERT INTO words (words, rowid, text) VALUES ('delete', old.id, COALESCE(old.plain, old.text));
            END;
            CREATE TRIGGER IF NOT EXISTS line_changed AFTER UPDATE OF text ON lines BEGIN
                INSERT INTO words (words, rowid, text) VALUES ('delete', old.id, COALESCE(old.plain, old.text));
                INSERT INTO words (rowid, text) VALUES (new.id, new.text);
                UPDATE lines SET plain = NULL WHERE id = new.id AND new.plain IS NOT NULL;
            END;
            CREATE TRIGGER IF NOT EXISTS line_indexed AFTER UPDATE OF plain ON lines WHEN new.plain IS NOT NULL BEGIN
                INSERT INTO words (words, rowid, text) VALUES ('delete', old.id, COALESCE(old.plain, old.text));
                INSERT INTO words (rowid, text) VALUES (new.id, new.plain);
            END;
            INSERT INTO words (words, rank) VALUES ('secure-delete', 1);
            """);
        search.ExecuteNonQuery();

        // Rows may have been added, edited or deleted while the index was unavailable.
        if (Number(db, "SELECT EXISTS(SELECT 1 FROM sqlite_master WHERE name = 'line_without_index')") != 0)
        {
            using var rebuild = Command(db, """
                DROP TRIGGER line_without_index;
                INSERT INTO words (words) VALUES ('delete-all');
                INSERT INTO words (rowid, text) SELECT id, COALESCE(plain, text) FROM lines;
                """);
            rebuild.ExecuteNonQuery();
        }
    }

    private void Do(Action<SqliteConnection> action) => _work.Writer.TryWrite(db =>
    {
        if (db is not null)
        {
            Try(() => action(db), Writing);
        }
    });

    private Task<T> AskOrFailAsync<T>(Func<SqliteConnection, T> question) => Ask(question, default!, mustFinish: true);

    private Task<T> Ask<T>(Func<SqliteConnection, T> question, T otherwise, bool mustFinish = false, string problem = Reading)
    {
        var answer = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Failed()
        {
            if (mustFinish)
            {
                answer.TrySetException(new HistoryException(Problem ?? "The history is closed"));
            }
            else
            {
                answer.TrySetResult(otherwise);
            }
        }

        if (!_work.Writer.TryWrite(db =>
        {
            if (db is null || !Try(() => answer.TrySetResult(question(db)), problem))
            {
                Failed();
            }
        }))
        {
            Failed();
        }

        return answer.Task;
    }

    private static SqliteCommand Command(SqliteConnection db, string text, params (string Name, object? Value)[] values)
    {
        var command = db.CreateCommand();
#pragma warning disable CA2100 // Every text is written here; what users type goes in as values.
        command.CommandText = text;
#pragma warning restore CA2100
        foreach (var (name, value) in values)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return command;
    }

    private static StoredLine Read(SqliteDataReader reader, int at) => new(
        DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(at + 1)),
        (LineKind)reader.GetInt32(at + 2),
        reader.GetString(at + 3),
        reader.GetString(at + 4),
        reader.IsDBNull(at + 5) ? null : reader.GetString(at + 5),
        reader.IsDBNull(at + 6) ? null : reader.GetString(at + 6),
        reader.GetBoolean(at + 7),
        reader.GetBoolean(at + 8),
        reader.GetString(at + 9),
        reader.GetBoolean(at + 10),
        (Levels)reader.GetInt32(at + 11),
        reader.GetString(at + 12),
        (Secrecy)reader.GetInt32(at + 13))
    {
        Id = reader.GetInt64(at),
    };
}
