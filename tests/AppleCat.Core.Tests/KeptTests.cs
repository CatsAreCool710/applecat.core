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
    [Fact]
    public async Task A_locked_log_catches_up_in_order_when_it_can_be_written_again()
    {
        var folder = Directory.CreateTempSubdirectory("applecat-logs");
        try
        {
            var style = new LogStyle(folder.FullName, "all.log") { Time = "" };
            var path = Path.Combine(folder.FullName, "all.log");
            await using var log = new TextLog();
            async Task Say(string text)
            {
                log.Add(style, "Net", "#cats", new StoredLine(DateTimeOffset.UtcNow, LineKind.Message, "ann", text));
                await log.CountAsync(DateTimeOffset.MinValue).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            }

            using (File.Create(path))
            {
                await Say("one");
                Assert.NotNull(log.TakeProblem());
                await Say("two");
            }

            await Say("three");
            Assert.True(log.TakeRecovery());
            Assert.False(log.TakeRecovery());
            Assert.Equal(["Net/#cats <ann> one", "Net/#cats <ann> two", "Net/#cats <ann> three"], await File.ReadAllLinesAsync(path, TestContext.Current.CancellationToken));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task A_locked_log_keeps_ten_thousand_lines_and_leaves_other_logs_alone()
    {
        var folder = Directory.CreateTempSubdirectory("applecat-logs");
        try
        {
            var style = new LogStyle(folder.FullName, "all.log") { Time = "" };
            var other = new LogStyle(folder.FullName, "other.log") { Time = "" };
            var path = Path.Combine(folder.FullName, "all.log");
            var stop = TestContext.Current.CancellationToken;
            await using var log = new TextLog();
            Task CaughtUp() => log.CountAsync(DateTimeOffset.MinValue).WaitAsync(TimeSpan.FromSeconds(20), stop);
            void Say(LogStyle which, string text) => log.Add(which, "Net", "#cats", new StoredLine(DateTimeOffset.UtcNow, LineKind.Message, "ann", text));

            using (File.Create(path))
            {
                for (var i = 0; i < 10_001; i++)
                {
                    Say(style, $"line {i}");
                }

                Say(other, "there");
                await CaughtUp();
                Assert.Contains("10,000", log.TakeProblem(), StringComparison.Ordinal);
                Assert.False(log.TakeRecovery());
                Assert.Equal(["Net/#cats <ann> there"], await File.ReadAllLinesAsync(Path.Combine(folder.FullName, "other.log"), stop));
            }

            Say(other, "another");
            await CaughtUp();
            Assert.True(log.TakeRecovery());
            var lines = await File.ReadAllLinesAsync(path, stop);
            Assert.Equal(10_000, lines.Length);
            Assert.Equal("Net/#cats <ann> line 0", lines[0]);
            Assert.Equal("Net/#cats <ann> line 9999", lines[^1]);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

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
        Assert.Contains("eggs", cats.Lines[^2].Text, StringComparison.Ordinal);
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
        Assert.True(await Type(t, "/buffer move first"));
        Assert.Equal(1, At(cats));
        Assert.True(await Type(t, "/buffer move down"));
        Assert.Equal(2, At(cats));
        Assert.False(await Type(t, "/buffer move sideways"));
        Assert.True(await Type(t, "/layout save"));
        Assert.True(await Type(t, "/layout load DAY"));
        Assert.Equal(usual, (At(cats), At(dogs), At(birds)));
        Assert.False(await Type(t, "/layout load night"));
        var saved = t.App.Settings.Layouts["day"];
        Assert.False(await Type(t, "/layout remove day"));
        Assert.Same(saved, t.App.Settings.Layouts["day"]);
        Assert.True(await Type(t, "/layout remove -yes day"));
        Assert.Empty(t.App.Layouts.Names);
        Assert.True(await Type(t, "/layout reset"));
        Assert.All(t.App.Conversations, c => Assert.Equal(0, c.Number));
    });

    [Fact]
    public void People_can_have_a_sound_of_their_own() => OneThread.Run(async () =>
    {
        await using var t = App(out _);
        var sounds = new List<SoundEvent>();
        t.App.Preferences.LimitsSounds = false;
        t.App.Sounded += sounds.Add;
        Assert.True(await Type(t, "/personsound ann private"));

        // It is played when it is chosen.
        Assert.Equal([SoundEvent.Private], sounds);
        sounds.Clear();
        Assert.False(await Type(t, "/personsound bob nothing_like_it"));
        Assert.Equal([SoundEvent.CommandFailed], sounds);
        sounds.Clear();
        t.Network.Handle(Said("Ann", "#cats", "hi"));
        Assert.Equal([SoundEvent.Private], sounds);
        sounds.Clear();
        t.Network.Handle(Said("bob", "#cats", "hi"));
        Assert.DoesNotContain(SoundEvent.Private, sounds);
        Assert.True(await Type(t, "/personsound ann off"));
        Assert.Empty(t.App.Preferences.SoundsOfPeople);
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
        Assert.StartsWith("! Nothing new. Before that, #cats: 2 messages", t.Listener.Take()[^1], StringComparison.Ordinal);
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
    public void What_was_missed_can_be_told_in_detail_and_after_it_was_read() => OneThread.Run(async () =>
    {
        await using var t = App(out _);
        var cats = t.Network.Open("#cats", ConversationKind.Channel);
        t.App.Current = t.Network.Server;
        var its = t.App.Preferences;
        string Last() => t.Listener.Take()[^1];
        Assert.True(await Type(t, "/missed #cats"));
        Assert.Contains("Nothing missed in #cats", Last(), StringComparison.Ordinal);
        foreach (var (nick, text) in new[] { ("ann", "see https://example.org and https://example.com"), ("bob", "me: hi"), ("ann", "more") })
        {
            t.Network.Handle(Said(nick, "#cats", text));
        }

        (its.MissedMost, its.MissedLinks) = (true, true);
        Assert.True(await Type(t, "/missed"));
        Assert.Equal("! #cats: 3 messages, 1 mention, from ann and bob, mostly ann, 2 links", Last());
        (its.MissedPeople, its.MissedMentions, its.MissedMost, its.MissedTimes) = (false, false, false, true);
        Assert.True(await Type(t, "/missed #cats"));
        Assert.Matches("^! #cats: 3 messages, 2 links, (at|between) ", Last());

        // Still known when it was opened, until something new is missed there.
        its.MissedTimes = false;
        t.App.Current = cats;
        Assert.True(await Type(t, "/missed #cats"));
        Assert.Equal("! #cats: 3 messages, 2 links", Last());
        t.App.Current = t.Network.Server;
        t.Network.Handle(Said("ann", "#cats", "once more"));
        Assert.True(await Type(t, "/missed #cats"));
        Assert.Equal("! #cats: 1 message", Last());
        Assert.False(await Type(t, "/missed #dogs"));
    });

    [Fact]
    public void Sounds_of_people_play_where_the_user_wants_them() => OneThread.Run(async () =>
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var t = App(out _, clock);
        var (sounds, its) = (new List<SoundEvent>(), t.App.Preferences);
        t.App.Sounded += sounds.Add;
        var cats = t.Network.Open("#cats", ConversationKind.Channel);
        t.App.Current = cats;
        List<SoundEvent> Heard(string text)
        {
            clock.Advance(TimeSpan.FromSeconds(30));
            sounds.Clear();
            t.Network.Handle(Said("ann", "#cats", text));
            return [.. sounds];
        }

        // It is heard when it is chosen.
        Assert.True(await Type(t, "/personsound ann private"));
        Assert.Equal([SoundEvent.Private], sounds);
        Assert.Equal([SoundEvent.Private], Heard("hi"));
        Assert.Equal([SoundEvent.Mention], Heard("me: hi"));
        its.PersonSoundsOnMention = MentionSound.Person;
        Assert.Equal([SoundEvent.Private], Heard("me: hi"));
        its.PersonSoundsOnMention = MentionSound.Both;
        Assert.Equal([SoundEvent.Mention, SoundEvent.Private], Heard("me: hi"));

        t.App.Current = t.Network.Server;
        its.SoundPlace = SoundPlace.Current;
        Assert.Empty(Heard("hi"));
        its.PersonSoundsEverywhere = true;
        Assert.Equal([SoundEvent.Private], Heard("hi"));
        cats.SoundsMutedUntil = DoNotDisturb.Always;
        Assert.Empty(Heard("hi"));
        its.PersonSoundsWhereMuted = true;
        Assert.Equal([SoundEvent.Private], Heard("hi"));
        cats.IsMuted = true;
        Assert.Empty(Heard("hi"));
        cats.IsMuted = false;

        // A file that is gone is told of once, and the usual sound plays.
        its.SoundsOfPeople = [new() { Who = "ann", Sound = Path.Combine(Path.GetTempPath(), "applecat-nothing-here.wav") }];
        (cats.SoundsMutedUntil, t.App.Current) = (null, cats);
        Assert.Equal([SoundEvent.Message], Heard("hi"));
        Heard("hi");
        Assert.Single(cats.Lines, l => l.Text.Contains("The sound of ann is gone", StringComparison.Ordinal));
        Assert.False(await Type(t, "/personsound ann choose"));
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
    public void The_next_ten_buffers_have_a_number_setting_of_their_own() => OneThread.Run(async () =>
    {
        await using var t = App(out _);
        var p = t.App.Preferences;
        var setting = Assert.Single(Options.Program, o => o.Name == "keys_more_buffers");
        var usual = OperatingSystem.IsMacOS() ? "ctrl_alt" : "alt_shift";
        Assert.Equal(usual, setting.Read(p));
        Assert.False(await Type(t, "/set keys_more_buffers ctrl"));
        Assert.Contains("messages", t.Listener.Take()[^1], StringComparison.Ordinal);
        Assert.Equal(usual, setting.Read(p));
        Assert.False(await Type(t, "/set keys_messages " + usual));
        Assert.Contains("11 to 20", t.Listener.Take()[^1], StringComparison.Ordinal);
        Assert.True(await Type(t, "/set keys_more_buffers none"));
        Assert.True(await Type(t, "/set keys_messages " + usual));
        Assert.True(await Type(t, "/set keys_more_buffers ctrl"));
        Assert.Equal("ctrl", setting.Read(p));
        Assert.Equal(OperatingSystem.IsMacOS(), setting.Choices.Contains("ctrl_alt"));
        if (!OperatingSystem.IsMacOS())
        {
            Assert.False(await Type(t, "/set keys_more_buffers ctrl_alt"));
            Assert.Equal("ctrl", setting.Read(p));
        }
    });

    [Theory]
    [InlineData(false, "none", "alt_shift")]
    [InlineData(true, "none", "ctrl_alt")]
    [InlineData(false, "message", "none")]
    [InlineData(false, "command", "none")]
    [InlineData(false, "action", "none")]
    [InlineData(true, "command", "none")]
    [InlineData(false, "terminal", "alt_shift")]
    public void Old_shortcuts_have_first_choice_of_numbers(bool mac, string other, string expected)
    {
        var before = Needs.IsMac;
        try
        {
            Needs.IsMac = () => mac;
            var p = new Preferences();
            var held = mac ? "Ctrl+Alt+" : "Alt+Shift+";
            var keys = held + "0, S";
            var action = "speech";
            switch (other)
            {
                case "message":
                    p.MessageKeys = NumberKeys.AltShift;
                    break;
                case "command":
                    p.CommandKeys[keys] = "/status";
                    break;
                case "action":
                    p.Keys[action] = held + "1";
                    break;
                case "terminal":
                    p.CommandKeys["terminal/" + keys] = "/status";
                    p.Keys["terminal/" + action] = held + "1";
                    break;
            }

            NumberKeyUses.Check(p);
            var setting = Assert.Single(Options.Program, o => o.Name == "keys_more_buffers");
            Assert.Equal(expected, setting.Read(p));
            Assert.Equal(other == "message" ? NumberKeys.AltShift : NumberKeys.Ctrl, p.MessageKeys);
            if (other is "action" or "command")
            {
                Assert.Equal("a shortcut", NumberKeyUses.Taken(p, mac ? NumberKeys.CtrlAlt : NumberKeys.AltShift, 3));
                Assert.NotNull(setting.Write(p, mac ? "ctrl_alt" : "alt_shift"));
                Assert.Equal("none", setting.Read(p));
                if (other == "command")
                {
                    Assert.Equal("/status", p.CommandKeys[keys]);
                }
                else
                {
                    Assert.Equal(held + "1", p.Keys[action]);
                }
            }
        }
        finally
        {
            Needs.IsMac = before;
        }
    }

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
