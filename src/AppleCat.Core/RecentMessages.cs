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
    private bool _isOther;
    private int _presses;
    private ChatLine? _line;
    private long _at;

    /// <summary>
    /// The message with a number, 1 for the newest, and how often it was asked for quickly: once, twice or
    /// three times. After the first time it is still the same message, whatever has come since.
    /// </summary>
    /// <param name="isOther">Asked for with the other keys, which have actions of their own.</param>
    /// <param name="quickly">How long two presses can be apart.</param>
    public (ChatLine? Line, int Presses) Ask(Conversation where, int number, bool isOther, TimeSpan quickly)
    {
        ArgumentNullException.ThrowIfNull(where);
        var isAgain = _line is not null && _presses < 3 && where == _where && number == _number && isOther == _isOther && clock.GetElapsedTime(_at) <= quickly;
        if (!isAgain)
        {
            (_where, _number, _isOther, _presses) = (where, number, isOther, 0);
            _line = At(where, number);
        }

        _at = clock.GetTimestamp();
        return (_line, ++_presses);
    }

    public static ChatLine? At(Conversation where, int number)
    {
        ArgumentNullException.ThrowIfNull(where);
        return where.Buffer.Lines.Where(l => !l.IsSeparator).Reverse().ElementAtOrDefault(number - 1);
    }
}
