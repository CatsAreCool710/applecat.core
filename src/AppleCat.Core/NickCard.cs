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
using AppleCat.Irc.Text;

namespace AppleCat.Core;

/// <summary>What is known about someone without asking the server, for pointing at a nick.</summary>
public static class NickCard
{
    /// <summary>The nick with what they are in the channel, and then a line for each thing that is known.</summary>
    public static ImmutableArray<string> Of(Conversation where, string nick)
    {
        ArgumentNullException.ThrowIfNull(where);
        var network = where.Network;
        var here = where.People.FirstOrDefault(p => network.Names.Equals(p.Nick, nick));
        var others = network.Conversations.Where(c => c != where && c.Kind == ConversationKind.Channel).Where(c => c.People.Any(p => network.Names.Equals(p.Nick, nick))).Select(c => c.Name).ToList();
        var user = (here ?? network.Conversations.SelectMany(c => c.People).FirstOrDefault(p => network.Names.Equals(p.Nick, nick)))?.Member.User;
        var lines = ImmutableArray.CreateBuilder<string>();
        var marks = RoleMark.Of(here?.Status ?? "", user?.IsServerOperator == true, user?.IsBot == true).Select(m => m.Name);
        lines.Add(string.Join(", ", marks.Prepend(user?.Nick ?? nick)));
        if (user is null)
        {
            return lines.ToImmutable();
        }

        if (user.IsAway)
        {
            var reason = FormattedText.Strip(user.Away?.Reason ?? "");
            lines.Add(Wording.Capital(Wording.Away(user.Away, network.App.Clock.GetUtcNow())) + (reason.Length > 0 ? ": " + Wording.Shorten(reason, 150) : ""));
        }

        void Add(string title, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                lines.Add($"{title}: {Wording.Shorten(FormattedText.Strip(value), 200)}");
            }
        }

        Add("Name", user.RealName);
        foreach (var (detail, value) in network.Profiles.Of(nick).Where(p => p.Detail.Name is not ("avatar" or "color")))
        {
            Add(detail.Title, value);
        }

        Add("Account", user.Account);
        Add("Address", user.Host is null ? null : $"{user.User}@{user.Host}");
        Add("Also in", string.Join(", ", others));
        return lines.ToImmutable();
    }
}
