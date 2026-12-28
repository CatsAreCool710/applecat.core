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
