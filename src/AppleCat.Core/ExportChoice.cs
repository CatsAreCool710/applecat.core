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
using System.Globalization;

namespace AppleCat.Core;

/// <summary>What kind of file a history is written to.</summary>
public enum ExportFormat
{
    Text,

    /// <summary>A page for a web browser, with a heading for each day.</summary>
    Html,

    /// <summary>A table for a spreadsheet.</summary>
    Csv,

    /// <summary>For other programs: one line of JSON for each line.</summary>
    Json,
}

/// <summary>How often a new file is started.</summary>
public enum ExportFiles
{
    One,
    Year,
    Month,
    Day,
}

/// <summary>Which lines of a history go into a file.</summary>
[Flags]
public enum ExportKinds
{
    None = 0,

    /// <summary>Messages and notices.</summary>
    Messages = 1,
    Actions = 2,

    /// <summary>Who joined and left the channel.</summary>
    Joins = 4,
    Quits = 8,

    /// <summary>Topics, modes, nicks, kicks and the like.</summary>
    Other = 16,

    Said = Messages | Actions,
    All = Said | Joins | Quits | Other,
}

/// <summary>What of a history goes into a file, and how it looks there.</summary>
public sealed record ExportChoice
{
    public const string Unix = "unix";
    public const string Iso = "yyyy-MM-ddTHH:mm:sszzz";

    /// <summary>The times that are offered. A window shows them with <see cref="Sample"/>.</summary>
    public static ImmutableArray<string> Times { get; } =
        [LogStyle.UsualTime, "HH:mm:ss", "HH:mm", "[HH:mm]", "[HH:mm:ss]", "h:mm tt", "MMM dd HH:mm:ss", Iso, Unix, ""];

    /// <summary>Only from then on.</summary>
    public DateTimeOffset? Since { get; init; }

    /// <summary>Only what was before that.</summary>
    public DateTimeOffset? Until { get; init; }

    public ExportKinds Kinds { get; init; } = ExportKinds.All;

    /// <summary>What people said, without joins and the like.</summary>
    public bool IsOnlyMessages
    {
        get => Kinds == ExportKinds.Said;
        init => Kinds = value ? ExportKinds.Said : Kinds;
    }

    /// <summary>Leaves out where people connect from.</summary>
    public bool HidesAddresses { get; init; }

    /// <summary>Writes nick1, nick2 and so on in place of the nicks, the same for the same person everywhere, and leaves out where people connect from.</summary>
    public bool HidesNicks { get; init; }

    public ExportFormat Format { get; init; }

    public ExportFiles Files { get; init; }

    /// <summary>The time before each line: a pattern, <see cref="Unix"/>, or nothing for none.</summary>
    public string Time { get; init; } = LogStyle.UsualTime;

    public bool IsUtc { get; init; }

    /// <summary>Keeps colors, bold and the like: as the characters that they are sent with, and in a web page as they look.</summary>
    public bool KeepsFormatting { get; init; }

    /// <summary>Begins each file with what it is from and when it was written.</summary>
    public bool HasHeader { get; init; }

    /// <summary>A line where a new day starts. Without a date in the time it is always there.</summary>
    public bool MarksDays { get; init; }

    /// <summary>Everything goes in one zip file.</summary>
    public bool IsZip { get; init; }

    /// <summary>What the zip file is encrypted with, or nothing. Never kept.</summary>
    public string Password { get; init; } = "";

    public bool MakesZip => IsZip || Password.Length > 0;

    public string Ending => Format switch { ExportFormat.Html => ".html", ExportFormat.Csv => ".csv", ExportFormat.Json => ".jsonl", _ => ".txt" };

    /// <summary>The time has no date in it, so something else has to tell the day.</summary>
    internal bool NeedsDays => Time.Length > 0 && Time != Unix && !Time.Contains('d', StringComparison.Ordinal);

