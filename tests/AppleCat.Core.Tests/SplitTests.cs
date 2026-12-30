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

namespace AppleCat.Core.Tests;

/// <summary>Conversations beside each other in one window.</summary>
public class SplitTests
{
    private static async Task<bool> Type(TestApp t, string command) => await Commands.TypedAsync(t.App, t.App.Current!, command);

    private static MessageEvent Said(string nick, string where, string text) => new()
    {
        Sender = new(nick, "u", "h"),
        Conversation = where,
        Text = text,
        Kind = MessageKind.Message,
        Time = DateTimeOffset.UtcNow,
    };

    private static string Shown(TestApp t) => string.Join(t.App.Splits.IsBelow ? "/" : "|", t.App.Splits.All.Select(s => (s == t.App.Splits.Here ? "*" : "") + s.Shown?.Name));

    private static TestApp App(params string[] channels)
    {
        var t = new TestApp();
        foreach (var channel in channels)
        {
            t.App.Current = t.Network.Open(channel, ConversationKind.Channel);
        }

        return t;
    }

    [Fact]
    public void A_program_that_shows_one_at_a_time_says_so() => OneThread.Run(async () =>
    {
        await using var t = App("#a", "#b");
        t.App.Client = new ExtensionWindowTests.Program { HasWindows = false };
        Assert.False(await Type(t, "/buffer beside #a"));
        Assert.False(await Type(t, "/buffer below"));
        Assert.False(t.App.Splits.IsSplit);
        Assert.Contains(t.Listener.Said, s => s.Contains("one buffer at a time", StringComparison.Ordinal));
    });

    [Fact]
    public void Commands_open_go_through_swap_and_close_splits() => OneThread.Run(async () =>
    {
        await using var t = App("#a", "#b", "#c");
        var changes = 0;
        t.App.Splits.Changed += () => changes++;
        foreach (var command in new[] { "next_split", "swap_splits", "close_split", "split_size 40" })
        {
            Assert.False(await Type(t, "/buffer " + command));
        }

        // The open one stays where the user is, and the one from before comes to its side.
        t.Listener.Take();
        Assert.True(await Type(t, "/buffer beside"));
        Assert.Equal("#b|*#c", Shown(t));
        Assert.Contains(t.Listener.Take(), s => s.EndsWith("#b beside #c", StringComparison.Ordinal));
        Assert.True(await Type(t, "/buffer beside #a"));
        Assert.Equal("#b|#c|*#a", Shown(t));
        Assert.Equal("#a", t.App.Current!.Name);
        Assert.True(await Type(t, "/buffer next_split"));
        Assert.Equal("*#b|#c|#a", Shown(t));
        Assert.True(await Type(t, "/buffer swap_splits"));
        Assert.Equal("#c|*#b|#a", Shown(t));
        Assert.True(await Type(t, "/buffer below"));
        Assert.Equal("#c/*#b/#a", Shown(t));
        Assert.True(await Type(t, "/buffer close_split"));
        Assert.Equal("#c/*#a", Shown(t));
        Assert.Same(t.Conversation("#b"), t.App.Conversations.Single(c => c.Name == "#b"));
        Assert.True(await Type(t, "/buffer split_size 70"));
        Assert.Equal(70, t.App.Splits.PercentOf(t.App.Splits.Here));
        Assert.Equal(30, t.App.Splits.PercentOf(t.App.Splits.All[0]));
        Assert.False(await Type(t, "/buffer split_size 5"));
        Assert.False(await Type(t, "/buffer beside nothing_like_it"));
        Assert.True(changes >= 6);
    });

