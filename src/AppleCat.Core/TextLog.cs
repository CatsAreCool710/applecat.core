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
using System.Threading.Channels;
using AppleCat.Irc.Text;

namespace AppleCat.Core;

/// <summary>
/// Writes conversations to plain text files, a folder for each network, for reading and searching
/// with other programs. One task does the writing, so nothing waits for the disk.
/// </summary>
internal sealed class TextLog : IAsyncDisposable
{
    private readonly Channel<Entry> _work = Channel.CreateUnbounded<Entry>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Task _worker;
    private string? _problem;
    private int _caughtUp;
    private int _wasFull;

    // One queue per log, so one file that stays locked can't hold up another.
    private readonly Dictionary<string, Queue<(string Text, long MostBytes, int Lines)>> _waiting = new(StringComparer.OrdinalIgnoreCase);
    private int _lines;

    public TextLog() => _worker = Task.Run(WorkAsync);

    private readonly record struct Entry(string Conversation, string Path, string Text, DateTime Day, bool HasMarks, long MostBytes, DateTimeOffset? ForgetsBefore = null,
        TaskCompletionSource<Plan>? Count = null, Plan? Deletes = null);

    internal sealed record Plan(DateTimeOffset Before, string[] Paths);

    /// <summary>The logs that are open, with the newest day in each. Only the writer uses it.</summary>
    private readonly Dictionary<string, (DateTime Day, bool HasMarks)> _open = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The log that each conversation goes to now. With one for each day, the old ones are closed.</summary>
    private readonly Dictionary<string, string> _current = [];

    /// <summary>The file that lists every text file that was written here, or null to know only those since the start.</summary>
    public string? ListPath { get; set; }

    /// <summary>The list as it was once, which had every file that something was added to.</summary>
    private string? OldListPath => ListPath is { } list ? Path.Combine(Path.GetDirectoryName(list)!, "log-files.txt") : null;

    /// <summary>The files that were written here. Only the writer uses it.</summary>
    private HashSet<string>? _written;

    /// <summary>Deletes the files that had no new line since then. Never one that wasn't written here.</summary>
    public void Forget(DateTimeOffset before) => _work.Writer.TryWrite(new Entry("", "", "", default, false, 0, before));

    internal Task<Plan> CountAsync(DateTimeOffset before)
    {
        var answer = new TaskCompletionSource<Plan>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_work.Writer.TryWrite(new Entry("", "", "", default, false, 0, before, answer)))
        {
            answer.SetException(new HistoryException("The log is closed"));
        }

