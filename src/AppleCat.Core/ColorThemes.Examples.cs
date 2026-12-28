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

/// <summary>What a color theme looks like, in words and as a few messages in its colors.</summary>
public static class ColorThemeExample
{
    /// <summary>"Very dark purple background, very light purple text, light purple accent, pink for your nick, light blue links".</summary>
    public static string Words(Preferences look, bool isSystemDark)
    {
        ArgumentNullException.ThrowIfNull(look);
        var window = WindowColors.Of(look, isSystemDark);
        string Chat(string name) => ColorWords.Of(Color(look, window, name));
        var background = ColorWords.Of(window.Back);
        return $"{char.ToUpperInvariant(background[0])}{background[1..]} background, {Chat("text")} text, {ColorWords.Of(window.Accent)} accent, {Chat("own_nick")} for your nick, {Chat("link")} links, {ColorWords.Of(window.Mention)} behind mentions";
    }

    /// <summary>A few messages in the colors of the theme, on its background, for any place that shows colors in messages.</summary>
    public static ImmutableArray<string> Lines(Preferences look, bool isSystemDark)
    {
        ArgumentNullException.ThrowIfNull(look);
        var window = WindowColors.Of(look, isSystemDark);
        string Part(Rgb color, string text, Rgb? background = null) => $"\x04{ColorNames.Code(color, background ?? window.Back)}{text}";
        string Of(string name, string text, Rgb? background = null) => Part(Color(look, window, name), text, background);
        string Nick(string nick) => Part(look.ColorsNicks ? ReadableColors.ForNick(nick, window.Selected, look.HasHighContrast ? ReadableColors.Strong : ReadableColors.Enough) : Color(look, window, "nick"), nick);
        return
        [
            Of("time", "14:05 ") + Of("join", "tabby joined"),
            Of("time", "14:05 ") + Nick("marmalade") + Of("text", ": Hello everyone"),
            Of("time", "14:06 ") + Of("own_nick", "you") + Of("own", ": Hello! See ") + Of("link", "https://example.org"),
            Of("time", "14:06 ", window.Mention) + Of("mention", "tabby: you: this one mentions you", window.Mention),
            Part(window.Text, "What is selected", window.Selected) + Part(window.AccentText, " A button ", window.Accent),
        ];
    }

    private static Rgb Color(Preferences look, WindowColors window, string name) => ChatColors.Of(look, ChatColors.All.First(c => c.Name == name), window.IsDark, window.Selected);
}
