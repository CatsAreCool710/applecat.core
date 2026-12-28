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

using Xunit;

namespace AppleCat.Core.Tests;

/// <summary>Conversations that have a window of their own.</summary>
public class OwnWindowTests
{
    [Fact]
    public void A_window_of_its_own_is_remembered_by_name() => OneThread.Run(async () =>
    {
        await using var t = ModelTests.InChannel(out var a);
        var app = t.App;
        var server = a.Network.Server;
        app.Current = server;
        Assert.False(app.HasOwnWindow(a));
        var place = app.GiveOwnWindow(a);
        Assert.True(app.HasOwnWindow(a));
        Assert.Equal((a.Network.Config.Id, a.Name), (place.OpenNetwork, place.OpenName));

        // Going to it isn't what the other window comes back to.
        app.Current = a;
        Assert.Equal("", app.Settings.Window.OpenName);

        place.Left = 42;
        app.TakeOwnWindow(place);
        Assert.False(app.HasOwnWindow(a));
        Assert.Equal(42, app.GiveOwnWindow(a).Left);
        Assert.Single(app.Settings.OwnWindows);
        Assert.True(Assert.Single(app.Settings.Copy().OwnWindows).IsOpen);

        // The server's window is another one.
        Assert.False(app.HasOwnWindow(server));
        Assert.NotSame(place, app.GiveOwnWindow(server));
    });

    [Fact]
    public void Closing_a_conversation_goes_to_one_in_the_same_window() => OneThread.Run(async () =>
    {
        await using var t = ModelTests.InChannel(out var a);
        var (ann, bob) = (a.Network.OpenChat("ann"), a.Network.OpenChat("bob"));
        t.App.GiveOwnWindow(ann);
        t.App.Current = bob;
        await a.Network.CloseAsync(bob);
        Assert.NotEqual(ann, t.App.Current);
        Assert.NotNull(t.App.Current);
    });

    [Fact]
    public void Closing_goes_back_through_what_was_used() => OneThread.Run(async () =>
    {
        await using var t = ModelTests.InChannel(out var cats);
        var other = t.App.AddNetwork(new NetworkConfig { Name = "Other", Host = "irc.other.test", Nick = "me" });
        var net = cats.Network;
        var (ann, bob, eve) = (net.OpenChat("ann"), net.OpenChat("bob"), net.OpenChat("eve"));
        var sameName = other.OpenChat("ann");
        void Go(params Conversation[] all) => Array.ForEach(all, c => t.App.Current = c);

        // Each closing goes one further back, also to another network, and not to the next in the list.
        Go(sameName, cats, eve, ann, bob);
        await net.CloseAsync(bob);
        Assert.Same(ann, t.App.Current);
        await net.CloseAsync(ann);
        Assert.Same(eve, t.App.Current);
        Assert.Same(cats, t.App.Previous);

        // What closes while another is open changes nothing, and isn't gone back to.
        await net.CloseAsync(cats);
        Assert.Same(eve, t.App.Current);
        await net.CloseAsync(eve);
        Assert.Same(sameName, t.App.Current);

        // Going to and fro keeps each once.
        bob = net.OpenChat("bob");
        eve = net.OpenChat("eve");
        Go(bob, eve, bob, eve);
        await net.CloseAsync(eve);
        await net.CloseAsync(bob);
        Assert.Same(sameName, t.App.Current);

        // One with a window of its own is no place to go to.
        bob = net.OpenChat("bob");
        eve = net.OpenChat("eve");
        Go(net.Server, bob, eve);
        t.App.GiveOwnWindow(bob);
        await net.CloseAsync(eve);
        Assert.Same(net.Server, t.App.Current);

        // A buffer of the user's works the same, and so does a network that is removed.
        var mine = t.App.AddWindow("mine", Levels.Notices)!;
        Go(sameName, mine);
        t.App.CloseWindow(mine);
        Assert.Same(sameName, t.App.Current);
        Go(net.Server, sameName);
        await t.App.RemoveNetworkAsync(other, forgetsHistory: false);
        Assert.Same(net.Server, t.App.Current);
        Assert.Same(bob, t.App.Previous);

        // As it was before.
        Assert.True(await Commands.TypedAsync(t.App, net.Server, "/set buffer_after_close neighbor"));
        var (one, two, three) = (net.OpenChat("one"), net.OpenChat("three"), net.OpenChat("two"));
        Go(three, one);
        await net.CloseAsync(one);
        Assert.Same(two, t.App.Current);
    });

    [Fact]
    public void Another_nick_keeps_the_window_and_old_places_go() => OneThread.Run(async () =>
    {
        await using var t = ModelTests.InChannel(out var a);
        var (ann, bob) = (a.Network.OpenChat("ann"), a.Network.OpenChat("bob"));
        t.App.TakeOwnWindow(t.App.GiveOwnWindow(bob));
        var place = t.App.GiveOwnWindow(ann);
        t.App.Rename(place, bob);
        Assert.True(t.App.HasOwnWindow(bob));
        Assert.False(t.App.HasOwnWindow(ann));
        Assert.Same(place, Assert.Single(t.App.Settings.OwnWindows));

        for (var i = 0; i < 150; i++)
        {
            t.App.TakeOwnWindow(t.App.GiveOwnWindow(a.Network.OpenChat("n" + i)));
        }

        Assert.Equal(100, t.App.Settings.OwnWindows.Count);
        Assert.True(t.App.HasOwnWindow(bob));
    });
}
