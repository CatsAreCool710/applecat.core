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

    /// <summary>Each conversation with something new, such as "#cats: 14 messages, 2 mentions, from ann, bob and 3 others". Mentions first.</summary>
    public static IReadOnlyList<string> List(ChatApp app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return [.. app.AllConversations.Where(c => c.Unread > 0 && c.Parts.Count == 0 && !c.IsMuted).OrderByDescending(c => c.Mentions > 0 || c.IsPrivate).ThenByDescending(c => c.Unread).Select(c => $"{c.SpokenTitle}: {About(c)}")];
    }

    /// <summary>All of it in one sentence, or null when there is nothing.</summary>
    public static string? Text(ChatApp app) => List(app) is { Count: > 0 } all ? "While you were gone, " + string.Join(". ", all) : null;

    /// <summary>What was missed in one conversation, also when it was opened since. Null when nothing was.</summary>
    public static string? In(Conversation where)
    {
        ArgumentNullException.ThrowIfNull(where);
        return where.MissedCount > 0 ? $"{where.SpokenTitle}: {About(where)}" : null;
    }

    private static string About(Conversation where)
    {
        var its = where.Network.App.Preferences;
        var lines = where.Lines.SelectMany(l => l.Group.Length > 0 ? l.Group : [l])
            .Where(l => l.IsChat && !l.IsOwn && l.Sender.Length > 0 && l.Time >= where.MissedSince && l.Time <= where.MissedUntil).TakeLast(where.MissedCount).ToList();
        var mentions = where.IsPrivate ? 0 : Math.Max(where.Mentions, lines.Count(l => l.IsMention));
        var people = lines.GroupBy(l => l.Sender, where.Network.Names).Select(g => (Nick: g.Last().Sender, Said: g.Count())).ToList();
        var links = lines.Sum(l => where.Network.App.LinksOf(l, where.Network.Rules).Count(i => !i.IsChannel));
        List<string> parts = [Wording.Count(where.MissedCount, "message", "messages")];
        if (its.MissedMentions && mentions > 0)
        {
            parts.Add(Wording.Count(mentions, "mention", "mentions"));
        }

        if (its.MissedPeople && !where.IsPrivate && people.Count > 0)
        {
            var nicks = people.Select(p => p.Nick).ToList();
            parts.Add($"from {(nicks.Count <= MostNicks + 1 ? Wording.Names(nicks) : $"{string.Join(", ", nicks.Take(MostNicks))} and {nicks.Count - MostNicks} others")}");
        }

        // Only when one person really did.
        if (its.MissedMost && people.OrderByDescending(p => p.Said).Take(2).ToList() is [var first, var second] && first.Said > second.Said)
        {
            parts.Add("mostly " + first.Nick);
        }

        if (its.MissedLinks && links > 0)
        {
            parts.Add(Wording.Count(links, "link", "links"));
        }

        if (its.MissedTimes)
        {
            var now = where.Network.App.Clock.GetUtcNow();
            var (from, until) = (Wording.Until(where.MissedSince, now), Wording.Until(where.MissedUntil, now));
            parts.Add(from == until ? "at " + from : $"between {from} and {until}");
        }

        return string.Join(", ", parts);
    }
}