        return answer.Task;
    }

    internal void Forget(Plan plan) => _work.Writer.TryWrite(new Entry("", "", "", default, false, 0, plan.Before, Deletes: plan));

    private HashSet<string> Written()
    {
        if (_written is null)
        {
            var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (ListPath is { } list && File.Exists(list))
            {
                written.UnionWith(File.ReadAllLines(list).Where(l => l.Length > 0));
            }
            else if (OldListPath is { } older && File.Exists(older))
            {
                // It has files too that were there before, and nothing tells which. None of them is ever deleted.
                File.WriteAllLines(ListPath!, []);
                File.Delete(older);
            }

            _written = written;
        }

        return _written;
    }

    private void DeleteOld(Entry request)
    {
        try
        {
            var written = Written();
            var before = request.ForgetsBefore!.Value;
            bool IsOld(string path) => File.Exists(path) && File.GetLastWriteTimeUtc(path) < before.UtcDateTime;
            if (request.Count is { } answer)
            {
                answer.SetResult(new Plan(before, written.Where(IsOld).ToArray()));
                return;
            }

            // A log may have been added to since the question was asked.
            var gone = request.Deletes is { } plan ? plan.Paths.Where(f => written.Contains(f) && IsOld(f)).ToList()
                : written.Where(f => !File.Exists(f) || IsOld(f)).ToList();
            foreach (var file in gone)
            {
                try
                {
                    if (File.Exists(file))
                    {
                        File.Delete(file);
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // Something else has it open. The others can go, and this one the next time.
                    continue;
                }

                written.Remove(file);

                // The place that a log goes on in is found again.
                _parts.Clear();
                _open.Remove(file);
            }

            if (gone.Count > 0 && ListPath is { } list)
            {
                File.WriteAllLines(list, written);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            if (request.Count is { } answer)
            {
                answer.SetException(new HistoryException(e.Message));
            }
            else
            {
                _problem = e.Message;
            }
        }
    }

    /// <summary>What went wrong since this was last asked, or null.</summary>
    public string? TakeProblem()
    {
        var problem = Interlocked.Exchange(ref _problem, null);
        return Interlocked.Exchange(ref _wasFull, 0) != 0 ? "10,000 lines had to wait. Further lines couldn't be kept" : problem;
    }

    public bool TakeRecovery() => Interlocked.Exchange(ref _caughtUp, 0) != 0;

    public void Add(LogStyle style, string network, string conversation, StoredLine line) =>
        _work.Writer.TryWrite(new Entry(
            $"{network}\n{conversation}\n{style.Name}", style.PathOf(network, conversation, line.Time),
            Write(line, style.Time, style.KeepsFormatting, style.PlaceOf(network, conversation)), line.Time.ToLocalTime().Date, style.HasMarks, style.MostBytes));

    public async ValueTask DisposeAsync()
    {
        _work.Writer.TryComplete();
        await _worker.ConfigureAwait(false);
    }

    /// <summary>A line as it is in a log.</summary>
    public static string Write(StoredLine line, string time = LogStyle.UsualTime, bool keepsFormatting = false, string place = "")
    {
        var when = time.Length == 0 ? "" : line.Time.ToLocalTime().DateTime.ToString(time, CultureInfo.InvariantCulture) + " ";
        when += place.Length == 0 ? "" : FormattedText.Strip(place).ReplaceLineEndings(" ") + " ";
        return when + Say(line, keepsFormatting);
    }

    /// <summary>The same without the time.</summary>
    internal static string Say(StoredLine line, bool keepsFormatting)
    {
        // A line end in a message would look like a line that someone else wrote.
        var text = (keepsFormatting ? line.Text : FormattedText.Strip(line.Text)).ReplaceLineEndings(" ");
        var sender = line.RelayedBy.Length > 0 ? $"{line.Sender} via {line.RelayedBy}" : line.Sender;
        return line.Kind switch
        {
            LineKind.Message => $"<{line.OnlyFor}{sender}> {text}",
            LineKind.Action => $"* {sender} {text}",
            LineKind.Notice => $"-{sender}- {text}",
            _ => $"-!- {text}",
        };
    }

    /// <summary>
    /// A name that every system takes for a file. Others choose these names, so nothing in one may
    /// lead out of the folder.
    /// </summary>
    internal static string FileName(string name)
    {
        var text = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            text.Append(c < ' ' || "\\/:*?\"<>|".Contains(c, StringComparison.Ordinal) ? '_' : c);
        }

        // Windows drops dots and spaces at the end, and has names of its own whatever comes after a dot.
        while (text.Length > 0 && text[^1] is '.' or ' ')
        {
            text[^1] = '_';
        }

        var made = text.ToString();
        var stem = made.Split('.')[0].TrimEnd().ToUpperInvariant();
        if (made.Length == 0 || stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
            || (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) && char.IsDigit(stem[3])))
        {
            made = "_" + made;
        }

        return made.Length > 120 ? made[..120] : made;
    }

    private async Task WorkAsync()
    {
        while (await _work.Reader.WaitToReadAsync().ConfigureAwait(false))
        {
            var texts = new Dictionary<string, StringBuilder>(StringComparer.OrdinalIgnoreCase);
            var most = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            Entry? request = null;
            for (var i = 0; i < 1000 && _work.Reader.TryRead(out var entry); i++)
            {
                if (entry.ForgetsBefore is not null)
                {
                    request = entry;
                    break;
                }

                StringBuilder TextOf(string path)
                {
                    if (!texts.TryGetValue(path, out var text))
                    {
                        texts[path] = text = new StringBuilder();
                    }

                    return text;
                }

                most[entry.Path] = entry.MostBytes;
                Mark(TextOf, entry);
                TextOf(entry.Path).Append(entry.Text).Append(Environment.NewLine);
            }

            if (texts.Count > 0)
            {
                await RetryAsync().ConfigureAwait(false);
            }

            foreach (var (path, text) in texts)
            {
                await AppendAsync(path, text.ToString(), most.GetValueOrDefault(path)).ConfigureAwait(false);
            }

            if (request is { } pending)
            {
                DeleteOld(pending);
            }
        }

        await RetryAsync().ConfigureAwait(false);
        foreach (var (path, _) in _open.Where(o => o.Value.HasMarks))
        {
            await AppendAsync(path, $"--- Log closed {MarkTime(DateTime.Now)}{Environment.NewLine}", 0).ConfigureAwait(false);
        }
    }

    private void Mark(Func<string, StringBuilder> textOf, Entry entry)
    {
        if (_current.TryGetValue(entry.Conversation, out var old) && !old.Equals(entry.Path, StringComparison.OrdinalIgnoreCase))
        {
            if (_open.TryGetValue(old, out var its) && its.Day > entry.Day)
            {
                // From before, such as what a bouncer kept. The newer log stays open.
                return;
            }

            _current[entry.Conversation] = entry.Path;
            if (!_current.ContainsValue(old) && _open.Remove(old, out its) && its.HasMarks)
            {
                textOf(old).Append("--- Log closed ").Append(MarkTime(DateTime.Now)).Append(Environment.NewLine);
            }
        }

        _current[entry.Conversation] = entry.Path;
        var text = textOf(entry.Path);
        var isOpen = _open.TryGetValue(entry.Path, out var last);
        if (entry.HasMarks && !isOpen)
        {
            text.Append("--- Log opened ").Append(MarkTime(DateTime.Now)).Append(Environment.NewLine);
        }

        // What a bouncer plays from before is no new day.
        if (entry.HasMarks && isOpen && entry.Day > last.Day)
        {
            text.Append("--- Day changed ").Append(entry.Day.ToString("ddd MMM dd yyyy", CultureInfo.InvariantCulture)).Append(Environment.NewLine);
        }

        _open[entry.Path] = (isOpen && last.Day > entry.Day ? last.Day : entry.Day, entry.HasMarks);
    }

    private static string MarkTime(DateTime time) => time.ToString("ddd MMM dd HH:mm:ss yyyy", CultureInfo.InvariantCulture);

    /// <summary>The number of the newest file for each log that got too big for one.</summary>
    private readonly Dictionary<string, int> _parts = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The file that a log goes on in: "cats.log", and when that is full, "cats (2).log" and so on.</summary>
    private string PartOf(string path, long mostBytes)
    {
        string Part(int number) => number < 2 ? path
            : Path.Combine(Path.GetDirectoryName(path)!, $"{Path.GetFileNameWithoutExtension(path)} ({number}){Path.GetExtension(path)}");
        if (!_parts.TryGetValue(path, out var part))
        {
            for (part = 1; File.Exists(Part(part + 1)); part++)
            {
            }
        }

        if (mostBytes > 0 && new FileInfo(Part(part)) is { Exists: true } file && file.Length >= mostBytes)
        {
            part++;
        }

        _parts[path] = part;
        return Part(part);
    }

    private async Task RetryAsync()
    {
        if (_lines == 0)
        {
            return;
        }

        foreach (var (path, parts) in _waiting.ToList())
        {
            while (parts.TryPeek(out var part) && await TryAppendAsync(path, part.Text, part.MostBytes).ConfigureAwait(false))
            {
                parts.Dequeue();
                _lines -= part.Lines;
            }

            if (parts.Count == 0)
            {
                _waiting.Remove(path);
            }
        }

        if (_lines == 0)
        {
            Interlocked.Exchange(ref _caughtUp, 1);
        }
    }

    private async Task AppendAsync(string path, string text, long mostBytes)
    {
        const int MostLines = 10_000;
        if (!_waiting.TryGetValue(path, out var parts) && await TryAppendAsync(path, text, mostBytes).ConfigureAwait(false))
        {
            return;
        }

        Interlocked.Exchange(ref _caughtUp, 0);
        var lines = text.AsSpan().Count('\n');
        if (_lines + lines > MostLines)
        {
            Interlocked.Exchange(ref _wasFull, 1);
            if (_lines == MostLines)
            {
                return;
            }

            lines = MostLines - _lines;
            var end = 0;
            for (var i = 0; i < lines; i++)
            {
                end = text.IndexOf('\n', end) + 1;
            }

            text = text[..end];
        }

        parts ??= _waiting[path] = new();
        parts.Enqueue((text, mostBytes, lines));
        _lines += lines;
    }

    private async Task<bool> TryAppendAsync(string path, string text, long mostBytes)
    {
        var wrote = false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var file = PartOf(path, mostBytes);
            var isNew = !File.Exists(file);
            if (isNew)
            {
                PrivateFile.Prepare(file);
            }

            await File.AppendAllTextAsync(file, text).ConfigureAwait(false);
            wrote = true;

            // A file that was there before has something in it that isn't from here, so it is never deleted.
            if (isNew && Written().Add(file) && ListPath is { } list && Directory.Exists(Path.GetDirectoryName(list)))
            {
                await File.AppendAllTextAsync(list, file + Environment.NewLine).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            _problem = e.Message;
        }

        // A failure writing the list of files mustn't put the same lines in the log twice.
        return wrote;
    }
}

