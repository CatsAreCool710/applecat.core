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

using AppleCat.Core;
using AppleCat.Irc.Session;
using Microsoft.Extensions.Time.Testing;

namespace AppleCat.Core.Tests;

/// <summary>Logging in after connecting, NickServ, and what was missed.</summary>
public class LoginTests
{
    private const string Asks = ":NickServ!NickServ@services.test NOTICE me :This nickname is registered. Please identify via /msg NickServ identify <password>.";

    private static async Task<TestApp> Connect(ScriptedServer server, LoginKind kind, FakeTimeProvider? clock = null)
    {
        var config = server.Config();
        config.Login = kind;
        var t = new TestApp(config, clock: clock) { Server = server };
        t.App.Secrets.Keep(Secrets.Account(config.Id), "hunter2");
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => t.Listener.Said.Contains("Net: Connected"), "connected");
        return t;
    }

    [Fact]
    public void Nothing_secret_goes_by_itself_to_another_server_without_encryption() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config("#cats");
        (config.OtherServers, config.Port, config.UseTls, config.Login, config.Account) = ([$"127.0.0.1 {config.Port} -notls"], 1, true, LoginKind.NickServ, "me");
        config.CommandsOnConnect = ["/msg NickServ identify first", "/msg bot hello"];
        config.Channels[0].HasKey = true;
        await using var t = new TestApp(config) { Server = server };
        t.App.Secrets.Keep(Secrets.Account(config.Id), "second");
        t.App.Secrets.Keep(Secrets.ChannelKey(config.Id, "#cats"), "third");
        t.App.Secrets.Keep(Secrets.ChannelCommand(config.Id, "#cats"), "/msg NickServ identify fourth; /say hi");
        _ = t.Network.ConnectAsync(1);
        await server.Accept();
        await server.Expect("PRIVMSG bot");
        await server.Send(Asks);
        await t.Until(() => t.Network.Server.Lines.Any(l => l.Text.Contains("so it wasn't sent", StringComparison.Ordinal)), "that it is told");

        await Commands.TypedAsync(t.App, t.Network.Server, "/join #cats");
        await server.Expect("JOIN #cats");
        await server.Send(":me!u@h JOIN #cats", ":s 353 me = #cats :me", ":s 366 me #cats :End");
        await server.Expect("PRIVMSG #cats");
        Assert.DoesNotContain(server.Received, l => l.Contains("first", StringComparison.Ordinal) || l.Contains("second", StringComparison.Ordinal) || l.Contains("third", StringComparison.Ordinal) || l.Contains("fourth", StringComparison.Ordinal));

        // Asked for, it goes.
        await Commands.TypedAsync(t.App, t.Network.Server, "/login");
        Assert.Contains("second", await server.Expect("PRIVMSG NickServ"), StringComparison.Ordinal);
        await Commands.TypedAsync(t.App, t.Network.Server, "/join #dogs typed");
        Assert.Equal("JOIN #dogs typed", await server.Expect("JOIN"));

        // The same for several at once: only the key that was typed goes.
        await Commands.TypedAsync(t.App, t.Network.Server, "/part #cats");
        await server.Expect("PART");
        await server.Send(":me!u@h PART #cats");
        await t.Until(() => t.Network.Find("#cats") is not { IsIn: true }, "left");
        await Commands.TypedAsync(t.App, t.Network.Server, "/join #birds,#cats typed");
        Assert.Equal(["JOIN #birds typed", "JOIN #cats"], [await server.Expect("JOIN"), await server.Expect("JOIN")]);
    });

    [Fact]
    public void Several_channels_at_once_get_the_keys_that_are_saved() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config();
        await using var t = new TestApp(config) { Server = server };
        t.App.Secrets.Keep(Secrets.ChannelKey(config.Id, "#b"), "saved");
        _ = t.Network.ConnectAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");
        await Commands.TypedAsync(t.App, t.Network.Server, "/join #a,#b,#c ,,typed");
        Assert.Equal("JOIN #b,#c,#a saved,typed", await server.Expect("JOIN"));
        await server.Send(":me!u@h JOIN #a", ":me!u@h JOIN #b", ":me!u@h JOIN #c");
        await t.Until(() => t.App.Current?.Name == "#c", "the last one opens");
        Assert.Equal(("saved", "typed"), (t.Secrets.Find(Secrets.ChannelKey(config.Id, "#b")), t.Secrets.Find(Secrets.ChannelKey(config.Id, "#c"))));
        Assert.Null(t.Secrets.Find(Secrets.ChannelKey(config.Id, "#a")));
    });

    [Fact]
    public void Tells_NickServ_the_password_when_it_asks_but_nobody_else() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var t = await Connect(server, LoginKind.NickServ, clock);
        Assert.Equal("PRIVMSG NickServ :IDENTIFY hunter2", await server.Expect("PRIVMSG"));

        async Task NothingSent()
        {
            var count = server.Received.Count;
            await Commands.TypedAsync(t.App, t.App.Current!, "/raw END");
            await server.Expect("END");
            Assert.DoesNotContain(server.Received.Skip(count), l => l.StartsWith("PRIVMSG", StringComparison.Ordinal));
        }

        // Nobody knows yet whether that was the real one, so it gets nothing more until the user says so.
        clock.Advance(TimeSpan.FromMinutes(5));
        await server.Send(Asks);
        await t.Until(() => t.Listener.Said.Exists(s => s.Contains("If it is the real one, type /login", StringComparison.Ordinal)), "asked the user");
        await NothingSent();
        Assert.Empty(t.Network.Config.NickServAddress);
        await Commands.TypedAsync(t.App, t.App.Current!, "/login");
        Assert.Equal("PRIVMSG NickServ :IDENTIFY hunter2", await server.Expect("PRIVMSG"));
        await server.Send(":NickServ!NickServ@services.test NOTICE me :You are now identified for me.");
        await t.Until(() => t.Network.Config.NickServAddress == "NickServ@services.test", "known");
        t.Listener.Take();

        // It asks while our answer is on its way.
        await server.Send(Asks);
        await t.Until(() => t.Listener.Said.Exists(s => s.Contains("Please identify", StringComparison.Ordinal)), "asked");
        clock.Advance(TimeSpan.FromMinutes(5));
        await server.Send(Asks);
        Assert.Equal("PRIVMSG NickServ :IDENTIFY hunter2", await server.Expect("PRIVMSG"));
        await t.Until(() => t.Listener.Said.Contains("Net: NickServ asked, so logging in again"), "said");
        Assert.DoesNotContain(t.App.Conversations.SelectMany(c => c.Lines), l => l.Text.Contains("hunter2", StringComparison.Ordinal));

        clock.Advance(TimeSpan.FromMinutes(5));
        await server.Send(Asks.Replace("services.test", "home.example", StringComparison.Ordinal));
        await t.Until(() => t.Listener.Said.Exists(s => s.Contains("home.example", StringComparison.Ordinal)), "warned");
        await NothingSent();

        // Being logged in already, there is no need.
        await server.Send(":s 900 me me!u@h meow :You are now logged in as meow", Asks);
        await t.Until(() => t.Network.Account == "meow", "logged in");
        clock.Advance(TimeSpan.FromMinutes(5));
        await server.Send(Asks);
        await NothingSent();
    });

    [Fact]
    public void Logs_in_by_command() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server, LoginKind.None);
        await Commands.TypedAsync(t.App, t.App.Current!, "/login");
        Assert.Contains(t.Listener.Take(), s => s.StartsWith("! No login is set", StringComparison.Ordinal));

        const string Command = "/login acc hunter2";
        Assert.True(Commands.HasSecret(t.App, t.App.Current!, Command));
        await Commands.TypedAsync(t.App, t.App.Current!, Command);
        Assert.Equal("PRIVMSG NickServ :IDENTIFY acc hunter2", await server.Expect("PRIVMSG"));

        // Where the server can do it, that is the better way.
        await server.Send(":s CAP me NEW :sasl=PLAIN");
        await server.Send(":s NOTICE me :mark");
        await t.Until(() => t.Network.Server.Lines.Any(l => l.Text == "mark"), "offered");
        var login = Commands.TypedAsync(t.App, t.App.Current!, Command);
        await server.Expect("CAP REQ sasl");
        await server.Send(":s CAP me ACK :sasl");
        await server.Expect("AUTHENTICATE PLAIN");
        await server.Send("AUTHENTICATE +", ":s 900 me me!u@h acc :Logged in", ":s 903 me :Done");
        Assert.True(await login);
        await t.Until(() => t.Listener.Said.Contains("Net: logged in as acc"), "said so");
    });

    [Fact]
    public void Sums_up_what_was_missed() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var config = server.Config("#a", "#b");
        config.SeenUpTo = clock.GetUtcNow().AddHours(-1);
        await using var t = new TestApp(config, clock: clock) { Server = server };
        await t.App.StartAsync();
        await server.Accept("server-time batch");
        string Old(int minutes, string text, string where) =>
            $"@time={clock.GetUtcNow().UtcDateTime.AddMinutes(-minutes):yyyy-MM-ddTHH:mm:ss.fffZ};batch=1 :ann!u@h PRIVMSG {where} :{text}";
        await server.Send(
            ":me!u@h JOIN #a", ":me!u@h JOIN #b", ":s BATCH +1 chathistory #a", Old(90, "before", "#a"), Old(30, "one", "#a"), Old(20, "me: two", "#a"), ":s BATCH -1",
            ":s BATCH +1 chathistory #b", Old(10, "three", "#b"), ":s BATCH -1");
        await t.Until(() => t.Network.Find("#b")?.Lines.Any(l => l.Text == "three") == true, "history");
        t.App.Tick();
        Assert.DoesNotContain(t.Listener.Said, s => s.Contains("you missed", StringComparison.Ordinal));
        clock.Advance(TimeSpan.FromSeconds(5));
        t.App.Tick();
        t.App.Tick();
        Assert.Single(t.Listener.Said, "Net: you missed 3 messages in 2 buffers, with 1 mention");
    });

    [Fact]
    public void Lists_and_adds_the_networks_of_ZNC() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config();
        (config.Bouncer, config.BouncerUser) = (BouncerKind.Znc, "me");
        await using var t = new TestApp(config) { Server = server };
        await t.App.StartAsync();
        await server.Accept();
        async Task Tell(params string[] rows)
        {
            await server.Expect("PING applecat-networks");
            await server.Send([.. rows.Select(r => ":*status!znc@znc.in PRIVMSG me :" + r), ":irc.znc.in PONG irc.znc.in applecat-networks"]);
        }

        await Tell("| libera | Yes | copper.libera.chat | me!u@h | 12 |");
        await t.Until(() => t.Network.BouncerNetworks.Count == 1, "listed by itself");
        var listing = Commands.TypedAsync(t.App, t.App.Current!, "/bouncer");
        await Tell("| libera | Yes | copper.libera.chat | me!u@h | 12 |", "| oftc | No |  |  |  |");
        Assert.True(await listing);
        Assert.Contains("! 2 networks. libera: connected. oftc: disconnected.", t.Listener.Said);
        Assert.Contains(t.App.Conversations.SelectMany(c => c.Lines), l => l.Text == "oftc: disconnected");

        const string Command = "/bouncer add -name hack -nick meow -password hunter2 irc.hackint.org";
        Assert.True(Commands.HasSecret(t.App, t.App.Current!, Command));
        var adding = Commands.TypedAsync(t.App, t.App.Current!, Command);
        await Tell();
        Assert.True(await adding);
        Assert.Equal("ZNC *status :AddNetwork hack", await server.Expect("ZNC"));
        Assert.Equal("ZNC *controlpanel :AddServer $me hack irc.hackint.org +6697 hunter2", await server.Expect("ZNC"));
        Assert.Equal("ZNC *controlpanel :SetNetwork Nick $me hack meow", await server.Expect("ZNC"));
    });
}
