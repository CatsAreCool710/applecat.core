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

/// <summary>Has the server hold back the messages of those who are ignored, so that they don't even come here.</summary>
public sealed partial class ChatNetwork
{
    /// <summary>Whom the server was told of on this connection, by their masks.</summary>
    private readonly HashSet<string> _silenced = new(StringComparer.OrdinalIgnoreCase);

    private long _silencedAt;

    /// <summary>When the bouncer reached its network again, whose server may know of nobody.</summary>
    private long? _returnedAt;

    /// <summary>Everyone whose private messages are ignored for good or for now, as the masks that servers take.</summary>
    private IEnumerable<string> ToSilence()
    {
        const Levels Private = Levels.Msgs | Levels.Notices | Levels.Ctcps;
        var now = App.Clock.GetUtcNow();
        var entries = IgnoredLines.Current([.. Config.Ignored, .. App.Preferences.Ignored], now).Select(IgnoredLines.Parse).ToList();
        var excepted = entries.Where(e => e.IsExcept).Select(e => e.Mask).ToList();
        foreach (var entry in entries)
        {
            // The server can't tell one text or kind of line from another, and knows no exceptions.
            // With one, only a plain nick is sure not to hold back the wrong person.
            var isSure = excepted.Count == 0 || !(entry.Mask.AsSpan().ContainsAny("!@*?") || excepted.Exists(m => m.StartsWith(entry.Mask, StringComparison.OrdinalIgnoreCase)));
            if (isSure && !entry.IsExcept && entry.Pattern.Length == 0 && (entry.Levels & Private) == Private && !Rules.IsChannel(entry.Mask) && !entry.Mask.Contains('$', StringComparison.Ordinal))
            {
                yield return entry.Mask.Contains('!', StringComparison.Ordinal) ? entry.Mask
                    : entry.Mask.Contains('@', StringComparison.Ordinal) ? "*!" + entry.Mask : entry.Mask + "!*@*";
            }
        }
    }

    /// <summary>Tells the server what changed since it was last told.</summary>
    internal void Silence()
    {
        if (!IsConnected || _readyAt is null || !Lists.Has(ServerListKind.Silence) || (!App.Preferences.IgnoresOnServer && _silenced.Count == 0))
        {
            return;
        }

        _silencedAt = App.Clock.GetTimestamp();
        var most = int.TryParse(Rules.Tokens.GetValueOrDefault("SILENCE"), out var limit) && limit > 0 ? limit : 15;
        var wanted = App.Preferences.IgnoresOnServer ? ToSilence().Distinct(StringComparer.OrdinalIgnoreCase).Take(most).ToHashSet(StringComparer.OrdinalIgnoreCase) : [];
        foreach (var mask in _silenced.Except(wanted, StringComparer.OrdinalIgnoreCase).ToList())
        {
            _silenced.Remove(mask);
            _ = Lists.ChangeAsync(ServerListKind.Silence, mask, isAdded: false);
        }

        foreach (var mask in wanted.Where(m => _silenced.Add(m)))
        {
            _ = Lists.ChangeAsync(ServerListKind.Silence, mask, isAdded: true);
        }
    }

    private void SilenceAgain()
    {
        _silenced.Clear();
        _returnedAt = App.Clock.GetTimestamp();
    }

    /// <summary>Those who are ignored for a time are let through again when it is over.</summary>
    private void SilenceIfDue()
    {
        // By then the server behind the bouncer has said what it can.
        if (_returnedAt is { } returned && App.Clock.GetElapsedTime(returned) >= TimeSpan.FromSeconds(5))
        {
            _returnedAt = null;
            Silence();
            return;
        }

        if (_silenced.Count > 0 && App.Clock.GetElapsedTime(_silencedAt) >= TimeSpan.FromSeconds(30))
        {
            Silence();
        }
    }
}
