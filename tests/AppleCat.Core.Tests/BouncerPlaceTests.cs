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
using AppleCat.Irc.Net;
using AppleCat.Irc.Protocol;
using AppleCat.Irc.Session;
using Microsoft.Extensions.Time.Testing;

namespace AppleCat.Core.Tests;

/// <summary>Where bouncers themselves are, and what they say.</summary>
public class BouncerPlaceTests
{
    /// <summary>What soju offers. It lets nobody in without a login.</summary>
    private const string Soju = "sasl soju.im/bouncer-networks";

    private static TestApp On(ScriptedServer server, NetworkConfig config, TimeProvider? clock = null)
    {
        (config.Bouncer, config.BouncerUser) = (BouncerKind.Soju, "me");
        var t = new TestApp(config, clock: clock) { Server = server };
        t.App.Secrets.Keep(Secrets.Bouncer(config.Id), "pa55");
        return t;
    }

    private static BouncerNetworkEvent Told(string id, string name, string state, string error = "") => new(new BouncerNetwork(id,
        ImmutableSortedDictionary<string, string>.Empty.Add("name", name).Add("state", state).Add("error", error)), IsRemoved: false);

    /// <summary>A bouncer, and one of its networks, both in the list.</summary>
    private static (ChatNetwork Bouncer, ChatNetwork Libera) Both(TestApp t)
    {
        var bouncer = t.App.AddNetwork(new NetworkConfig { Name = "soju", Host = "bnc.example", Bouncer = BouncerKind.Soju, BouncerUser = "me", Nick = "me", ConnectAtStart = true });
        bouncer.Handle(Told("1", "libera", "connected"));
        var libera = t.App.AddBouncerNetwork(bouncer, bouncer.BouncerNetworks["1"]);
        libera.IsShown = true;
        return (bouncer, libera);
    }

