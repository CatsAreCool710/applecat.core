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

using AppleCat.Irc.Session;

namespace AppleCat.Core;

/// <summary>
/// Marks the user away after a while without the keyboard or mouse, and back when they return.
/// Networks where they are away already are left alone.
/// </summary>
internal sealed class AutoAway(ChatApp app)
{
    private readonly HashSet<ChatNetwork> _away = [];

    public void Tick()
    {
        var minutes = app.Preferences.AutoAwayMinutes;
        if (app.Client?.IdleTime is not { } idle)
        {
            return;
        }

        if (minutes > 0 && idle >= TimeSpan.FromMinutes(minutes))
        {
            // Others who use the same bouncer from elsewhere aren't away.
            foreach (var network in app.Networks.Where(n => n is { IsConnected: true, IsAway: false } && !_away.Contains(n)
                && (n.Config.Bouncer == BouncerKind.None || app.Preferences.AutoAwayOnBouncers)))
            {
                _away.Add(network);
                _ = network.SendAsync("AWAY", network.AwayMessage);
            }
        }
        else if (_away.Count > 0)
        {
            foreach (var network in _away.Where(n => n is { IsConnected: true, IsAway: true }))
            {
                _ = network.SendAsync("AWAY");
            }

            _away.Clear();
        }
    }
}
