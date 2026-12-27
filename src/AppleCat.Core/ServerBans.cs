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
using System.Globalization;

namespace AppleCat.Core;

/// <summary>What a server's operators can ban, or let through.</summary>
public enum ServerBanKind
{
    /// <summary>A user@host on this server.</summary>
    KLine,

    /// <summary>A user@host on the whole network.</summary>
    GLine,

    /// <summary>An IP address.</summary>
    ZLine,

    /// <summary>An IP address, on servers without Z-lines.</summary>
    DLine,

    /// <summary>A user@host that the network then ignores.</summary>
    Shun,

    /// <summary>A nick.</summary>
    QLine,

    /// <summary>A user@host that no ban is for.</summary>
    ELine,
}

/// <summary>
/// Server bans, in the order of words that each kind of server wants. Some want the time after
/// the address and some before it, and each takes bans away in its own way.
/// </summary>
public static class ServerBans
{
    /// <summary>The kinds that a server has, by what it says it runs.</summary>
    public static ImmutableArray<ServerBanKind> KindsOf(string program) => FamilyOf(program) switch
    {
        Family.Unreal => [ServerBanKind.KLine, ServerBanKind.GLine, ServerBanKind.ZLine, ServerBanKind.Shun],
        Family.Insp => [ServerBanKind.KLine, ServerBanKind.GLine, ServerBanKind.ZLine, ServerBanKind.QLine, ServerBanKind.ELine, ServerBanKind.Shun],
        Family.Ergo => [ServerBanKind.KLine, ServerBanKind.DLine],
        Family.Ratbox => [ServerBanKind.KLine, ServerBanKind.DLine, ServerBanKind.QLine],
        _ => [.. Enum.GetValues<ServerBanKind>()],
    };

    public static string NameOf(ServerBanKind kind) => kind switch
    {
        ServerBanKind.KLine => "K-line, an address on this server",
        ServerBanKind.GLine => "G-line, an address on the whole network",
        ServerBanKind.ZLine => "Z-line, an IP address",
        ServerBanKind.DLine => "D-line, an IP address",
        ServerBanKind.Shun => "Shun, ignores an address",
        ServerBanKind.QLine => "Q-line, a nick",
        _ => "E-line, an exception from bans",
    };

    /// <summary>What is wrong with a time, or null. It is minutes, or a number with m, h, d or w. Nothing is for good.</summary>
    public static string? WhyNotTime(string time) => string.IsNullOrWhiteSpace(time) || MinutesOf(time) > 0 ? null : "Type a time such as 30 for minutes, 2h or 1d, or nothing for good";

    /// <summary>The words of the command that makes a ban.</summary>
    public static ImmutableArray<string> Add(ServerBanKind kind, string program, string target, string time, string reason)
    {
        var minutes = MinutesOf(time);
        reason = string.IsNullOrWhiteSpace(reason) ? "No reason given" : reason.Trim();
        var family = FamilyOf(program);
        var isTimeFirst = family is Family.Ratbox or Family.Ergo || (family == Family.Other && kind is ServerBanKind.KLine or ServerBanKind.DLine);
        if (!isTimeFirst)
        {
            return [Word(kind, family), target, minutes == 0 ? "0" : minutes.ToString(CultureInfo.InvariantCulture) + "m", reason];
        }

        var first = minutes.ToString(CultureInfo.InvariantCulture) + (family == Family.Ergo ? "m" : "");
        return minutes == 0 ? [Word(kind, family), target, reason] : [Word(kind, family), first, target, reason];
    }

    /// <summary>The words of the command that takes one away.</summary>
    public static ImmutableArray<string> Remove(ServerBanKind kind, string program, string target)
    {
        var family = FamilyOf(program);
        return family switch
        {
            Family.Unreal => [Word(kind, family), "-" + target],
            Family.Insp => [Word(kind, family), target],
            _ when kind is ServerBanKind.KLine or ServerBanKind.DLine || family == Family.Ratbox => ["UN" + Word(kind, family), target],
            _ => [Word(kind, family), "-" + target],
        };
    }

    private static string Word(ServerBanKind kind, Family family) =>
        kind == ServerBanKind.QLine && family == Family.Ratbox ? "RESV" : kind.ToString().ToUpperInvariant();

    private static int MinutesOf(string time)
    {
        time = time.Trim();
        if (time.Length == 0)
        {
            return 0;
        }

        var unit = char.ToLowerInvariant(time[^1]) switch
        {
            'm' => 1,
            'h' => 60,
            'd' => 60 * 24,
            'w' => 60 * 24 * 7,
            >= '0' and <= '9' => 0,
            _ => -1,
        };
        return unit >= 0 && int.TryParse(unit == 0 ? time : time[..^1], NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number is > 0 and <= 100_000
            ? number * Math.Max(1, unit) : -1;
    }

    private static Family FamilyOf(string program)
    {
        bool Has(string part) => program.Contains(part, StringComparison.OrdinalIgnoreCase);
        return Has("unreal") ? Family.Unreal
            : Has("inspircd") ? Family.Insp
            : Has("ergo") || Has("oragono") ? Family.Ergo
            : Has("solanum") || Has("charybdis") || Has("ratbox") || Has("hybrid") || Has("juno") ? Family.Ratbox
            : Family.Other;
    }

    private enum Family
    {
        Other,
        Unreal,
        Insp,
        Ergo,
        Ratbox,
    }
}
