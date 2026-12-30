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
using AppleCat.Irc.Text;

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

    /// <summary>The colors of windows, apart from messages.</summary>
    public static ImmutableArray<ChatColor> Window { get; } =
    [
        new("background", "Background", WindowColors.Light.Back, WindowColors.Dark.Back),
        new("window_text", "Text of lists and bars", WindowColors.Light.Text, WindowColors.Dark.Text),
        new("accent", "Accent, for buttons, links and marks", WindowColors.Light.Accent, WindowColors.Dark.Accent),
        new("selected", "Behind what is selected", WindowColors.Light.Selected, WindowColors.Dark.Selected),
        new("mention_background", "Behind mentions of you", WindowColors.Light.Mention, WindowColors.Dark.Mention),
        new("shade", "Behind every other message, when shaded", WindowColors.Light.Shade, WindowColors.Dark.Shade),
        new("found", "Behind words that were found", WindowColors.Light.Found, WindowColors.Dark.Found),
        new("lines", "Borders and lines", WindowColors.Light.Line, WindowColors.Dark.Line),

        // They differ in how light and how blue they are too, for people who don't tell red and green apart.
        Of("activity_message", "Buffers with new messages", 0x136986, 0x5CE6A0),
        Of("activity_private", "Buffers with new private messages", 0x5900B2, 0xC6B3FF),
        Of("activity_mention", "Buffers with new mentions of you", 0xB22D00, 0xFFC44D),
    ];

    /// <summary>What the first 16 colors that people put in messages look like. The others are the same everywhere.</summary>
    public static ImmutableArray<ChatColor> Numbered { get; } =
        [.. Enumerable.Range(0, 16).Select(n => new ChatColor($"irc{n}", $"Color {n} in messages, {ColorNames.All[n].ToLowerInvariant()}", ReadableColors.From(TextColor.Numbered(n)), ReadableColors.From(TextColor.Numbered(n))))];

    /// <summary>All that can be chosen.</summary>
    public static ImmutableArray<ChatColor> Every { get; } = [.. All, .. Window, .. Numbered];

    /// <summary>What the user chose for one of them, or their color theme has. Null when it is the usual one.</summary>
    public static Rgb? OwnOf(Preferences preferences, string name)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        return (preferences.Colors.TryGetValue(name, out var text) ? Parse(text) : null)
            ?? (name == "accent" && preferences.FollowsSystemAccent ? Accents.System : null)
            ?? (preferences.ColorTheme?.Colors.TryGetValue(name, out var its) == true ? Parse(its) : null);
    }

    /// <summary>A color that someone put in a message, as the user has it.</summary>
    public static Rgb Of(Preferences preferences, TextColor color) =>
        color is { IsExact: false, Value: >= 0 and < 16 } ? OwnOf(preferences, $"irc{color.Value}") ?? ReadableColors.From(color) : ReadableColors.From(color);

    /// <summary>The color of one of them, as the user has it, that can be read on a background.</summary>
    public static Rgb Of(Preferences preferences, ChatColor color, bool isDark, Rgb background)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        ArgumentNullException.ThrowIfNull(color);
        return ReadableColors.On(background, OwnOf(preferences, color.Name) ?? (isDark ? color.Dark : color.Light), preferences.HasHighContrast ? ReadableColors.Strong : ReadableColors.Enough);
    }

    /// <summary>The color of chat text on ordinary, selected, shaded and mention rows.</summary>
    public static Rgb Of(Preferences preferences, ChatColor color, WindowColors colors)
    {
        ArgumentNullException.ThrowIfNull(colors);
        var made = Of(preferences, color, colors.IsDark, colors.Hardest);
        var enough = preferences.HasHighContrast ? ReadableColors.Strong : ReadableColors.Enough;
        return ReadableColors.Contrast(made, colors.HardestFor(made)) >= enough ? made : colors.Text;
    }

    /// <summary>The color of a conversation in which something is new, that can be read on the background and on what is selected. Null for none.</summary>
    public static Rgb? OfActivity(Preferences preferences, ActivityKind kind, WindowColors colors)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        ArgumentNullException.ThrowIfNull(colors);
        if (kind == ActivityKind.None || !preferences.ColorsActivity)
        {
            return null;
        }

        var its = Window.First(c => c.Name == NameOf(kind));
        var enough = preferences.HasHighContrast ? ReadableColors.Strong : ReadableColors.Enough;
        var found = Of(preferences, its, colors.IsDark, colors.Back);
        found = ReadableColors.On(colors.Selected, found, enough);
        return ReadableColors.Contrast(found, colors.Back) >= enough ? found : colors.Text;
    }

    private static string NameOf(ActivityKind kind) => kind switch { ActivityKind.Mention => "activity_mention", ActivityKind.Private => "activity_private", _ => "activity_message" };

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

    /// <summary>What to say once the user has no colors of their own any more.</summary>
    public static string WhichAreAll(Preferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        return preferences.ColorTheme is { } theme ? $"All colors are those of {theme.Name}" : "All colors are the default ones";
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
