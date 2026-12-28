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

/// <summary>
/// The accent color: that of the color theme, the system's, or one of the user's own. It is in buttons,
/// marks and what is selected.
/// </summary>
public static class Accents
{
    private const string Color = "accent";

    /// <summary>What to type for the one of the theme, and for the system's.</summary>
    public const string OfTheme = "theme";
    public const string OfSystem = "system";

    /// <summary>Those to choose from by name. Any other color can be typed.</summary>
    public static ImmutableArray<(string Name, Rgb Color)> All { get; } =
    [
        ("purple", Rgb.From(0x8E44C9)), ("blue", Rgb.From(0x1F6FD0)), ("pink", Rgb.From(0xD6408F)), ("red", Rgb.From(0xCC2F3A)), ("orange", Rgb.From(0xD96A0B)),
        ("yellow", Rgb.From(0xD9A400)), ("green", Rgb.From(0x3A8F3E)), ("teal", Rgb.From(0x12868A)), ("graphite", Rgb.From(0x6B7280)),
    ];

    /// <summary>The system's own accent color. The program tells it, and null is for a system that has none.</summary>
    public static Rgb? System { get; set; }

    /// <summary>"theme", "system", the name of one, or the number of another color.</summary>
    public static string Read(Preferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        return !preferences.Colors.TryGetValue(Color, out var own) ? preferences.FollowsSystemAccent ? OfSystem : OfTheme
            : ChatColors.Parse(own) is { } color && All.FirstOrDefault(a => a.Color == color).Name is { } name ? name : own;
    }

    /// <summary>Changes it. Gives what is wrong, or null.</summary>
    public static string? Set(Preferences preferences, string text)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        ArgumentNullException.ThrowIfNull(text);
        text = text.Trim();
        var isOfSystem = text.Equals(OfSystem, StringComparison.OrdinalIgnoreCase);
        var isOfTheme = text.Length == 0 || text.Equals(OfTheme, StringComparison.OrdinalIgnoreCase);
        var named = All.FirstOrDefault(a => a.Name.Equals(text, StringComparison.OrdinalIgnoreCase));
        if (ChatColors.Set(preferences, Color, isOfSystem || isOfTheme ? "" : named.Name is null ? text : ChatColors.Write(named.Color)) is not null)
        {
            return $"{Wording.Shorten(text, 30)} is not a color. Use {OfTheme}, {OfSystem}, a name such as purple, or a number such as #FF8800";
        }

        preferences.FollowsSystemAccent = isOfSystem;
        return null;
    }
}
