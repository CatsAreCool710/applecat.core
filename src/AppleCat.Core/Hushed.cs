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

/// <summary>What the user sent with a ^ before the command, and so doesn't want to see.</summary>
public sealed partial class ChatNetwork
{
    private static readonly TimeSpan _hushTime = TimeSpan.FromSeconds(60);

    /// <summary>To whom, what, how much of it wasn't seen yet, and when it was sent.</summary>
    private readonly List<(string Target, string Text, int Left, long At)> _hushed = [];

    /// <summary>Messages on their way that aren't shown, by what the library calls them.</summary>
    private readonly HashSet<long> _hushedSends = [];

    /// <summary>What a hidden command sends isn't shown when it comes back as a message of our own.</summary>
    private void Hush(string target, string text, bool isWanted = false)
    {
        if ((isWanted || App.IsHushed) && text.Length > 0)
        {
            _hushed.RemoveAll(h => App.Clock.GetElapsedTime(h.At) > _hushTime);
            _hushed.Add((target, text, text.Length, App.Clock.GetTimestamp()));
        }
    }

    private void HushSent(IrcMessage message, bool isWanted = false)
    {
        if (message.Command.ToUpperInvariant() is not ("PRIVMSG" or "NOTICE") || message.Parameters is not [var targets, var text, ..])
        {
            return;
        }

        const string Action = "\u0001ACTION ";
        foreach (var target in targets.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            Hush(target, text.StartsWith(Action, StringComparison.Ordinal) ? text[Action.Length..].TrimEnd('\x01') : text, isWanted);
        }
    }

    /// <summary>Whether a message of ours is one of those, or a part of one that was too long for one line.</summary>
    private bool WasHushed(string target, string text)
    {
        // A part can have a mark at its ends, for where the message goes on.
        var middle = text.Length < 20 ? text : text[(text.Length / 4)..^(text.Length / 4)];
        var at = _hushed.FindIndex(h => Names.Equals(h.Target, target) && App.Clock.GetElapsedTime(h.At) <= _hushTime
            && (h.Text == text || (h.Text.Length > text.Length / 2 && middle.Length >= 10 && h.Text.Contains(middle, StringComparison.Ordinal))));
        if (at < 0)
        {
            return false;
        }

        // What the user says again themselves is shown.
        var (to, whole, left, since) = _hushed[at];
        _hushed.RemoveAt(at);
        if (left - text.Length > 0)
        {
            _hushed.Insert(at, (to, whole, left - text.Length, since));
        }

        return true;
    }
}
