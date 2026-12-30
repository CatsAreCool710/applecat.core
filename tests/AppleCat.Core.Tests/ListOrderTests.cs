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

namespace AppleCat.Core.Tests;

/// <summary>The order of the list, made by hand with keys, commands and the mouse.</summary>
public class ListOrderTests
{
    private static async Task<bool> Type(TestApp t, string command) => await Commands.TypedAsync(t.App, t.App.Current!, command);

    private static string List(TestApp t, int network = 0) => string.Join(" ", t.App.Networks[network].Conversations.Skip(1).Select(c => c.Name));

    private static TestApp App(params string[] channels)
    {
        var t = new TestApp();
        foreach (var channel in channels)
        {
            t.App.Current = t.Network.Open(channel, ConversationKind.Channel);
        }

        return t;
    }

    [Theory]
    [InlineData("save", "Every buffer keeps its number")]
    [InlineData("reset", "Buffers are numbered as in the list")]
    public void The_numbers_of_a_layout_are_those_of_the_buffers(string verb, string answer) => OneThread.Run(async () =>
    {
        await using var t = App("#a", "#b");
        Assert.True(await Type(t, "/layout " + verb));
        Assert.Equal(answer, t.App.Current!.Lines[^1].Text);
    });

    [Fact]
    public void Moving_goes_past_what_the_list_shows() => OneThread.Run(async () =>
    {
        await using var t = App("#a", "#b", "#c", "#d");
        var order = t.App.ListOrder;
        Conversation Of(string name) => t.Network.Find(name)!;

        // Two in the middle are in a buffer of their own, below the network.
        t.App.Current = Of("#b");
        Assert.True(await Type(t, "/buffer add #c"));
        Assert.Equal([Of("#a"), Of("#d")], order.Around(Of("#a")));
        Assert.True(order.Step(Of("#a"), 1));
        Assert.Equal([Of("#d"), Of("#a")], order.Around(Of("#a")));
        Assert.False(order.Step(Of("#a"), 1));

        // The Status window for all networks is always above, and no other changes places with it.
        t.App.Preferences.UsesStatusWindow = true;
        t.App.LookAtList();
        var both = Of("#b").Buffer;
        Assert.True(await Type(t, "/buffer new Mine"));
        var mine = t.App.Windows.Single(w => w.Name == "Mine");
        Assert.Equal([both, mine], order.Around(mine));
        Assert.True(order.Move(mine, 0));
        Assert.Equal([t.App.StatusWindow!, mine, both], t.App.Conversations.Where(c => c.Kind == ConversationKind.Window));
        Assert.Equal([mine.Window, both.Window], t.App.Settings.Windows.Where(w => !w.IsStatus));
        Assert.False(order.Step(t.App.StatusWindow!, 1));
        t.App.Preferences.UsesStatusWindow = false;
        t.App.LookAtList();

        // A network whose Status window is closed can still be gone past, but isn't the row beside it.
        var other = t.App.AddNetwork(new NetworkConfig { Name = "Other", Host = "other.test", Nick = "me" });
        var theirs = other.Open("#theirs", ConversationKind.Channel);
        Assert.True(t.App.CloseStatus(t.Network.Server));
        Assert.Equal([t.Network.Server, other.Server], order.Around(other.Server));
        Assert.Equal(Of("#d"), order.PlaceAt(other.Server, Of("#d"), isAfter: false)?.Beside);
        Assert.Same(theirs, order.PlaceAt(t.Network.Server, theirs, isAfter: true)?.Beside);
    });

    [Fact]
    public void Conversations_move_in_the_list_and_stay_there() => OneThread.Run(async () =>
    {
        await using var t = App("#c", "#a", "#b");
        Assert.Equal("#a #b #c", List(t));
        Assert.True(await Type(t, "/buffer order up"));
        Assert.Equal("#b #a #c", List(t));
        Assert.False(await Type(t, "/buffer order up"));
        Assert.True(await Type(t, "/buffer order last"));
        Assert.Equal("#a #c #b", List(t));
        Assert.True(await Type(t, "/buffer order 2"));
        Assert.Equal("#a #b #c", List(t));
        Assert.False(await Type(t, "/buffer order sideways"));
        Assert.True(await Type(t, "/buffer order first"));
        Assert.Equal("#b #a #c", List(t));

        // New ones come below, and one that comes back is where it was.
        t.Network.Open("#0", ConversationKind.Channel);
        Assert.Equal("#b #a #c #0", List(t));
        await t.Network.CloseAsync(t.Conversation("#a"));
        Assert.True(await Type(t, "/buffer order down"));
        Assert.Equal("#c #b #0", List(t));
        t.Network.Open("#a", ConversationKind.Channel);
        Assert.Equal("#a #c #b #0", List(t));
        Assert.True(await Type(t, "/buffer order name"));
        Assert.Equal("#0 #a #b #c", List(t));
        Assert.False(await Type(t, "/buffer order name"));
    });

