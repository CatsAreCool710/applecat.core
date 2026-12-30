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

/// <summary>Waits at a port for one person, and goes on waiting after someone who isn't let in.</summary>
internal sealed class DccDoor : IDisposable
{
    private readonly Socket _socket;

    private DccDoor(Socket socket) => _socket = socket;

    public int Port => ((IPEndPoint)_socket.LocalEndPoint!).Port;

    /// <summary>Listens on the first free port of these, or on any when both are 0.</summary>
    public static DccDoor Open(int lowest, int highest)
    {
        for (var port = lowest; ; port++)
        {
            // Both kinds of address, unless the system has the newer one turned off.
            var hasBoth = Socket.OSSupportsIPv6;
            var socket = new Socket(hasBoth ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                if (hasBoth)
                {
                    socket.DualMode = true;
                }

                socket.ExclusiveAddressUse = true;
                socket.Bind(new IPEndPoint(hasBoth ? IPAddress.IPv6Any : IPAddress.Any, port));
                socket.Listen(5);
                return new DccDoor(socket);
            }
            catch (SocketException) when (port < highest)
            {
                socket.Dispose();
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
    }

    /// <summary>The first connection that may come in. No other is let in afterwards.</summary>
    public async Task<(NetworkStream Connection, IPAddress From)> AcceptAsync(Func<IPAddress, Task<bool>> mayEnter, CancellationToken stop)
    {
        while (true)
        {
            var connection = await _socket.AcceptAsync(stop);
            try
            {
                var from = Plain(((IPEndPoint)connection.RemoteEndPoint!).Address);
                if (await mayEnter(from).WaitAsync(stop))
                {
                    _socket.Dispose();
                    connection.NoDelay = true;
                    return (new NetworkStream(connection, ownsSocket: true), from);
                }
            }
            catch (SocketException)
            {
                // Gone again already.
            }
            catch
            {
                connection.Dispose();
                throw;
            }

            connection.Dispose();
        }
    }

    /// <summary>The same address can be written in the older way, in the newer, and with a network card's number.</summary>
    public static IPAddress Plain(IPAddress address) =>
        address.IsIPv4MappedToIPv6 ? address.MapToIPv4()
        : address.AddressFamily == AddressFamily.InterNetworkV6 ? new IPAddress(address.GetAddressBytes()) : address;

    public void Dispose() => _socket.Dispose();
}

/// <summary>
/// Who may connect to this computer for a file or a direct chat. Whoever finds the port could be the
/// first, so only the address that the server shows for the person is let in. Where it shows none, the
/// first one is, and the user hears from where.
/// </summary>
internal sealed class DccArrivals(ChatApp app)
{
    private static readonly TimeSpan LooksWithin = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan Remembers = TimeSpan.FromHours(1);
    private const int MostTold = 3;

    /// <summary>Who was turned away for whom. Someone with a bouncer comes from another address than the server shows.</summary>
    private readonly List<(ChatNetwork Network, string Nick, IPAddress From, long At)> _turnedAway = [];

    /// <summary>Waits for someone. What comes back beside the connection is what to tell of the address, or nothing when it is theirs.</summary>
    /// <param name="network">Where they are.</param>
    /// <param name="nick">Whom we wait for.</param>
    /// <param name="offered">The address that they gave themselves, if they did.</param>
    /// <param name="own">The address that they were told to connect to.</param>
    /// <param name="what">What they connect for, as in "for cat.png".</param>
    /// <param name="again">What the user types to let someone in who was turned away.</param>
    /// <param name="door">Where they come in.</param>
    /// <param name="stop">Stops waiting.</param>
    /// <param name="looks">Gets what ends when their address is known. Whoever connects before waits until then.</param>
    public async Task<(NetworkStream Connection, string Note)> WaitAsync(
        ChatNetwork network, string nick, IPAddress? offered, IPAddress own, string what, string again, DccDoor door, CancellationToken stop, Action<Task>? looks = null)
    {
        // An address inside someone's own network isn't the one that they come from.
        var looking = FileTransfers.IsPublic(offered) ? Task.FromResult<IReadOnlyList<IPAddress>>([DccDoor.Plain(offered!)]) : LookAsync(network, nick, own.AddressFamily);
        looks?.Invoke(looking);
        _turnedAway.RemoveAll(t => app.Clock.GetElapsedTime(t.At) > Remembers);
        var before = _turnedAway.Where(t => t.Network == network && network.Names.Equals(t.Nick, nick)).Select(t => t.From).Distinct().ToList();
        _turnedAway.RemoveAll(t => t.Network == network && network.Names.Equals(t.Nick, nick));
        List<IPAddress> told = [];
        var (connection, from) = await door.AcceptAsync(async from =>
        {
            var known = await looking;

            // The user heard of that one and tried again. With several, nobody can say which it was.
            if (known.Count == 0 || known.Contains(from) || before is [var only] && only.Equals(from))
            {
                return true;
            }

            if (!told.Contains(from) && told.Count < MostTold)
            {
                told.Add(from);
                _turnedAway.Add((network, nick, from, app.Clock.GetTimestamp()));
                network.Tell(null, LineKind.Error, Levels.Dcc, $"Someone at {from} connected {what} and was turned away, because the server shows {known[0]} for {nick}. "
                    + $"If {nick} uses a bouncer, it can still be {nick}: {again} lets that address in", isSaid: false, place: RoutePlace.ServerAndCurrent);
                app.Announcer.Problem($"Someone at {from} was turned away, because {nick} has another address");
            }

            return false;
        }, stop);
        var its = await looking;
        return (connection, its.Contains(from) ? "" : its.Count == 0 ? $"{from}" : $"{from}, which isn't the address that the server shows for {nick}");
    }

    /// <summary>The addresses that the server shows for someone, or none when it hides them.</summary>
    private async Task<IReadOnlyList<IPAddress>> LookAsync(ChatNetwork network, string nick, AddressFamily family)
    {
        try
        {
            var host = network.Conversations.Select(c => c.Kind == ConversationKind.Channel ? c.FindPerson(nick)?.Member.User.Host : null).FirstOrDefault(h => h is { Length: > 0 })
                ?? (await network.LookUpAsync(nick).WaitAsync(LooksWithin, app.Clock))?.Host;
            if (host is not { Length: > 0 } || network.Proxy is not null)
            {
                return [];
            }

            if (IPAddress.TryParse(host, out var address))
            {
                address = DccDoor.Plain(address);
                return address.AddressFamily == family && IsTheirs(address) ? [address] : [];
            }

            // A name made up by the server or chosen by the person may belong to another computer. Then its address has another name.
            if (Uri.CheckHostName(host) != UriHostNameType.Dns || !host.Contains('.', StringComparison.Ordinal))
            {
                return [];
            }

            var found = (await Dns.GetHostAddressesAsync(host, family).WaitAsync(LooksWithin, app.Clock)).Select(DccDoor.Plain).Where(IsTheirs).ToList();
            return found is [var first, ..] && host.Equals((await Dns.GetHostEntryAsync(first).WaitAsync(LooksWithin, app.Clock)).HostName, StringComparison.OrdinalIgnoreCase) ? found : [];
        }
        catch (Exception e) when (e is SocketException or TimeoutException or ArgumentException)
        {
            return [];
        }
    }

    /// <summary>One inside a network of their own, or of the server's, says nothing.</summary>
    private bool IsTheirs(IPAddress address) => app.Files.AllowsThisComputer || address.AddressFamily == AddressFamily.InterNetworkV6 || FileTransfers.IsPublic(address);
}
