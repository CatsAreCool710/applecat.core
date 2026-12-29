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

/// <summary>Which messages to go to, one after the other.</summary>
public enum StepTo
{
    /// <summary>Messages that mention the user.</summary>
    Mention,

    /// <summary>Messages of the one who wrote the message that the user is at.</summary>
    SamePerson,

    /// <summary>Messages with a link.</summary>
    Link,
}

/// <summary>Where a step goes.</summary>
/// <param name="At">The place in the list, or -1 when there is none.</param>
/// <param name="Problem">What to say then.</param>
public readonly record struct StepResult(int At, string Problem);

/// <summary>Goes from a message to the next or previous one of a kind, the same way in every program.</summary>
public static class Stepping
{
    /// <summary>Finds the nearest message of the kind.</summary>
    /// <param name="where">The buffer whose lines these are.</param>
    /// <param name="lines">What the list shows, with null for what is no line.</param>
    /// <param name="from">Where the user is, or the number of lines when they are at none.</param>
    /// <param name="isBack">Towards the older ones.</param>
    /// <param name="to">What to look for.</param>
    public static StepResult Find(Conversation where, IReadOnlyList<ChatLine?> lines, int from, bool isBack, StepTo to)
    {
        ArgumentNullException.ThrowIfNull(where);
        ArgumentNullException.ThrowIfNull(lines);
        var which = isBack ? "earlier" : "later";

        // At no message, or at one that nobody wrote, it is about who wrote the one before.
        string? person = null;
        for (var i = Math.Min(from, lines.Count - 1); to == StepTo.SamePerson && person is null && i >= 0; i--)
        {
            person = lines[i] is { IsChat: true, Sender.Length: > 0 } line ? line.Sender : null;
        }

        if (to == StepTo.SamePerson && person is null)
        {
            return new StepResult(-1, "No messages");
        }

        for (var i = from + (isBack ? -1 : 1); i >= 0 && i < lines.Count; i += isBack ? -1 : 1)
        {
            if (lines[i] is { } line && (to switch
            {
                StepTo.Mention => line.IsMention,
                StepTo.SamePerson => line.IsChat && where.Network.Names.Equals(line.Sender, person),
                _ => line.IsChat && where.Network.App.LinksOf(line, where.Network.Rules).Any(l => !l.IsChannel),
            }))
            {
                return new StepResult(i, "");
            }
        }

        return new StepResult(-1, to switch
        {
            StepTo.Mention => $"No {which} mention here",
            StepTo.SamePerson => $"No {which} message of {person} here",
            _ => $"No {which} link here",
        });
    }
}
