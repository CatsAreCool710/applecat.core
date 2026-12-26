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

using System.Text.RegularExpressions;
using AppleCat.Irc.Text;

namespace AppleCat.Core;

/// <summary>
/// Reads what a bridge to another chat passes on. Most bridges are one bot that puts who said it
/// in front: <c>&lt;ann&gt; hello</c>, or <c>[discord] &lt;ann&gt; hello</c>.
/// </summary>
internal static partial class Relays
{
    /// <summary>
    /// Who said it and what they said, or null when nobody is named. Anyone can type such a line, so
    /// this is only for those who the user says are bridges.
    /// </summary>
    public static (string Sender, string Text)? Read(string text)
    {
        for (var end = text.IndexOf('>', StringComparison.Ordinal); end >= 0; end = text.IndexOf('>', end + 1))
        {
            var match = Named().Match(FormattedText.Strip(text[..(end + 1)]));
            if (!match.Success)
            {
                return null;
            }

            // Bridges put characters that nobody sees into names, so that these don't mention anyone.
            var name = string.Concat(match.Groups["name"].Value.Where(c => !IsUnseen(c))).Trim();
            if (name.Length > 0 && !name.Contains('>', StringComparison.Ordinal))
            {
                return (name, text[(end + 1)..].TrimStart());
            }
        }

        return null;
    }

    private static bool IsUnseen(char c) => char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.Control;

    [GeneratedRegex(@"^\s*(?:\[[^\]<>]{1,32}\]\s*)?<(?<name>[^<>]{1,64})>$", RegexOptions.CultureInvariant)]
    private static partial Regex Named();
}
