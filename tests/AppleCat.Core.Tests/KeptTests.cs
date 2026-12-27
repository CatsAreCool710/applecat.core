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

/// <summary>What the user keeps for later: bookmarks, layouts, sounds of people, and what came while they were gone.</summary>
public sealed class KeptTests
{
    private static MessageEvent Said(string nick, string where, string text) => new()
    {
        Sender = new(nick, "u", "h"),
        Conversation = where,
        Text = text,
        Kind = MessageKind.Message,
        Time = DateTimeOffset.UtcNow,
    };

    private static Task<bool> Type(TestApp t, string text) => Commands.TypedAsync(t.App, t.App.Current!, text);

    private static TestApp App(out Conversation cats, TimeProvider? clock = null)
    {
        var t = new TestApp(clock: clock);
        cats = t.Network.Open("#cats", ConversationKind.Channel);
        t.App.Current = cats;
        return t;
    }

    [Fact]
    public void Bookmarks_are_kept_with_notes_and_found_again() => OneThread.Run(async () =>
    {
        await using var t = App(out var cats);
        t.Network.Handle(Said("ann", "#cats", "flour, eggs and milk"));
        t.Network.Handle(Said("bob", "#cats", "thanks"));
        Assert.True(await Type(t, "/bookmark 2 the recipe"));
        Assert.True(await Type(t, "/bookmark"));
        Assert.False(await Type(t, "/bookmark 90"));
        var all = await t.App.Bookmarks.ListAsync();
        Assert.Equal(2, all.Length);
        Assert.Contains("thanks", all[0].ToString(), StringComparison.Ordinal);
        Assert.Contains("the recipe", all[1].ToString(), StringComparison.Ordinal);

        Assert.True(await Type(t, "/bookmarks recipe"));
        Assert.Contains("eggs", cats.Lines[^1].Text, StringComparison.Ordinal);
        Assert.True(await Type(t, "/bookmarks note 2 for Sunday"));
        Assert.Contains("for Sunday", (await t.App.Bookmarks.ListAsync())[1].ToString(), StringComparison.Ordinal);
        Assert.True(await Type(t, "/bookmarks remove 1"));
        Assert.Single(await t.App.Bookmarks.ListAsync());
        Assert.False(await Type(t, "/bookmarks goto 7"));
    });

    [Fact]
    public void Conversations_move_to_other_numbers_and_layouts_bring_them_back() => OneThread.Run(async () =>
    {
        await using var t = App(out var cats);
        var dogs = t.Network.Open("#dogs", ConversationKind.Channel);
        var birds = t.Network.Open("#birds", ConversationKind.Channel);
        int At(Conversation c) => t.App.Numbered.ToList().IndexOf(c) + 1;
        var usual = (At(cats), At(dogs), At(birds));
        Assert.True(await Type(t, "/layout save day"));
        Assert.True(await Type(t, "/window move first"));
        Assert.Equal(1, At(cats));
        Assert.True(await Type(t, "/window move down"));
        Assert.Equal(2, At(cats));
        Assert.False(await Type(t, "/window move sideways"));
        Assert.True(await Type(t, "/layout save"));
        Assert.True(await Type(t, "/layout load DAY"));
        Assert.Equal(usual, (At(cats), At(dogs), At(birds)));
        Assert.False(await Type(t, "/layout load night"));
        Assert.True(await Type(t, "/layout remove day"));
        Assert.Empty(t.App.Layouts.Names);
        Assert.True(await Type(t, "/layout reset"));
        Assert.All(t.App.Conversations, c => Assert.Equal(0, c.Number));
    });

    [Fact]
    public void People_can_have_a_sound_of_their_own() => OneThread.Run(async () =>
    {
        await using var t = App(out _);
        var sounds = new List<SoundEvent>();
        t.App.Sounded += sounds.Add;
        Assert.True(await Type(t, "/personsound ann private"));
        Assert.False(await Type(t, "/personsound bob nothing_like_it"));
        t.Network.Handle(Said("Ann", "#cats", "hi"));
        Assert.Equal([SoundEvent.Private], sounds);
        sounds.Clear();
        t.Network.Handle(Said("bob", "#cats", "hi"));
        Assert.DoesNotContain(SoundEvent.Private, sounds);
        Assert.True(await Type(t, "/personsound ann off"));
        Assert.Empty(t.App.Preferences.PersonSounds);
    });

    [Fact]
    public void What_was_missed_is_said_when_asked_and_on_coming_back() => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var t = App(out var cats, clock);
        t.App.Preferences.CatchUpMinutes = 5;
        t.App.IsActive = false;
        t.Network.Handle(Said("ann", "#cats", "hello"));
        t.Network.Handle(Said("bob", "#cats", "me: hi"));
        t.Listener.Take();
        clock.Advance(TimeSpan.FromMinutes(6));
        t.App.IsActive = true;
        Assert.Contains(t.Listener.Take(), s => s.Contains("2 messages, 1 mention, from ann and bob", StringComparison.Ordinal));

