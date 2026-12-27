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

public enum MessageSpacing
{
    Tight,
    Normal,
    Relaxed,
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

/// <summary>Lines to show what chat looks like with some settings.</summary>
public static class SampleLines
{
    public static ImmutableArray<ChatLine> For(Preferences preferences)
    {
        var wording = new Wording(() => preferences);
        var time = new DateTimeOffset(DateTime.Today.AddHours(14).AddMinutes(5));
        ChatLine Line(int seconds, LineKind kind, Levels level, string sender, string text, string status = "", bool isBot = false) => new(wording)
        {
            Time = time.AddSeconds(seconds),
            Kind = kind,
            Level = level,
            Sender = sender,
            Text = text,
            SenderStatus = status,
            IsFromBot = isBot,
        };
        ImmutableArray<ChatLine> lines =
        [
            Line(0, LineKind.Day, Levels.None, "", Wording.Day(time)),
            Line(0, LineKind.Traffic, Levels.Joins, "", "tabby joined"),
            Line(5, LineKind.Message, Levels.Public, "tabby", "Hello everyone. This message is long enough to take more than one line, so that you can see the space between its lines as well as the space between messages."),
            Line(12, LineKind.Message, Levels.Public, "tabby", "Has anyone tried the new version?"),
            Line(80, LineKind.NewMessages, Levels.None, "", "New messages"),
            Line(80, LineKind.Message, Levels.Public, "marmalade", "Yes, it works \u0002well\u0002, and it has \u000304colors\u0003", "@"),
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
