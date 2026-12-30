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
using System.Text.RegularExpressions;

namespace AppleCat.Core;

/// <summary>How <see cref="Phrases.Duration"/> writes a time.</summary>
public enum DurationStyle
{
    /// <summary>2 days and 3 hours.</summary>
    Words,

    /// <summary>2d 3h.</summary>
    Brief,

    /// <summary>2d 3h 4m 5s.</summary>
    Exact,

    /// <summary>1:23:45, as players show it.</summary>
    Clock,
}

/// <summary>How <see cref="Phrases.Size"/> counts.</summary>
public enum SizeStyle
{
    /// <summary>GB, counted in 1000s as on the box.</summary>
    Thousands,

    /// <summary>GB, counted in 1024s as Windows does.</summary>
    Windows,

    /// <summary>GiB, which are the same and say so.</summary>
    Binary,
}

/// <summary>
/// Numbers, times and lists as people say them, for scripts and plugins. They are the same for
/// everyone, whatever the computer's language is, as they often go to others.
/// </summary>
public static partial class Phrases
{
    private static readonly CultureInfo _culture = CultureInfo.InvariantCulture;

    /// <summary>
    /// A text from elsewhere, such as the title of a page or a song, as plain words on one line: without colors and
    /// formatting, signs that turn the direction of what follows, control characters and spaces without width. Those
    /// that some scripts and emoji need stay, such as the joiners. Use it for whatever goes into a message or a
    /// variable and wasn't written by the user.
    /// </summary>
    public static string Plain(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Unseen().Replace(LineEnds().Replace(Irc.Text.FormattedText.Strip(text), " "), "");
    }

    [GeneratedRegex(@"[\t-\r\u0085\u2028\u2029]+", RegexOptions.CultureInvariant)]
    private static partial Regex LineEnds();

    [GeneratedRegex(@"[\p{Cc}\u200B\u202A-\u202E\u2060-\u2064\u2066-\u2069\uFEFF]", RegexOptions.CultureInvariant)]
    private static partial Regex Unseen();

    /// <summary>1 room, 5 rooms, 5,445 rooms. <paramref name="many"/> is for words that get more than an s, such as entries.</summary>
    public static string Count(long count, string one, string? many = null) => $"{count.ToString("#,0", _culture)} {(count == 1 ? one : many ?? one + "s")}";

    /// <summary>a, a and b, or a, b and c.</summary>
    public static string Join(IEnumerable<string> all, string last = "and")
    {
        ArgumentNullException.ThrowIfNull(all);
        var them = all.ToList();
        return them.Count < 2 ? string.Concat(them) : $"{string.Join(", ", them[..^1])} {last} {them[^1]}";
    }

    /// <summary>23.4, or 23 when there is nothing after the point. Never minus zero.</summary>
    public static string Number(double value, int decimals = 1)
    {
        decimals = Math.Clamp(decimals, 0, 15);
        return (Math.Round(value, decimals, MidpointRounding.AwayFromZero) + 0.0).ToString(decimals == 0 ? "#,0" : "#,0." + new string('#', decimals), _culture);
    }

    /// <summary>950, 12.4K, 3.1M or 2B.</summary>
    public static string Brief(double value) => Math.Abs(value) switch
    {
        < 1000 => Number(value, 0),
        < 999_950 => Number(value / 1000) + "K",
        < 999_950_000 => Number(value / 1_000_000) + "M",
        _ => Number(value / 1_000_000_000) + "B",
    };

    /// <summary>51%, for a number up to 100.</summary>
    public static string Percent(double value, int decimals = 0) => Number(value, decimals) + "%";

    /// <summary>850 bytes, 1.5 MB, 32 GB or 1.8 TB.</summary>
    public static string Size(double bytes, SizeStyle style = SizeStyle.Thousands, int decimals = 1)
    {
        var step = style == SizeStyle.Thousands ? 1000.0 : 1024;
        if (Math.Abs(bytes) < step)
        {
            return Count((long)bytes, "byte");
        }

        const string Units = "KMGTPE";
        var unit = -1;
        var last = Math.Pow(10, -Math.Clamp(decimals, 0, 15)) / 2;
        while (unit < Units.Length - 1 && (unit < 0 || Math.Abs(bytes) >= step - last))
        {
            bytes /= step;
            unit++;
        }

        return $"{Number(bytes, decimals)} {Units[unit]}{(style == SizeStyle.Binary ? "iB" : "B")}";
    }

