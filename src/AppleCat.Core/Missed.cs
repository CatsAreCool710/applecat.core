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

/// <summary>Puts what came while nobody was looking in a few words.</summary>
public static class Missed
{
    private const int MostNicks = 3;

    /// <summary>"#cats: 14 messages, 2 mentions, from ann, bob and 3 others", for each conversation with something new. Mentions first.</summary>
    public static IReadOnlyList<string> List(ChatApp app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return [.. app.Conversations.Where(c => c.Unread > 0 && !c.IsMuted).OrderByDescending(c => c.Mentions > 0 || c.IsPrivate).ThenByDescending(c => c.Unread).Select(Of)];
    }

    /// <summary>All of it in one sentence, or null when there is nothing.</summary>
    public static string? Text(ChatApp app) => List(app) is { Count: > 0 } all ? "While you were gone, " + string.Join(". ", all) : null;

    private static string Of(Conversation where)
    {
        var nicks = where.Lines.Reverse().Where(l => l.IsChat && !l.IsOwn && l.Sender.Length > 0).Take(where.Unread).Select(l => l.Sender)
            .Distinct(where.Network.Names).Reverse().ToList();
        var text = $"{where.SpokenTitle}: {Wording.Count(where.Unread, "message", "messages")}" + (where.Mentions > 0 ? ", " + Wording.Count(where.Mentions, "mention", "mentions") : "");
        return where.IsPrivate || nicks.Count == 0 ? text
            : $"{text}, from {(nicks.Count <= MostNicks + 1 ? Wording.Names(nicks) : $"{string.Join(", ", nicks.Take(MostNicks))} and {nicks.Count - MostNicks} others")}";
    }
}
