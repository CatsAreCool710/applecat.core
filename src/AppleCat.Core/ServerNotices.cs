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
using System.Text.RegularExpressions;

namespace AppleCat.Core;

/// <summary>What a server tells its operators about.</summary>
public enum ServerNoticeKind
{
    /// <summary>Anything else.</summary>
    Other,
    Connections,
    Nicks,
    Kills,
    Bans,
    Operators,
    Floods,
    Refused,
    Channels,
    Links,
}

/// <summary>Where server notices of one kind go.</summary>
public enum NoticePlace
{
    /// <summary>The network's server window, or a window that takes server notices.</summary>
    Server,

    /// <summary>A window of their own.</summary>
    Window,
    Hidden,
}

/// <summary>
/// Sorts what servers tell their operators. There is no standard for these, only the words that
/// the usual servers have for them, so what isn't known stays with the others.
/// </summary>
public static partial class ServerNotices
{
    public static ImmutableArray<ServerNoticeKind> Kinds { get; } = [.. Enum.GetValues<ServerNoticeKind>().Where(k => k != ServerNoticeKind.Other), ServerNoticeKind.Other];

    /// <summary>The kind in words, which is also the name of its window.</summary>
    public static string NameOf(ServerNoticeKind kind) => kind switch
    {
        ServerNoticeKind.Connections => "Users connecting",
        ServerNoticeKind.Nicks => "Nick changes",
        ServerNoticeKind.Kills => "Kills",
        ServerNoticeKind.Bans => "Server bans",
        ServerNoticeKind.Operators => "Operators",
        ServerNoticeKind.Floods => "Floods and spam",
        ServerNoticeKind.Refused => "Refused connections",
        ServerNoticeKind.Channels => "New channels",
        ServerNoticeKind.Links => "Server links",
        _ => "Other server notices",
    };

    /// <summary>The kind of a notice, by what the server says it is about or else by its words.</summary>
    public static ServerNoticeKind KindOf(string text, string? happened = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (happened is not null)
        {
            return OfEvent(happened);
        }

        // The first that fits: a refused client is also one that connects, and a ban names the operator.
        return Floods().IsMatch(text) ? ServerNoticeKind.Floods
            : Refused().IsMatch(text) ? ServerNoticeKind.Refused
            : Kills().IsMatch(text) ? ServerNoticeKind.Kills
            : Bans().IsMatch(text) ? ServerNoticeKind.Bans
            : Operators().IsMatch(text) ? ServerNoticeKind.Operators
            : Nicks().IsMatch(text) ? ServerNoticeKind.Nicks
            : Connections().IsMatch(text) ? ServerNoticeKind.Connections
            : LinksOfServers().IsMatch(text) ? ServerNoticeKind.Links
            : Channels().IsMatch(text) ? ServerNoticeKind.Channels
            : ServerNoticeKind.Other;
    }

    /// <summary>The kind of one of UnrealIRCd's events, which have the same names in every language and version.</summary>
    private static ServerNoticeKind OfEvent(string name)
    {
        bool Starts(string with) => name.StartsWith(with, StringComparison.Ordinal);
        return name switch
        {
            "FLOOD_BLOCKED" or "HANDSHAKE_DATA_FLOOD" or "TLS_HANDSHAKE_FLOOD" or "HIGH_CONNECTION_RATE" or "SENDQ_EXCEEDED" or "RECVQ_EXCEEDED" or "SPAMFILTER_MATCH"
                or "ANTIRANDOM_DENIED_USER" or "ANTIMIXEDUTF8_HIT" => ServerNoticeKind.Floods,
            "CBL_HIT_REJECTED_USER" or "MAXPERIP_LIMIT" or "NO_HOST_MATCH" or "AUTHENTICATION_FAILED" => ServerNoticeKind.Refused,
            "KILL_COMMAND" => ServerNoticeKind.Kills,
            "RMTKL_COMMAND" or "BAN_REALNAME" => ServerNoticeKind.Bans,
            "FORCED_NICK_CHANGE" or "LOCAL_NICK_CHANGE" or "REMOTE_NICK_CHANGE" or "NICK_COLLISION" => ServerNoticeKind.Nicks,
            "SERVER_LINKED" or "SERVER_LINKED_REMOTE" or "SERVER_SYNCED" => ServerNoticeKind.Links,
            "SAJOIN_COMMAND" or "SAPART_COMMAND" or "SAMODE_COMMAND" or "CHGHOST_COMMAND" or "CHGIDENT_COMMAND" or "CHGNAME_COMMAND" => ServerNoticeKind.Operators,
            _ when Starts("CONNTHROTTLE_") => ServerNoticeKind.Floods,
            _ when Starts("TKL_") || Starts("QLINE_") => ServerNoticeKind.Bans,
            _ when Starts("OPER_") || Starts("OPEROVERRIDE_") => ServerNoticeKind.Operators,
            _ when Starts("LINK_") || Starts("REMOTE_LINK_") => ServerNoticeKind.Links,
            _ when name.EndsWith("_CLIENT_CONNECT", StringComparison.Ordinal) || name.EndsWith("_CLIENT_DISCONNECT", StringComparison.Ordinal) => ServerNoticeKind.Connections,
            _ => ServerNoticeKind.Other,
        };
    }

    private const RegexOptions How = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    [GeneratedRegex(@"\b(flood(er|ing)?|spam(bot|mer|ming)?|clones?|possible .*bot|excess flood)\b", How)]
    private static partial Regex Floods();

    [GeneratedRegex(@"\b(reject(ed|ing)|unauthori[sz]ed|refus(ed|ing)|throttled?|too many (connections|clones)|(k|g|z|x|d)-?lined client|banned client)\b", How)]
    private static partial Regex Refused();

    [GeneratedRegex(@"\b(received kill|kill message|killed)\b|^\W*kill\b", How)]
    private static partial Regex Kills();

    [GeneratedRegex(@"\b([kgzxdeq]-?lines?|shuns?|resvs?|klined?|temporary .*line|akills?|server ban|(un)?dlined?|expired .*ban)\b", How)]
    private static partial Regex Bans();

    [GeneratedRegex(@"\b(opered up|is now an? (irc |server )?(oper|operator|admin)|failed oper|oper attempt|(de-?)?oper(ed|ator)?|samode|sajoin|sapart|sanick|override)\b", How)]
    private static partial Regex Operators();

    [GeneratedRegex(@"\bnick(name)? change\b|\bchanged (their|his|her) nick\b|\bhas changed .*nick\b", How)]
    private static partial Regex Nicks();

    [GeneratedRegex(@"\bclient (connecting|exiting|disconnecting|connected|disconnected)\b|\bCONNECT\b.*:|^\W*(quit|connect(ed)?|disconnect(ed)?)\b", How)]
    private static partial Regex Connections();

    [GeneratedRegex(@"\b(net(join|split|break)|link with|server .*(split|link(ed|ing)?|introduced)|squit|end of burst|burst)\b", How)]
    private static partial Regex LinksOfServers();

    [GeneratedRegex(@"\b(is creating|created|creating) (new )?channel\b|\bchannel .* created\b|\bcreating channel\b", How)]
    private static partial Regex Channels();
}
