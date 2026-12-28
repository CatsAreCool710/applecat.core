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

/// <summary>The command for colors of certain people.</summary>
public static partial class Commands
{
    private static readonly ImmutableDictionary<string, bool> NickColorOptions = new Dictionary<string, bool> { ["network"] = true }.ToImmutableDictionary();

    private static Task<bool> NickColor(CommandCall c)
    {
        var typed = CommandOptions.Read(c.Rest, NickColorOptions);
        var network = typed.Has("network") ? NamedNetwork(c.App, typed["network"]) : c.Network;
        if (typed.Problem is { } problem)
        {
            return Problem(c, problem);
        }

        if (network is null)
        {
            return Problem(c, $"There is no network {typed["network"]}");
        }

        if (typed.Words is not [var nick, .. var rest])
        {
            var all = network.Config.NickColors;
            all.ForEach(n => Show(c, n.ToString()));
            return Answer(c, all.Count == 0 ? $"No nick has a color of its own on {network.Title}" : Listed(c, Wording.Count(all.Count, "nick", "nicks"), $" on {network.Title}"));
        }

        var now = network.ColorNameOf(nick);
        if (rest.Count == 0)
        {
            return Answer(c, now is null ? $"{nick} has no color of its own" : $"{nick}: {now}");
        }

        // A name such as dark blue is written in one word.
        var color = string.Concat(rest);
        return network.SetNickColor(nick, color) is { } wrong ? Problem(c, wrong)
            : Answer(c, network.ColorNameOf(nick) is { } its ? $"{nick}: {its}" : now is null ? $"{nick} has no color of its own" : $"{nick} has the automatic color");
    }
}
