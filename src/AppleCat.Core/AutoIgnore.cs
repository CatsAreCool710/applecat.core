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

using AppleCat.Irc.Protocol;

namespace AppleCat.Core;

/// <summary>Notices who floods the user with messages, questions to their program or invitations, to ignore them for a while.</summary>
internal sealed class AutoIgnore(ChatNetwork network)
{
    private const int MostRemembered = 500;

    /// <summary>When something came, from whose address, and of which kind.</summary>
    private readonly Queue<(long At, string Who, Levels Level)> _came = [];

    /// <summary>
    /// Counts something that came. True when that was too much, and whoever sent it is ignored from
    /// now on. <paramref name="status"/> is what they are in the channel.
    /// </summary>
    public bool Count(IrcSource from, Levels level, string status = "")
    {
        var p = network.App.Preferences;
        level &= p.AutoIgnoreLevels & Levels.All;
        if (level == Levels.None || status.Length > 0 || network.Strangers.IsFamiliar(from.Name) || network.Names.Equals(from.Name, network.Nick)
            || LineRedactor.IsKnownService(from.Name, from.Host))
        {
            return false;
        }

        var now = network.App.Clock.GetTimestamp();
        while (_came.TryPeek(out var first) && (_came.Count >= MostRemembered || network.App.Clock.GetElapsedTime(first.At, now) > TimeSpan.FromSeconds(p.AutoIgnoreSeconds)))
        {
            _came.Dequeue();
        }

        // By the address, as whoever floods soon has another nick.
        var who = from is { User.Length: > 0, Host.Length: > 0 } ? $"*!{from.User}@{from.Host}" : from.Name;
        _came.Enqueue((now, who, level));
        if (_came.Count(c => c.Level == level && c.Who.Equals(who, StringComparison.OrdinalIgnoreCase)) <= p.AutoIgnoreLines)
        {
            return false;
        }

        var until = network.App.Clock.GetUtcNow().AddMinutes(p.AutoIgnoreMinutes);
        network.SetIgnored(who, true, $"{LevelText.Write(level)} {IgnoredLines.WriteUntil(until)}");
        network.Tell(null, LineKind.Info, Levels.ClientNotice, $"Ignoring {LevelText.Write(level)} from {from.Name} for {Phrases.Count(p.AutoIgnoreMinutes, "minute")}, for flooding. /unignore {who} ends it");
        return true;
    }
}
