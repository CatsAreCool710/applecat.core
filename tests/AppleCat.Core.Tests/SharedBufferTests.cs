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

/// <summary>Channels that take others into their buffer, buffers that can't be closed, and closing several.</summary>
public sealed class SharedBufferTests
{
    private static Task<bool> Type(TestApp t, string text) => Commands.TypedAsync(t.App, t.App.Current!, text);

    private static Conversation Join(ChatNetwork network, string name)
    {
        var made = network.Open(name, ConversationKind.Channel);
        made.IsIn = true;
        return made;
    }

    private static void Say(TestApp t, string where, string text) => t.Network.Handle(new MessageEvent
    {
        Sender = new IrcSource("ann", "u", "host.test"),
        Text = text,
        Conversation = where,
        Kind = MessageKind.Message,
        Time = t.App.Clock.GetUtcNow(),
    });

    private static TestApp Three(out Conversation birds, out Conversation cats, out Conversation dogs)
    {
        var t = new TestApp();
        (birds, cats, dogs) = (Join(t.Network, "#birds"), Join(t.Network, "#cats"), Join(t.Network, "#dogs"));
        t.App.Current = cats;
        t.Listener.Take();
        return t;
    }

    [Fact]
    public void A_channel_takes_another_and_has_its_own_place_again_when_that_goes() => OneThread.Run(async () =>
    {
        await using var t = Three(out var birds, out var cats, out var dogs);
        Assert.Equal([t.Network.Server, birds, cats, dogs], t.App.Numbered);
        Assert.True(await Type(t, "/buffer add #dogs"));
        var both = cats.Buffer;
        Assert.Same(both, dogs.Buffer);
        Assert.Same(cats, t.App.Current);
        Assert.Equal("#cats and #dogs", both.Name);
        Assert.Equal("#cats and #dogs", both.Spoken);
        Assert.Contains(cats.Lines, l => l.PlainText == "#cats and #dogs are in one buffer");

        // It is where #cats was.
        Assert.Equal([t.Network.Server, birds, both], t.App.Numbered);
        Say(t, "#dogs", "Woof");
        Assert.Equal("#dogs", both.Lines[^1].From);

        Assert.True(await Type(t, "/buffer add #birds"));
        Assert.Equal("#cats, #dogs and #birds", both.Name);
        Assert.True(await Type(t, "/buffer remove #birds"));
        Assert.True(await Type(t, "/buffer remove #dogs"));
        Assert.Empty(t.App.Windows);
        Assert.Empty(t.App.Settings.Windows);
        Assert.Same(cats, t.App.Current);
        Assert.False(cats.IsPart);
        Assert.Contains(cats, t.App.Conversations);
        Assert.Contains(dogs, t.App.Conversations);
        Assert.Equal(0, cats.Number);
    });

    [Fact]
    public void Closing_all_but_one_leaves_that_one_and_a_name_makes_it_the_users() => OneThread.Run(async () =>
    {
        await using var t = Three(out _, out var cats, out var dogs);
        Assert.True(t.App.Share(cats, dogs));
        await t.Network.CloseAsync(cats);
        Assert.Same(dogs, t.App.Current);
        Assert.False(dogs.IsPart);
        Assert.Empty(t.App.Windows);

        cats = Join(t.Network, "#cats");
        Assert.True(t.App.Share(dogs, cats));
        Assert.True(await Type(t, "/buffer name pets"));
        await t.Network.CloseAsync(cats);
        Assert.Equal("pets", Assert.Single(t.App.Windows).Name);
    });

