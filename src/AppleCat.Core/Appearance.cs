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

/// <summary>How a message is laid out.</summary>
public enum MessageLayout
{
    /// <summary>The time, the nick and the text in one line.</summary>
    Line,

    /// <summary>The same, with the nicks in a column of their own.</summary>
    Columns,

    /// <summary>The nick and the time above the text, once for messages that follow each other.</summary>
    Grouped,

    /// <summary>As the user's own formats say.</summary>
    Custom,
}

/// <summary>Where the conversations are in a row.</summary>
public enum TabPlace
{
    None,
    Top,
    Bottom,
}

/// <summary>Where a list is, beside the messages.</summary>
public enum Side
{
    Left,
    Right,
}

/// <summary>What the nick list goes by.</summary>
public enum PeopleOrder
{
    Role,
    Name,

    /// <summary>Who said something last is first, and those who didn't come after them by name.</summary>
    Spoke,
}

/// <summary>What the list of buffers has.</summary>
public enum TreeFilter
{
    All,

    /// <summary>What has something new, what is open and what is pinned.</summary>
    Unread,
}

public enum MessageSpacing
{
    Tight,
    Normal,
    Relaxed,
}

/// <summary>How much room everything has, as one choice for several settings.</summary>
public enum Density
{
    /// <summary>As much as possible on the screen.</summary>
    Compact,
    Normal,
    Relaxed,

    /// <summary>As the settings behind it say.</summary>
    Custom,
}

/// <summary>What the choices of room are made of.</summary>
public static class Densities
{
    private static readonly ImmutableArray<(Density Density, MessageSpacing Spacing, int LineHeight, bool IsCompact)> All =
    [
        (Density.Compact, MessageSpacing.Tight, 100, true),
        (Density.Normal, MessageSpacing.Normal, 100, false),
        (Density.Relaxed, MessageSpacing.Relaxed, 125, false),
    ];

    public static Density Of(Preferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        foreach (var each in All)
        {
            if ((each.Spacing, each.LineHeight, each.IsCompact) == (preferences.Spacing, preferences.LineHeight, preferences.IsCompact))
            {
                return each.Density;
            }
        }

        return Density.Custom;
    }

    /// <summary>Changes the settings to those of a choice. Custom leaves them as they are.</summary>
    public static void Apply(Preferences preferences, Density density)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        foreach (var each in All.Where(a => a.Density == density))
        {
            (preferences.Spacing, preferences.LineHeight, preferences.IsCompact) = (each.Spacing, each.LineHeight, each.IsCompact);
        }
    }
}

/// <summary>What is around a nick before its message.</summary>
public enum NickMarks
{
    Colon,
    Angle,
    Square,
    None,
}

public enum Brackets
{
    None,
    Square,
    Round,
    Angle,
}

/// <summary>Pictures made of characters, whose lines only make sense whole and under each other.</summary>
public static class TextArt
{
    /// <summary>Whether a line, without its formatting, is most likely part of one.</summary>
    public static bool Is(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var (blocks, signs) = (0, 0);
        foreach (var c in text)
        {
            // Lines, blocks, shapes and braille patterns, but braille that someone writes has no other signs with it.
            blocks += c is >= '\u2500' and <= '\u259F' ? 1 : 0;
            signs += c is '/' or '\\' or '|' or '_' ? 1 : 0;
        }

        return text.Length >= 10 && !text.Contains("://", StringComparison.Ordinal) && (blocks >= 5 || (signs >= 8 && signs * 3 >= text.Count(c => !char.IsWhiteSpace(c))));
    }
}

/// <summary>Lines to show what chat looks like with some settings.</summary>
public static class SampleLines
{
    public static ImmutableArray<ChatLine> For(Preferences preferences) => Make(preferences, isForColors: false);

    /// <summary>A few with as many of the colors in them as can be, to show what a color theme looks like.</summary>
    public static ImmutableArray<ChatLine> ForColors(Preferences preferences) => Make(preferences, isForColors: true);

    private static ImmutableArray<ChatLine> Make(Preferences preferences, bool isForColors)
    {
        var wording = new Wording(() => preferences);
        var time = new DateTimeOffset(DateTime.Today.AddHours(14).AddMinutes(5));
        ChatLine Line(int seconds, LineKind kind, Levels level, string sender, string text, string status = "", bool isBot = false, bool isOwn = false, bool isMention = false) => new(wording)
        {
            IsOwn = isOwn,
            IsMention = isMention,
            Time = time.AddSeconds(seconds),
            Kind = kind,
            Level = level,
            Sender = sender,
            Text = text,
            SenderStatus = status,
            IsFromBot = isBot,
        };
        ImmutableArray<ChatLine> lines = isForColors ?
        [
            Line(0, LineKind.Traffic, Levels.Joins, "", "tabby joined"),
            Line(5, LineKind.Message, Levels.Public, "tabby", "Hello everyone"),
            Line(80, LineKind.Message, Levels.Public, "you", "Hello! See https://example.org", isOwn: true),
            Line(90, LineKind.Message, Levels.Public, "marmalade", "you: this one mentions you", "@", isMention: true),
            Line(95, LineKind.Action, Levels.Public | Levels.Actions, "whiskers", "purrs", "+"),
            Line(140, LineKind.Traffic, Levels.Quits, "", "calico quit"),
        ]
        :
        [
            Line(0, LineKind.Day, Levels.None, "", Wording.Day(time)),
            Line(0, LineKind.Traffic, Levels.Joins, "", "tabby joined"),
            Line(5, LineKind.Message, Levels.Public, "tabby", "Hello everyone. This message is long enough to take more than one line, so that you can see the space between its lines as well as the space between messages."),
            Line(12, LineKind.Message, Levels.Public, "tabby", "Has anyone tried the new version?"),
            Line(80, LineKind.NewMessages, Levels.None, "", "New messages"),
            Line(80, LineKind.Message, Levels.Public, "marmalade", "Yes, it works \u0002well\u0002, and it has \u000304colors\u0003", "@"),
            Line(85, LineKind.Message, Levels.Public, "tabby", "\U0001F389"),
            Line(90, LineKind.Action, Levels.Public | Levels.Actions, "tabby", "purrs"),
            Line(110, LineKind.Message, Levels.Public, "whiskerbot", "It is sunny today", "+", isBot: true),
            Line(140, LineKind.Traffic, Levels.Quits, "", "calico quit"),
        ];
        for (var i = 1; i < lines.Length; i++)
        {
            lines[i].Follow(lines[i - 1]);
        }

        return lines;
    }
}
