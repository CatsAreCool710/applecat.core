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
using AppleCat.Irc.Protocol;
using AppleCat.Irc.Session;
using Microsoft.Extensions.Time.Testing;
using static AppleCat.Core.Tests.ModelTests;

namespace AppleCat.Core.Tests;

/// <summary>Filters, muted conversations and Do not disturb.</summary>
public class QuietTests
{
    private static readonly DateTimeOffset Noon = new(2026, 7, 1, 12, 0, 0, TimeSpan.Zero);

    private static async Task<string> Type(TestApp t, string text)
    {
        t.Listener.Take();
        await Commands.TypedAsync(t.App, t.App.Current!, text);
        return Assert.Single(t.Listener.Take());
    }

    [Theory]
    [InlineData("for my list", "Type @bob FOR MY LIST of files", true)]
    [InlineData("for*list", "Type @bob for my list", false)]
    [InlineData("*for*list*", "Type @bob for my list of", true)]
    [InlineData("a?b*", "axb c", false)]
    [InlineData("a?b*", "a?b c", true)]
    [InlineData(@"c:\x*", @"c:\x y", true)]
    [InlineData("*", "", true)]
    [InlineData("**", "hello", true)]
    [InlineData("a**b", "a\nxB", true)]
    [InlineData("a*b", "ab\n", true)]
    [InlineData("a*b", "a\nb", true)]
    [InlineData("ab*bc", "abc", false)]
    [InlineData("*ab*ab", "aBaB", true)]
    [InlineData("*ab*ab", "ab", false)]
    [InlineData("ab*", "abc", true)]
    [InlineData("*ab", "abc", false)]
    [InlineData("", "anything", false)]
    public void A_filter_fits(string filter, string text, bool fits) => Assert.Equal(fits, Filters.Fits([filter], text));

