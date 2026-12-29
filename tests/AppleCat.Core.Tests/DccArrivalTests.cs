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
using System.Text.RegularExpressions;
using AppleCat.Irc.Dcc;

namespace AppleCat.Core.Tests;

/// <summary>Who may connect to this computer for a file or a direct chat. All of them are on this computer, at two of its addresses.</summary>
public sealed partial class DccArrivalTests
{
    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    /// <summary>Macs have only the first of these addresses.</summary>
    public static bool HasTwoAddresses => !OperatingSystem.IsMacOS();

    [GeneratedRegex("2130706433 ([0-9]+)")]
    private static partial Regex PortIn();

    private static async Task<TestApp> Connect(ScriptedServer server, string host)
    {
        var t = new TestApp(server.Config("#cats")) { Server = server };
        t.App.Files.AllowsThisComputer = true;
        (t.App.Preferences.FileWay, t.App.Preferences.FileAddress) = (FileWay.Listen, "127.0.0.1");
        await t.App.StartAsync();
        await server.Accept();
        await server.Expect("JOIN");
        await server.Send(":me!u@h JOIN #cats", $":ann!u@{host} JOIN #cats");
        await t.Until(() => t.Network.Find("#cats")?.FindPerson("ann") is not null, "joined");
        return t;
    }

    private static async Task<int> PortOf(ScriptedServer server) =>
        int.Parse(PortIn().Match(await server.Expect("PRIVMSG ann")).Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);

    private static async Task<NetworkStream> ConnectFrom(string address, int port)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        socket.Bind(new IPEndPoint(IPAddress.Parse(address), 0));
        await socket.ConnectAsync(IPAddress.Loopback, port, Stop);
        return new NetworkStream(socket, ownsSocket: true);
    }

    private static async Task<bool> IsHungUp(NetworkStream connection)
    {
        try
        {
            return await connection.ReadAsync(new byte[1], Stop) == 0;
        }
        catch (IOException)
        {
            return true;
        }
    }

    private static bool Has(TestApp t, string text) => t.Network.Server.Lines.Any(l => l.Text.Contains(text, StringComparison.Ordinal));

    [Theory(Skip = "This system has one address of its own", SkipUnless = nameof(HasTwoAddresses))]
    [InlineData("127.0.0.1")]
    [InlineData("::ffff:127.0.0.1")]
    public void A_file_goes_to_the_address_that_the_server_shows(string host) => OneThread.Run(async () =>
    {
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllBytesAsync(path, [1, 2, 3], Stop);
            using var server = new ScriptedServer();
            await using var t = await Connect(server, host);
            var sending = t.App.Files.OfferAsync(t.Network, "ann", path, isSecure: false);
            var port = await PortOf(server);
            for (var i = 0; i < 5; i++)
            {
                await using var wrong = await ConnectFrom("127.0.0.2", port);
                Assert.True(await IsHungUp(wrong));
            }

            Assert.Single(t.Network.Server.Lines, l => l.Text.Contains("Someone at 127.0.0.2 connected", StringComparison.Ordinal));
            await using (var right = await ConnectFrom("127.0.0.1", port))
            {
                var got = new byte[3];
                await right.ReadExactlyAsync(got, Stop);
                Assert.Equal([1, 2, 3], got);
                await right.WriteAsync(new byte[] { 0, 0, 0, 3 }, Stop);
                Assert.True(await sending);
            }

            Assert.False(Has(t, "goes to someone"));

            // Someone with a bouncer comes from elsewhere. The user has heard of it, and tries again.
            sending = t.App.Files.OfferAsync(t.Network, "ann", path, isSecure: false);
            await using var again = await ConnectFrom("127.0.0.2", await PortOf(server));
            await again.ReadExactlyAsync(new byte[3], Stop);
            await again.WriteAsync(new byte[] { 0, 0, 0, 3 }, Stop);
            Assert.True(await sending);
            Assert.True(Has(t, "goes to someone at 127.0.0.2, which isn't the address that the server shows for ann"));
        }
        finally
        {
            File.Delete(path);
        }
    });

    [Theory(Skip = "This system has one address of its own", SkipUnless = nameof(HasTwoAddresses))]
    [InlineData("user/ann", true)]
    [InlineData("2001:db8::1", true)]
    [InlineData("127.0.0.1", false)]
    public void A_direct_chat_says_from_where_they_are_when_nobody_can_tell(string host, bool isHidden) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server, host);
        var asking = t.App.DirectChats.StartAsync(t.Network, "ann", isSecure: false);
        var port = await PortOf(server);
        await using var ann = await ConnectFrom("127.0.0.2", port);
        if (!isHidden)
        {
            Assert.True(await IsHungUp(ann));
            Assert.Null(t.Network.Find("=ann"));
            await using var right = await ConnectFrom("127.0.0.1", port);
            await t.Until(() => t.Network.Find("=ann") is { IsIn: true }, "open");
            Assert.Contains(t.Conversation("=ann").Lines, l => l.Text == "The direct chat with ann is open");
            right.Close();
            await asking;
            return;
        }

        await t.Until(() => t.Network.Find("=ann") is { IsIn: true }, "open");
        Assert.Contains(t.Conversation("=ann").Lines, l => l.Text == "The direct chat with ann is open, with someone at 127.0.0.2");
        await using var line = new DccChat(ann);
        await line.SayAsync("hi", false, Stop);
        await t.Until(() => t.Conversation("=ann").Lines.Any(l => l.Text == "hi"), "heard");
        await line.DisposeAsync();
        await asking;
    });
}