    [Fact]
    public void The_first_row_keeps_its_height_even_when_only_one_buffer_is_saved() => OneThread.Run(async () =>
    {
        await using var t = App("#a", "#b", "#c");
        Assert.True(await Type(t, "/buffer grid on"));
        Assert.True(await Type(t, "/buffer beside #a"));
        Assert.True(await Type(t, "/buffer beside #b"));
        Assert.True(await Type(t, "/buffer row_size 70"));
        Assert.True(await Type(t, "/buffer close_split"));
        Assert.True(await Type(t, "/buffer close_split"));
        Assert.False(t.App.Splits.IsSplit);

        await using var again = App("#a", "#b", "#c");
        again.App.Splits.Use(SavedSplits.Checked(t.App.Splits.Save()));
        Assert.True(await Type(again, "/buffer beside #a"));
        Assert.True(await Type(again, "/buffer beside #b"));
        Assert.True(again.App.Splits.IsGrid);
        Assert.Equal(70, again.App.Splits.FirstRow);
    });

    [Fact]
    public void Three_or_four_go_in_two_rows() => OneThread.Run(async () =>
    {
        await using var t = App("#a", "#b", "#c", "#d");
        Assert.False(await Type(t, "/buffer row_size 60"));
        Assert.True(await Type(t, "/buffer grid on"));
        Assert.True(await Type(t, "/buffer beside #a"));
        Assert.False(t.App.Splits.IsGrid);
        Assert.True(await Type(t, "/buffer beside #b"));
        Assert.True(t.App.Splits.IsGrid);
        Assert.Equal(100, t.App.Splits.PercentOf(t.App.Splits.Here));
        Assert.True(await Type(t, "/buffer beside #c"));
        var all = t.App.Splits.All;
        Assert.Equal("#d|#a|#b|*#c", Shown(t));
        Assert.Equal("#d beside #a, above #b beside #c", t.App.Splits.DescribeAll());

        // Those above each other are as wide as each other.
        Assert.True(await Type(t, "/buffer split_size 70"));
        Assert.Equal([30, 70, 30, 70], all.Select(t.App.Splits.PercentOf));
        Assert.True(await Type(t, "/buffer row_size 60"));
        Assert.False(await Type(t, "/buffer row_size 95"));
        Assert.False(await Type(t, "/buffer grid maybe"));
        Assert.True(await Type(t, "/buffer swap_splits"));
        Assert.Equal([30, 70, 30, 70], all.Select(t.App.Splits.PercentOf));

        var saved = SavedSplits.Checked(t.App.Splits.Save());
        Assert.Equal((true, 60d, 4), (saved.IsGrid, saved.FirstRow, saved.Places.Count));
        Assert.Equal(50, SavedSplits.Checked(new() { FirstRow = 0 }).FirstRow);
        Assert.True(await Type(t, "/buffer grid"));
        Assert.False(t.App.Splits.IsGrid);
        t.App.Splits.Use(saved);
        Assert.True(t.App.Splits.IsGrid);
        Assert.Equal(60, t.App.Splits.FirstRow);
    });

    [Fact]
    public void The_open_conversation_is_the_split_that_the_user_is_at() => OneThread.Run(async () =>
    {
        await using var t = App("#a", "#b", "#c", "#d", "#e");
        t.App.Current = t.Conversation("#a");
        Assert.True(await Type(t, "/buffer beside #b"));

        // One in view is gone to, and any other comes in place of the open one.
        t.App.Current = t.Conversation("#a");
        Assert.Equal("*#a|#b", Shown(t));
        t.App.Current = t.Conversation("#c");
        Assert.Equal("*#c|#b", Shown(t));
        Assert.True(await Type(t, "/buffer beside #d"));
        Assert.True(await Type(t, "/buffer beside #e"));
        Assert.False(await Type(t, "/buffer beside #a"));
        Assert.Equal("#c|#d|*#e|#b", Shown(t));

        // The one in view isn't read.
        t.Network.Handle(Said("ann", "#b", "hello"));
        t.Network.Handle(Said("ann", "#e", "hello"));
        Assert.Equal((1, 0), (t.Conversation("#b").Unread, t.Conversation("#e").Unread));
        t.App.Current = t.Conversation("#b");
        Assert.Equal(0, t.Conversation("#b").Unread);
    });