    /// <summary>A record shows all that it has, but a password is nobody's business.</summary>
    private bool PrintMembers(System.Text.StringBuilder text)
    {
        text.Append(CultureInfo.InvariantCulture, $"{Format}, {Files}, {Kinds}");
        return true;
    }

    /// <summary>The same for a time that is chosen from a list.</summary>
    /// <param name="range">Which time.</param>
    /// <param name="from">The first day, when it is between two.</param>
    /// <param name="to">The last day.</param>
    /// <param name="now">The time now.</param>
    /// <returns>What is wrong with one of the days, if anything is, and whether that is the last.</returns>
    public (ExportChoice Choice, string? Problem, bool IsEnd) In(ExportRange range, string from, string to, DateTimeOffset now)
    {
        var today = DayOf("today", isEnd: false, IsUtc, now)!.Value;
        if (range != ExportRange.Between)
        {
            return (this with
            {
                Until = null,
                Since = range switch
                {
                    ExportRange.Today => today,
                    ExportRange.Week => now.AddDays(-7),
                    ExportRange.Month => now.AddDays(-30),
                    ExportRange.Year => DayOf($"{today.Year}-1-1", isEnd: false, IsUtc, now),
                    _ => null,
                },
            }, null, false);
        }

        var (first, last) = (DayOf(from, isEnd: false, IsUtc, now), DayOf(to, isEnd: true, IsUtc, now));
        return first is null || last is null ? (this, string.Create(CultureInfo.InvariantCulture, $"Type a day such as {today:yyyy-MM-dd}."), first is not null)
            : last <= first ? (this, "The last day is before the first.", true) : (this with { Since = first, Until = last }, null, false);
    }

    /// <summary>When a typed day begins or, as the last one, ends. With a time, it is that. Null when it can't be read.</summary>
    internal static DateTimeOffset? DayOf(string text, bool isEnd, bool isUtc, DateTimeOffset now)
    {
        var zone = isUtc ? TimeZoneInfo.Utc : TimeZoneInfo.Local;
        if (TypedTime.Parse(text, now, zone) is not { } at || !isEnd || text.Contains(':', StringComparison.Ordinal))
        {
            return TypedTime.Parse(text, now, zone);
        }

        // Not every day has 24 hours.
        var next = at.DateTime.Date.AddDays(1);
        return new(next, zone.GetUtcOffset(next));
    }

    /// <summary>Why something can't be the time, or null when it can.</summary>
    public static string? WhyNotTime(string pattern)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        try
        {
            _ = pattern is "" or Unix ? "" : DateTimeOffset.UnixEpoch.ToString(pattern, CultureInfo.InvariantCulture);
            return null;
        }
        catch (FormatException)
        {
            return LogStyle.WhyNotTime(pattern) ?? $"{pattern} is no way to write a time";
        }
    }

    /// <summary>A time as it is written with this.</summary>
    public string Sample(DateTimeOffset time) => Time == Unix ? time.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)
        : Time.Length == 0 ? "" : Here(time).ToString(Time, CultureInfo.InvariantCulture);

    internal DateTimeOffset Here(DateTimeOffset time) => IsUtc ? time.ToUniversalTime() : time.ToLocalTime();

    internal bool Has(StoredLine line) => !line.IsDeleted && (Kinds & KindOf(line)) != ExportKinds.None
        && (Since is not { } since || line.Time >= since) && (Until is not { } until || line.Time < until);

    private static ExportKinds KindOf(StoredLine line) => line.Kind switch
    {
        LineKind.Message or LineKind.Notice => ExportKinds.Messages,
        LineKind.Action => ExportKinds.Actions,
        _ => (line.Level & (Levels.Joins | Levels.Parts)) != Levels.None ? ExportKinds.Joins
            : (line.Level & Levels.Quits) != Levels.None ? ExportKinds.Quits : ExportKinds.Other,
    };
}

/// <summary>What was written, and what went wrong, if anything did.</summary>
public sealed record ExportResult(int Files, int Buffers, int Lines, string? Problem);
