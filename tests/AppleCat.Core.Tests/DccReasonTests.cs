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

using System.Globalization;
using System.Net;
using System.Net.Sockets;
using AppleCat.Irc.Dcc;
using AppleCat.Irc.Session;

namespace AppleCat.Core.Tests;

/// <summary>What the user hears of who connects to whom for a file or a direct chat, and of why it came to nothing.</summary>
public sealed class DccReasonTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("applecat-files-").FullName;

    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private async Task<TestApp> Connect(ScriptedServer server, bool allowsThisComputer = true, string host = "h", Action<NetworkConfig>? changes = null)
    {
        var config = server.Config("#cats");
        changes?.Invoke(config);
        var t = new TestApp(config) { Server = server };
        t.App.Files.AllowsThisComputer = allowsThisComputer;
        t.App.Files.UsualFolder = _folder;
        await t.App.StartAsync();
        await server.Accept();
        await server.Expect("JOIN");
        await server.Send(":me!u@h JOIN #cats", $":ann!u@{host} JOIN #cats");
        await t.Until(() => t.Network.Find("#cats")?.FindPerson("ann") is not null, "joined");
        return t;
    }

    private static string Dcc(string text) => $":ann!u@h PRIVMSG me :\u0001DCC {text}\u0001";

    private static async Task<FileTransfer> Offer(TestApp t, string text)
    {
        await t.Server!.Send(Dcc(text));
        await t.Until(() => t.App.Files.Offered(t.Network) is not null, "offered");
        return t.App.Files.Offered(t.Network)!;
    }

    private static bool HasLine(TestApp t, string text) => t.Network.Server.Lines.Any(l => l.Text.Contains(text, StringComparison.Ordinal));

    private static int ClosedPort()
    {
        using var closed = DccListener.Open(0, 0);
        return closed.Port;
    }

    private async Task<string> SomeFile(string name = "cat.jpg")
    {
        var path = Path.Combine(_folder, name);
        await File.WriteAllBytesAsync(path, [1, 2, 3], Stop);
        return path;
    }

    [Fact]
    public void A_file_that_cannot_be_fetched_says_from_where_and_why() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server, host: "198.51.100.7");
        var port = ClosedPort();
        var file = await Offer(t, $"SEND cat.png 2130706433 {port} 10");
        Assert.Equal($"cat.png from ann, offered at 127.0.0.1 port {port}, 10 bytes", file.ToString());
        Assert.False(await t.App.Files.AcceptAsync(file).WaitAsync(TimeSpan.FromSeconds(20), Stop));
        Assert.StartsWith($"The connection was refused at 127.0.0.1 port {port}, which is the address that ann's client gave. ", file.Problem, StringComparison.Ordinal);
        Assert.EndsWith(". The server shows 198.51.100.7 for ann", file.Problem, StringComparison.Ordinal);
        Assert.Contains("cat.png from ann failed. " + file.Problem, t.Listener.Said);
        Assert.Equal("cat.png from ann, " + file.Problem, file.ToString());

        // Who connects where is in the buffer as it happens, but nobody has to hear it each time.
        Assert.True(HasLine(t, $"Connecting to ann at 127.0.0.1 port {port}"));
        Assert.DoesNotContain(t.Listener.Said, s => s.Contains("Connecting to", StringComparison.Ordinal));
        t.Listener.Take();
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/dcc"));
        Assert.Contains(t.Listener.Said, s => s.Contains($"127.0.0.1 port {port}", StringComparison.Ordinal));

        // The same for a direct chat. None of it goes to anyone else.
        await server.Send(Dcc($"CHAT chat 2130706433 {port}"));
        await t.Until(() => t.App.DirectChats.Offered(t.Network) is not null, "asked");
        Assert.Equal($"Direct chat with ann, offered at 127.0.0.1 port {port}", t.App.DirectChats.Offered(t.Network)!.ToString());
        Assert.False(await t.App.DirectChats.AcceptAsync(t.App.DirectChats.Offered(t.Network)!).WaitAsync(TimeSpan.FromSeconds(20), Stop));
        Assert.Contains(t.Listener.Said, s => s.StartsWith($"No direct chat with ann. The connection was refused at 127.0.0.1 port {port}", StringComparison.Ordinal));
        Assert.DoesNotContain(await server.Rest(t), l => l.Contains("127.0.0.1", StringComparison.Ordinal) || l.Contains("198.51.100.7", StringComparison.Ordinal));
    });

    [Fact]
    public void An_address_that_only_works_inside_a_network_is_named_with_the_offer() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server);
        await Offer(t, "SEND cat.png 3232235781 5001 10");
        Assert.Contains("ann offers you cat.png, 10 bytes. Their client gave 192.168.1.5, which only works inside the same network", t.Listener.Said);
        await server.Send(Dcc("CHAT chat 3232235781 5001"), Dcc("SEND nonsense"));
        await t.Until(() => t.Listener.Said.Exists(s => s.StartsWith("ann asks for a direct chat", StringComparison.Ordinal) && s.Contains("192.168.1.5", StringComparison.Ordinal)), "asked");
        await t.Until(() => t.Listener.Said.Contains("ann sent an invalid DCC request: SEND nonsense"), "the other");

        // One for everyone needs no remark, and neither does one that means nothing.
        t.Listener.Take();
        await server.Send(Dcc("SEND dog.png 134744072 5001 10"), Dcc("SEND cow.png 3232235781 0 10 7"));
        await t.Until(() => t.Listener.Said.Contains("ann offers you dog.png, 10 bytes") && t.Listener.Said.Contains("ann offers you cow.png, 10 bytes"), "offered");
    });

    [Theory]
    [InlineData(SocketError.TimedOut, "203.0.113.5", "Nobody answered at 203.0.113.5 port 5001", "router or firewall")]
    [InlineData(SocketError.ConnectionRefused, "203.0.113.5", "The connection was refused at 203.0.113.5 port 5001", "isn't waiting there any more")]
    [InlineData(SocketError.TimedOut, "100.64.0.9", "Nobody answered at 100.64.0.9 port 5001", "only works inside the same network")]
    [InlineData(SocketError.NetworkUnreachable, "2001:db8::1", "This computer has no way to 2001:db8::1 port 5001", "no IPv6")]
    [InlineData(SocketError.HostUnreachable, "192.168.1.5", "This computer has no way to 192.168.1.5 port 5001", "only works inside the same network")]
    public void Errors_of_the_system_are_in_words(SocketError code, string address, string begins, string has)
    {
        var way = new DccWay(IPAddress.Parse(address), 5001, DccSource.Theirs);
        foreach (var e in (Exception[])[new SocketException((int)code), new IOException("There was no answer.", new SocketException((int)code))])
        {
            var text = way.Problem(e, "ann", [IPAddress.Parse("198.51.100.7")]);
            Assert.StartsWith(begins + ", which is the address that ann's client gave", text, StringComparison.Ordinal);
            Assert.Contains(has, text, StringComparison.Ordinal);
            Assert.EndsWith("The server shows 198.51.100.7 for ann", text, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("The server shows", way.Problem(new SocketException((int)code), "ann", [IPAddress.Parse(address)]), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("192.168.1.5", (int)DccSource.Computer, "this computer's address and only works inside the same network")]
    [InlineData("192.168.1.5", (int)DccSource.Setting, "your file_address and only works inside the same network")]
    [InlineData("203.0.113.5", (int)DccSource.Setting, "your file_address. It has to be the address of your router")]
    [InlineData("203.0.113.5", (int)DccSource.Server, "the address that the server shows for you. Your router has to pass that port on")]
    public void Says_what_they_were_told_when_nobody_came(string address, int source, string meaning)
    {
        var way = new DccWay(IPAddress.Parse(address), 5001, (DccSource)source);
        var text = way.NobodyCame("ann", TimeSpan.FromMinutes(10), isOurOffer: true);
        Assert.StartsWith("ann didn't connect within 10 minutes. They may not have accepted. Their client was told " + address + " port 5001, which is " + meaning, text, StringComparison.Ordinal);
        Assert.EndsWith("/set file_connection connect, AppleCat connects to them", text, StringComparison.Ordinal);
        Assert.DoesNotContain("file_connection", way.NobodyCame("ann", TimeSpan.FromMinutes(2), isOurOffer: false), StringComparison.Ordinal);
    }

    [Fact]
    public void Says_which_ports_are_all_in_use() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server);
        using var busy = DccListener.Open(0, 0);
        t.App.Preferences.FileWay = FileWay.Listen;
        t.App.Preferences.FilePorts = busy.Port.ToString(CultureInfo.InvariantCulture);
        Assert.False(await t.App.Files.OfferAsync(t.Network, "ann", await SomeFile()).WaitAsync(TimeSpan.FromSeconds(20), Stop));
        Assert.StartsWith($"Port {busy.Port}, the only one in file_ports, is in use", t.App.Files.All[^1].Problem, StringComparison.Ordinal);
    });

    [Theory]
    [InlineData("192.168.1.5", "203.0.113.9", "3405803785")]
    [InlineData("192.168.1.5", "192.168.1.5", "3232235781")]
    [InlineData("192.168.1.5", null, null)]
    [InlineData("198.51.100.3", null, "3325256707")]
    public void They_are_told_an_address_that_can_work_or_the_user_what_to_set(string own, string? shown, string? told) => OneThread.Run(async () =>
    {
        // A bouncer on this computer, or a tunnel to the server: our end of the connection is 127.0.0.1.
        using var server = new ScriptedServer();
        await using var t = await Connect(server, allowsThisComputer: false);
        t.App.Files.FindOldAddress = () => IPAddress.Parse(own);
        var file = await Offer(t, "SEND cat.png 16843009 0 10 7");
        var taking = t.App.Files.AcceptAsync(file);
        if (told != "3325256707")
        {
            await server.Expect("WHOIS me");
            await server.Send(":s 311 me me u user/me * :Me", shown is null ? ":s 320 me me :is a cat" : $":s 378 me me :is connecting from *@example.org {shown}", ":s 318 me me :End");
        }

        if (told is not null)
        {
            Assert.StartsWith($"PRIVMSG ann :\u0001DCC SEND cat.png {told} ", await server.Expect("PRIVMSG ann"), StringComparison.Ordinal);
            await t.Until(() => HasLine(t, "Waiting for ann to connect to "), "waiting");
            Assert.StartsWith("cat.png from ann, waiting for them to connect to ", file.ToString(), StringComparison.Ordinal);
            t.App.Files.Stop(file);
        }

        Assert.False(await taking.WaitAsync(TimeSpan.FromSeconds(20), Stop));
        if (told is null)
        {
            Assert.Contains("/set file_address takes that address, and /set file_ports", file.Problem, StringComparison.Ordinal);
            Assert.DoesNotContain(await server.Rest(t), l => l.StartsWith("PRIVMSG", StringComparison.Ordinal));
        }
    });

    [Fact]
    public void A_bouncer_does_not_show_where_we_are() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server, allowsThisComputer: false);
        t.Network.Config.Bouncer = BouncerKind.Znc;
        t.App.Files.FindOldAddress = () => IPAddress.Parse("192.168.1.5");
        var file = await Offer(t, "SEND cat.png 16843009 0 10 7");
        Assert.False(await t.App.Files.AcceptAsync(file).WaitAsync(TimeSpan.FromSeconds(20), Stop));
        Assert.Contains("file_address", file.Problem, StringComparison.Ordinal);
        Assert.DoesNotContain(await server.Rest(t), l => l.StartsWith("WHOIS", StringComparison.Ordinal));
    });

    [Fact]
    public void A_made_up_address_in_a_passive_offer_turns_nobody_away() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server, host: "127.0.0.1");
        t.App.Preferences.FileAddress = "127.0.0.1";
        var file = await Offer(t, "SEND cat.png 16843009 0 3 7");
        var taking = t.App.Files.AcceptAsync(file);
        var port = int.Parse((await server.Expect("PRIVMSG ann")).Split(' ')[6], CultureInfo.InvariantCulture);
        using (var ann = new TcpClient())
        {
            await ann.ConnectAsync(IPAddress.Loopback, port, Stop);
            await ann.GetStream().WriteAsync(new byte[] { 1, 2, 3 }, Stop);
            Assert.True(await taking.WaitAsync(TimeSpan.FromSeconds(20), Stop));
        }

        Assert.False(HasLine(t, "turned away"));
    });

    [Fact]
    public void Goes_out_from_the_local_address_or_not_at_all() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server, changes: c => c.ServerOptions = "-host 127.0.0.1");
        Assert.Equal(IPAddress.Loopback, t.Network.LocalAddress);

        // What is got from the web leaves from there too, and not another way where that can't be.
        using (var site = new TcpListener(IPAddress.Loopback, 0))
        {
            site.Start();
            var came = site.AcceptSocketAsync();
            using var client = AppleCat.Core.Extensions.Extension.ClientOf(AppleCat.Core.Extensions.Extension.LeavingFrom(IPAddress.Loopback));
            using var end = new CancellationTokenSource();
            var asking = client.GetAsync(new Uri($"http://127.0.0.1:{((IPEndPoint)site.LocalEndpoint).Port}/"), end.Token);
            using (var visitor = await came.WaitAsync(TimeSpan.FromSeconds(10)))
            {
                Assert.Equal(IPAddress.Loopback, ((IPEndPoint)visitor.RemoteEndPoint!).Address);
            }

            await end.CancelAsync();
            await Assert.ThrowsAnyAsync<Exception>(() => asking);
            var problem = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(new Uri("http://[::1]:9/"), TestContext.Current.CancellationToken));
            Assert.Contains("can't be reached from the local address", problem.ToString(), StringComparison.Ordinal);
        }
        using var peer = DccListener.Open(0, 0);
        var file = await Offer(t, $"SEND cat.png ::1 {peer.Port} 10");
        Assert.False(await t.App.Files.AcceptAsync(file).WaitAsync(TimeSpan.FromSeconds(20), Stop));
        Assert.Contains("local address in the settings, 127.0.0.1, which is IPv4", file.Problem, StringComparison.Ordinal);

        using var own = new SocketsHttpHandler();
        using var web = t.App.Uploads.Web(t.Network, own);
        var e = await Assert.ThrowsAsync<HttpRequestException>(() => web.GetAsync(new Uri($"http://[::1]:{peer.Port}/"), Stop));
        Assert.Contains("local address in the settings, 127.0.0.1", e.Message, StringComparison.Ordinal);
    });

    [Theory]
    [InlineData(":s 401 me ann :No such nick/channel", "There is nobody called ann")]
    [InlineData(":ann!u@h QUIT :bye", "ann left the network")]
    public void What_waits_for_someone_who_is_gone_ends(string line, string why) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server);
        t.App.Preferences.FileWay = FileWay.Connect;
        var path = await SomeFile();
        var sending = t.App.Files.OfferAsync(t.Network, "ann", path);
        var other = t.App.Files.OfferAsync(t.Network, "bob", path);
        var asking = t.App.DirectChats.StartAsync(t.Network, "ann", isSecure: false);
        await server.Expect("PRIVMSG ann :\u0001DCC CHAT");
        Assert.Equal("If AppleCat closes now, this is cut off: cat.jpg to ann (waiting), cat.jpg to bob (waiting) and the direct chat with ann. Close anyway?", t.App.WhatClosingCutsOff());
        await server.Send(line);
        Assert.False(await sending.WaitAsync(TimeSpan.FromSeconds(20), Stop));
        Assert.False(await asking.WaitAsync(TimeSpan.FromSeconds(20), Stop));
        Assert.Equal(why, t.App.Files.All[0].Problem);
        Assert.Contains("No direct chat with ann. " + why, t.Listener.Said);
        Assert.Equal("cat.jpg to bob, waiting for an answer, 3 bytes", t.App.Files.All[1].ToString());
        t.App.Files.Stop(t.App.Files.All[1]);
        Assert.False(await other.WaitAsync(TimeSpan.FromSeconds(20), Stop));
    });

    [Fact]
    public void Long_names_in_any_script_fit_on_the_disk()
    {
        var name = FileTransfers.SafeName(new string('猫', 300) + ".tar");
        Assert.EndsWith("猫.tar", name, StringComparison.Ordinal);
        Assert.InRange(System.Text.Encoding.UTF8.GetByteCount(name), 200, 240);
    }

    [Fact(Skip = "Other systems have no names that are so long", SkipUnless = nameof(IsWindows))]
    public void A_long_name_leaves_room_for_the_port_and_the_size() => OneThread.Run(async () =>
    {
        // The server puts nick, user and host before the line.
        using var server = new ScriptedServer();
        await using var t = await Connect(server);
        var sending = t.App.Files.OfferAsync(t.Network, "ann", await SomeFile(new string('é', 190) + ".jpg"));
        var line = await server.Expect("PRIVMSG ann");
        Assert.InRange(System.Text.Encoding.UTF8.GetByteCount(line), 300, 510 - 80);
        Assert.Matches("é\\.jpg 199 0 3 [0-9]+\u0001$", line);

        // Their answer has the name from the offer.
        var offered = line.Split(' ')[4];
        var other = t.App.Files.OfferAsync(t.Network, "ann", await SomeFile());
        await server.Expect("PRIVMSG ann");
        await server.Send($":ann!u@h NOTICE me :\u0001DCC REJECT SEND {offered}\u0001");
        Assert.False(await sending.WaitAsync(TimeSpan.FromSeconds(20), Stop));
        Assert.Equal("Declined.", t.App.Files.All[0].Problem);
        t.App.Files.Stop(t.App.Files.All[1]);
        Assert.False(await other.WaitAsync(TimeSpan.FromSeconds(20), Stop));
    });

    /// <summary>Elsewhere a file can get another name while a program has it open.</summary>
    public static bool IsWindows => OperatingSystem.IsWindows();

    [Theory(Skip = "Only Windows keeps a file that is open from getting another name", SkipUnless = nameof(IsWindows))]
    [InlineData(true)]
    [InlineData(false)]
    public void A_file_that_is_here_is_never_deleted(bool letsGo) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server);
        using var peer = DccListener.Open(0, 0);
        var file = await Offer(t, $"SEND cat.png 2130706433 {peer.Port} 20");
        var taking = t.App.Files.AcceptAsync(file);
        await using var ann = await peer.AcceptAsync(Stop);
        var part = Path.Combine(_folder, "cat.png.part");
        await using (new FileStream(part, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            await ann.WriteAsync(new byte[20], Stop);
            if (letsGo)
            {
                await Task.Delay(700, Stop);
                Assert.False(taking.IsCompleted);
            }
            else
            {
                Assert.True(await taking.WaitAsync(TimeSpan.FromSeconds(30), Stop));
            }
        }

        Assert.True(await taking.WaitAsync(TimeSpan.FromSeconds(30), Stop));
        Assert.Equal(letsGo ? Path.Combine(_folder, "cat.png") : part, file.Path);
        Assert.Equal(20, new FileInfo(file.Path).Length);
        Assert.Equal(!letsGo, t.Listener.Said.Exists(s => s.Contains("can't be given that name. It is here: " + part, StringComparison.Ordinal)));
    });

    [Fact]
    public void Stopping_a_new_file_says_that_what_had_arrived_is_gone() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server);
        using var peer = DccListener.Open(0, 0);
        var port = peer.Port;
        var file = await Offer(t, $"SEND cat.png 2130706433 {port} 20");
        Assert.Null(t.App.WhatClosingCutsOff());
        var taking = t.App.Files.AcceptAsync(file);
        await using var ann = await peer.AcceptAsync(Stop);
        await ann.WriteAsync(new byte[10], Stop);
        await t.Until(() => file.Moved == 10, "half of it");
        Assert.Equal($"cat.png from ann, 50% of 20 bytes, connected to 127.0.0.1 port {port}", file.ToString());
        Assert.Equal("If AppleCat closes now, this is cut off: cat.png from ann (50%). Close anyway?", t.App.WhatClosingCutsOff());
        t.App.Files.Stop(file);
        Assert.False(await taking.WaitAsync(TimeSpan.FromSeconds(20), Stop));
        Assert.Contains("! cat.png from ann stopped. What had arrived was deleted", t.Listener.Said);
        Assert.Empty(Directory.GetFiles(_folder));
        Assert.Null(t.App.WhatClosingCutsOff());
    });

    [Fact]
    public void A_file_that_breaks_off_says_who_had_connected() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server);
        using var peer = DccListener.Open(0, 0);
        var port = peer.Port;
        var file = await Offer(t, $"SEND cat.png 2130706433 {port} 20");
        var taking = t.App.Files.AcceptAsync(file);
        await using (var ann = await peer.AcceptAsync(Stop))
        {
            await ann.WriteAsync(new byte[10], Stop);
            await t.Until(() => file.Moved == 10, "half of it");
        }

        Assert.False(await taking.WaitAsync(TimeSpan.FromSeconds(20), Stop));
        Assert.EndsWith($". AppleCat had connected to 127.0.0.1 port {port}", file.Problem, StringComparison.Ordinal);
        Assert.DoesNotContain("transport connection", file.Problem, StringComparison.Ordinal);

        // The same as the system says it, and an error of the disk, which has nothing to do with them.
        var way = new DccWay(IPAddress.Parse("192.168.1.5"), 5001, DccSource.Computer) { IsConnected = true };
        Assert.Equal("ann's side cut the connection. ann had connected to 192.168.1.5 port 5001",
            DccWay.Ended(new IOException("Unable to read data", new SocketException((int)SocketError.ConnectionReset)), "ann", way));
        Assert.Equal("The disk is full.", DccWay.Ended(new IOException("The disk is full.", unchecked((int)0x80070070)), "ann", way));
    });
}
