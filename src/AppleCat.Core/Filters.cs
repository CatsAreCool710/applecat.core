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

namespace AppleCat.Core;

/// <summary>Texts that hide what others say: anywhere in a message, or with a * in it, as the whole of it.</summary>
internal static class Filters
{
    public static bool Fits(IReadOnlyCollection<string> patterns, string text) => patterns.Count > 0 && patterns.Any(p => Fits(p, text));

    private static bool Fits(string pattern, string text)
    {
        if (!pattern.Contains('*', StringComparison.Ordinal))
        {
            return pattern.Length > 0 && text.Contains(pattern, StringComparison.OrdinalIgnoreCase);
        }

        var rest = pattern.AsSpan();
        var left = text.AsSpan();
        var first = rest.IndexOf('*');
        if (!left.StartsWith(rest[..first], StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        rest = rest[(first + 1)..];
        left = left[first..];
        while (rest.IndexOf('*') is >= 0 and var star)
        {
            var at = left.IndexOf(rest[..star], StringComparison.OrdinalIgnoreCase);
            if (at < 0)
            {
                return false;
            }

            left = left[(at + star)..];
            rest = rest[(star + 1)..];
        }

        // As before, the end can be just before a final line feed.
        return left.EndsWith(rest, StringComparison.OrdinalIgnoreCase)
            || (left.EndsWith('\n') && left[..^1].EndsWith(rest, StringComparison.OrdinalIgnoreCase));
    }
}
