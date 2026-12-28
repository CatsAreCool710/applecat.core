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

/// <summary>What the 99 colors of messages are called, so that they can be chosen without seeing them.</summary>
public static class ColorNames
{
    private static readonly string[] _first =
        ["White", "Black", "Blue", "Green", "Red", "Brown", "Purple", "Orange", "Yellow", "Light green", "Teal", "Cyan", "Light blue", "Pink", "Gray", "Light gray"];

    private static readonly string[] _shades = ["Very dark", "Dark", "Medium", "Bright", "Soft", "Pale"];
    private static readonly string[] _hues = ["red", "orange", "yellow", "lime", "green", "sea green", "cyan", "sky blue", "blue", "violet", "magenta", "rose"];

    /// <summary>All of them, by number.</summary>
    public static ImmutableArray<string> All { get; } = [.. Enumerable.Range(0, 99).Select(NameOf)];

    /// <summary>The code for a color in a message, with its background if it has one. Always with two digits, so that numbers after it stay text.</summary>
    /// <param name="text">A number from 0 to 98, or null to only change the background.</param>
    public static string Code(int text, int? background = null) =>
        text.ToString("00", CultureInfo.InvariantCulture) + (background is { } b ? "," + b.ToString("00", CultureInfo.InvariantCulture) : "");

    /// <summary>The same for exact colors, which not every program shows.</summary>
    public static string Code(Rgb text, Rgb? background = null) => ChatColors.Write(text)[1..] + (background is { } b ? "," + ChatColors.Write(b)[1..] : "");

    private static string NameOf(int number) => number switch
    {
        < 16 => _first[number],
        < 88 => $"{_shades[(number - 16) / 12]} {_hues[(number - 16) % 12]}",
        88 => "Black, of the grays",
        98 => "White, of the grays",
        _ => $"Gray, {(int)Math.Round(ReadableColors.From(Irc.Text.TextColor.Numbered(number)).R / 2.55)}% white",
    };
}
