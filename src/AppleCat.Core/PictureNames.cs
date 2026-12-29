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

/// <summary>Phones and cameras name a picture after the day when it was taken.</summary>
internal static partial class PictureNames
{
    /// <summary>The name, or a plain one with the same ending when there is a date in it.</summary>
    public static string WithoutDate(string name)
    {
        if (!HasDate(name))
        {
            return name;
        }

        var ending = Path.GetExtension(name);
        return "picture" + (ending.Skip(1).All(char.IsAsciiLetter) ? ending : "");
    }

    // A time can follow the year first, as in 20261229080500. A year at the end has to be the end.
    private static bool HasDate(string name) =>
        YearFirst().Matches(name).Any(m => IsDay(m, "yyyyMMdd")) || YearLast().Matches(name).Any(m => IsDay(m, "ddMMyyyy") || IsDay(m, "MMddyyyy"));

    private static bool IsDay(Match match, string form) =>
        DateTime.TryParseExact(string.Concat(match.Value.Where(char.IsAsciiDigit)), form, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) && day.Year is >= 1990 and < 2100;

    [GeneratedRegex("(?<![0-9])[0-9]{4}([-_. ]?)[0-9]{2}\\1[0-9]{2}", RegexOptions.CultureInvariant)]
    private static partial Regex YearFirst();

    [GeneratedRegex("(?<![0-9])[0-9]{2}([-_. ]?)[0-9]{2}\\1[0-9]{4}(?![0-9])", RegexOptions.CultureInvariant)]
    private static partial Regex YearLast();
}