    /// <summary>2 days and 3 hours, or as the style says. All but <see cref="DurationStyle.Exact"/> and <see cref="DurationStyle.Clock"/> have the two longest parts.</summary>
    public static string Duration(TimeSpan time, DurationStyle style = DurationStyle.Words)
    {
        time = time.Duration();
        if (style == DurationStyle.Clock)
        {
            return time.TotalHours >= 1 ? string.Create(_culture, $"{(long)time.TotalHours}:{time:mm\\:ss}") : time.ToString(@"m\:ss", _culture);
        }

        (int Count, string Letter, string Word)[] parts = [(time.Days, "d", "day"), (time.Hours, "h", "hour"), (time.Minutes, "m", "minute"), (time.Seconds, "s", "second")];
        var first = Math.Max(0, Array.FindIndex(parts, p => p.Count > 0) is var at && at < 0 ? 3 : at);
        var shown = style == DurationStyle.Exact ? parts[first..] : parts[first..Math.Min(first + 2, 4)].Where((p, i) => i == 0 || p.Count > 0);
        return style == DurationStyle.Words ? string.Join(" and ", shown.Select(p => Count(p.Count, p.Word))) : string.Join(' ', shown.Select(p => p.Count.ToString(_culture) + p.Letter));
    }

    /// <summary>
    /// How long 10m, 1h30m, "2 days and 3 hours" or 90 is, or null when a text says nothing like that. A
    /// number alone counts in <paramref name="unit"/>: s, m, h, d or w.
    /// </summary>
    public static TimeSpan? ReadDuration(string text, string unit = "m")
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(unit);
        var parts = DurationParts().Match(text);
        if (!parts.Success)
        {
            return null;
        }

        var seconds = 0.0;
        foreach (var (number, word) in parts.Groups["number"].Captures.Zip(parts.Groups["unit"].Captures, (n, u) => (n.Value, u.Value.Length > 0 ? u.Value : unit)))
        {
            seconds += double.Parse(number, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture)
                * char.ToLowerInvariant(word[0]) switch { 'w' => 604800, 'd' => 86400, 'h' => 3600, 'm' => 60, _ => 1 };
        }

        // More than a century is a slip of the finger.
        return seconds <= 100 * 366 * 86400.0 ? TimeSpan.FromSeconds(seconds) : null;
    }

    // Only the last number may be without a unit, as in 1h30.
    [GeneratedRegex(@"^\s*(?:(?<number>[0-9]+(?:\.[0-9]+)?)\s*(?<unit>w|weeks?|d|days?|h|hrs?|hours?|m|mins?|minutes?|s|secs?|seconds?)(?![a-z])(?:\s*,)?(?:\s*and\b)?\s*|(?<number>[0-9]+(?:\.[0-9]+)?)(?<unit>)\s*$)+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DurationParts();

    /// <summary>just now, 5 minutes ago, 3 hours ago or 2 days ago.</summary>
    public static string Ago(TimeSpan time) => time switch
    {
        { TotalMinutes: < 1 } => "just now",
        { TotalHours: < 1 } => Count((long)time.TotalMinutes, "minute") + " ago",
        { TotalDays: < 1 } => Count((long)time.TotalHours, "hour") + " ago",
        _ => Count((long)time.TotalDays, "day") + " ago",
    };

    /// <summary>23.4°C, 74.1°F, or with "both" 23.4°C (74.1°F). It is given in Celsius.</summary>
    public static string Temperature(double celsius, string unit = "C", int decimals = 1) => unit?.ToUpperInvariant() switch
    {
        "F" => $"{Number((celsius * 1.8) + 32, decimals)}°F",
        "BOTH" => $"{Temperature(celsius, "C", decimals)} ({Temperature(celsius, "F", decimals)})",
        _ => $"{Number(celsius, decimals)}°C",
    };
}
