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

/// <summary>
/// Tells once that the user is away or back when it is on several networks at the same time, as each
/// server answers for itself. Only when the user wants that, as most know a line for each of them. It is for whatever marks them away: a command, the time, a locked
/// computer, or do not disturb.
/// </summary>
internal sealed class AwayTogether(ChatApp app)
{
    /// <summary>A server that takes longer to answer is told of alone.</summary>
    private static readonly TimeSpan _patience = TimeSpan.FromSeconds(3);

    private readonly Dictionary<ChatNetwork, (bool IsAway, long At)> _asked = [];
    private readonly List<(ChatNetwork Network, string Text)> _told = [];
    private bool _isAway;
    private bool _isNew;
    private int _round;

    public void Asked(ChatNetwork network, bool isAway) => _asked[network] = (isAway, app.Clock.GetTimestamp());

    public void Forget(ChatNetwork network)
    {
        _asked.Remove(network);
        _told.RemoveAll(t => t.Network == network);
    }

    /// <summary>
    /// A server answered. False when no other one is about to say the same, and then it is told as it
    /// is. Otherwise it is told here, with the others.
    /// </summary>
    /// <param name="isNew">Whether that changed something there, which is what has a sound.</param>
    public bool Answered(ChatNetwork network, bool isAway, bool isNew, string text)
    {
        var wasAsked = _asked.Remove(network) && app.Preferences.ShowsOwnAwayOnce;
        if (_told.Count > 0 && (_isAway != isAway || _told.Any(t => t.Network == network)))
        {
            Tell();
        }

        var isWaiting = _asked.Any(a => a.Value.IsAway == isAway && a.Key.IsConnected && app.Clock.GetElapsedTime(a.Value.At) < _patience);
        if (!wasAsked || (_told.Count == 0 && !isWaiting))
        {
            return false;
        }

        _told.Add((network, text));
        (_isAway, _isNew) = (isAway, _isNew || isNew);
        if (!isWaiting)
        {
            Tell();
        }
        else if (_told.Count == 1)
        {
            _ = network.WatchAsync(TellLaterAsync(_round));
        }

        return true;
    }

    private async Task TellLaterAsync(int round)
    {
        await Task.Delay(_patience, app.Clock);
        if (round == _round)
        {
            Tell();
        }
    }

    private void Tell()
    {
        _round++;
        var told = _told.ToList();
        var isNew = _isNew;
        _told.Clear();
        _isNew = false;
        if (told.Count == 0)
        {
            return;
        }

        if (isNew)
        {
            app.Sound(_isAway ? SoundEvent.OwnAway : SoundEvent.OwnBack, null);
        }

        if (told is [var (only, alone)])
        {
            only.AwayChanged(alone, _isAway);
            return;
        }

        var where = app.Current ?? told[0].Network.Server;
        foreach (var (network, text) in told.Where(t => t.Network.Server != where))
        {
            app.News(network.Server, text, isSpoken: false);
        }

        // The message and the time are said when they are the same everywhere.
        var begin = _isAway ? "You are away" : "You are back";
        var rest = told.Select(t => t.Text[begin.Length..]).Distinct().ToList();
        var all = $"{begin} on {told.Count} networks{(rest.Count == 1 ? rest[0] : "")}";
        if (app.IsUserActing || told.Any(t => t.Network.IsAsking))
        {
            app.Reply(where, all);
        }
        else
        {
            app.News(where, all);
        }
    }
}
