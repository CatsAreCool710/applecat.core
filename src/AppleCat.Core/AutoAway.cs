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
/// Marks the user away after a while without the keyboard or mouse, or while the computer is
/// locked, and back when they return. Networks where they are away already are left alone. It also
/// ends being away for a set time.
/// </summary>
internal sealed class AutoAway(ChatApp app)
{
    /// <summary>The networks that it marked away, and when.</summary>
    private readonly Dictionary<ChatNetwork, long> _away = [];
    private readonly Dictionary<ChatNetwork, DateTimeOffset> _until = [];
    private readonly HashSet<ChatNetwork> _returning = [];
    private bool _isLocked;

    /// <summary>The computer is locked now.</summary>
    public bool IsLocked => _isLocked;

    /// <summary>The user goes away on a network, for a time or until they say so.</summary>
    public DateTimeOffset? ReturnAfter(ChatNetwork network, TimeSpan? time)
    {
        _away.Remove(network);
        if (time is { } wait)
        {
            return _until[network] = app.Clock.GetUtcNow() + wait;
        }

        _until.Remove(network);
        return null;
    }

    public bool IsOver(ChatNetwork network) => _until.TryGetValue(network, out var until) && until <= app.Clock.GetUtcNow();

    /// <summary>How much of a set time is left, in whole minutes, or null for none.</summary>
    public TimeSpan? LeftOf(ChatNetwork network) =>
        _until.TryGetValue(network, out var until) ? TimeSpan.FromMinutes(Math.Ceiling((until - app.Clock.GetUtcNow()).TotalMinutes)) : null;

    public void Returned(ChatNetwork network) => _until.Remove(network);

    public void Forget(ChatNetwork network)
    {
        _away.Remove(network);
        _until.Remove(network);
        _returning.Remove(network);
    }

    private async Task ReturnAsync(ChatNetwork network, DateTimeOffset until)
    {
        try
        {
            if (await network.ComeBackAsync() && _until.GetValueOrDefault(network) == until)
            {
                _until.Remove(network);
            }
        }
        finally
        {
            _returning.Remove(network);
        }
    }

    public void Locked(bool isLocked)
    {
        _isLocked = isLocked;
        Tick();
    }

    private bool IsTime => (_isLocked && app.Preferences.IsAwayWhenLocked)
        || (app.Preferences.AutoAwayMinutes is > 0 and var minutes && app.Client?.IdleTime >= TimeSpan.FromMinutes(minutes));

    private async Task MarkAsync(ChatNetwork network, long at)
    {
        var message = await network.AutoAwayMessageAsync();
        if (!_away.TryGetValue(network, out var asked) || asked != at)
        {
            return;
        }

        if (message is null || !IsTime || network.IsAway || !await network.SendAsync("AWAY", message))
        {
            _away.Remove(network);
        }
    }

    public void Tick()
    {
        foreach (var (network, until) in _until.Where(u => u.Value <= app.Clock.GetUtcNow()).ToList())
        {
            // The greeting can finish before the answer to AWAY arrives.
            if (network is { IsConnected: true, IsAway: true } && _returning.Add(network))
            {
                _ = network.WatchAsync(ReturnAsync(network, until));
            }
        }

        if (IsTime)
        {
            // Others who use the same bouncer from elsewhere aren't away.
            foreach (var network in app.Networks.Where(n => n is { IsConnected: true, IsAway: false, HasNoNetwork: false } && !_away.ContainsKey(n)
                && ((n.Config.Bouncer == BouncerKind.None && n.FoundBouncer == BouncerKind.None) || app.Preferences.AutoAwayOnBouncers)))
            {
                _away[network] = app.Clock.GetTimestamp();
                _ = network.WatchAsync(MarkAsync(network, _away[network]));
            }
        }
        else
        {
            foreach (var (network, at) in _away.ToList())
            {
                if (network is { IsConnected: true, IsAway: true })
                {
                    _away.Remove(network);
                    _ = network.ComeBackAsync();
                }
                else if (!app.Networks.Contains(network) || (network.IsSettled && app.Clock.GetElapsedTime(at) > TimeSpan.FromSeconds(30)))
                {
                    // Back already. Until then the server may not have answered yet, or we are away again once it is reached.
                    _away.Remove(network);
                }
            }
        }
    }
}
