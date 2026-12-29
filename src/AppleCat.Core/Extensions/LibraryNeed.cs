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
/// A library that a script needs. There is only ever an oldest version that will do, since a library
/// never loses anything: so no two scripts can want versions that exclude each other.
/// </summary>
/// <param name="Name">The script that is the library.</param>
/// <param name="Version">The first version that has all that the script needs, or empty for any.</param>
public sealed record LibraryNeed(string Name, string Version)
{
    /// <summary>What a script says, such as "game_functions 1.0".</summary>
    internal static LibraryNeed Of(string text)
    {
        var parts = text.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
        return new(parts.ElementAtOrDefault(0) ?? "", parts.ElementAtOrDefault(1)?.Trim() ?? "");
    }

    public override string ToString() => Version.Length > 0 ? $"{Name} {Version} or later" : Name;
}
