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
using System.Text.RegularExpressions;
using AppleCat.Irc.Text;

namespace AppleCat.Core;

/// <summary>
/// Many people type *this* for bold and _this_ for underlined. It can be shown that way. The signs
/// stay, so that nothing that was written is missing.
/// </summary>
public static partial class TypedStyles
{
    /// <summary>The same pieces of text, with what is between such signs in bold or underlined.</summary>
    public static ImmutableArray<TextSpan> Apply(ImmutableArray<TextSpan> spans)
    {
        var text = string.Concat(spans.Select(s => s.Text));
        if (text.AsSpan().IndexOfAny('*', '_') < 0)
        {
            return spans;
        }

        var found = Marked().Matches(text).Where(m => m.Value.Any(char.IsLetterOrDigit)).ToList();
        if (found.Count == 0)
        {
            return spans;
        }

        var all = ImmutableArray.CreateBuilder<TextSpan>();
        var at = 0;
        foreach (var span in spans)
        {
            var (start, end) = (at, at + span.Text.Length);
            while (start < end)
            {
                var its = found.Find(m => m.Index <= start && start < m.Index + m.Length);
                var stop = its is not null ? its.Index + its.Length : found.Where(m => m.Index > start).Select(m => m.Index).DefaultIfEmpty(end).Min();
                stop = Math.Min(stop, end);
                all.Add(new(span.Text[(start - at)..(stop - at)], its is null ? span.Style : its.Value[0] == '*' ? span.Style with { Bold = true } : span.Style with { Underline = true }));
                start = stop;
            }

            at = end;
        }

        return all.ToImmutable();
    }

    // Only whole words, so that a_name_like_this, 2*3*4 and links stay as they are.
    [GeneratedRegex("""(?<![^\s(\["'])(?<sign>[*_])(?=[^\s*_])[^*_\r\n]{0,200}(?<=[^\s*_])\k<sign>(?![^\s.,;:!?)\]"'])""", RegexOptions.CultureInvariant)]
    private static partial Regex Marked();
}
