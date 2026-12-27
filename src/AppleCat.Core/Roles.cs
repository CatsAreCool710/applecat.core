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

/// <summary>What someone can be in a channel or on the network.</summary>
public enum Role
{
    Owner,
    Admin,
    Op,
    Halfop,
    Voice,

    /// <summary>A status that this server has and few others do.</summary>
    Other,
    ServerOperator,
    Bot,
}

/// <summary>How roles are shown beside nicks.</summary>
public enum RoleStyle
{
    None,

    /// <summary>The channel's own signs, such as @ and +.</summary>
    Signs,
    Words,
    Icons,
}

/// <summary>A role that someone has, its sign, or nothing when it has none, and its name.</summary>
public sealed record RoleMark(Role Role, string Sign, string Name)
{
    /// <summary>The name of its color.</summary>
    public string Color => Role switch
    {
        Role.Owner => "owner",
        Role.Admin => "admin",
        Role.Op => "op",
        Role.Halfop => "halfop",
        Role.ServerOperator => "operator",
        Role.Bot => "bot",
        _ => "voice",
    };

    /// <summary>The highest status someone has in the channel, and what they are on the network.</summary>
    public static ImmutableArray<RoleMark> Of(string status, bool isServerOperator, bool isBot)
    {
        ArgumentNullException.ThrowIfNull(status);
        var marks = ImmutableArray.CreateBuilder<RoleMark>();
        if (status.Length > 0)
        {
            var role = status[0] switch { '~' => Role.Owner, '&' => Role.Admin, '@' => Role.Op, '%' => Role.Halfop, '+' => Role.Voice, _ => Role.Other };
            marks.Add(new(role, status[..1], role == Role.Voice ? "voiced" : Wording.StatusName(status[0])));
        }

        if (isServerOperator)
        {
            marks.Add(new(Role.ServerOperator, "", "server operator"));
        }

        if (isBot)
        {
            marks.Add(new(Role.Bot, "", "bot"));
        }

        return marks.ToImmutable();
    }
}
