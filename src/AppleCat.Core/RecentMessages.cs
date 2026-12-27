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

/// <summary>Reads the newest messages by number, and copies one when its number comes twice in a row.</summary>
public sealed class RecentMessages(TimeProvider clock)
{
    private Conversation? _where;
    private int _number;
    private ChatLine? _line;
    private long _at;

    /// <summary>
    /// The message with a number, 1 for the newest, and whether to copy it. The second time it is the one
    /// that was read the first time, whatever has come since.
    /// </summary>
    public (ChatLine? Line, bool IsCopied) Ask(Conversation where, int number, TimeSpan twice)
    {
        ArgumentNullException.ThrowIfNull(where);
        if (_line is { } read && where == _where && number == _number && clock.GetElapsedTime(_at) <= twice)
        {
            _line = null;
            return (read, true);
        }

        (_where, _number, _at) = (where, number, clock.GetTimestamp());
        _line = At(where, number);
        return (_line, false);
    }

    public static ChatLine? At(Conversation where, int number)
    {
        ArgumentNullException.ThrowIfNull(where);
        return where.Lines.Where(l => l.Kind != LineKind.Day).Reverse().ElementAtOrDefault(number - 1);
    }
}
