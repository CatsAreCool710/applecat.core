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
    public void A_file_fails_when_the_proxy_cannot_be_reached() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server);
        using var peer = DccListener.Open(0, 0);
        var config = t.Network.Config;
        config.ProxyUse = ProxyUse.On;
        config.ProxyHost = "127.0.0.1";
        using (var closed = DccListener.Open(0, 0))
        {
            config.ProxyPort = closed.Port;
        }

        await server.Send(Dcc($"SEND cat.png 2130706433 {peer.Port} 10"));
        await t.Until(() => t.App.Files.Offered(t.Network) is not null, "offered");
        var file = t.App.Files.Offered(t.Network)!;
        Assert.False(await t.App.Files.AcceptAsync(file).WaitAsync(TimeSpan.FromSeconds(10), Stop));
        Assert.Equal(TransferState.Failed, file.State);
        Assert.NotEmpty(file.Problem);
        Assert.Contains(SoundEvent.DccFailed, t.Sounds);
    });

    private async Task<PartialFile> BeginPartAsync(ChatApp app, int length)
    {
        var path = Path.Combine(_folder, "cat.png.part");
        await File.WriteAllBytesAsync(path, Content(length), Stop);
        var part = new PartialFile { Name = "cat.png", Network = app.Networks[0].Config.Id, Nick = "ann", Path = path, Size = 500_000 };
        app.Settings.PartialFiles.Add(part);
        return part;
    }

    [Theory]
    [InlineData("quit")]
    [InlineData("remove")]
    [InlineData("stop")]
    public void A_partial_file_survives_leaving_unless_the_user_stopped_it(string why) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        using var peer = DccListener.Open(0, 0);
        var settings = new Settings { Networks = [server.Config()] };
        var store = new SettingsStore(_folder);
        var app = new ChatApp(settings, store, new MemorySecretStore(), new Irc.Net.MemorySecurePromiseStore(), new HistoryStore(null), new Listener())
        {
            DataFolder = _folder,
            UsualLogFolder = _folder,
            MayCheckForUpdates = false,
            Pace = Irc.Net.SendPace.None,
        };
        var network = app.Networks[0];
        app.Files.AllowsThisComputer = true;
        app.Files.UsualFolder = _folder;
        var part = await BeginPartAsync(app, 196_608);
        var content = Content(500_000);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Stop);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        Task<bool> taking;
        Stream? connection = null;
        try
        {
            await using (app)
            {
                var offered = new TaskCompletionSource<FileTransfer>(TaskCreationOptions.RunContinuationsAsynchronously);
                app.Files.Changed += () =>
                {
                    if (app.Files.Offered(network) is { } offer)
                    {
                        offered.TrySetResult(offer);
                    }
                };

                await app.StartAsync();
                await server.Accept();
                await server.Send(Dcc($"SEND cat.png 2130706433 {peer.Port} 500000"));
                var file = await offered.Task.WaitAsync(limit.Token);
                taking = app.Files.AcceptAsync(file);
                await server.Expect("PRIVMSG ann :\u0001DCC RESUME");
                await server.Send(Dcc($"ACCEPT cat.png {peer.Port} 196608"));
                connection = await peer.AcceptAsync(limit.Token);
                await connection.WriteAsync(content.AsMemory(196_608, 65_536), limit.Token);
                while (file.Moved < 262_144)
                {
                    await connection.ReadExactlyAsync(new byte[4], limit.Token);
                }

                server.Hang();
                if (why == "stop")
                {
                    app.Files.Stop(file);
                    Assert.False(await taking.WaitAsync(limit.Token));
                }
                else if (why == "remove")
                {
                    await app.RemoveNetworkAsync(network, forgetsHistory: false);
                    Assert.True(taking.IsCompleted);
                }
            }
        }
        finally
        {
            if (connection is not null)
            {
                await connection.DisposeAsync();
            }
        }

        Assert.False(await taking.WaitAsync(limit.Token));
        var kept = store.Load().PartialFiles;
        if (why == "stop")
        {
            Assert.False(File.Exists(part.Path));
            Assert.Empty(kept);
        }
        else
        {
            Assert.Equal(part.Path, Assert.Single(kept).Path);
            Assert.Equal(content[..262_144], await File.ReadAllBytesAsync(part.Path, Stop));
        }
    });

    [Fact]
    public void A_new_copy_completes_the_nick_then_the_name() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server);
        using var peer = DccListener.Open(0, 0);
        await server.Send(Dcc($"SEND cat.png 2130706433 {peer.Port} 500000"));
        await t.Until(() => t.App.Files.Offered(t.Network) is not null, "offered");
        var here = t.Network.Server;
        Assert.Contains("-new", CommandCompletion.After(here, ["dcc", "get"], "-") ?? []);
        Assert.Equal(["ann"], CommandCompletion.After(here, ["dcc", "get", "-new"], ""));
        Assert.Equal(["cat.png"], CommandCompletion.After(here, ["dcc", "get", "-new", "ann"], ""));
    });

    private sealed class ResumeClock() : Microsoft.Extensions.Time.Testing.FakeTimeProvider(DateTimeOffset.UtcNow)
    {
        public bool IsWaiting { get; private set; }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            IsWaiting |= dueTime == TimeSpan.FromSeconds(15);
            return timer;
        }
    }

    [Theory]
    [InlineData("silent")]
    [InlineData("late")]
    [InlineData("gone")]
    [InlineData("smaller")]
    [InlineData("new")]
    public void The_part_stays_until_an_answer_and_new_bytes_arrive(string reply) => OneThread.Run(async () =>
    {
        var clock = new ResumeClock();
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config(), clock: clock) { Server = server };
        t.App.Files.AllowsThisComputer = true;
        t.App.Files.UsualFolder = _folder;
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");
        var part = await BeginPartAsync(t.App, 131_072);
        using var peer = DccListener.Open(0, 0);
        var port = peer.Port;
        if (reply is "silent" or "smaller" or "gone")
        {
            peer.Dispose();
        }

        await server.Send(Dcc($"SEND cat.png 2130706433 {port} 500000"));
        await t.Until(() => t.App.Files.Offered(t.Network) is not null, "offered");
        var file = t.App.Files.Offered(t.Network)!;
        if (reply == "gone")
        {
            server.Hang();
            await t.Until(() => !t.Network.IsConnected, "lost");
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Stop);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        if (reply == "new")
        {
            var fresh = Commands.TypedAsync(t.App, t.Network.Server, "/dcc get -new ann cat.png");
            Assert.True(file.State is TransferState.Waiting or TransferState.Running);
            await using (var sender = await peer.AcceptAsync(limit.Token))
            {
                await DccConnection.SendAsync(sender, new MemoryStream(Content(500_000)), null, limit.Token);
            }

            Assert.True(await fresh.WaitAsync(limit.Token));
            Assert.NotEqual(part.Path, file.Path);
            Assert.Equal(Content(500_000), await File.ReadAllBytesAsync(file.Path, Stop));
        }
        else
        {
            var taking = t.App.Files.AcceptAsync(file);
            if (reply != "gone")
            {
                await server.Expect("PRIVMSG ann :\u0001DCC RESUME");
                if (reply == "smaller")
                {
                    await server.Send(Dcc($"ACCEPT cat.png {port} 65536"));

                    // Nobody listens there, and then it is of use where the server sees them.
                    await server.Expect("WHOIS ann");
                    await server.Send(":s 401 me ann :No such nick");
                }
                else
                {
                    await t.Until(() => clock.IsWaiting, "waiting for ACCEPT", seconds: 5);
                    clock.Advance(TimeSpan.FromSeconds(16));
                }
            }

            if (reply == "late")
            {
                await server.Send(Dcc($"ACCEPT cat.png {port} 131072"));
                await t.Until(() => file.State != TransferState.Waiting, "the answer was late", seconds: 5);
                var state = file.State;
                if (!file.IsOver)
                {
                    t.App.Files.Stop(file);
                    await taking.WaitAsync(limit.Token);
                }

                Assert.Equal(TransferState.Failed, state);
            }

            Assert.False(await taking.WaitAsync(limit.Token));
            if (reply != "smaller")
            {
                Assert.Contains("didn't say whether", file.Problem, StringComparison.Ordinal);
                Assert.Contains("/dcc get -new ann cat.png", file.Problem, StringComparison.Ordinal);
            }
        }

        Assert.Same(part, Assert.Single(t.App.Settings.PartialFiles));
        Assert.Equal(Content(131_072), await File.ReadAllBytesAsync(part.Path, Stop));
    });

    [Fact]
    public void An_earlier_position_is_used_once_bytes_arrive() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server);
        var part = await BeginPartAsync(t.App, 131_072);
        var content = Content(500_000);
        Array.Fill(content, (byte)7, 65_536, 65_536);
        using var peer = DccListener.Open(0, 0);
        await server.Send(Dcc($"SEND cat.png 2130706433 {peer.Port} 500000"));
        await t.Until(() => t.App.Files.Offered(t.Network) is not null, "offered");
        var file = t.App.Files.Offered(t.Network)!;
        var taking = t.App.Files.AcceptAsync(file);
        await server.Expect("PRIVMSG ann :\u0001DCC RESUME");
        await server.Send(Dcc($"ACCEPT cat.png {peer.Port} 65536"));
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Stop);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        long before;
        await using (var sender = await peer.AcceptAsync(limit.Token))
        {
            before = new FileInfo(part.Path).Length;
            await DccConnection.SendAsync(sender, new MemoryStream(content) { Position = 65_536 }, null, limit.Token);
        }

        Assert.True(await taking.WaitAsync(limit.Token));
        Assert.Equal(131_072, before);
        Assert.Empty(t.App.Settings.PartialFiles);
        Assert.Equal(content, await File.ReadAllBytesAsync(file.Path, Stop));
    });

    [Theory]
    [InlineData("a.txt", "a.txt")]
    [InlineData("a b.txt", "\"a b.txt\"")]
    [InlineData("a.txt", "")]
    [InlineData("a.txt", "other.txt")]
    public void Declining_a_file_leaves_the_other_offer_alone(string name, string answer) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server);
        var a = Path.Combine(_folder, name);
        var b = Path.Combine(_folder, "b.txt");
        await File.WriteAllBytesAsync(a, Content(10), Stop);
        await File.WriteAllBytesAsync(b, Content(20), Stop);
        var files = t.App.Files;
        var first = files.OfferAsync(t.Network, "ann", a);
        await server.Expect("PRIVMSG ann");
        var second = files.OfferAsync(t.Network, "ann", b);
        await server.Expect("PRIVMSG ann");
        var target = answer.Length > 0 ? " " + answer : "";
        await server.Send($":ann!u@h NOTICE me :\u0001DCC REJECT SEND{target}\u0001", ":s NOTICE me :after");
        await t.Until(() => t.Network.Server.Lines.Any(l => l.Text.Contains("after", StringComparison.Ordinal)), "the answer");
        if (answer.Trim('"') == name)
        {
            await t.Until(() => first.IsCompleted || second.IsCompleted, "declined");
            Assert.True(first.IsCompleted);
            Assert.Equal("Declined.", files.All[0].Problem);
        }
        else
        {
            Assert.Contains(t.Network.Server.Lines, l => l.Text == "ann declined a file");
            Assert.Equal(TransferState.Waiting, files.All[0].State);
        }

        Assert.Equal(TransferState.Waiting, files.All[1].State);
        foreach (var file in files.All)
        {
            files.Stop(file);
        }

        Assert.False(await first.WaitAsync(TimeSpan.FromSeconds(10), Stop));
        Assert.False(await second.WaitAsync(TimeSpan.FromSeconds(10), Stop));
    });

    [Fact]
    public void A_file_of_unknown_size_waits_even_for_a_trusted_account() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server);
        t.Network.Config.TrustedSenders = ["ann"];
        using var peer = DccListener.Open(0, 0);
        await server.Send("@account=ann " + Dcc($"SEND cat.png 2130706433 {peer.Port}"));
        await t.Until(() => t.App.Files.All.Count == 1, "offered");
        var file = Assert.Single(t.App.Files.All);
        Assert.Equal(TransferState.Offered, file.State);
        Assert.Null(file.Size);
        Assert.Contains("of unknown size", file.ToString(), StringComparison.Ordinal);
        var content = Content(2_000_000);
        var taking = t.App.Files.AcceptAsync(file);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Stop);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        await using (var sender = await peer.AcceptAsync(limit.Token))
        {
            await DccConnection.SendAsync(sender, new MemoryStream(content), null, limit.Token);
        }

        Assert.True(await taking.WaitAsync(limit.Token));
        Assert.Equal(content, await File.ReadAllBytesAsync(file.Path, Stop));
        Assert.Contains("Received 2 MB of cat.png. Its size wasn't told", t.Listener.Said);
    });

    [Fact]
    public void A_listener_that_fails_does_not_change_a_completed_transfer() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server);
        string? path = null;
        t.App.Files.Received += _ => throw new IOException("listener");
        t.App.Files.Received += value => path = value;
        using var peer = DccListener.Open(0, 0);
        await server.Send(Dcc($"SEND cat.png 2130706433 {peer.Port} 20"));
        await t.Until(() => t.App.Files.Offered(t.Network) is not null, "offered");
        var file = Assert.Single(t.App.Files.All);
        var taking = t.App.Files.AcceptAsync(file);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Stop);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        await using (var sender = await peer.AcceptAsync(limit.Token))
        {
            await DccConnection.SendAsync(sender, new MemoryStream(Content(20)), null, limit.Token);
        }

        var result = await taking.WaitAsync(limit.Token);
        var error = Assert.Single(t.Failures);
        t.Failures.Clear();
        Assert.Equal("listener", error.Message);
        Assert.True(result);
        Assert.Equal(file.Path, path);
        Assert.Equal(TransferState.Done, file.State);
        Assert.Equal(Content(20), await File.ReadAllBytesAsync(file.Path, Stop));
    });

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
