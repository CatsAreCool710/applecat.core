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
using System.Text.RegularExpressions;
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

    /// <summary>Named after a pattern of the user's.</summary>
    Pattern,
}

/// <summary>What the text logs are called and look like.</summary>
public sealed record LogStyle(string Folder, LogFiles Files = LogFiles.One)
{
    public const string UsualPattern = "{network}/{name}/{year}-{month}.log";
    public const string UsualTime = "yyyy-MM-dd HH:mm:ss";

    private static readonly string[] Words = ["network", "name", "year", "month", "day"];

    /// <summary>Folders and a file name, with {network}, {name}, {year}, {month} and {day}.</summary>
    public string Pattern { get; init; } = UsualPattern;

    /// <summary>The time before each line, or nothing for none.</summary>
    public string Time { get; init; } = UsualTime;

    /// <summary>Keeps the characters for colors, bold and the like.</summary>
    public bool KeepsFormatting { get; init; }

    /// <summary>Writes a line when a log is opened or closed, and when a new day starts in it.</summary>
    public bool HasMarks { get; init; }

    public static LogStyle Of(Preferences preferences, string folder)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        return new LogStyle(folder, preferences.LogFiles)
        {
            Pattern = preferences.LogPattern,
            Time = preferences.LogTime,
            KeepsFormatting = preferences.LogsFormatting,
            HasMarks = preferences.LogsMarks,
        };
    }

    /// <summary>Why a pattern can't name files, or null when it can.</summary>
    public static string? WhyNotPattern(string pattern)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        var parts = pattern.Split('{', '}');
        for (var i = 1; i < parts.Length; i += 2)
        {
            if (!Words.Contains(parts[i], StringComparer.OrdinalIgnoreCase))
            {
                return $"There is no {{{parts[i]}}}. There are {string.Join(", ", Words.Select(w => $"{{{w}}}"))}";
            }
        }

        return parts.Length % 2 == 0 ? "A { in the file name has no }"
            : !pattern.Contains("{name}", StringComparison.OrdinalIgnoreCase) ? "The file name needs {name}, or all conversations would go to one file"
            : Path.IsPathRooted(pattern) ? "The file name goes in the log folder, so it can't start with a drive or a slash"
            : pattern[^1] is '/' or '\\' ? "The file name can't end with a slash" : null;
    }

    /// <summary>Why something can't be the time in a log, or null when it can.</summary>
    public static string? WhyNotTime(string pattern)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        try
        {
            _ = pattern.Length == 0 ? "" : DateTime.UnixEpoch.ToString(pattern, CultureInfo.InvariantCulture);
            return null;
        }
        catch (FormatException)
        {
            return $"{pattern} isn't a pattern for a time";
        }
    }

    internal string PathOf(string network, string conversation, DateTimeOffset time)
    {
        var when = time.ToLocalTime();
        string When(string format) => when.ToString(format, CultureInfo.InvariantCulture);
        if (Files != LogFiles.Pattern)
        {
            var name = TextLog.FileName(conversation);
            return Files switch
            {
                LogFiles.Month => Path.Combine(Folder, TextLog.FileName(network), name, When("yyyy-MM") + ".log"),
                LogFiles.Day => Path.Combine(Folder, TextLog.FileName(network), name, When("yyyy-MM-dd") + ".log"),
                _ => Path.Combine(Folder, TextLog.FileName(network), name + ".log"),
            };
        }

        // Cut into folders first, so that a slash in a name of someone's choosing makes none.
        var path = Folder;
        foreach (var part in Pattern.Split('/', '\\').Where(p => p.Length > 0))
        {
            path = Path.Combine(path, TextLog.FileName(Regex.Replace(part, @"\{(\w+)\}", m => m.Groups[1].Value.ToUpperInvariant() switch
            {
                "NETWORK" => network,
                "NAME" => conversation,
                "YEAR" => When("yyyy"),
                "MONTH" => When("MM"),
                "DAY" => When("dd"),
                _ => m.Value,
            })));
        }

        return path;
    }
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

    private readonly record struct Entry(string Conversation, string Path, string Text, DateTime Day, bool HasMarks);

    /// <summary>The logs that are open, with the newest day in each. Only the writer uses it.</summary>
    private readonly Dictionary<string, (DateTime Day, bool HasMarks)> _open = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The log that each conversation goes to now. With one for each day, the old ones are closed.</summary>
    private readonly Dictionary<string, string> _current = [];

    /// <summary>What went wrong since this was last asked, or null.</summary>
    public string? TakeProblem() => Interlocked.Exchange(ref _problem, null);

    public void Add(LogStyle style, string network, string conversation, StoredLine line) =>
        _work.Writer.TryWrite(new Entry(
            $"{network}\n{conversation}", style.PathOf(network, conversation, line.Time), Write(line, style.Time, style.KeepsFormatting), line.Time.ToLocalTime().Date, style.HasMarks));

    public async ValueTask DisposeAsync()
    {
        _work.Writer.TryComplete();
        await _worker.ConfigureAwait(false);
    }

    /// <summary>A line as it is in a log. The form is the one that is common.</summary>
    public static string Write(StoredLine line, string time = LogStyle.UsualTime, bool keepsFormatting = false)
    {
        // A line end in a message would look like a line that someone else wrote.
        var text = (keepsFormatting ? line.Text : FormattedText.Strip(line.Text)).ReplaceLineEndings(" ");
        var sender = line.RelayedBy.Length > 0 ? $"{line.Sender} via {line.RelayedBy}" : line.Sender;
        var when = time.Length == 0 ? "" : line.Time.ToLocalTime().DateTime.ToString(time, CultureInfo.InvariantCulture) + " ";
        return when + line.Kind switch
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
            for (var i = 0; i < 1000 && _work.Reader.TryRead(out var entry); i++)
            {
                StringBuilder TextOf(string path)
                {
                    if (!texts.TryGetValue(path, out var text))
                    {
                        texts[path] = text = new StringBuilder();
                    }

                    return text;
                }

                Mark(TextOf, entry);
                TextOf(entry.Path).Append(entry.Text).Append(Environment.NewLine);
            }

            foreach (var (path, text) in texts)
            {
                await AppendAsync(path, text.ToString()).ConfigureAwait(false);
            }
        }

        foreach (var (path, _) in _open.Where(o => o.Value.HasMarks))
        {
            await AppendAsync(path, $"--- Log closed {MarkTime(DateTime.Now)}{Environment.NewLine}").ConfigureAwait(false);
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

    private async Task AppendAsync(string path, string text)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.AppendAllTextAsync(path, text).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            _problem = e.Message;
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
