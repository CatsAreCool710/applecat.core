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

namespace AppleCat.Core;

/// <summary>From when to when an export is, as people choose it.</summary>
public enum ExportRange
{
    All,
    Today,
    Week,
    Month,
    Year,

    /// <summary>From a day to another, both included.</summary>
    Between,
}

/// <summary>What the choices of an export are called in windows, each in the order of its values.</summary>
public static class ExportTitles
{
    public static ImmutableArray<string> Ranges { get; } = ["Everything", "Today", "The last 7 days", "The last 30 days", "This year", "Between two days"];

    public static ImmutableArray<string> Formats { get; } = ["Text", "Web page", "Table for a spreadsheet (CSV)", "Data for other programs (JSON)"];

    public static ImmutableArray<string> Files { get; } = ["One file for each buffer", "A file for each year", "A file for each month", "A file for each day"];

    public static ImmutableArray<(ExportKinds Kind, string Title)> Kinds { get; } =
    [
        (ExportKinds.Messages, "Messages and notices"), (ExportKinds.Actions, "Actions"), (ExportKinds.Joins, "Joins and parts"), (ExportKinds.Quits, "Quits"),
        (ExportKinds.Other, "Other events, such as topics and modes"),
    ];

    /// <summary>One of <see cref="ExportChoice.Times"/>, as an example.</summary>
    public static string OfTime(string time, DateTimeOffset now)
    {
        var sample = new ExportChoice { Time = time }.Sample(now);
        return time switch
        {
            "" => "No time",
            ExportChoice.Unix => $"{sample} (Unix time)",
            ExportChoice.Iso => $"{sample} (with the time zone)",
            _ => sample,
        };
    }
}