    [Fact]
    public void It_is_the_same_after_a_restart() => OneThread.Run(async () =>
    {
        await using var t = Three(out _, out var cats, out var dogs);
        Assert.True(t.App.Share(cats, dogs));
        var config = Assert.Single(t.App.Settings.Windows);
        Assert.True(config.IsFromTalk);
        var settings = new Settings { Networks = { new NetworkConfig { Id = t.Network.Config.Id, Name = "Net", Host = "irc.test", Nick = "me" } }, Windows = { config } };
        await using var again = new TestApp(settings: settings);
        var network = again.App.Networks[0];
        Assert.Equal([network.Server], again.App.Conversations);
        var (first, second) = (Join(network, "#cats"), Join(network, "#dogs"));
        Assert.Same(first.Buffer, second.Buffer);
        Assert.Equal([network.Server, first.Buffer], again.App.Conversations);
        Assert.Equal("#cats and #dogs", first.Buffer.Name);
    });

    [Fact]
    public void Each_kind_of_buffer_can_have_its_own_sound_when_the_user_goes_there() => OneThread.Run(async () =>
    {
        await using var t = Three(out var birds, out var cats, out var dogs);
        t.App.Preferences.LimitsSounds = false;
        t.App.IsActive = true;
        Assert.True(t.App.Share(cats, dogs));
        Assert.True(await Type(t, "/buffer new mentions"));
        var own = t.App.Current!;
        Assert.Equal(ConversationKind.Window, own.Kind);

        async Task<SoundEvent[]> Goes(params Conversation[] places)
        {
            // The same one is only heard four times a second, by the real clock.
            t.Sounds.Clear();
            foreach (var place in places)
            {
                await Task.Delay(260);
                t.App.Current = place;
            }

            return [.. t.Sounds];
        }

        // All are off at first. A buffer that was only just made is heard as that.
        await Goes(cats, own, birds);
        Assert.Empty(await Goes(cats, dogs, t.Network.Server, own, birds));
        foreach (var sound in new[] { SoundEvent.SwitchedShared, SoundEvent.SwitchedItem, SoundEvent.SwitchedStatus, SoundEvent.SwitchedWindow })
        {
            t.App.Preferences.SoundSwitches[sound] = true;
        }

        Assert.Equal([SoundEvent.SwitchedShared, SoundEvent.SwitchedItem, SoundEvent.SwitchedStatus, SoundEvent.SwitchedWindow], await Goes(cats, dogs, t.Network.Server, own, birds));

        // Without its own, it has the one for any buffer, but nothing goes elsewhere in the same buffer.
        t.App.Preferences.SoundSwitches.Clear();
        t.App.Preferences.SoundSwitches[SoundEvent.Switched] = true;
        Assert.Equal(Enumerable.Repeat(SoundEvent.Switched, 4), await Goes(cats, dogs, t.Network.Server, own, birds));

        // A single channel in a buffer of the user's is a channel, and closing one of two isn't going anywhere.
        t.App.Preferences.SoundSwitches[SoundEvent.SwitchedItem] = true;
        await Goes(cats, dogs);
        t.Sounds.Clear();
        Assert.True(await Type(t, "/buffer name pets"));
        await t.Network.CloseAsync(dogs);
        Assert.Same(cats, t.App.Current);
        Assert.DoesNotContain(SoundEvent.SwitchedItem, t.Sounds);
        t.App.Preferences.SoundSwitches[SoundEvent.SwitchedChannel] = true;
        Assert.Equal([SoundEvent.Switched, SoundEvent.SwitchedChannel], await Goes(own, cats));

        // An encrypted private chat, which is heard as a private chat without its own.
        Assert.True(await Type(t, "/query ann"));
        var ann = t.App.Current!;
        Assert.True(await Type(t, "/setkey cbc:correct-horse"));
        t.App.Preferences.SoundSwitches[SoundEvent.SwitchedPrivate] = true;
        await Goes(own);
        Assert.Equal([SoundEvent.SwitchedPrivate], await Goes(ann));
        t.App.Preferences.SoundSwitches[SoundEvent.SwitchedEncrypted] = true;
        Assert.Equal([SoundEvent.Switched, SoundEvent.SwitchedEncrypted], await Goes(own, ann));

        // From one split to another. What comes into the same split is heard by its kind.
        Assert.Null(t.App.Splits.Open(cats, isBelow: false));
        Assert.Equal([SoundEvent.SwitchedEncrypted, SoundEvent.SwitchedChannel], await Goes(ann, cats));
        t.App.Preferences.SoundSwitches[SoundEvent.SwitchedSplit] = true;
        Assert.Equal([SoundEvent.SwitchedSplit, SoundEvent.SwitchedSplit, SoundEvent.Switched], await Goes(ann, cats, own));
    });

