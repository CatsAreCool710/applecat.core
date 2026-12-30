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

using System.Text.RegularExpressions;
using AppleCat.Irc.Protocol;
using AppleCat.Irc.Session;

namespace AppleCat.Core;

/// <summary>Which masks in a channel's lists fit a person.</summary>
public static partial class BanMasks
{
    private const int MostLevels = 5;

    /// <summary>
    /// Whether a mask fits someone, as far as can be told from here. Besides nick!user@host it knows
    /// the ways that servers write one for an account or a real name, such as $a:ann and ~account:ann.
    /// </summary>
    public static bool Fits(string mask, UserInfo user, CaseMapping mapping)
    {
        ArgumentNullException.ThrowIfNull(mask);
        ArgumentNullException.ThrowIfNull(user);
        return Fits(mask, user, mapping, 0) == true;
    }

    /// <summary>The same, or null for a mask with more in each other than any server makes.</summary>
    private static bool? Fits(string mask, UserInfo user, CaseMapping mapping, int depth)
    {
        if (depth > MostLevels)
        {
            return null;
        }

        var isNamed = Named().IsMatch(mask);
        if (isNamed || Extended().IsMatch(mask))
        {
            var rest = isNamed ? mask : mask[1..];
            var (kind, value) = rest.Split(':', 2) is [var k, var v] ? (k, v) : (rest, "");
            var isNot = kind.StartsWith('~') || kind.StartsWith('!');
            bool? fits = kind.TrimStart('~', '!') switch
            {
                "a" or "account" or "R" => user.Account is { } account && (value.Length == 0 || IrcMask.IsMatch(value, account, mapping)),
                "r" or "realname" when value.Length > 0 => user.RealName is { } name && IrcMask.IsMatch(value, name, mapping),
                "U" or "unauthed" => user.Account is null && IsAt(value),

                // Of something else, such as not being able to talk, for whoever the rest fits.
                "q" or "quiet" or "n" or "nickchange" or "j" or "join" or "m" or "msgbypass" or "f" or "forward" or "mute" or "blockcolor" or "stripcolor" => Fits(value, user, mapping, depth + 1),
                "t" or "time" when value.Split(':', 2) is [_, var timed] => Fits(timed, user, mapping, depth + 1),
                _ => false,
            };
            return fits is { } known ? known != isNot : null;
        }

        // "m:mask" and the like, as some servers write the same.
        return mask.Length > 2 && mask[1] == ':' && char.IsAsciiLetter(mask[0])
            ? mask[0] switch
            {
                'R' => user.Account is { } account && IrcMask.IsMatch(mask[2..], account, mapping),
                'r' => user.RealName is { } name && IrcMask.IsMatch(mask[2..], name, mapping),
                _ => Fits(mask[2..], user, mapping, depth + 1),
            }
            : IsAt(mask);

        bool IsAt(string plain)
        {
            // Some lists have a channel to go to after the mask.
            plain = plain.Split('$', 2)[0];
            return plain.Length > 0 && IrcMask.IsMatch(Whole(plain), $"{user.Nick}!{user.User ?? "*"}@{user.Host ?? "*"}", mapping);
        }
    }

    /// <summary>Whether an entry of the list of bans only keeps from talking.</summary>
    public static bool IsQuiet(string mask) => Quiet().IsMatch(mask);

    [GeneratedRegex(@"^~?(?:(?:t|time):\d+:~?)?(?:q|quiet|m|mute):")]
    private static partial Regex Quiet();

    /// <summary>$a, $~a:ann, ~account:ann and the like, and not a mask such as ~user@host.</summary>
    [GeneratedRegex(@"^(?:\$[~!]?[A-Za-z]+(?::|$)|~!?[A-Za-z]+:)")]
    private static partial Regex Extended();

    /// <summary>The same by name and without a sign, as newer servers write it.</summary>
    [GeneratedRegex(@"^!?(?:account|realname|unauthed|mute|quiet|nickchange|join|blockcolor|stripcolor):")]
    private static partial Regex Named();

    /// <summary>A mask that leaves parts out, as the server fills it up.</summary>
    private static string Whole(string mask) => (mask.Contains('!', StringComparison.Ordinal), mask.Contains('@', StringComparison.Ordinal)) switch
    {
        (true, true) => mask,
        (true, false) => mask + "@*",
        (false, true) => "*!" + mask,
        _ => mask + "!*@*",
    };
}
