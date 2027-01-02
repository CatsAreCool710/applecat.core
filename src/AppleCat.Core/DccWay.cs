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
using AppleCat.Irc.Dcc;
using AppleCat.Irc.Net;

namespace AppleCat.Core;

/// <summary>Who gave the address that one of two people connects to.</summary>
internal enum DccSource
{
    /// <summary>They did, so we connect to them.</summary>
    Theirs,

    /// <summary>The user, in file_address.</summary>
    Setting,

    /// <summary>This computer, which has it.</summary>
    Computer,

    /// <summary>The server, which shows it for us.</summary>
    Server,
}

/// <summary>
/// Who connects to whom for a file or a direct chat, and where. All that is made of it is for the user
/// alone: where someone is, is nobody else's business.
/// </summary>
internal sealed record DccWay(IPAddress? Address, int Port, DccSource Source)
{
    /// <summary>We connect to them.</summary>
    public bool IsOurs => Source == DccSource.Theirs;

    public bool IsConnected { get; init; }

    public static DccWay To(DccMessage their) => new(their.Address is { } address ? DccDoor.Plain(address) : null, their.Port, DccSource.Theirs);

    public string Place => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{Address} port {Port}").TrimStart();

    /// <summary>For lists, as in "waiting, connecting to 203.0.113.5 port 5001".</summary>
    public string Now => IsConnected ? (IsOurs ? $"connected to {Place}" : $"they connected to {Place}") : IsOurs ? $"connecting to {Place}" : $"waiting for them to connect to {Place}";

    /// <summary>What the address of ours is that they were told, and what to do when it doesn't work.</summary>
    public string Meaning => (Source, IsLocal(Address)) switch
    {
        (DccSource.Setting, true) => "which is your file_address and only works inside the same network",
        (DccSource.Setting, _) => "which is your file_address. It has to be the address of your router, and the router has to pass that port on to this computer",
        (DccSource.Server, _) => "which is the address that the server shows for you. Your router has to pass that port on to this computer, and /set file_ports chooses the port",
        (_, true) => "which is this computer's address and only works inside the same network",
        _ => "which is this computer's address. A firewall may keep them out",
    };

    /// <summary>One that only leads somewhere inside a home, a company or a tunnel.</summary>
    public static bool IsLocal(IPAddress? address) => address is not null && DccDoor.Plain(address) is var plain && !IPAddress.IsLoopback(plain)
        && (plain.AddressFamily == AddressFamily.InterNetwork ? plain.GetAddressBytes()[0] is > 0 and < 224 && !FileTransfers.IsPublic(plain)
            : plain.IsIPv6LinkLocal || plain.IsIPv6UniqueLocal);

    /// <summary>What to add to an offer when the address in it can't work from everywhere, or nothing.</summary>
    public static string Doubt(DccMessage offer) => !offer.IsPassive && IsLocal(offer.Address) ? $". Their client gave {DccDoor.Plain(offer.Address!)}, which only works inside the same network" : "";

    /// <summary>Why not to connect there, with the address, or null.</summary>
    public static string? WhyNot(DccMessage to) => DccMessage.WhyNot(to.Address, to.Port) is not { } why ? null
        : to.Address is null ? why : $"{why.TrimEnd('.')}: {To(to).Place}";

    /// <summary>Nobody came in.</summary>
    /// <param name="nick">Who didn't.</param>
    /// <param name="within">How long we waited.</param>
    /// <param name="isOurOffer">We began, so they may not want it, and another way can be chosen.</param>
    public string NobodyCame(string nick, TimeSpan within, bool isOurOffer) =>
        $"{nick} didn't connect within {within.TotalMinutes:0} minutes. {(isOurOffer ? "They may not have accepted. " : "")}Their client was told {Place}, {Meaning}"
        + (isOurOffer ? ". With /set file_connection connect, AppleCat connects to them" : "");

    /// <summary>They never answered an offer where they are the one to say where to connect to.</summary>
    public static string NoAnswer(string nick, TimeSpan within) =>
        $"{nick} didn't answer within {within.TotalMinutes:0} minutes. They may not have accepted, or their client doesn't know passive offers. With /set file_connection listen, they connect to you";

    /// <summary>Why we couldn't connect to them, in words.</summary>
    /// <param name="e">What happened.</param>
    /// <param name="nick">Whose client gave the address.</param>
    /// <param name="shown">What the server shows for them, if anything.</param>
    public string Problem(Exception e, string nick, IReadOnlyList<IPAddress> shown)
    {
        var given = $", which is the address that {nick}'s client gave";
        var code = CodeOf(e);
        if (e is ProxyException)
        {
            return $"{(code is { } its ? Said(its, "the proxy") : null) ?? e.Message.TrimEnd('.')}. It was to connect to {Place}{given}";
        }

        if (code is null || Said(code.Value, Place) is not { } said)
        {
            return $"{e.Message.TrimEnd('.')}. AppleCat tried {Place}{given}";
        }

        var advice = IsLocal(Address) ? ". It only works inside the same network"
            : code == SocketError.TimedOut ? $". It may be wrong, or {nick}'s router or firewall lets nobody in"
            : code == SocketError.ConnectionRefused ? $". Their client isn't waiting there any more, or their router doesn't pass the port on"
            : Address?.AddressFamily == AddressFamily.InterNetworkV6 ? ". This computer may have no IPv6" : "";
        return said + given + advice + (shown is [var first, ..] && !shown.Contains(DccDoor.Plain(Address!)) ? $". The server shows {first} for {nick}" : "");
    }

    /// <summary>What went wrong later, in words, and between whom when it was about the connection.</summary>
    /// <param name="e">What happened.</param>
    /// <param name="nick">The other person.</param>
    /// <param name="way">What was connected, if anything was.</param>
    public static string Ended(Exception e, string nick, DccWay? way)
    {
        // An error of the disk has a number of its own, and nothing to do with where they are.
        const int Ours = unchecked((int)0x80131620);
        var said = InWords(e, nick);
        return way is { IsConnected: true } && (CodeOf(e) is not null || e.HResult == Ours) ? $"{said.TrimEnd('.')}. {(way.IsOurs ? "AppleCat" : nick)} had connected to {way.Place}" : said;
    }

    private static string InWords(Exception e, string nick) => CodeOf(e) switch
    {
        SocketError.ConnectionReset or SocketError.ConnectionAborted or SocketError.Shutdown => $"{nick}'s side cut the connection",
        SocketError.TimedOut => $"The connection to {nick} was lost",
        SocketError.NetworkDown or SocketError.NetworkUnreachable or SocketError.NetworkReset or SocketError.HostUnreachable or SocketError.HostDown => "This computer lost its connection to the network",
        _ => e.Message,
    };

    internal static SocketError? CodeOf(Exception e) => (e as SocketException ?? e.InnerException as SocketException)?.SocketErrorCode;

    private static string? Said(SocketError code, string place) => code switch
    {
        SocketError.TimedOut => $"Nobody answered at {place}",
        SocketError.ConnectionRefused => $"The connection was refused at {place}",
        SocketError.HostUnreachable or SocketError.NetworkUnreachable or SocketError.NetworkDown or SocketError.HostDown or SocketError.AddressFamilyNotSupported => $"This computer has no way to {place}",
        SocketError.AccessDenied => $"A firewall on this computer doesn't let AppleCat connect to {place}",
        SocketError.ConnectionReset or SocketError.ConnectionAborted => $"The connection was cut at {place}",
        _ => null,
    };
}