    [Fact]
    public void Items_are_moved_to_a_number_or_name_and_brought_here() => OneThread.Run(async () =>
    {
        await using var t = Three(out var birds, out var cats, out var dogs);
        Assert.True(await Type(t, "/buffer item move 2"));
        Assert.Same(birds.Buffer, cats.Buffer);
        Assert.Same(cats, t.App.Current);
        Assert.True(await Type(t, "/buffer item next"));
        Assert.Same(birds, t.App.Current);
        Assert.True(await Type(t, "/buffer item goto 2"));
        Assert.Same(cats, t.App.Current);
        Assert.True(await Type(t, "/buffer item goto #birds"));
        Assert.Same(birds, t.App.Current);
        Assert.True(await Type(t, "/buffer item move #dogs"));
        Assert.Same(birds.Buffer, dogs.Buffer);
        var pets = t.App.AddWindow("pets", Levels.None)!;
        Assert.True(await Type(t, "/buffer item move pets"));
        Assert.Same(pets, birds.Buffer);
        Assert.NotSame(pets, dogs.Buffer);
        Assert.False(await Type(t, "/buffer item move 1"));
        Assert.False(await Type(t, "/buffer item move 40"));
        Assert.False(await Type(t, "/buffer item"));
    });

    [Fact]
    public void Join_and_query_open_in_this_buffer_when_asked() => OneThread.Run(async () =>
    {
        await using var t = Three(out _, out var cats, out var dogs);
        Assert.True(await Type(t, "/query -window ann"));
        var ann = t.Network.Find("ann")!;
        Assert.Same(ann, t.App.Current);
        Assert.Same(cats.Buffer, ann.Buffer);
        Assert.True(await Type(t, "/join -window #dogs"));
        Assert.Same(cats.Buffer, dogs.Buffer);
        t.App.Current = t.Network.Server;
        Assert.False(await Type(t, "/query -window bob"));
        Assert.Null(t.Network.Find("bob"));
    });

    [Fact]
    public void Protected_ones_stay_until_that_is_off() => OneThread.Run(async () =>
    {
        await using var t = Three(out var birds, out var cats, out var dogs);
        Assert.True(await Type(t, "/buffer protect on"));
        Assert.False(await Type(t, "/buffer close"));
        Assert.False(await Type(t, "/close"));
        await t.Network.CloseByHandAsync(cats);
        Assert.Contains(cats, t.App.Conversations);
        Assert.Contains(cats.Lines, l => l.PlainText.StartsWith("#cats is protected", StringComparison.Ordinal));

        Assert.True(await Type(t, "/buffer close 2 9"));
        Assert.Equal([t.Network.Server, cats], t.App.Conversations);
        Assert.Contains(cats.Lines, l => l.PlainText == "Closed #birds and #dogs. #cats stays open");
        Assert.True(await Type(t, "/buffer protect off"));
        Assert.True(await Type(t, "/buffer close"));
        Assert.DoesNotContain(cats, t.App.Conversations);
        Assert.False(await Type(t, "/buffer close 7"));
        Assert.NotSame(birds, dogs);
    });

    [Fact]
    public void The_one_typed_to_can_go_without_its_name() => OneThread.Run(async () =>
    {
        await using var t = Three(out _, out var cats, out var dogs);
        Assert.True(t.App.Share(cats, dogs));
        Assert.True(await Type(t, "/set print_active_channel off"));
        Say(t, "#cats", "Meow");
        Assert.Equal("", cats.Buffer.Lines[^1].From);
        Say(t, "#dogs", "Woof");
        Assert.Equal("#dogs", cats.Buffer.Lines[^1].From);
        Assert.True(await Type(t, "/set print_active_channel on"));
        Say(t, "#cats", "Purr");
        Assert.Equal("#cats", cats.Buffer.Lines[^1].From);
    });

