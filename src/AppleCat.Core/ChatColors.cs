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
using System.Drawing;

namespace AppleCat.Core;

/// <summary>Something in chat that has a color of its own, and what it is on light and on dark backgrounds.</summary>
public sealed record ChatColor(string Name, string Label, Rgb Light, Rgb Dark);

/// <summary>The colors of the parts of chat. Those the user chose are made darker or lighter when they couldn't be read.</summary>
public static class ChatColors
{
    public static ImmutableArray<ChatColor> All { get; } =
    [
        Of("text", "Messages", 0x1A1A1A, 0xF2F2F2),
        Of("own", "Your messages", 0x1A1A1A, 0xF2F2F2),
        Of("action", "Actions", 0x1A1A1A, 0xF2F2F2),
        Of("notice", "Notices", 0x1A1A1A, 0xF2F2F2),
        Of("mention", "Mentions", 0x1A1A1A, 0xF2F2F2),
        Of("nick", "Nicks, when they don't each have a color", 0x1A1A1A, 0xF2F2F2),
        Of("own_nick", "Your nick", 0x0B5CAD, 0x8CC8FF),
        Of("owner", "Owners", 0x7A1FA2, 0xE0A8FF),
        Of("admin", "Admins", 0xA3185A, 0xFF9EC9),
        Of("op", "Ops", 0x1B6E2B, 0x9BE7A5),
        Of("halfop", "Halfops", 0x0F6B6B, 0x8FE3E3),
        Of("voice", "Voiced", 0x0B5CAD, 0x8CC8FF),
        Of("operator", "Server operators", 0x8A3B00, 0xFFC08A),
        Of("bot", "Bots", 0x595959, 0xCACACA),
        Of("join", "Joins", 0x1B6E2B, 0x9BE7A5),
        Of("part", "Parts, quits and kicks", 0x8A3B00, 0xFFC08A),
        Of("event", "Other events", 0x595959, 0xCACACA),
        Of("time", "Timestamps", 0x595959, 0xCACACA),
        Of("link", "Links", 0x0B5CAD, 0x8CC8FF),
        Of("error", "Errors", 0xB3121D, 0xFFB4B4),
    ];

    /// <summary>The color of one of them, as the user has it, that can be read on a background.</summary>
    public static Rgb Of(Preferences preferences, ChatColor color, bool isDark, Rgb background)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        ArgumentNullException.ThrowIfNull(color);
        return ReadableColors.On(background, preferences.Colors.TryGetValue(color.Name, out var text) && Parse(text) is { } own ? own : isDark ? color.Dark : color.Light, preferences.HasHighContrast ? ReadableColors.Strong : ReadableColors.Enough);
    }

    /// <summary>A color from its name, such as orange, or its number, such as #FF8800. Null when it is neither.</summary>
    public static Rgb? Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        text = text.Trim();
        if (text.Length == 6 && text.All(char.IsAsciiHexDigit))
        {
            text = "#" + text;
        }

        try
        {
            // Not Windows' own names, whose colors come and go with its theme.
            var color = text.Length == 0 ? Color.Empty : ColorTranslator.FromHtml(text);
            return color.IsEmpty || color.IsSystemColor || color.A != 255 ? null : new Rgb(color.R, color.G, color.B);
        }
        catch (Exception e) when (e is ArgumentException or FormatException or OverflowException)
        {
            return null;
        }
    }

    public static string Write(Rgb color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    /// <summary>Changes a color, or puts it back with nothing. Gives what is wrong, or null.</summary>
    public static string? Set(Preferences preferences, string name, string text)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        if (string.IsNullOrWhiteSpace(text) || text.Trim().Equals("default", StringComparison.OrdinalIgnoreCase))
        {
            preferences.Colors.Remove(name);
            return null;
        }

        if (Parse(text) is not { } color)
        {
            return $"{Wording.Shorten(text.Trim(), 30)} is not a color. Use a name such as orange, or a number such as #FF8800";
        }

        preferences.Colors[name] = Write(color);
        return null;
    }

    private static ChatColor Of(string name, string label, int light, int dark) => new(name, label, Rgb.From(light), Rgb.From(dark));
}
