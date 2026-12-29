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

/// <summary>
/// The fonts that come with AppleCat, so that they can be chosen without installing anything. Their
/// files are in the folder Fonts, each with its license. Each program with windows copies them itself.
/// </summary>
public static class OwnFonts
{
    /// <summary>Made for people with low vision, with letters that are hard to mistake for each other.</summary>
    public const string LowVision = "Atkinson Hyperlegible";

    /// <summary>Made for people with dyslexia, with letters that are heavier at the bottom.</summary>
    public const string Dyslexia = "OpenDyslexic";

    /// <summary>The names of all of them.</summary>
    public static IReadOnlyList<string> All { get; } = [LowVision, Dyslexia];

    /// <summary>One of them as it is written, however it was typed, or null for any other font.</summary>
    public static string? Find(string? name) => All.FirstOrDefault(f => f.Equals(name?.Trim(), StringComparison.OrdinalIgnoreCase));
}
