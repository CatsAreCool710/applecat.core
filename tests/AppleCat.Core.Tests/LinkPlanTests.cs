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

using AppleCat.Irc.Protocol;
using AppleCat.Irc.Session;

namespace AppleCat.Core.Tests;

public sealed class LinkPlanTests
{
    [Fact]
    public void The_link_for_help_finds_the_channel_on_the_saved_network() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(new NetworkConfig { Name = "Stormux", Host = "irc.stormux.org", ConnectAtStart = false });
        var link = IrcLink.Parse("ircs://irc.stormux.org:6697/applecat");
        Assert.NotNull(link);
        Assert.Equal(("irc.stormux.org", 6697, true, "#applecat"), (link.Host, link.Port, link.UseTls, link.Channel));
        var plan = LinkPlan.For(t.App, link);
        Assert.Same(t.Network, plan.Network);
        Assert.Equal("Connect to Stormux and join #applecat?", plan.Question);
    });

    [Fact]
    public void The_right_port_matters_even_when_the_channel_is_open_elsewhere() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(new NetworkConfig { Name = "A", Host = "one.test", Port = 7001, Nick = "me" });
        var second = t.App.AddNetwork(new NetworkConfig { Name = "B", Host = "one.test", Port = 7002, OtherServers = ["two.test 7003"] });
        t.Network.Handle(new JoinedEvent("#cats", new UserInfo("me"), IsSelf: true));
        var link = new IrcLink("ONE.test", 7002, true, "#cats", null);
        var plan = LinkPlan.For(t.App, link);
        Assert.Null(plan.Place);
        Assert.Same(second, plan.Network);
        Assert.Equal("Connect to B and join #cats?", plan.Question);
        Assert.Same(second, LinkPlan.For(t.App, link with { Host = "two.test", Port = 7003 }).Network);
        Assert.Same(second, LinkPlan.For(t.App, link with { Host = "two.test" }).Network);
        Assert.Equal("three.test", LinkPlan.For(t.App, link with { Host = "three.test" }).ToAdd?.Host);
    });

    [Fact]
    public void A_network_can_be_known_by_another_server_or_through_a_bouncer() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(new NetworkConfig { Name = "Away", Host = "bnc.test", Bouncer = BouncerKind.Soju, BouncerNetwork = "libera" });
        var link = new IrcLink("other.libera.chat", 6697, true, "#cats", null);
        Assert.Same(t.Network, LinkPlan.For(t.App, link).Network);
        var direct = t.App.AddNetwork(new NetworkConfig { Name = "Here", Host = "one.libera.chat" });
        Assert.Equal([t.Network, direct], LinkPlan.For(t.App, link).Choices);
        Assert.Same(direct, LinkPlan.For(t.App, link with { Host = "one.libera.chat" }).Network);
        Assert.NotNull(LinkPlan.For(t.App, link with { Host = "unlike-libera.chat" }).ToAdd);
    });

    [Fact]
    public void The_chosen_network_can_be_removed_while_the_question_is_open() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var other = t.App.AddNetwork(new NetworkConfig { Name = "B", Host = "irc.test" });
        var link = new IrcLink("irc.test", 6697, true, "#cats", null);
        var plan = LinkPlan.For(LinkPlan.For(t.App, link).Choices[1], link);
        await t.App.RemoveNetworkAsync(other, forgetsHistory: false);
        await plan.FollowAsync(link);
        Assert.Empty(other.Config.Channels);
        Assert.Empty(t.Network.Config.Channels);
    });

    [Fact]
    public void An_equal_match_asks_before_going_anywhere() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(new NetworkConfig { Name = "A", Host = "one.test", Nick = "me" });
        var other = t.App.AddNetwork(new NetworkConfig { Name = "B", Host = "one.test" });
        t.Network.Handle(new JoinedEvent("#cats", new UserInfo("me"), IsSelf: true));
        var link = new IrcLink("one.test", 6697, true, "#cats", null);
        var plan = LinkPlan.For(t.App, link);
        Assert.Equal([t.Network, other], plan.Choices);
        Assert.Equal("Open #cats on A or on B?", plan.Question);
        Assert.Null(plan.Place);
        Assert.Null(plan.Network);
        Assert.Null(plan.ToAdd);
        Assert.Same(t.Network.Find("#cats"), LinkPlan.For(plan.Choices[0], link).Place);
        Assert.Same(other, LinkPlan.For(plan.Choices[1], link).Network);
    });
}
