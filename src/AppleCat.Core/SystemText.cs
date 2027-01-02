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

using System.Text.RegularExpressions;

namespace AppleCat.Core;

/// <summary>
/// The guide of the terminal version is for Linux and the Mac. What only Linux has is between two marks in it, and what
/// only a Mac has is in a comment.
/// </summary>
public static partial class SystemText
{
    /// <summary>Takes out what is for the other system, and the marks.</summary>
    public static string For(string text, bool isMac)
    {
        ArgumentNullException.ThrowIfNull(text);
        text = text.ReplaceLineEndings("\n");
        return isMac ? OnlyMac().Replace(OnlyLinux().Replace(text, ""), "$1") : OnlyMac().Replace(OnlyLinux().Replace(text, "$1"), "");
    }

    [GeneratedRegex(@"<!-- linux -->\n(.*?\n)<!-- /linux -->\n", RegexOptions.Singleline)]
    private static partial Regex OnlyLinux();

    [GeneratedRegex(@"<!-- mac\n(.*?\n)-->\n", RegexOptions.Singleline)]
    private static partial Regex OnlyMac();
}