/// <summary>Reads a time or a day as people type it.</summary>
public static class TypedTime
{
    private static readonly string[] Days = ["yyyy-M-d", "yyyy/M/d", "yyyy.M.d"];
    private static readonly string[] Hours = ["H:mm", "H:mm:ss", "h:mmtt", "h:mm tt", "htt", "h tt"];

    /// <summary>A time where the user is. Of an hour that comes twice when the clocks go back, the first.</summary>
    internal static DateTimeOffset First(DateTime at, TimeZoneInfo zone) => new(at, zone.IsAmbiguousTime(at) ? zone.GetAmbiguousTimeOffsets(at).Max() : zone.GetUtcOffset(at));

    private static TimeSpan? TimeOf(string text) => DateTime.TryParseExact(text.Trim(), Hours, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? at.TimeOfDay : null;

    /// <summary>
    /// 18:30, 9pm, tomorrow 9:00, friday 18:00, 12-31 18:00 or 2026-12-31 18:00: the next one after
    /// <paramref name="now"/>. Null for what is over or is no time, and for a day without an hour.
    /// </summary>
    internal static DateTimeOffset? Coming(string text, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        text = text.Trim();
        var here = TimeZoneInfo.ConvertTime(now, zone).DateTime;
        if (TimeOf(text) is { } only)
        {
            return Next([here.Date, here.Date.AddDays(1)], only);
        }

        var space = text.IndexOf(' ', StringComparison.Ordinal);
        return space > 0 && TimeOf(text[(space + 1)..]) is { } time ? Next(DaysOf(text[..space]), time) : null;

        DateTimeOffset? Next(IEnumerable<DateTime> days, TimeSpan at) =>
            days.Select(d => First(DateTime.SpecifyKind(d + at, DateTimeKind.Unspecified), zone)).Where(t => t > now).Select(t => (DateTimeOffset?)t).FirstOrDefault();

        IEnumerable<DateTime> DaysOf(string t)
        {
            if (t.Equals("today", StringComparison.OrdinalIgnoreCase))
            {
                return [here.Date];
            }

            if (t.Equals("tomorrow", StringComparison.OrdinalIgnoreCase))
            {
                return [here.Date.AddDays(1)];
            }

            if (DateTime.TryParseExact(t, Days, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            {
                return [day];
            }

            var years = Enumerable.Range(here.Year, 2).Select(y => DateTime.TryParseExact(y + "-" + t.Replace('/', '-'), "yyyy-M-d", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : (DateTime?)null);
            return [.. years.OfType<DateTime>(), .. Enumerable.Range(0, 8).Select(d => here.Date.AddDays(d)).Where(d => t.Length >= 3
                && (d.DayOfWeek.ToString().Equals(t, StringComparison.OrdinalIgnoreCase) || d.DayOfWeek.ToString()[..3].Equals(t, StringComparison.OrdinalIgnoreCase)))];
        }
    }

    /// <summary>
    /// 14:05, 2:05 pm, 2026-11-30, 11-30, today, yesterday, a day of the week, or a day and a time.
    /// Those without a year or a day are the last that were, before <paramref name="now"/>.
    /// </summary>
    public static DateTimeOffset? Parse(string text, DateTimeOffset now, TimeZoneInfo? zone = null) => Parse(text, now, zone ?? TimeZoneInfo.Local, out _);

    internal static DateTimeOffset? Parse(string text, DateTimeOffset now, TimeZoneInfo zone, out bool hasTime)
    {
        hasTime = true;
        text = text.Trim();
        var here = TimeZoneInfo.ConvertTime(now, zone).DateTime;
        if (TimeOf(text) is { } only)
        {
            var at = here.Date + only;
            return Make(at > here ? at.AddDays(-1) : at);
        }

        if (DayOf(text) is { } whole)
        {
            hasTime = false;
            return Make(whole);
        }

        for (var i = text.IndexOf(' ', StringComparison.Ordinal); i > 0; i = text.IndexOf(' ', i + 1))
        {
            if (DayOf(text[..i]) is { } day && TimeOf(text[(i + 1)..]) is { } time)
            {
                return Make(day + time);
            }
        }

        if (!DateTime.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.None, out var other))
        {
            return null;
        }

        hasTime = other.TimeOfDay != TimeSpan.Zero || text.Contains(':', StringComparison.Ordinal);
        return Make(other);

        // An hour that the clocks skipped in spring is taken as if they hadn't.
        DateTimeOffset Make(DateTime at) => new(DateTime.SpecifyKind(at, DateTimeKind.Unspecified), zone.GetUtcOffset(at));

        DateTime? DayOf(string t)
        {
            t = t.Trim();
            if (t.Equals("today", StringComparison.OrdinalIgnoreCase))
            {
                return here.Date;
            }

            if (t.Equals("yesterday", StringComparison.OrdinalIgnoreCase))
            {
                return here.Date.AddDays(-1);
            }

            if (DateTime.TryParseExact(t, Days, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            {
                return day;
            }

            if (DateTime.TryParseExact(here.Year + "-" + t.Replace('/', '-'), "yyyy-M-d", CultureInfo.InvariantCulture, DateTimeStyles.None, out day))
            {
                return day > here ? day.AddYears(-1) : day;
            }

            for (var back = 0; t.Length >= 3 && back < 7; back++)
            {
                var name = here.Date.AddDays(-back).DayOfWeek.ToString();
                if (name.Equals(t, StringComparison.OrdinalIgnoreCase) || name[..3].Equals(t, StringComparison.OrdinalIgnoreCase))
                {
                    return here.Date.AddDays(-back);
                }
            }

            return null;
        }
    }
}