    [Fact]
    public void A_closed_conversation_leaves_no_hole_and_one_place_is_enough() => OneThread.Run(async () =>
    {
        await using var t = App("#a", "#b", "#c");
        Assert.True(await Type(t, "/buffer beside #a"));
        Assert.True(await Type(t, "/buffer beside #b"));
        await t.Network.CloseAsync(t.Conversation("#b"));
        Assert.Equal("#c|*#a", Shown(t));
        Assert.Equal("#a", t.App.Current!.Name);
        await t.Network.CloseAsync(t.Conversation("#c"));
        Assert.Equal("*#a", Shown(t));
        Assert.False(t.App.Splits.IsSplit);

        // In a window of its own it isn't in a split, and the other way round.
        var d = t.Network.Open("#d", ConversationKind.Channel);
        Assert.True(await Type(t, "/buffer beside #d"));
        t.App.GiveOwnWindow(d);
        Assert.Equal("*#a", Shown(t));
        Assert.Null(t.App.Splits.Open(d, isBelow: true));
        Assert.Equal("#a/*#d", Shown(t));
        Assert.False(t.App.HasOwnWindow(d));

        await t.App.RemoveNetworkAsync(t.Network, forgetsHistory: false);
        Assert.False(t.App.Splits.IsSplit);
    });

    [Fact]
    public void Alone_a_conversation_has_nothing_beside_it() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Assert.False(await Type(t, "/buffer beside"));
        t.Network.Open("#a", ConversationKind.Channel);
        Assert.True(await Type(t, "/buffer beside"));
        Assert.Equal(2, t.App.Splits.All.Count);
    });

    [Fact]
    public void Splits_come_back_after_a_restart_as_their_conversations_do() => OneThread.Run(async () =>
    {
        Settings saved;
        await using (var t = App("#a", "#b", "#c"))
        {
            Assert.Null(t.App.Splits.Open(t.Conversation("#a"), isBelow: true));
            Assert.Null(t.App.Splits.Open(t.Conversation("#b"), isBelow: true));
            Assert.Equal("#c/#a/*#b", Shown(t));
            t.App.Current = t.Conversation("#a");
            t.App.Splits.Resize(t.App.Splits.Here, 50);
            saved = t.App.Settings.Copy();
        }

        await using var again = new TestApp(settings: saved);
        Assert.False(again.App.Splits.IsSplit);
        again.Network.IsShown = true;
        var b = again.Network.Open("#b", ConversationKind.Channel);
        again.App.Current = again.Network.Open("#a", ConversationKind.Channel);
        Assert.Equal("*#a/#b", Shown(again));

        // Those still to come aren't forgotten when it ends now.
        Assert.Equal(["#c", "#a", "#b"], again.App.Splits.Save().Places.Select(p => p.Name));
        again.Network.Open("#c", ConversationKind.Channel);
        Assert.Equal("#c/*#a/#b", Shown(again));
        Assert.Equal(50, again.App.Splits.PercentOf(again.App.Splits.Here));

        // Once the user arranges them, nothing comes back by itself.
        Assert.True(again.App.Splits.Close(b));
        await again.Network.CloseAsync(again.Conversation("#c"));
        again.Network.Open("#c", ConversationKind.Channel);
        Assert.Equal("*#a", Shown(again));
        Assert.Empty(again.App.Splits.Save().Places);
    });

    [Fact]
    public void Layouts_keep_splits() => OneThread.Run(async () =>
    {
        await using var t = App("#a", "#b", "#c");
        t.App.Layouts.Save("one");
        Assert.True(await Type(t, "/buffer beside #a"));
        t.App.Layouts.Save("two");
        Assert.True(await Type(t, "/buffer close_split"));
        t.App.Current = t.Conversation("#b");
        Assert.True(await Type(t, "/layout load two"));
        Assert.Equal("#c|*#a", Shown(t));
        Assert.Equal("#a", t.App.Current!.Name);
        Assert.True(await Type(t, "/layout load one"));
        Assert.Equal("*#a", Shown(t));
    });

    [Fact]
    public void Broken_settings_give_no_splits() =>
        Assert.Empty(SavedSplits.Checked(new() { Places = [new() { Share = double.NaN }, new() { Share = -1 }, null!] }).Places);
}