    [Fact]
    public void Going_to_the_next_one_can_stay_on_the_network() => OneThread.Run(async () =>
    {
        await using var t = Three(out _, out var cats, out var dogs);
        var other = t.App.AddNetwork(new NetworkConfig { Name = "Other", Host = "other.test", Nick = "me" });
        other.IsShown = true;
        var theirs = Join(other, "#cats");
        Assert.True(t.App.Share(cats, theirs));
        Assert.True(t.App.Share(cats, dogs));
        Assert.Equal("#cats on Net, #cats on Other and #dogs", cats.Buffer.Name);
        Assert.Same(theirs, t.App.NeighborPart(1));
        Assert.True(await Type(t, "/buffer server -sticky"));
        Assert.Same(dogs, t.App.NeighborPart(1));
        Assert.True(await Type(t, "/buffer server -unsticky"));
        Assert.Same(theirs, t.App.NeighborPart(1));
    });

    [Fact]
    public void It_takes_the_split_of_the_one_that_was_there() => OneThread.Run(async () =>
    {
        await using var t = Three(out var birds, out var cats, out var dogs);
        Assert.True(await Type(t, "/buffer beside #birds"));
        t.App.Current = cats;
        Assert.True(t.App.Splits.IsSplit);
        Assert.True(t.App.Share(cats, dogs));
        Assert.True(t.App.Splits.IsSplit);
        Assert.NotNull(t.App.Splits.Of(cats));
        Assert.NotNull(t.App.Splits.Of(birds));
        Assert.True(t.App.Release(dogs));
        Assert.True(t.App.Splits.IsSplit);
        Assert.Same(cats, t.App.Splits.Of(cats)!.Shown);
    });

    [Fact]
    public void Whoever_shows_the_open_channel_hears_that_its_buffer_is_another() => OneThread.Run(async () =>
    {
        await using var t = Three(out var birds, out var cats, out var dogs);
        List<(string Name, Conversation Buffer, Conversation? Shown)> told = [];
        t.App.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ChatApp.Current))
            {
                told.Add((t.App.Current!.Name, t.App.Current.Buffer, t.App.Splits.Here.Shown));
            }
        };

        // Made around the open one, which stays the one to type to.
        Assert.True(await Type(t, "/buffer add #dogs"));
        Assert.Equal(("#cats", cats.Buffer, cats.Buffer), Assert.Single(told));
        Assert.NotSame(cats, cats.Buffer);
        told.Clear();

        // The other one leaves, so the open one is by itself again.
        Assert.True(await Type(t, "/buffer remove #dogs"));
        Assert.Equal(("#cats", cats, cats), Assert.Single(told));

        // The open one leaves. Only what the user is at then is told, and once.
        Assert.True(await Type(t, "/buffer add #dogs"));
        told.Clear();
        Assert.True(await Type(t, "/buffer remove"));
        Assert.Equal(("#dogs", dogs, dogs), Assert.Single(told));
        Assert.Empty(t.App.Windows);

        // The same where more than one stays.
        Assert.True(await Type(t, "/buffer add #cats"));
        Assert.True(await Type(t, "/buffer add #birds"));
        var buffer = dogs.Buffer;
        told.Clear();
        Assert.True(await Type(t, "/buffer remove"));
        var (name, where, shown) = Assert.Single(told);
        Assert.NotEqual("#dogs", name);
        Assert.Same(buffer, where);
        Assert.Same(buffer, shown);
        Assert.Same(birds.Buffer, cats.Buffer);
        Assert.Same(dogs, dogs.Buffer);
    });
}
