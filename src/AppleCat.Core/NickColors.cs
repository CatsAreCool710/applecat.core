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

/// <summary>Choosing a nick before the network's rules are known.</summary>
public static class Nicks
{
    /// <summary>What makes a nick impossible, or what to ask if only some networks take it.</summary>
    public static (string? Problem, string? Question) WhyDoubtful(string nick)
    {
        ArgumentNullException.ThrowIfNull(nick);
        if (nick.Length == 0 || nick.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) || char.IsAsciiDigit(nick[0])
            || nick[0] is '#' or '&' or ':' or '@' or '+' or '/' or '-')
        {
            return ("A nick is one word that starts with a letter, such as ann or ann_away", null);
        }

        return nick.All(c => char.IsAsciiLetterOrDigit(c) || c is '[' or ']' or '\\' or '`' or '_' or '^' or '{' or '|' or '}' or '-')
            ? (null, null) : (null, $"Most networks refuse {nick} as a nick. Use it anyway?");
    }
}

/// <summary>The color that the user gave someone's nick on a network, in place of the automatic one.</summary>
public sealed record NickColor
{
    public string Nick { get; init; } = "";

    /// <summary>A name such as purple, or a number such as #8000FF.</summary>
    public string Color { get; init; } = "";

    public override string ToString() => $"{Nick}: {Color}";
}

/// <summary>Colors that the user gives to nicks and networks. A nick keeps its color when its owner takes another nick, as with sounds and ignoring.</summary>
public static class NickColors
{
    /// <summary>Some names of colors, to choose from. Others work too.</summary>
    public static ImmutableArray<string> Names { get; } =
        ["red", "crimson", "orange", "gold", "yellow", "olive", "lime", "green", "teal", "turquoise", "cyan", "blue", "navy", "indigo", "purple", "violet", "magenta", "pink", "brown", "gray"];

    /// <summary>What means no color of its own.</summary>
    public static bool IsNone(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Trim().ToUpperInvariant() is "" or "DEFAULT" or "AUTOMATIC" or "NONE" or "OFF";
    }

    /// <summary>What is wrong with a color, or null for one that can be used or for none.</summary>
    public static string? WhyNot(string text) => IsNone(text) || ChatColors.Parse(text) is not null ? null
        : $"{Wording.Shorten(text.Trim(), 30)} is not a color. Use a name such as purple, or a number such as #8000FF";

    /// <summary>A color as it is kept: its name when it has one, or its number. Empty for none.</summary>
    public static string Kept(string text) => IsNone(text) || ChatColors.Parse(text) is not { } color ? ""
        : text.Trim() is var name && name.All(char.IsAsciiLetter) && !name.All(char.IsAsciiHexDigit) ? name.ToLowerInvariant() : ChatColors.Write(color);

    /// <summary>
    /// The color of a nick, which can be read on a background: the user's own for that person, or the automatic
    /// one. Null when it is as all nicks are.
    /// </summary>
    /// <param name="network">Where they are, or null when that isn't known.</param>
    /// <param name="isOwn">It is the user, who has no automatic color.</param>
    public static Rgb? Of(ChatNetwork? network, string nick, bool isOwn, Preferences preferences, Rgb background, double enough = ReadableColors.Enough)
    {
        ArgumentNullException.ThrowIfNull(nick);
        ArgumentNullException.ThrowIfNull(preferences);
        return network?.ColorOf(nick) is { } own ? ReadableColors.On(background, own, enough)
            : preferences.ColorsNicks && !isOwn ? ReadableColors.ForNick(nick, background, enough) : null;
    }

    /// <summary>Such as "ann = purple", as the setting of the network takes them.</summary>
    internal static List<string> Write(IEnumerable<NickColor> all) => [.. all.Select(c => $"{c.Nick} = {c.Color}")];

    /// <summary>Reads what <see cref="Write"/> gives, or says what is wrong with it.</summary>
    internal static string? Read(IEnumerable<string> parts, out List<NickColor> colors)
    {
        colors = [];
        foreach (var part in parts)
        {
            if (part.Split('=', 2, StringSplitOptions.TrimEntries) is not [var nick, var color] || WhyNotNick(nick) is not null || IsNone(color))
            {
                return $"{part} isn't a nick, a = and a color";
            }

            if (WhyNot(color) is { } wrong)
            {
                return wrong;
            }

            colors.RemoveAll(c => c.Nick.Equals(nick, StringComparison.OrdinalIgnoreCase));
            colors.Add(new() { Nick = nick, Color = Kept(color) });
        }

        return null;
    }

    /// <summary>What is wrong with a nick to give a color to, or null.</summary>
    public static string? WhyNotNick(string nick)
    {
        ArgumentNullException.ThrowIfNull(nick);
        return nick.Length == 0 || nick.Any(char.IsWhiteSpace) ? "Type one nick, without spaces"
            : nick.AsSpan().ContainsAny('=', ';') ? "A nick can't have = or ; in it" : null;
    }
}

/// <summary>The colors that the user gave to the network and to people on it.</summary>
public sealed partial class ChatNetwork
{
    /// <summary>The color of the mark that the network and its conversations have in lists, or null for none.</summary>
    public Rgb? Color => ChatColors.Parse(Config.Color);

    /// <summary>The same, so that it stands out from the background and from what is selected.</summary>
    public Rgb? MarkOn(WindowColors colors)
    {
        ArgumentNullException.ThrowIfNull(colors);
        return Color is { } color ? ReadableColors.On(colors.Selected, ReadableColors.On(colors.Back, color, ReadableColors.Mark), ReadableColors.Mark) : null;
    }

    /// <summary>The color that the user gave a nick, or null for the automatic one.</summary>
    public Rgb? ColorOf(string nick) => Colored(nick) is { } own ? ChatColors.Parse(own.Color) : null;

    /// <summary>The same as it was typed, such as purple.</summary>
    public string? ColorNameOf(string nick) => Colored(nick)?.Color;

    private NickColor? Colored(string nick) => Config.NickColors.Count == 0 ? null : Config.NickColors.Find(c => Names.Equals(c.Nick, nick));

    /// <summary>Gives a nick a color of its own, or the automatic one again with nothing. Gives what is wrong, or null.</summary>
    public string? SetNickColor(string nick, string color)
    {
        if ((NickColors.WhyNotNick(nick) ?? NickColors.WhyNot(color)) is { } wrong)
        {
            return wrong;
        }

        List<NickColor> all = [.. Config.NickColors.Where(c => !Names.Equals(c.Nick, nick))];
        if (NickColors.Kept(color) is { Length: > 0 } kept)
        {
            all.Add(new() { Nick = nick, Color = kept });
        }

        Config.NickColors = [.. all.OrderBy(c => c.Nick, StringComparer.OrdinalIgnoreCase)];
        App.TellColors(this);
        App.SaveSoon();
        return null;
    }
}
