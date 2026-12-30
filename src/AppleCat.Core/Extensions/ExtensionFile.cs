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

namespace AppleCat.Core.Extensions;

/// <summary>
/// A file that comes with a script or plugin, such as a list of words, and where its maker has it from.
/// A script names it in its first comments, such as "// @file words.txt Words for games; https://example.org; CC0-1.0".
/// </summary>
/// <param name="Name">Its path in the script's folder or the plugin's, with / between folders.</param>
/// <param name="About">What it is.</param>
/// <param name="Source">Where it is from, or empty when the maker of the script or plugin made it.</param>
/// <param name="License">Its own license, or empty when it is that of the script or plugin.</param>
public sealed record ExtensionFile(string Name, string About = "", string Source = "", string License = "")
{
    /// <summary>Whether a name stays below the folder of the script or plugin, on every system.</summary>
    internal static bool IsBelow(string name) =>
        name.Length > 0 && !name.Contains(':', StringComparison.Ordinal) && !name.Split('/', '\\').Any(p => p.Trim(' ', '.').Length == 0);

    /// <summary>What a tag of a script says: the name, and then what it is, where it is from and its license, with ; between them.</summary>
    internal static ExtensionFile Of(string tag)
    {
        var (name, rest) = CommandCall.Split(tag);
        var parts = rest.Split(';', 3, StringSplitOptions.TrimEntries);
        return new(name, parts[0], parts.ElementAtOrDefault(1) ?? "", parts.ElementAtOrDefault(2) ?? "");
    }

    /// <summary>All of it in a line, such as "words.txt: Words for games, from example.org, license CC0-1.0".</summary>
    public override string ToString() =>
        $"{Name}{(About.Length > 0 ? ": " + About : "")}{(Source.Length > 0 ? ", from " + Source : "")}{(License.Length > 0 ? ", license " + License : "")}";
}
