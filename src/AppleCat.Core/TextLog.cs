// AppleCat, an accessible IRC client for Windows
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

/// <summary>How the text logs are split up.</summary>
public enum LogFiles
{
    /// <summary>One file for each conversation.</summary>
    One,
    Month,
    Day,
}

/// <summary>
/// Writes conversations to plain text files, a folder for each network, for reading and searching
/// with other programs. One task does the writing, so nothing waits for the disk.
/// </summary>
internal sealed class TextLog : IAsyncDisposable
{
    private readonly Channel<Entry> _work = Channel.CreateUnbounded<Entry>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Task _worker;
    private string? _problem;

    public TextLog() => _worker = Task.Run(WorkAsync);

    private readonly record struct Entry(string Path, DateTimeOffset Time, string Text, bool IsHistory);

    /// <summary>What went wrong since this was last asked, or null.</summary>
    public string? TakeProblem() => Interlocked.Exchange(ref _problem, null);

    public void Add(string folder, LogFiles files, string network, string conversation, StoredLine line, bool isHistory) =>
        _work.Writer.TryWrite(new Entry(PathOf(folder, files, network, conversation, line.Time), line.Time, Write(line), isHistory));

    public async ValueTask DisposeAsync()
    {
        _work.Writer.TryComplete();
        await _worker.ConfigureAwait(false);
    }

    public static string PathOf(string folder, LogFiles files, string network, string conversation, DateTimeOffset time)
    {
        var name = FileName(conversation);
        var when = time.ToLocalTime();
        return files switch
        {
            LogFiles.Month => Path.Combine(folder, FileName(network), name, when.ToString("yyyy-MM", CultureInfo.InvariantCulture) + ".log"),
            LogFiles.Day => Path.Combine(folder, FileName(network), name, when.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".log"),
            _ => Path.Combine(folder, FileName(network), name + ".log"),
        };
    }

    /// <summary>A line as it is in a log. The form is the one that is common.</summary>
    public static string Write(StoredLine line)
    {
        var text = FormattedText.Strip(line.Text);
        var sender = line.RelayedBy.Length > 0 ? $"{line.Sender} via {line.RelayedBy}" : line.Sender;
        return line.Time.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss ", CultureInfo.InvariantCulture) + line.Kind switch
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
        // The time of the newest line in each file. What a server plays again is in there already.
        var newest = new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);
        while (await _work.Reader.WaitToReadAsync().ConfigureAwait(false))
        {
            var texts = new Dictionary<string, StringBuilder>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < 1000 && _work.Reader.TryRead(out var entry); i++)
            {
                if (!newest.TryGetValue(entry.Path, out var last))
                {
                    last = File.Exists(entry.Path) ? File.GetLastWriteTimeUtc(entry.Path) : DateTimeOffset.MinValue;
                }

                if (entry.IsHistory && entry.Time <= last)
                {
                    newest[entry.Path] = last;
                    continue;
                }

                newest[entry.Path] = entry.Time > last ? entry.Time : last;
                if (!texts.TryGetValue(entry.Path, out var text))
                {
                    texts[entry.Path] = text = new StringBuilder();
                }

                text.Append(entry.Text).Append(Environment.NewLine);
            }

            foreach (var (path, text) in texts)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    await File.AppendAllTextAsync(path, text.ToString()).ConfigureAwait(false);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    _problem = e.Message;
                }
            }
        }
    }
}

/// <summary>Reads a time or a day as people type it.</summary>
public static class TypedTime
{
    private static readonly string[] Days = ["yyyy-M-d", "yyyy/M/d", "yyyy.M.d"];
    private static readonly string[] Hours = ["H:mm", "H:mm:ss", "h:mmtt", "h:mm tt", "htt", "h tt"];

    /// <summary>
    /// 14:05, 2:05 pm, 2026-11-30, 11-30, today, yesterday, a day of the week, or a day and a time.
    /// Those without a year or a day are the last that were, before <paramref name="now"/>.
    /// </summary>
    public static DateTimeOffset? Parse(string text, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        text = text.Trim();
        var here = TimeZoneInfo.ConvertTime(now, zone).DateTime;
        if (TimeOf(text) is { } only)
        {
            var at = here.Date + only;
            return Make(at > here ? at.AddDays(-1) : at);
        }

        if (DayOf(text) is { } whole)
        {
            return Make(whole);
        }

        for (var i = text.IndexOf(' ', StringComparison.Ordinal); i > 0; i = text.IndexOf(' ', i + 1))
        {
            if (DayOf(text[..i]) is { } day && TimeOf(text[(i + 1)..]) is { } time)
            {
                return Make(day + time);
            }
        }

        return DateTime.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.None, out var other) ? Make(other) : null;

        // An hour that the clocks skipped in spring is taken as if they hadn't.
        DateTimeOffset Make(DateTime at) => new(DateTime.SpecifyKind(at, DateTimeKind.Unspecified), zone.GetUtcOffset(at));

        TimeSpan? TimeOf(string t) => DateTime.TryParseExact(t.Trim(), Hours, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? at.TimeOfDay : null;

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