    [Fact]
    public void Pinned_ones_and_networks_move_among_themselves() => OneThread.Run(async () =>
    {
        await using var t = App("#a", "#b", "#c", "#d");
        t.Conversation("#c").IsPinned = t.Conversation("#d").IsPinned = true;
        Assert.Equal(["#c", "#d"], t.App.ListOrder.Around(t.Conversation("#c")).Select(c => c.Name).Order());
        var isFirst = List(t).StartsWith("#c", StringComparison.Ordinal);
        Assert.True(t.App.ListOrder.Step(t.Conversation("#c"), isFirst ? 1 : -1));
        Assert.Equal(isFirst ? "#d #c #a #b" : "#c #d #a #b", List(t));
        Assert.True(t.Network.MovePin(t.Conversation("#c"), isUp: isFirst));
        Assert.Equal(isFirst ? "#c #d #a #b" : "#d #c #a #b", List(t));

        var other = t.App.AddNetwork(new NetworkConfig { Name = "Other", Host = "irc.test", Nick = "me" });
        other.IsShown = true;
        t.App.Current = other.Server;
        Assert.True(await Type(t, "/buffer order up"));
        Assert.Same(other, t.App.Networks[0]);
        Assert.Same(other.Config, t.App.Settings.Networks[0]);
        Assert.False(await Type(t, "/buffer order first"));
    });

    [Fact]
    public void Windows_of_the_user_move_too() => OneThread.Run(async () =>
    {
        await using var t = App("#a");
        var (one, two) = (t.App.AddWindow("one", Levels.None)!, t.App.AddWindow("two", Levels.None)!);
        Assert.True(t.App.ListOrder.Step(two, -1));
        Assert.Equal([two, one], t.App.Windows);
        Assert.Equal(["two", "one"], t.App.Settings.Windows.Select(w => w.Name));
    });

    [Fact]
    public void Numbers_go_along() => OneThread.Run(async () =>
    {
        await using var t = App("#a", "#b", "#c");
        int At(string name) => t.App.Numbered.ToList().IndexOf(t.Conversation(name)) + 1;
        Assert.True(await Type(t, "/buffer order first"));
        Assert.Equal((2, 3, 4), (At("#c"), At("#a"), At("#b")));
        Assert.All(t.App.Conversations, c => Assert.Equal(0, c.Number));

        // Also those that are kept.
        t.App.Layouts.KeepNumbers();
        Assert.True(await Type(t, "/buffer order down"));
        Assert.Equal((2, 3, 4), (At("#a"), At("#c"), At("#b")));
    });

    [Fact]
    public void Layouts_keep_the_order() => OneThread.Run(async () =>
    {
        await using var t = App("#a", "#b", "#c");
        t.App.Layouts.Save("names");
        Assert.True(await Type(t, "/buffer order first"));
        t.App.Layouts.Save("mine");
        Assert.True(t.App.Layouts.Use("names"));
        Assert.Equal("#a #b #c", List(t));
        Assert.True(t.App.Layouts.Use("mine"));
        Assert.Equal("#c #a #b", List(t));
    });

    [Fact]
    public void Dragging_lands_where_the_line_is() => OneThread.Run(async () =>
    {
        await using var t = App("#a", "#b", "#c", "#d");
        t.Conversation("#d").IsPinned = true;
        var order = t.App.ListOrder;
        var (a, b, c, d) = (t.Conversation("#a"), t.Conversation("#b"), t.Conversation("#c"), t.Conversation("#d"));
        Assert.Equal(new ListPlace(1, b, true), order.PlaceAt(a, b, isAfter: true));
        Assert.Equal(new ListPlace(1, b, true), order.PlaceAt(a, c, isAfter: false));
        Assert.Equal(new ListPlace(0, a, false), order.PlaceAt(c, a, isAfter: false));

        // Where it is already, it stays.
        Assert.Null(order.PlaceAt(a, a, isAfter: true));
        Assert.Null(order.PlaceAt(a, b, isAfter: false));

        // Not among the pinned ones, nor out of the network.
        Assert.Equal(new ListPlace(0, a, false), order.PlaceAt(c, d, isAfter: false));
        Assert.Equal(new ListPlace(0, a, false), order.PlaceAt(c, t.Network.Server, isAfter: true));
        Assert.Null(order.PlaceAt(d, b, isAfter: true));
        var other = t.App.AddNetwork(new NetworkConfig { Name = "Other", Host = "irc.test", Nick = "me" });
        other.IsShown = true;
        var there = other.Open("#there", ConversationKind.Channel);
        Assert.Null(order.PlaceAt(a, there, isAfter: true));
        Assert.Null(order.PlaceAt(a, t.App.AddWindow("mine", Levels.None)!, isAfter: true));

        // A network goes past all of another.
        Assert.Equal(new ListPlace(1, there, true), order.PlaceAt(t.Network.Server, there, isAfter: false));
        Assert.Equal(new ListPlace(0, t.Network.Server, false), order.PlaceAt(other.Server, t.Network.Server, isAfter: false));
        Assert.Null(order.PlaceAt(other.Server, c, isAfter: false));

        var place = order.PlaceAt(a, c, isAfter: true)!;
        Assert.True(order.Move(a, place.To));
        Assert.Equal("#d #b #c #a", List(t));
    });
}
