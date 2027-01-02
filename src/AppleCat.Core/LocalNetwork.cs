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

using System.Net;
using System.Net.Sockets;

namespace AppleCat.Core;

/// <summary>
/// From version 15 on, macOS asks whether a program may reach computers in the user's own network. After a
/// no, connections there fail as if there was no way to them, and nothing says why.
/// </summary>
internal static class LocalNetwork
{
    private const string NoRoute = "No route to host";

    private static readonly string[] NearEnds = [".local", ".lan", ".home", ".internal", ".home.arpa"];

    public static bool CanBeBlocked => OperatingSystem.IsMacOSVersionAtLeast(15);

    /// <summary>What to look at. The permission of a program in a terminal is that of the terminal.</summary>
    public static string Advice(bool isTerminal) =>
        $"macOS may be keeping {(isTerminal ? "your terminal" : "AppleCat")} from your own network. Turn on {(isTerminal ? "the terminal program" : "AppleCat")} in System Settings, Privacy & Security, Local Network. If it is on already, check the address and whether the other computer is on";

    /// <summary>Whether a connection to this host failed the way that it does then.</summary>
    public static bool IsLikely(string detail, string host) =>
        detail.StartsWith(NoRoute, StringComparison.OrdinalIgnoreCase)
        && (IsNear(host) || (IPEndPoint.TryParse(detail[NoRoute.Length..].Trim(), out var at) && IsNear(at.Address.ToString())));

    /// <summary>An address or a name of the kind that only works at home or in a company.</summary>
    public static bool IsNear(string host)
    {
        if (!IPAddress.TryParse(host, out var address))
        {
            return !host.Contains('.', StringComparison.Ordinal)
                || NearEnds.Any(end => host.TrimEnd('.').EndsWith(end, StringComparison.OrdinalIgnoreCase));
        }

        address = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        var b = address.GetAddressBytes();
        return address.AddressFamily == AddressFamily.InterNetworkV6 ? address.IsIPv6LinkLocal || address.IsIPv6UniqueLocal
            : b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and < 32) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
    }
}
