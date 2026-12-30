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
using AppleCat.Core;
using AppleCat.Irc.Dcc;

namespace AppleCat.Core.Tests;

/// <summary>Files that go straight from one person to another.</summary>
public sealed class FileTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("applecat-files-").FullName;

    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private sealed class PlainFile(string folder) : SecretFile(folder)
    {
        protected override byte[] Protect(byte[] secret, byte[] name) => secret;

        protected override byte[] Unprotect(byte[] secret, byte[] name) => secret;
    }

    [Fact]
    public void A_password_without_a_value_is_as_good_as_none()
    {
        File.WriteAllText(Path.Combine(_folder, "secrets.json"), """{"a":null,"b":"aHVudGVyMg==","c":""}""");
        var file = new PlainFile(_folder);
        Assert.Null(file.Find("a"));
        Assert.False(file.MayHave("a"));
        Assert.False(file.IsKept("a"));
        Assert.Equal("hunter2", file.Find("b"));
        Assert.Equal(["b", "c"], file.Names);
        Assert.Null(file.Problem);

        // It can be set again, and what was there stays.
        file.Keep("a", "new");
        file = new PlainFile(_folder);
        Assert.Equal(("new", "hunter2"), (file.Find("a"), file.Find("b")));
        File.WriteAllText(Path.Combine(_folder, "secrets.json"), "null");
        Assert.Empty(new PlainFile(_folder).Names);
    }

    private async Task<TestApp> Connect(ScriptedServer server)
    {
        var t = new TestApp(server.Config()) { Server = server };
        t.App.Files.AllowsThisComputer = true;
        t.App.Files.UsualFolder = _folder;
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");
        return t;
    }

    private static string Dcc(string text, string nick = "ann") => $":{nick}!u@h PRIVMSG me :\u0001DCC {text}\u0001";

    private static byte[] Content(int size)
    {
        var content = new byte[size];
        new Random(2).NextBytes(content);
        return content;
    }

    [Theory]
    [InlineData("cat.png", "cat.png")]
    [InlineData(@"C:\Windows\evil.exe", "evil.exe")]
    [InlineData("../../evil.exe", "evil.exe")]
    [InlineData("a:b*c?.txt", "a_b_c_.txt")]
    [InlineData("NUL.txt", "_NUL.txt")]
    [InlineData("com1", "_com1")]
    [InlineData("...", "file")]
    [InlineData("photo\u202Egpj.exe", "photogpj.exe")]
    [InlineData("name. . ", "name")]
    public void Names_are_only_names(string offered, string expected) => Assert.Equal(expected, FileTransfers.SafeName(offered));

    [Fact]
    public void Long_names_keep_their_ending()
    {
        var name = FileTransfers.SafeName(new string('x', 300) + ".tar");
        Assert.Equal(120, name.Length);
        Assert.EndsWith(".tar", name, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("8.8.8.8", true)]
    [InlineData("::ffff:8.8.8.8", true)]
    [InlineData("192.168.1.2", false)]
    [InlineData("172.20.0.1", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("2001:db8::1", false)]
    public void Knows_which_addresses_everyone_can_reach(string address, bool expected) =>
        Assert.Equal(expected, FileTransfers.IsPublic(IPAddress.Parse(address)));

    [Fact]
    public void Takes_a_file_only_when_told_to_and_goes_on_where_it_broke_off() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server);
        var content = Content(500_000);
        using var first = DccListener.Open(0, 0);
        await server.Send(Dcc($"SEND \"my cat.png\" 2130706433 {first.Port} 500000"));
        await t.Until(() => t.Listener.Said.Exists(s => s.StartsWith("ann offers you my cat.png, 500 KB", StringComparison.Ordinal)), "offered");
        Assert.Contains(SoundEvent.DccOffer, t.Sounds);
        Assert.Empty(Directory.GetFiles(_folder));

        // They hang up in the middle.
        var taking = Commands.TypedAsync(t.App, t.App.Current!, "/dcc get ann");
        await using (var connection = await first.AcceptAsync(Stop))
        {
            await connection.WriteAsync(content.AsMemory(0, 200_000), Stop);
            await connection.ReadExactlyAsync(new byte[4], Stop);
        }

        Assert.False(await taking);
        Assert.Contains(SoundEvent.DccFailed, t.Sounds);
        var part = Assert.Single(t.App.Settings.PartialFiles);
        var have = new FileInfo(part.Path).Length;
        Assert.InRange(have, 1, 200_000);
        Assert.EndsWith(".part", part.Path, StringComparison.Ordinal);

        // The same again, and only the rest of it is sent.
        using var second = DccListener.Open(0, 0);
        await server.Send(Dcc($"SEND \"my cat.png\" 2130706433 {second.Port} 500000"));
        await t.Until(() => t.App.Files.Offered(t.Network) is not null, "offered again");
        taking = t.App.Files.AcceptAsync(t.App.Files.Offered(t.Network, "ann", "my cat.png")!);
        Assert.Equal($"PRIVMSG ann :\u0001DCC RESUME \"my cat.png\" {second.Port} {have}\u0001", await server.Expect("PRIVMSG ann"));
        await server.Send(Dcc($"ACCEPT file.ext {second.Port} {have}"));
        await using (var connection = await second.AcceptAsync(Stop))
        {
            await using var rest = new MemoryStream(content) { Position = have };
            await DccConnection.SendAsync(connection, rest, null, Stop);
        }

        Assert.True(await taking);
        Assert.Equal([Path.Combine(_folder, "my cat.png")], Directory.GetFiles(_folder));
        Assert.Equal(content, await File.ReadAllBytesAsync(Path.Combine(_folder, "my cat.png"), Stop));
        Assert.Empty(t.App.Settings.PartialFiles);
        Assert.Contains("Received my cat.png from ann", t.Listener.Said);
        Assert.Contains(SoundEvent.DccDone, t.Sounds);
    });

    [Fact]
    public void Does_not_connect_to_just_anywhere_or_drown_in_offers() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server);
        t.App.Files.AllowsThisComputer = false;
        await server.Send(Dcc("SEND a.txt 2130706433 5000 10"), Dcc("SEND b.txt 3232235777 80 10"), Dcc("SEND c.txt 1 5000 10"), Dcc("SEND d.txt 1 5000 10"),
            Dcc("SSEND e.txt 3232235777 80 10", "bob"), Dcc("CHAT chat 3232235777 80", "bob"), Dcc("SEND nonsense", "bob"),
            ":ann!u@h PRIVMSG me :\u0001VERSION\u0001");
        await t.Until(() => t.Network.Server.Lines.Any(l => l.Text.Contains("VERSION", StringComparison.Ordinal)), "all of them");
        Assert.Equal(["a.txt", "b.txt", "c.txt", "e.txt"], t.App.Files.All.Select(f => f.Name));
        Assert.False(await t.App.Files.AcceptAsync(t.App.Files.Offered(t.Network, "ann", "a.txt")!));
        Assert.False(await t.App.Files.AcceptAsync(t.App.Files.Offered(t.Network, "ann", "b.txt")!));
        Assert.False(await t.App.Files.AcceptAsync(t.App.Files.Offered(t.Network, "bob", "e.txt")!));
        Assert.False(await t.App.DirectChats.AcceptAsync(t.App.DirectChats.Offered(t.Network, "bob")!));
        Assert.Empty(Directory.GetFiles(_folder));
        await Commands.TypedAsync(t.App, t.App.Current!, "/dcc close ann c.txt");
        Assert.Equal("NOTICE ann :\u0001DCC REJECT SEND c.txt\u0001", await server.Expect("NOTICE ann :\u0001DCC"));
    });

    [Fact]
    public void Takes_files_unasked_only_from_accounts_that_are_trusted() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server);
        t.Network.Config.TrustedSenders = ["ann"];
        await server.Send(Dcc("SEND a.txt 2130706433 5000 10"));
        await t.Until(() => t.App.Files.All.Count == 1, "offered");
        Assert.Equal(TransferState.Offered, t.App.Files.All[0].State);
        using var listener = DccListener.Open(0, 0);
        await server.Send("@account=ann " + Dcc($"SEND b.txt 2130706433 {listener.Port} 3", "other"));
        await using (var connection = await listener.AcceptAsync(Stop))
        {
            await DccConnection.SendAsync(connection, new MemoryStream([1, 2, 3]), null, Stop);
        }

        await t.Until(() => t.App.Files.All is [_, { State: TransferState.Done }], "taken");
    });

    [Fact]
    public void Can_be_declined_and_stopped() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server);
        var path = Path.Combine(_folder, "a b.txt");
        await File.WriteAllBytesAsync(path, Content(10), Stop);
        var sending = Commands.TypedAsync(t.App, t.App.Current!, $"/dcc send ann {path}");
        Assert.StartsWith("PRIVMSG ann :\u0001DCC SEND \"a b.txt\" 199 0 10 ", await server.Expect("PRIVMSG ann"), StringComparison.Ordinal);
        await server.Send(":ann!u@h NICK anna", ":anna!u@h NOTICE me :\u0001DCC REJECT SEND a b.txt\u0001");
        Assert.False(await sending);
        Assert.Equal("Declined.", t.App.Files.All[^1].Problem);

        sending = t.App.Files.OfferAsync(t.Network, "ann", path);
        await server.Expect("PRIVMSG ann");
        await Commands.TypedAsync(t.App, t.App.Current!, "/dcc close");
        Assert.False(await sending);
        Assert.Contains("! a b.txt to ann stopped", t.Listener.Said);
        Assert.False(await t.App.Files.OfferAsync(t.Network, "ann", Path.Combine(_folder, "none")));
    });
}