        // Not after a moment, and only for what is new.
        t.App.IsActive = false;
        clock.Advance(TimeSpan.FromMinutes(1));
        t.App.IsActive = true;
        Assert.Empty(t.Listener.Take());
        Assert.True(await Type(t, "/missed"));
        Assert.Contains("Nothing missed", t.Listener.Take()[^1], StringComparison.Ordinal);
        Assert.Equal(0, cats.Unread);
    });

    [Fact]
    public void Do_not_disturb_turns_itself_on_each_day_once() => OneThread.Run(async () =>
    {
        var evening = new DateTimeOffset(new DateTime(2026, 12, 1, 21, 30, 0, DateTimeKind.Local));
        var clock = new FakeTimeProvider(evening.ToUniversalTime());
        clock.SetLocalTimeZone(TimeZoneInfo.Local);
        await using var t = App(out _, clock);
        Assert.False(await Type(t, "/dnd hours 25:00-07:00"));
        Assert.True(await Type(t, "/dnd hours 22:00-07:00"));
        t.App.Tick();
        Assert.False(t.App.Quiet.IsOn);
        clock.Advance(TimeSpan.FromHours(1));
        t.App.Tick();
        Assert.True(t.App.Quiet.IsOn);

        // Turned off by hand, it stays off for the night.
        Assert.True(await Type(t, "/dnd off"));
        clock.Advance(TimeSpan.FromHours(1));
        t.App.Tick();
        Assert.False(t.App.Quiet.IsOn);
        clock.Advance(TimeSpan.FromHours(23));
        t.App.Tick();
        Assert.True(t.App.Quiet.IsOn);
        clock.Advance(TimeSpan.FromHours(9));
        t.App.Tick();
        Assert.False(t.App.Quiet.IsOn);
    });

    [Fact]
    public void Messages_of_one_person_are_found_one_after_the_other() => OneThread.Run(async () =>
    {
        await using var t = App(out var cats);
        var went = new List<string>();
        t.App.LineAsked += (_, line) => went.Add(line.Text);
        t.Network.Handle(Said("ann", "#cats", "first"));
        t.Network.Handle(Said("bob", "#cats", "ann said first"));
        t.Network.Handle(Said("ann", "#cats", "second"));
        Assert.True(await Type(t, "/find from:ann"));
        Assert.True(await Type(t, "/find from:ann"));
        Assert.True(await Type(t, "/find from:ANN second"));
        Assert.False(await Type(t, "/find from:bob second"));
        Assert.Equal(["second", "first", "second"], went);
        Assert.NotNull(cats);
    });

    [Fact]
    public void Two_uses_of_the_number_keys_never_have_the_same_ones() => OneThread.Run(async () =>
    {
        await using var t = App(out _);
        Assert.False(await Type(t, "/set keys_messages alt"));
        Assert.Contains("conversations", t.Listener.Take()[^1], StringComparison.Ordinal);
        Assert.Equal(NumberKeys.Ctrl, t.App.Preferences.MessageKeys);
        Assert.True(await Type(t, "/set keys_messages_other none"));
        Assert.True(await Type(t, "/set keys_messages none"));
        Assert.True(await Type(t, "/set keys_messages ctrl"));

        var twice = new Preferences { MessageKeys = NumberKeys.Alt, OtherMessageKeys = NumberKeys.Alt };
        NumberKeyUses.Check(twice);
        Assert.Equal((NumberKeys.Alt, NumberKeys.None, NumberKeys.None), (twice.ConversationKeys, twice.MessageKeys, twice.OtherMessageKeys));
    });

    [Fact]
    public void Variables_are_written_as_the_user_wants() => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(new DateTime(2026, 12, 1, 17, 30, 0, DateTimeKind.Local)));
        await using var t = App(out var cats, clock);
        string Fill(string text) => Variables.Fill(text, t.Network, cats);
        Assert.Equal("17-30 #CATS #cats me", Fill("${time:HH-mm} ${C:upper} ${C:lower} ${N}"));
        Assert.Equal("#cat\u2026", Fill("${C:4}"));

        // What doesn't fit changes nothing, and what isn't a variable stays.
        Assert.Equal("#cats ${nothing:upper}", Fill("${C:zz} ${nothing:upper}"));
    });

    [Fact]
    public void Writing_to_someone_who_left_is_told() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config("#a")) { Server = server };
        var connecting = t.Network.ConnectAsync();
        await server.Accept();
        await connecting;
        await server.Expect("JOIN #a");
        await server.Send(":me!u@h JOIN #a", ":s 353 me = #a :@me ann bob", ":s 366 me #a :End", ":ann!u@h PRIVMSG #a :hello", ":ann!u@h PART #a");
        await t.Until(() => t.Network.Find("#a") is { People.Count: 2 }, "ann to leave");
        var a = t.App.Current = t.Conversation("#a");
        t.Listener.Take();
        Assert.True(await Commands.TypedAsync(t.App, a, "ann: are you there?"));
        Assert.Contains(t.Listener.Take(), s => s.Contains("ann isn't in #a any more", StringComparison.Ordinal));
        Assert.True(await Commands.TypedAsync(t.App, a, "bob: hi"));
        Assert.True(await Commands.TypedAsync(t.App, a, "note: this is no nick"));
        Assert.DoesNotContain(t.Listener.Take(), s => s.Contains("any more", StringComparison.Ordinal));
    });
}