    [Theory]
    [InlineData("bnc.example", 7001, "port")]
    [InlineData("later.example", 6697, "address")]
    public void The_other_networks_of_a_bouncer_move_with_it(string host, int port, string what) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var (bouncer, libera) = Both(t);
        var other = t.App.AddNetwork(new NetworkConfig { Name = "Other", Host = "bnc.example", Port = 8000, Bouncer = BouncerKind.Soju, BouncerUser = "me", Nick = "me" });
        bouncer.KnowOnBouncer("23", "left");
        var known = t.App.Settings.BouncerNetworksKnown.Single(k => k.EndsWith("|23", StringComparison.Ordinal));
        var edited = libera.Config.Copy();
        edited.Host = host;
        edited.Port = port;
        NetworkEdits.Change(libera, edited, new Dictionary<string, string>());
        Assert.Equal((host, port), (bouncer.Config.Host, bouncer.Config.Port));
        Assert.Equal(("bnc.example", 8000), (other.Config.Host, other.Config.Port));
        Assert.Same(libera, NetworkEdits.FindBouncerNetwork(t.App, bouncer, bouncer.BouncerNetworks["1"]));
        Assert.DoesNotContain(known, t.App.Settings.BouncerNetworksKnown);
        Assert.Contains($"soju|{host}|{port}|me|23", t.App.Settings.BouncerNetworksKnown);
        var answer = Assert.Single(t.Listener.Said, s => s.Contains("other 1 network", StringComparison.Ordinal) && s.Contains(what, StringComparison.Ordinal));
        Assert.Contains(libera.Server.Lines, l => answer.Contains(l.Text, StringComparison.Ordinal) && l.Text.Contains(what, StringComparison.Ordinal));
    });

    [Fact]
    public void A_bouncer_is_only_in_the_list_while_there_is_a_reason() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var (bouncer, libera) = Both(t);
        t.App.Current = libera.Server;
        Assert.DoesNotContain(bouncer.Server, t.App.Conversations);
        Assert.False(bouncer.IsListed);
        Assert.Contains(libera.Server, t.App.Conversations);

        // While it is open.
        t.App.Current = bouncer.Server;
        Assert.Contains(bouncer.Server, t.App.Conversations);
        t.App.Current = libera.Server;
        Assert.DoesNotContain(bouncer.Server, t.App.Conversations);

        // While it can't connect.
        bouncer.Handle(new DisconnectedEvent(DisconnectReason.Unreachable, "no route", TimeSpan.FromSeconds(5), null));
        Assert.True(bouncer.IsListed);
        Assert.Contains("no route", bouncer.StateText, StringComparison.Ordinal);
        bouncer.Handle(new DisconnectedEvent(DisconnectReason.Requested, "", null, null));
        Assert.False(bouncer.IsListed);

        await Commands.TypedAsync(t.App, libera.Server, "/set show_bouncers on");
        Assert.True(bouncer.IsListed);
    });

    [Fact]
    public void A_bouncer_without_other_networks_stays_in_the_list() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(new NetworkConfig { Name = "soju", Host = "bnc.example", Bouncer = BouncerKind.Soju, BouncerUser = "me", Nick = "me", ConnectAtStart = true });
        Assert.True(t.Network.IsListed);
        Assert.Same(t.Network.Server, t.App.Current);
    });

    [Fact]
    public void Trouble_is_told_where_the_user_looks_for_it() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var (bouncer, libera) = Both(t);
        t.App.Current = t.Network.Server;

        // In the network's own place when it is here, and in the open one when it isn't.
        bouncer.Handle(Told("1", "libera", "disconnected", "timed out"));
        Assert.Contains(libera.Server.Lines, l => l.Text == "libera: disconnected, timed out");
        bouncer.Handle(Told("2", "oftc", "disconnected", "refused"));
        bouncer.Handle(Told("2", "oftc", "connecting"));
        bouncer.Handle(Told("2", "oftc", "disconnected", "refused"));
        Assert.Single(t.Network.Server.Lines, l => l.Text == "oftc: disconnected, refused");
    });

    [Fact]
    public void One_that_is_in_the_list_goes_through_the_bouncer_instead_of_being_added_again() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(settings: new Settings { Networks = [new NetworkConfig { Name = "Own", Host = "irc.own.test", Nick = "me" }] });
        var bouncer = t.App.AddNetwork(new NetworkConfig { Name = "soju", Host = "bnc.example", Bouncer = BouncerKind.Soju, BouncerUser = "me", Nick = "me" });
        t.App.Secrets.Keep(Secrets.Bouncer(bouncer.Config.Id), "pa55");

        // As it is in the long list, and one that was used, with history and settings.
        var unused = t.App.AddNetwork(new NetworkConfig { Name = "Libera.Chat", Host = "irc.libera.chat", ConnectAtStart = false });
        var used = t.App.AddNetwork(new NetworkConfig
        {
            Name = "Home",
            Host = "irc.home.test",
            Nick = "me",
            Login = LoginKind.Password,
            Account = "ann",
            Color = "red",
            Conversations = [new() { Name = "#cats", IsMuted = true }],
        });
        var count = t.App.Networks.Count;
        var (id, usedId) = (unused.Config.Id, used.Config.Id);
        BouncerNetwork Its(string number, string name, string host) => new(number, ImmutableSortedDictionary<string, string>.Empty.Add("name", name).Add("host", host));
        Assert.Same(unused, t.App.AddBouncerNetwork(bouncer, Its("1", "libera", "irc.eu.libera.chat")));
        Assert.Same(used, t.App.AddBouncerNetwork(bouncer, Its("2", "house", "irc.home.test")));
        Assert.Equal(count, t.App.Networks.Count);
        Assert.Equal((id, "Libera.Chat", "bnc.example", BouncerKind.Soju, "libera", "1"),
            (unused.Config.Id, unused.Title, unused.Config.Host, unused.Config.Bouncer, unused.Config.BouncerNetwork, unused.Config.BouncerNetworkId));
        Assert.Equal("pa55", t.App.Secrets.Find(Secrets.Bouncer(id)));
        Assert.Equal((usedId, "Home", "red", LoginKind.None), (used.Config.Id, used.Title, used.Config.Color, used.Config.Login));
        Assert.True(Assert.Single(used.Config.Conversations).IsMuted);

        // Once more changes nothing, also after a new name there. One that nobody has is added.
        Assert.Same(unused, t.App.AddBouncerNetwork(bouncer, Its("1", "lib", "irc.eu.libera.chat")));
        Assert.Equal("other", t.App.AddBouncerNetwork(bouncer, Its("3", "other", "irc.other.test")).Title);
        Assert.Equal(count + 1, t.App.Networks.Count);
    });

    [Theory]
    [InlineData("Libera.Chat", "irc.libera.chat", "libera", null, true)]
    [InlineData("Libera.Chat", "irc.libera.chat", "liberachat", null, true)]
    [InlineData("OFTC", "irc.oftc.net", "x", "irc6.oftc.net", true)]
    [InlineData("BrasIRC", "irc.brasirc.com.br", "x", "irc.other.com.br", false)]
    [InlineData("Mine", "a.dyndns.test", "x", "b.dyndns.test", false)]
    [InlineData("Mine", "irc.mine.test", "x", "irc.mine.test", true)]
    [InlineData("Rizon", "irc.rizon.net", "ergo", "irc.ergo.chat", false)]
    public void Networks_are_known_by_name_and_server(string name, string host, string called, string? at, bool isSame) =>
        Assert.Equal(isSame, CommonNetworks.IsNetwork(new NetworkConfig { Name = name, Host = host }, called, at));

    [Fact]
    public void The_long_list_leaves_out_what_goes_through_a_bouncer()
    {
        var settings = new Settings
        {
            Version = 5,
            Networks =
            [
                new NetworkConfig { Name = "libera", Host = "bnc.example", Bouncer = BouncerKind.Soju, BouncerNetwork = "libera", BouncerNetworkId = "1" },
                new NetworkConfig { Name = "Libera.Chat", Host = "irc.libera.chat", ConnectAtStart = false },
                new NetworkConfig { Name = "Rizon", Host = "irc.rizon.net", ConnectAtStart = false },
            ],
        };
        CommonNetworks.AddTo(settings);
        Assert.Equal(["libera"], settings.Networks.Select(n => n.Name).Where(n => n.Contains("libera", StringComparison.OrdinalIgnoreCase)));
        Assert.Single(settings.Networks, n => n.Name == "Rizon");
    }

    [Fact]
    public void Networks_added_elsewhere_are_offered_once_or_added() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var t = On(server, config, clock);
        await t.App.StartAsync();
        await server.Accept(Soju);
        await t.Until(() => t.Network.IsConnected, "connected");
        Task Later()
        {
            clock.Advance(TimeSpan.FromSeconds(4));
            t.App.Tick();
            return Task.CompletedTask;
        }

        t.Listener.Take();
        t.Network.Handle(Told("7", "oftc", "connected"));
        await Later();
        Assert.Contains(t.Listener.Take(), s => s.Contains("oftc. To add it, type /bouncer import oftc", StringComparison.Ordinal));
        t.Network.Handle(Told("7", "oftc", "disconnected"));
        await Later();
        Assert.DoesNotContain(t.Listener.Take(), s => s.Contains("import", StringComparison.Ordinal));

        t.App.Preferences.AddsBouncerNetworks = true;
        t.Network.Handle(Told("8", "hack", "connected"));
        await Later();
        var added = Assert.Single(t.App.Networks, n => n.Title == "hack");

        // One that the user takes away stays away.
        await t.App.RemoveNetworkAsync(added, forgetsHistory: true);
        t.Network.Handle(Told("8", "hack", "disconnected"));
        await Later();
        Assert.DoesNotContain(t.App.Networks, n => n.Title == "hack");
    });

    [Fact]
    public void Nothing_that_needs_a_network_goes_to_soju_itself() => OneThread.Run(async () =>
    {
        foreach (var isBound in new[] { false, true })
        {
            using var server = new ScriptedServer();
            var config = server.Config();
            (config.UserModes, config.Friends) = ("+i", ["ann"]);
            config.BouncerNetwork = isBound ? "libera" : "";
            await using var t = On(server, config);
            await t.App.StartAsync();
            await server.Accept(Soju, isBound ? "BOUNCER_NETID=1 " : "");
            await t.Until(() => t.Network.IsConnected, "connected");
            await Commands.TypedAsync(t.App, t.Network.Server, "/raw PING end");
            if (isBound)
            {
                Assert.Equal("MODE me +i", await server.Expect("MODE"));
            }
            else
            {
                await server.Expect("PING end");
                Assert.DoesNotContain(server.Received, l => l.StartsWith("MODE", StringComparison.Ordinal) || l.Contains("ann", StringComparison.Ordinal));
            }
        }
    });

    [Fact]
    public void Going_away_everywhere_leaves_out_soju_itself() => OneThread.Run(async () =>
    {
        using var soju = new ScriptedServer();
        using var other = new ScriptedServer();
        var bound = other.Config();
        (bound.Name, bound.Bouncer, bound.BouncerUser, bound.BouncerNetwork) = ("libera", BouncerKind.Soju, "me", "libera");
        var config = soju.Config();
        (config.Bouncer, config.BouncerUser) = (BouncerKind.Soju, "me");
        await using var t = new TestApp(settings: new Settings { Networks = [config, bound] }) { Server = soju };
        foreach (var one in new[] { config, bound })
        {
            t.App.Secrets.Keep(Secrets.Bouncer(one.Id), "pa55");
        }

        t.App.Preferences.ShowsOwnAwayOnce = true;
        t.App.Preferences.AutoAwayOnBouncers = true;
        t.App.Preferences.AutoAwayMessage = "asleep";
        await t.App.StartAsync();
        await Task.WhenAll(soju.Accept(Soju), other.Accept(Soju, "BOUNCER_NETID=1 "));
        await t.Until(() => t.App.Networks.All(n => n.IsConnected), "both connected");
        var libera = t.App.Networks[1];
        t.App.Current = libera.Server;

        // As a command, and by itself when the computer is locked.
        Assert.True(await Commands.TypedAsync(t.App, libera.Server, "/aaway lunch"));
        await other.Expect("AWAY lunch");
        await other.Send(":s 306 me :Answer");
        await t.Until(() => libera.IsAway, "away");
        Assert.Equal(["You are away: lunch"], t.App.Conversations.Concat(t.App.Networks.Select(n => n.Server)).Distinct().SelectMany(c => c.Lines).Select(l => l.Text).Where(l => l.Contains("away", StringComparison.Ordinal)));
        Assert.True(await Commands.TypedAsync(t.App, libera.Server, "/aaway"));
        await other.Expect("AWAY");
        await other.Send(":s 305 me :Answer");
        await t.Until(() => !libera.IsAway, "back");
        t.App.Preferences.IsAwayWhenLocked = true;
        t.App.ComputerLocked(true);
        await other.Expect("AWAY asleep");
        await Commands.TypedAsync(t.App, t.Network.Server, "/raw PING end");
        await soju.Expect("PING end");
        Assert.DoesNotContain(soju.Received, l => l.StartsWith("AWAY", StringComparison.Ordinal));
        Assert.DoesNotContain(t.App.Conversations.SelectMany(c => c.Lines), l => l.Text.Contains("networks", StringComparison.Ordinal));
        Assert.Empty(t.Failures);
    });

    [Fact]
    public void Answers_come_where_the_user_asked() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config();
        await using var t = On(server, config);
        await t.App.StartAsync();
        await server.Accept(Soju);
        await t.Until(() => t.Network.IsConnected, "connected");
        var other = t.App.AddNetwork(new NetworkConfig { Name = "other", Host = "irc.example", Nick = "me", ConnectAtStart = true });
        t.App.Current = other.Server;
        Assert.True(await Commands.TypedAsync(t.App, other.Server, "/soju help"));
        Assert.Equal("PRIVMSG BouncerServ help", await server.Expect("PRIVMSG BouncerServ help"));
        await server.Send(":BouncerServ!BouncerServ@BouncerServ PRIVMSG me :available commands");
        await t.Until(() => other.Server.Lines.Any(l => l.Text == "available commands"), "the answer");
        Assert.False(await Commands.TypedAsync(t.App, other.Server, "/znc help"));
    });
}
