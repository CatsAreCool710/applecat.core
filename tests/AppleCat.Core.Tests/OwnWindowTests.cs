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
