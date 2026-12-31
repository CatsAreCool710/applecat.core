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
using Microsoft.Extensions.Time.Testing;

namespace AppleCat.Core.Tests;

/// <summary>Buffers of the user's own that show channels and private chats.</summary>
public sealed class OwnBufferTests
{
    private readonly FakeTimeProvider _clock = new(new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));

    private void Say(TestApp t, string where, string text, string who = "ann")
    {
        _clock.Advance(TimeSpan.FromSeconds(1));
        t.Network.Handle(new MessageEvent { Sender = new IrcSource(who, "u", "host.test"), Text = text, Conversation = where, Kind = MessageKind.Message, Time = _clock.GetUtcNow() });
    }

    private TestApp Three(out Conversation cats, out Conversation dogs, out Conversation birds, Settings? settings = null)
    {
        var t = new TestApp(clock: _clock, settings: settings);
        Conversation Join(string name)
        {
            var made = t.Network.Open(name, ConversationKind.Channel);
            made.IsIn = true;
            made.SetPeople([new(new("me"), ""), new(new("ann", "u", "host.test"), "@")]);
            return made;
        }

        (cats, dogs, birds) = (Join("#cats"), Join("#dogs"), Join("#birds"));
        t.App.Current = cats;
        t.Listener.Take();
        return t;
    }

    private static Task<bool> Type(TestApp t, string text) => Commands.TypedAsync(t.App, t.App.Current!, text);

    private static string[] Chat(Conversation c) => [.. c.Lines.Where(l => l.IsChat).Select(l => $"{l.From} {l.PlainText}".Trim())];

    private static ChatNetwork Another(TestApp t, string name) =>
        t.App.AddNetwork(new NetworkConfig { Name = name, Host = "other.test", Nick = "me" });

    [Fact]
    public void Typing_says_which_channel_of_the_buffer_it_is_in() => OneThread.Run(async () =>
    {
        await using var t = Three(out var cats, out var dogs, out _);
        t.App.IsActive = true;
        Assert.Equal("ann is typing", cats.TypingNotice("ann"));
        Assert.Equal("ann is typing in #dogs", dogs.TypingNotice("ann"));
        Assert.True(await Type(t, "/buffer new pets"));
        var pets = t.App.Current!.Buffer;
        Assert.True(t.App.Hold(pets, cats));
        Assert.Equal("ann is typing", cats.TypingNotice("ann"));
        Assert.True(t.App.Hold(pets, dogs));
        Assert.Equal("ann is typing in #cats", cats.TypingNotice("ann"));

        // The same name on another network says which one is meant, whatever is chosen for networks.
        t.App.Preferences.SpokenNetwork = SpokenNetwork.Never;
        var theirs = Another(t, "Other").Open("#cats", ConversationKind.Channel);
        Assert.Equal("ann is typing in #cats on Other", theirs.TypingNotice("ann"));
        Assert.Equal($"ann is typing in #cats on {t.Network.SpokenName}", cats.TypingNotice("ann"));
        Assert.Equal("ann is typing in #dogs", dogs.TypingNotice("ann"));
    });

    [Theory]
    [InlineData("#cats")]
    [InlineData("ann")]
    public void Two_parts_named_alike_say_the_network(string name) => OneThread.Run(async () =>
    {
        await using var t = Three(out var cats, out _, out _);
        var other = Another(t, "Other");
        var first = name == "#cats" ? cats : t.Network.OpenChat(name);
        var second = other.Open(name, first.Kind);
        var pets = t.App.AddWindow("pets", Levels.None)!;
        Assert.True(t.App.Hold(pets, first));
        Assert.True(t.App.Hold(pets, second));
        t.App.Current = first;
        t.Listener.Take();
        Assert.True(await Type(t, "/buffer next_channel"));
        Assert.Equal($"! To {name} on Other", Assert.Single(t.Listener.Take()));
        Assert.Equal($"pets: {name} on Net and {name} on Other", pets.Spoken);
        Assert.True(await Type(t, "/buffer list"));
        Assert.Contains(second.Lines, l => l.Text.Contains(pets.Spoken, StringComparison.Ordinal));
        Assert.True(await Type(t, $"/buffer talk {name}"));
        Assert.Same(first, t.App.Current);
        Assert.True(await Type(t, $"/buffer talk {name}"));
        Assert.Same(second, t.App.Current);
        Assert.True(await Type(t, $"/buffer talk {name} on Net"));
        Assert.Same(first, t.App.Current);
        Assert.True(await Type(t, $"/buffer remove {name} on Other"));
        Assert.Contains(t.Listener.Take(), s => s.Contains($"{name} on Other has its own place", StringComparison.Ordinal));
        Assert.Same(first, Assert.Single(pets.Parts));
    });

    [Fact]
    public void Lines_of_two_channels_named_alike_say_the_network() => OneThread.Run(async () =>
    {
        await using var t = Three(out var cats, out _, out _);
        var other = Another(t, "Other");
        var theirs = other.Open("#cats", ConversationKind.Channel);
        Say(t, "#cats", "one");
        other.Handle(new MessageEvent { Sender = new IrcSource("bob", "u", "host.test"), Text = "two", Conversation = "#cats", Kind = MessageKind.Message, Time = _clock.GetUtcNow() });
        var lines = new[] { cats.Lines[^1], theirs.Lines[^1] };
        Assert.All(lines, l => Assert.DoesNotContain("#cats", l.ToString(), StringComparison.Ordinal));

        var pets = t.App.AddWindow("pets", Levels.None)!;
        Assert.True(t.App.Hold(pets, cats));
        Assert.Contains("ann on #cats: one", lines[0].ToString(), StringComparison.Ordinal);
        Assert.True(t.App.Hold(pets, theirs));
        Assert.Contains("ann on #cats on Net: one", lines[0].ToString(), StringComparison.Ordinal);
        Assert.Contains("bob on #cats on Other: two", lines[1].ToString(), StringComparison.Ordinal);

        // They say the new name of a network too.
        var changed = other.Config.Copy();
        changed.Name = "Third";
        NetworkEdits.Change(other, changed, new Dictionary<string, string>());
        Assert.Equal("Third", other.Title);
        Assert.Contains("bob on #cats on Third: two", lines[1].ToString(), StringComparison.Ordinal);
        Assert.Equal("#cats on Third", theirs.TalkName);
    });

    [Fact]
    public void A_line_in_a_shared_buffer_names_the_network_once() => OneThread.Run(async () =>
    {
        await using var t = Three(out var cats, out _, out _);
        var other = Another(t, "Other");
        var theirs = other.Open("#cats", ConversationKind.Channel);
        var pets = t.App.AddWindow("pets", Levels.None)!;
        Assert.True(t.App.Hold(pets, cats));
        Assert.True(t.App.Hold(pets, theirs));
        t.App.Preferences.SpokenNetwork = SpokenNetwork.Always;
        t.App.Current = theirs;
        t.Listener.Take();
        Say(t, "#cats", "hello there", "bob");
        Assert.Equal("bob on #cats on Net: hello there", Assert.Single(t.Listener.Take()));
    });

    [Fact]
    public void Adding_a_part_starts_on_the_previous_network_then_finds_the_other_one() => OneThread.Run(async () =>
    {
        await using var t = Three(out var cats, out _, out _);
        var other = Another(t, "Other");
        var theirs = other.Open("#cats", ConversationKind.Channel);
        t.App.Current = other.Open("#dogs", ConversationKind.Channel);
        Assert.True(await Type(t, "/buffer new pets"));
        Assert.True(await Type(t, "/buffer add #cats"));
        Assert.Same(theirs, t.App.Current);
        Assert.True(await Type(t, "/buffer add #cats"));
        Assert.Equal([theirs, cats], t.App.Current!.Buffer.Parts);
        Assert.Contains(t.Listener.Take(), s => s.Contains("pets has #cats on Other and #cats on Net", StringComparison.Ordinal));
    });

    [Fact]
    public void The_user_can_name_the_network_when_several_fit() => OneThread.Run(async () =>
    {
        await using var t = Three(out _, out _, out var birds);
        var other = Another(t, "Other");
        var theirs = other.Open("#cats", ConversationKind.Channel);
        t.App.Current = Another(t, "Third").Server;
        Assert.True(await Type(t, "/buffer new pets"));
        Assert.False(await Type(t, "/buffer add #birds #cats"));
        Assert.Empty(t.App.Current!.Parts);
        Assert.Contains(t.Listener.Take(), s => s.Contains("/buffer add -network", StringComparison.Ordinal));
        Assert.False(await Type(t, "/buffer add -network None #cats"));
        Assert.True(await Type(t, "/buffer add -network Other #cats"));
        Assert.Same(theirs, t.App.Current);
        Assert.Contains(t.Listener.Take(), s => s.Contains("pets has #cats on Other", StringComparison.Ordinal));
        Assert.True(await Type(t, "/buffer add #birds"));
        Assert.True(await Type(t, "/buffer next_channel"));
        Assert.Same(birds, t.App.Current);
        Assert.Contains("! To #birds", t.Listener.Take());
    });

    [Fact]
    public void Completion_offers_a_network_and_the_parts_by_their_full_names() => OneThread.Run(async () =>
    {
        await using var t = Three(out var cats, out _, out _);
        var other = Another(t, "Other");
        var theirs = other.Open("#cats", ConversationKind.Channel);
        var pets = t.App.AddWindow("pets", Levels.None)!;
        Assert.True(t.App.Hold(pets, cats));
        Assert.Contains("-network", CommandCompletion.After(cats, ["buffer", "add"], "-") ?? []);
        Assert.Contains("Other", CommandCompletion.After(cats, ["buffer", "add", "-network"], "") ?? []);
        Assert.Contains("#cats", CommandCompletion.After(cats, ["buffer", "add", "-network", "Other"], "") ?? []);
        Assert.True(t.App.Hold(pets, theirs));
        Assert.Contains("#cats on Other", CommandCompletion.After(cats, ["buffer", "talk"], "") ?? []);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_channel_can_move_both_ways_between_buffers(bool command) => OneThread.Run(async () =>
    {
        await using var t = Three(out var cats, out _, out _);
        Say(t, "#cats", "hello");
        var one = t.App.AddWindow("one", Levels.None)!;
        var two = t.App.AddWindow("two", Levels.None)!;
        foreach (var window in new[] { one, two, one })
        {
            t.App.Current = window;
            if (command)
            {
                t.Listener.Take();
                Assert.True(await Type(t, "/buffer add #cats"));
                Assert.Contains(t.Listener.Take(), s => s.Contains($"{window.Name} has #cats", StringComparison.Ordinal));
            }
            else
            {
                Assert.True(t.App.Hold(window, cats));
            }

            Assert.Same(window, cats.Buffer);
            Assert.Same(cats, Assert.Single(window.Parts));
            Assert.Equal(["#cats hello"], Chat(window));
            Assert.Empty(window == one ? two.Parts : one.Parts);
        }
    });

    [Fact]
    public void The_name_on_either_network_can_make_two_parts_ambiguous() => OneThread.Run(async () =>
    {
        await using var t = Three(out _, out _, out _);
        var other = t.App.AddNetwork(new NetworkConfig { Name = "Second Net", Host = "next.test", Nick = "me", CaseMapping = "ascii" });
        var first = t.Network.Open("#pets[1]", ConversationKind.Channel);
        var second = other.Open("#pets{1}", ConversationKind.Channel);
        Assert.True(await Type(t, "/buffer new Pets #pets[1]"));
        var words = CommandCall.Words("buffer add -network \"Second Net\"");
        Assert.Contains("#pets{1}", CommandCompletion.After(first, words, "#") ?? []);
        Assert.True(await Type(t, "/buffer add -network \"Second Net\" #pets{1}"));
        Assert.Equal("Pets: #pets[1] on Net and #pets{1} on Second Net", first.Buffer.Spoken);
        Assert.True(await Type(t, "/buffer talk #pets{1} on Second Net"));
        Assert.Same(second, t.App.Current);
    });

    [Fact]
    public void Several_channels_are_in_one_buffer_by_time_and_each_line_says_its_own() => OneThread.Run(async () =>
    {
        await using var t = Three(out var cats, out var dogs, out var birds);
        Say(t, "#cats", "one");
        Say(t, "#dogs", "two");
        Say(t, "#cats", "three");
        Assert.True(await Type(t, "/buffer new pets #cats #dogs"));
        var pets = Assert.Single(t.App.Windows);
        Assert.Equal((cats, pets), (t.App.Current, t.App.Current!.Buffer));
        Assert.Equal(["#cats one", "#dogs two", "#cats three"], Chat(pets));
        Assert.Equal([t.Network.Server, birds, pets], t.App.Conversations);
        Assert.Equal([t.Network.Server, birds, pets, cats, dogs], t.App.AllConversations);
        Assert.Equal("pets: #cats and #dogs", pets.Spoken);

        // Both are in front of the user, so both are heard, with where they are from, and nothing is unread.
        t.Listener.Take();
        Say(t, "#dogs", "four");
        Assert.Contains(t.Listener.Take(), s => s.Contains("#dogs", StringComparison.Ordinal) && s.Contains("four", StringComparison.Ordinal));
        Assert.Equal((0, 0), (pets.Unread, dogs.Unread));
        Assert.Equal("#dogs four", Chat(pets)[^1]);

        // What is cleared there is gone from the channels too.
        Assert.True(await Type(t, "/clear"));
        Assert.Empty(pets.Lines);
        Assert.Empty(dogs.Lines);
    });

    [Fact]
    public void Lines_from_before_say_their_channel_as_long_as_they_are_in_a_shared_buffer() => OneThread.Run(async () =>
    {
        await using var t = Three(out var cats, out var dogs, out var birds);
        Say(t, "#cats", "one");
        Say(t, "#dogs", "two");
        Say(t, "#birds", "three");

        // They were read before the buffer was made, as those on the screen are.
        var lines = new[] { cats, dogs, birds }.Select(c => c.Lines[^1]).ToArray();
        Assert.All(lines, l => Assert.DoesNotContain("#", l.ToString(), StringComparison.Ordinal));
        var renewed = 0;
        lines[0].PropertyChanged += (_, _) => renewed++;

        Assert.True(await Type(t, "/buffer new pets #cats #dogs"));
        Assert.Contains("ann on #cats: one", lines[0].ToString(), StringComparison.Ordinal);
        Assert.Contains("ann on #dogs: two", lines[1].ToString(), StringComparison.Ordinal);
        Assert.True(renewed > 0);
        Assert.True(await Type(t, "/buffer add #birds"));
        Assert.Contains("ann on #birds: three", lines[2].ToString(), StringComparison.Ordinal);

        // Back in its own place it is clear again without.
        Assert.True(await Type(t, "/buffer remove #birds"));
        Assert.DoesNotContain("#birds", lines[2].ToString(), StringComparison.Ordinal);
        Assert.True(await Type(t, "/buffer close"));
        Assert.All(lines, l => Assert.DoesNotContain("#", l.ToString(), StringComparison.Ordinal));
    });

    [Fact]
    public void Lines_know_what_is_above_them_there_and_commands_find_the_channels() => OneThread.Run(async () =>
    {
        await using var t = Three(out var cats, out var dogs, out var birds);
        Say(t, "#cats", "one");
        Say(t, "#cats", "two");
        Assert.True(cats.Lines[^1].IsContinued);
        Assert.True(await Type(t, "/buffer new pets #cats #dogs"));
        Say(t, "#dogs", "three");
        Say(t, "#cats", "four");
        Say(t, "#cats", "five");
        var pets = t.App.Windows[0];
        Assert.Equal([false, true, false, false, true], pets.Lines.Where(l => l.IsChat).Select(l => l.IsContinued));

        // News about the whole network goes to the server buffer once.
        t.Network.Tell(null, LineKind.Info, Levels.Crap, "news");
        Assert.DoesNotContain(pets.Lines, l => l.Text == "news");
        Assert.Single(t.Network.Server.Lines, l => l.Text == "news");

        // Each channel is still found by its name.
        t.App.Current = birds;
        Say(t, "#dogs", "six");
        Assert.Contains("#dogs: 1 message", Assert.Single(Missed.List(t.App)), StringComparison.Ordinal);
        Assert.False(await Type(t, "/buffer remove"));
        Assert.Equal("3", Variables.Fill("$channels", t.Network, birds));

        // Let go, nothing of the other one is above its lines.
        t.App.Release(cats);
        // The answer to the command is above the third.
        Assert.Equal([false, true, false, true], cats.Lines.Where(l => l.IsChat).Select(l => l.IsContinued));
        Assert.Equal(["#dogs three", "#dogs six"], Chat(pets));
    });

    [Fact]
    public void The_user_types_to_one_of_them_and_switches() => OneThread.Run(async () =>
    {
        await using var t = Three(out var cats, out var dogs, out var birds);
        Assert.True(await Type(t, "/buffer new pets #cats #dogs"));
        Assert.True(await Type(t, "/buffer next_channel"));
        Assert.Same(dogs, t.App.Current);
        Assert.Contains(t.Listener.Take(), s => s.Contains("To #dogs", StringComparison.Ordinal));
        Assert.True(await Type(t, "/buffer next_channel"));
        Assert.Same(cats, t.App.Current);
        Assert.True(await Type(t, "/buffer talk dog"));
        Assert.Same(dogs, t.App.Current);
        Assert.False(await Type(t, "/buffer talk #birds"));

        // It is remembered while another buffer is open, whichever way the user comes back.
        t.App.Current = birds;
        Assert.Same(dogs, t.App.Previous);
        t.App.Current = t.App.Windows[0];
        Assert.Same(dogs, t.App.Current);
        Assert.True(await Type(t, "/goto cats"));
        Assert.Same(cats, t.App.Current);
        Assert.Same(birds, t.App.Neighbor(-1));
        Assert.Same(t.App.Windows[0], t.App.Splits.Here.Shown);
    });

    [Fact]
    public void What_is_unread_in_them_counts_for_the_buffer() => OneThread.Run(async () =>
    {
        await using var t = Three(out var cats, out var dogs, out var birds);
        Assert.True(await Type(t, "/buffer new pets #cats #dogs"));
        var pets = t.App.Windows[0];
        t.App.Current = birds;
        Say(t, "#cats", "one");
        Say(t, "#dogs", "me: two");
        Say(t, "#cats", "three");
        Assert.Equal((3, 1), (pets.Unread, pets.Mentions));
        Assert.Same(pets, t.App.NextWithActivity());
        t.App.Current = pets;
        Assert.Equal((0, 0, 0, 0), (pets.Unread, pets.Mentions, cats.Unread, dogs.Unread));
        Assert.Equal("one", pets.FirstUnread!.PlainText);
        Assert.Single(pets.Lines, l => l.Kind == LineKind.NewMessages);

        // Going to the other one there isn't leaving.
        Assert.True(await Type(t, "/buffer next_channel"));
        Assert.NotNull(pets.FirstUnread);
        t.App.Current = birds;
        Assert.Null(pets.FirstUnread);
    });

    [Fact]
    public void They_get_their_own_place_again() => OneThread.Run(async () =>
    {
        await using var t = Three(out var cats, out var dogs, out _);
        Say(t, "#dogs", "one");
        Assert.True(await Type(t, "/buffer new pets"));
        Assert.Equal(["pets"], t.App.Windows.Select(w => w.Name));
        Assert.Same(t.App.Windows[0], t.App.Current);
        Assert.False(await Type(t, "/buffer add #fish"));
        Assert.True(await Type(t, "/buffer add #cats #dogs"));
        Assert.True(t.App.Current!.IsPart);
        Assert.False(await Type(t, "/buffer add #dogs"));
        Assert.True(await Type(t, "/buffer remove #dogs"));
        Assert.True(dogs is { IsPart: false, IsListed: true });
        Assert.Equal(["one"], Chat(dogs));
        Assert.Empty(Chat(t.App.Windows[0]));

        // Closing the buffer leaves no channel.
        Assert.True(await Type(t, "/wc"));
        Assert.Empty(t.App.Windows);
        Assert.True(cats is { IsPart: false, IsListed: true, IsIn: true });
        Assert.Same(cats, t.App.Current);

        // It can have the other one in its own buffer too, but a Status window can't.
        Assert.True(await Type(t, "/buffer add #dogs"));
        Assert.Same(cats.Buffer, dogs.Buffer);
        t.App.Current = t.Network.Server;
        t.Listener.Take();
        Assert.False(await Type(t, "/buffer add #dogs"));
        Assert.Contains(t.Listener.Take(), s => s.Contains("The Status window can't have channels", StringComparison.Ordinal));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Closing_one_shows_the_channel_that_the_user_was_at(bool isSplit) => OneThread.Run(async () =>
    {
        await using var t = Three(out var cats, out _, out var birds);
        Assert.True(await Type(t, "/buffer new pets #cats #dogs"));
        if (isSplit)
        {
            Assert.Null(t.App.Splits.Open(birds, isBelow: false));
        }

        t.App.Current = cats;
        Assert.Same(t.App.Windows[0], t.App.Splits.Here.Shown);
        var told = 0;
        t.App.PropertyChanged += (_, e) => told += e.PropertyName == nameof(ChatApp.Current) ? 1 : 0;
        Assert.True(await Type(t, "/wc"));
        Assert.Empty(t.App.Windows);
        Assert.Same(cats, t.App.Current);
        Assert.Same(cats, t.App.Splits.Here.Shown);
        Assert.True(told > 0);
        Assert.Equal(isSplit ? 2 : 1, t.App.Splits.All.Count);
        Assert.All(t.App.Splits.All, s => Assert.Contains(s.Shown!, t.App.Conversations));
    });

    [Fact]
    public void One_that_is_closed_comes_back_there_and_a_chat_can_be_there_too() => OneThread.Run(async () =>
    {
        await using var t = Three(out var cats, out var dogs, out _);
        var ann = t.Network.Open("ann", ConversationKind.Chat);
        Assert.True(await Type(t, "/buffer new pets #cats ann"));
        var pets = t.App.Windows[0];
        await t.Network.CloseAsync(cats);
        Assert.Equal([ann], pets.Parts);
        Assert.Same(ann, t.App.Current);
        cats = t.Network.Open("#cats", ConversationKind.Channel);
        Assert.Equal([cats, ann], pets.Parts);
        Assert.False(cats.IsListed);

        // With nothing left it is still there, and it is what is open.
        await t.Network.CloseAsync(cats);
        await t.Network.CloseAsync(ann);
        Assert.Same(pets, t.App.Current);
        Assert.False(await Type(t, "hello"));
        Assert.True(await Type(t, "/buffer add #dogs"));
        Assert.Same(dogs, t.App.Current);
    });

    [Fact]
    public void They_are_there_again_after_a_restart() => OneThread.Run(async () =>
    {
        var settings = new Settings
        {
            Networks = [new NetworkConfig { Name = "Net", Host = "irc.test", Nick = "me", Conversations = [new() { Name = "ann", IsOpenChat = true }, new() { Name = "bob", IsOpenChat = true }] }],
        };
        settings.Windows.Add(new WindowConfig { Name = "friends", Places = [new() { Network = settings.Networks[0].Id, Name = "Bob" }, new() { Network = settings.Networks[0].Id, Name = "ann" }] });
        await using var t = new TestApp(settings: settings);
        Assert.Equal(["bob", "ann"], t.App.Windows[0].Parts.Select(p => p.Name));
        Assert.Equal([t.Network.Server, t.App.Windows[0]], t.App.Conversations);
        t.App.Current = t.App.Windows[0];
        Assert.Equal("bob", t.App.Current!.Name);

        // A new nick of theirs is known the next time too.
        t.Network.Handle(new NickChangedEvent("bob", "rob", [], false));
        Assert.Equal("rob", t.App.Current.Name);
        Assert.Contains(settings.Windows[0].Places, p => p.Name == "rob");
        Assert.Equal(2, t.App.Windows[0].Parts.Count);
    });
}
