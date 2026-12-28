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

/// <summary>When pictures with several frames move.</summary>
public enum Motion
{
    /// <summary>Only their first frame is shown.</summary>
    Never,

    /// <summary>While the mouse is over one, or its message is selected.</summary>
    Hover,

    /// <summary>By themselves too, for a few seconds.</summary>
    Always,
}

/// <summary>What the title bar of a window looks like, for systems that let a program choose.</summary>
/// <param name="IsDark">Its buttons are light on dark.</param>
public readonly record struct TitleBarColors(bool IsDark, Rgb Back, Rgb Text, Rgb Border)
{
    /// <summary>The colors of the theme, or null when the title bar is left to the system.</summary>
    /// <param name="isContrast">The system has a contrast theme, which always goes first.</param>
    public static TitleBarColors? Of(Preferences preferences, WindowColors colors, bool isContrast)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        ArgumentNullException.ThrowIfNull(colors);
        return preferences.ColorsTitleBar && !isContrast ? new(colors.IsDark, colors.Back, ReadableColors.On(colors.Back, colors.Text), colors.Line) : null;
    }
}

/// <summary>How much of a window covers what is behind it.</summary>
public static class WindowOpacity
{
    /// <summary>With less, text is lost in whatever is behind the window.</summary>
    public const int Least = 40;

    /// <summary>In percent. 100 is a usual window, and so is every one while the system has a contrast theme.</summary>
    public static int Of(Preferences preferences, bool isContrast)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        return isContrast ? 100 : Math.Clamp(preferences.WindowOpacity, Least, 100);
    }
}

/// <summary>What the buttons on a message under the mouse do.</summary>
public enum MessageButton
{
    Reply,
    React,
    Copy,

    /// <summary>Everything else, as the menu of the message.</summary>
    More,
}

/// <summary>
/// Which buttons the message under the mouse has. They are only for the mouse: the same is in the
/// menu of a message, so they are no stop for Tab and nothing that a screen reader comes across.
/// </summary>
public static class MessageButtons
{
    /// <summary>Those that would do something with this line where it is shown.</summary>
    public static IReadOnlyList<MessageButton> For(Conversation shown, ChatLine line)
    {
        ArgumentNullException.ThrowIfNull(shown);
        ArgumentNullException.ThrowIfNull(line);
        if (line.IsSeparator)
        {
            return [];
        }

        var home = ChatApp.HomeOf(shown, line);
        var isMessage = line is { IsChat: true, IsDeleted: false };

        // A line of a private chat that isn't open can be answered too, and opens it.
        var hasPlace = home.IsTalk || (line.Source is { Conversation.Length: > 0 } source && !source.Network.Rules.IsChannel(source.Conversation));
        List<MessageButton> all = [];
        if (isMessage && hasPlace)
        {
            all.Add(MessageButton.Reply);
        }

        if (isMessage && line.MessageId is not null && home.Network.CanReact)
        {
            all.Add(MessageButton.React);
        }

        return [.. all, MessageButton.Copy, MessageButton.More];
    }

    /// <summary>What one is called, for its tooltip.</summary>
    public static string NameOf(MessageButton button) => button switch
    {
        MessageButton.Reply => "Reply",
        MessageButton.React => "React",
        MessageButton.Copy => "Copy",
        _ => "More",
    };
}