    [Fact]
    public void Two_hundred_filters_can_check_a_thousand_messages_in_a_second()
    {
        var patterns = Enumerable.Range(1, 200).Select(n => "*part" + n + "*other*").ToArray();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 1_000; i++)
        {
            Assert.False(Filters.Fits(patterns, "Testing a line from the channel"));
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), $"Only {i + 1} messages in a second");
        }
    }

    [Theory]
    [InlineData("filter")]
    [InlineData("speechfilter")]
    public void Only_a_dash_before_here_means_this_buffer(string command) => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a);
        await Type(t, $"/{command} here");
        await Type(t, $"/{command} here we go");
        Assert.Equal(["here", "here we go"], command == "filter" ? t.App.Preferences.Filters : t.App.Preferences.SpeechFilters);
        Assert.Empty(command == "filter" ? a.Filters : a.SpeechFilters);
        await Type(t, $"/{command} -here");
        Assert.Contains("here", command == "filter" ? t.App.Preferences.Filters : t.App.Preferences.SpeechFilters);
        await Type(t, $"/{command} - here");
        Assert.Equal(["here we go"], command == "filter" ? t.App.Preferences.Filters : t.App.Preferences.SpeechFilters);
    });

    [Fact]
    public void Filters_hide_what_others_say_everywhere_or_in_one_channel() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a);
        var b = t.Network.Open("#b", ConversationKind.Channel);
        Assert.Equal("! No filters", await Type(t, "/filter"));
        Assert.Equal("! Hiding spam", await Type(t, "/filter spam"));
        Assert.Equal("! Hiding *advert* here", await Type(t, "/filter -here *advert*"));
        Assert.Equal("! Hidden everywhere: spam. Hidden here: *advert*", await Type(t, "/filter"));

        t.Network.Handle(Said("ann", "Spam me"));
        t.Network.Handle(Said("ann", "spam", "ann"));
        t.Network.Handle(Said("ann", "an advert"));
        t.Network.Handle(Said("ann", "an advert for me"));
        t.Network.Handle(Said("ann", "an advert", "#b"));
        t.Network.Handle(Said("me", "spam advert", isOwn: true));
        Assert.Equal(["ann: an advert for me", "me: spam advert"], a.Lines.Where(l => l.IsChat).Select(l => l.Spoken));
        Assert.Equal(["ann: an advert"], b.Lines.Where(l => l.IsChat).Select(l => l.Spoken));
        Assert.Null(t.Network.Find("ann"));
        Assert.Equal(1, b.Unread);

        Assert.Equal("! There is no filter nothing", await Type(t, "/filter -nothing"));
        Assert.Equal("! No longer hiding SPAM", await Type(t, "/filter -SPAM"));
        Assert.Equal("! This channel has no filters now", await Type(t, "/filter -here clear"));
        t.Network.Handle(Said("ann", "spam advert"));
        Assert.Equal("ann: spam advert", a.Lines[^1].Spoken);
    });

    [Fact]
    public void Messages_with_some_texts_are_shown_and_not_spoken() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a);
        Assert.Equal("! No speech filters", await Type(t, "/speechfilter"));
        Assert.Equal("! Not speaking messages with my list", await Type(t, "/speechfilter my list"));
        Assert.Equal("! Not speaking messages with *slots* here", await Type(t, "/speechfilter -here *slots*"));
        Assert.Equal("! Not spoken everywhere: my list. Not spoken here: *slots*", await Type(t, "/speechfilter"));

        t.Listener.Said.Clear();
        t.Network.Handle(Said("ann", "Type @ann for My List"));
        t.Network.Handle(Said("ann", "2 slots open"));
        t.Network.Handle(Said("ann", "2 slots for me"));
        t.Network.Handle(Said("ann", "hello"));
        Assert.Equal(["ann: 2 slots for me", "ann: hello"], t.Listener.Said.Select(s => s.Split(", ")[0]));
        Assert.Equal(4, a.Lines.Count(l => l.IsChat));

        Assert.Equal("! Speaking messages again with my list", await Type(t, "/speechfilter -my list"));
        Assert.Equal("! This buffer has no speech filters now", await Type(t, "/speechfilter -here clear"));
        t.Listener.Said.Clear();
        t.Network.Handle(Said("ann", "my list has slots"));
        Assert.Single(t.Listener.Said);
    });

    [Fact]
    public void A_channel_can_leave_out_who_comes_and_goes() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a);
        void Joins(string nick) => t.Network.Handle(new JoinedEvent("#a", new(nick), false));
        t.Listener.Said.Clear();
        Joins("eve");
        Assert.Single(t.Listener.Said);
        a.SpokenLevels &= ~Levels.Joins;
        Joins("kim");
        Assert.Single(t.Listener.Said);
        Assert.Equal("kim joined", a.Lines[^1].Spoken);

        // Everything that wasn't changed here follows the settings, both ways.
        t.App.Preferences.SpokenLevels = Levels.Joins | Levels.Public;
        Assert.Equal(Levels.Public, a.SpokenLevels);
        a.SpokenLevels |= Levels.Joins;
        t.App.Preferences.SpokenLevels = Levels.All & ~Levels.Quits;
        Assert.Equal(Levels.All & ~Levels.Quits, a.SpokenLevels);
    });

    [Fact]
    public void Sounds_and_notifications_can_be_off_in_one_conversation() => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(Noon);
        await using var t = InChannel(out var a, clock);
        t.App.IsActive = false;
        void Mention()
        {
            clock.Advance(TimeSpan.FromMinutes(1));
            t.Sounds.Clear();
            t.Alerts.Clear();
            t.Network.Handle(Said("ann", "me!"));
        }

        Mention();
        Assert.Contains(SoundEvent.Mention, t.Sounds);
        Assert.Single(t.Alerts);

        Assert.Equal("! #a: sounds off", await Type(t, "/sounds #a off"));
        Mention();
        Assert.Empty(t.Sounds);
        Assert.Single(t.Alerts);
        Assert.Contains("ann on #a: me!", t.Listener.Take());

        Assert.StartsWith("! #a: notifications off until ", await Type(t, "/notifications off 2h"), StringComparison.Ordinal);
        Assert.Equal("! #a: sounds on", await Type(t, "/sounds on"));
        Mention();
        Assert.Contains(SoundEvent.Mention, t.Sounds);
        Assert.Empty(t.Alerts);
        clock.Advance(TimeSpan.FromHours(2));
        Mention();
        Assert.Single(t.Alerts);
        Assert.Null(a.NotificationsMutedUntil);
        Assert.StartsWith("! /sounds", await Type(t, "/sounds off soon"), StringComparison.Ordinal);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Typing_has_no_sound_while_it_should_be_quiet(bool isSystem) => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a, new FakeTimeProvider(Noon));
        a.Typing = TypingNews.Sound;
        t.Sounds.Clear();
        t.Network.Handle(new TypingEvent(new IrcSource("ann"), "#a", TypingState.Active));
        Assert.Equal([SoundEvent.Typing], t.Sounds);

        t.Sounds.Clear();
        if (isSystem)
        {
            t.App.Quiet.SystemMutesSounds = true;
        }
        else
        {
            await Type(t, "/dnd on");
        }

        t.Network.Handle(new TypingEvent(new IrcSource("bob"), "#a", TypingState.Active));
        Assert.Empty(t.Sounds);

        // Asked for by the user, one is heard all the same.
        t.App.TryPersonSound("mention", "bob");
        Assert.Equal([SoundEvent.Mention], t.Sounds);
    });

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void When_the_system_is_quiet_answers_still_get_through(bool sounds, bool speech) => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(Noon);
        await using var t = InChannel(out var a, clock);
        t.App.IsActive = false;
        t.App.Quiet.SystemMutesSounds = sounds;
        t.App.Quiet.SystemMutesSpeech = speech;
        t.Sounds.Clear();
        t.Network.Handle(Said("ann", "me!"));
        Assert.Equal(1, a.Unread);
        Assert.Single(t.Alerts);
        Assert.Equal(!sounds, t.Sounds.Contains(SoundEvent.Mention));
        Assert.Equal(!speech, t.Listener.Take().Contains("ann on #a: me!"));
        Assert.False(t.App.Quiet.IsOn);
        Assert.Equal("! No filters", await Type(t, "/filter"));

        clock.Advance(TimeSpan.FromMinutes(1));
        t.App.Quiet.SystemMutesSounds = false;
        t.App.Quiet.SystemMutesSpeech = false;
        t.Sounds.Clear();
        t.Network.Handle(Said("bob", "me!", second: 60));
        Assert.Contains(SoundEvent.Mention, t.Sounds);
        Assert.Contains("bob on #a: me!", t.Listener.Take());
    });

    [Fact]
    public void The_system_can_quiet_what_a_script_plays_or_says() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out _);
        t.App.Quiet.SystemMutesSounds = true;
        t.App.Quiet.SystemMutesSpeech = true;
        t.App.Preferences.SpeaksScripts = true;
        t.App.Announcer.FromScript("hello");
        Assert.Empty(t.Listener.Take());
        Assert.False(t.App.SoundFile("test.wav", "test"));

        t.App.Quiet.SystemMutesSounds = false;
        t.App.Quiet.SystemMutesSpeech = false;
        t.App.Announcer.FromScript("hello");
        Assert.Equal(["hello"], t.Listener.Take());
        Assert.True(t.App.SoundFile("test.wav", "test"));
    });

    [Fact]
    public void A_persons_sound_is_for_a_message_even_when_it_is_named_connected() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out _);
        t.App.Preferences.SoundsOfPeople = [new() { Who = "ann", Sound = "connected" }];
        t.App.Quiet.SystemMutesSounds = true;
        t.Network.Handle(Said("ann", "first"));
        Assert.DoesNotContain(SoundEvent.Connected, t.Sounds);
        t.App.Quiet.SystemMutesSounds = false;
        t.Network.Handle(Said("ann", "second", second: 1));
        Assert.Contains(SoundEvent.Connected, t.Sounds);
    });

    [Fact]
    public void News_of_progress_waits_while_the_system_is_quiet() => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(Noon);
        await using var t = InChannel(out _, clock);
        var files = t.App.Files;
        files.Take(t.Network, new CtcpRequestEvent(new("ann"), "me", "DCC", "SEND cats.txt 2130706433 1234 100", true));
        var file = Assert.Single(files.All);
        file.State = TransferState.Running;
        try
        {
            t.App.Quiet.SystemMutesSpeech = true;
            file.Moved = 25;
            clock.Advance(TimeSpan.FromSeconds(11));
            files.Tick();
            Assert.Empty(t.Listener.Take());
            t.App.Quiet.SystemMutesSpeech = false;
            file.Moved = 50;
            clock.Advance(TimeSpan.FromSeconds(11));
            files.Tick();
            Assert.Equal(["cats.txt: 50%"], t.Listener.Take());
        }
        finally
        {
            file.State = TransferState.Done;
            file.Closed.SetResult();
        }
    });

    [Fact]
    public void Do_not_disturb_holds_back_all_but_what_it_should() => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(Noon);
        await using var t = InChannel(out var a, clock);
        Assert.StartsWith("! Do not disturb is on until ", await Type(t, "/dnd 30"), StringComparison.Ordinal);
        t.Sounds.Clear();
        t.Network.Handle(Said("ann", "me!"));
        t.Network.Handle(Said("bob", "psst", "bob"));
        t.Network.Handle(new JoinedEvent("#a", new("cy"), false));
        Assert.Empty(t.Listener.Take());
        Assert.Empty(t.Sounds);
        Assert.Empty(t.Alerts);
        Assert.Equal("ann: me!", a.Lines.Last(l => l.IsChat).Spoken);
        Assert.Equal(1, t.Conversation("bob").Unread);

        // Notifications can come through while the rest is held back.
        await Type(t, "/set dnd_notifications off");
        t.Network.Handle(Said("cy", "me!", second: 0.5));
        Assert.Single(t.Alerts);
        Assert.Empty(t.Listener.Take());
        await Type(t, "/set dnd_notifications on");
        t.Alerts.Clear();
        t.Sounds.Clear();

        Assert.Equal("! ann gets through Do not disturb", await Type(t, "/dnd allow ann"));
        Assert.Equal("! ann can get through", await Type(t, "/dnd list"));
        t.Network.Handle(Said("ann", "me!", second: 1));
        Assert.Equal(["ann: me!"], t.Listener.Take());
        Assert.Contains(SoundEvent.Mention, t.Sounds);
        Assert.Single(t.Alerts);
        await Type(t, "/dnd deny ann");
        t.App.Preferences.QuietAllowsPrivate = true;
        t.Network.Handle(Said("bob", "psst", "bob", second: 2));
        Assert.Equal(["Private message from bob: psst"], t.Listener.Take());

        clock.Advance(TimeSpan.FromMinutes(31));
        t.App.Tick();
        Assert.Equal(["Do not disturb is off"], t.Listener.Take());
        t.Network.Handle(Said("ann", "hi", second: 3));
        Assert.Equal(["ann: hi"], t.Listener.Take());

        Assert.Equal("! Do not disturb is on", await Type(t, "/dnd"));
        Assert.Equal("! Do not disturb is off", await Type(t, "/dnd"));
        Assert.StartsWith("! /dnd", await Type(t, "/dnd sometime"), StringComparison.Ordinal);
    });

    [Fact]
    public void Do_not_disturb_can_mark_us_away_and_back() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => t.Listener.Said.Contains("Net: Connected"), "connected");
        await Commands.TypedAsync(t.App, t.App.Current!, "/dnd 30 -a");
        await server.Expect("AWAY :Do not disturb");
        await server.Send(":s 306 me :You are away");
        await t.Until(() => t.Network.IsAway, "away");
        await Commands.TypedAsync(t.App, t.App.Current!, "/dnd off");
        await server.Expect("AWAY");
        await server.Send(":s 305 me :You are back");
        await t.Until(() => !t.Network.IsAway, "back");

        // One's own away message is left alone.
        await Commands.TypedAsync(t.App, t.App.Current!, "/away lunch");
        await server.Expect("AWAY lunch");
        await server.Send(":s 306 me :You are away");
        await t.Until(() => t.Network.IsAway, "away");
        await Commands.TypedAsync(t.App, t.App.Current!, "/dnd 30 -a");
        await Commands.TypedAsync(t.App, t.App.Current!, "/dnd off");
        await Commands.TypedAsync(t.App, t.App.Current!, "/raw END");
        Assert.Equal("END", await server.Expect(""));
    });

    [Theory]
    [InlineData("30", 30)]
    [InlineData("2h", 120)]
    [InlineData("1h30m", 90)]
    [InlineData("1d", 1440)]
    [InlineData("0", null)]
    [InlineData("h", null)]
    [InlineData("1h30", null)]
    [InlineData("-5", null)]
    [InlineData("900d", null)]
    [InlineData("until", null)]
    public void Reads_lengths(string text, int? minutes) =>
        Assert.Equal(minutes is { } m ? Noon.AddMinutes(m) : null, DoNotDisturb.Read(text, Noon));

    [Fact]
    public void Reads_a_time_of_day()
    {
        var local = Noon.ToLocalTime();
        var later = local.AddHours(1);
        var earlier = local.AddHours(-1);
        Assert.Equal(later, DoNotDisturb.Read($"until {later:HH:mm}", Noon));
        Assert.Equal(earlier.AddDays(1), DoNotDisturb.Read($"until {earlier:HH:mm}", Noon));
    }
}
