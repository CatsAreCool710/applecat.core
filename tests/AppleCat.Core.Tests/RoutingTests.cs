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

namespace AppleCat.Core.Tests;

/// <summary>Levels, windows, times, sounds and the commands for them. No connection.</summary>
public sealed class RoutingTests
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _clock = new(Noon);

    private MessageEvent Said(string who, string text, string? where = "#a", MessageKind kind = MessageKind.Message) => new()
    {
        Sender = new IrcSource(who, "u", "host.test"),
        Text = text,
        Conversation = where,
        Kind = kind,
        Time = _clock.GetUtcNow(),
    };

    private TestApp InChannel(out Conversation channel, Settings? settings = null)
    {
        var t = new TestApp(clock: _clock, settings: settings);
        channel = t.Network.Open("#a", ConversationKind.Channel);
        channel.IsIn = true;
        channel.SetPeople([new(new("me"), ""), new(new("ann", "u", "host.test"), "@")]);
        t.App.Current = channel;
        t.Listener.Take();
        return t;
    }

    private static string[] Texts(Conversation c) => [.. c.Lines.Where(l => !l.IsSeparator).Select(l => l.PlainText)];

    private static Task<bool> Type(TestApp t, string text) => Commands.TypedAsync(t.App, t.App.Current!, text);

    [Theory]
    [InlineData("ALL -JOINS -PARTS", Levels.All & ~Levels.Joins & ~Levels.Parts, "ALL -JOINS -PARTS")]
    [InlineData("msgs, notice", Levels.Msgs | Levels.Notices, "MSGS NOTICES")]
    [InlineData("hil", Levels.Hilight, "HILIGHT")]
    [InlineData("ALL NONE", Levels.None, "NONE")]
    [InlineData("events -topics ^joins", LevelText.Events & ~Levels.Topics & ~Levels.Joins, "PARTS QUITS KICKS MODES NICKS")]
    [InlineData("joins no_act", Levels.Joins | Levels.NoAct, "JOINS NO_ACT")]
    public void Levels_are_written_as_words(string text, Levels levels, string written)
    {
        var read = Levels.None;
        Assert.Null(LevelText.Change(text, ref read));
        Assert.Equal((levels, written), (read, LevelText.Write(read)));
        var again = Levels.None;
        LevelText.Change(written, ref again);
        Assert.Equal(levels, again);
    }

    [Theory]
    [InlineData("MSGS CATS", "CATS")]
    [InlineData("-", "-")]
    [InlineData("P", "P")]
    public void A_wrong_level_changes_nothing(string text, string wrong)
    {
        var levels = Levels.Crap;
        Assert.Equal(wrong, LevelText.Change(text, ref levels));
        Assert.Equal(Levels.Crap, levels);
    }

    [Fact]
    public void Getting_back_in_after_a_kick_uses_the_servers_spelling_rules() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(clock: _clock);
        t.Network.Handle(new JoinedEvent("#a[b]", new("me"), true));
        var channel = t.Conversation("#a[b]");
        t.Network.Handle(new KickedEvent("#a{b}", "me", new IrcSource("ann"), "out", true));
        Assert.False(channel.IsIn);
        t.Network.Handle(new JoinedEvent("#a[b]", new("me"), true));
        Assert.True(channel.IsIn);

        channel.IsIn = false;
        t.Network.Handle(new ReadyEvent());
        Assert.DoesNotContain(channel.Lines, line => line.Text.Contains("Not joined again", StringComparison.Ordinal));
    });

    [Fact]
    public void A_window_takes_lines_that_have_no_place_of_their_own() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a);
        var notices = t.App.AddWindow("notices", Levels.SNotes | Levels.Public)!;
        t.Network.Handle(Said("irc.test", "hello", null, MessageKind.Notice));
        t.Network.Handle(Said("ann", "hi"));
        Assert.Equal(["hello"], Texts(notices));
        Assert.Equal(["hi"], Texts(a));
        Assert.Empty(Texts(t.Network.Server));

        // With levels first, even those of a channel go there, and say where they are from.
        t.App.Preferences.ChecksLevelFirst = true;
        t.Network.Handle(Said("ann", "again"));
        Assert.Equal(["hello", "again"], Texts(notices));
        Assert.Equal("#a", notices.Lines[^1].From);
        a.Levels = Levels.Public;
        t.Network.Handle(Said("ann", "back"));
        Assert.Equal(["hi", "back"], Texts(a));
    });

    [Fact]
    public void A_window_of_one_network_goes_first_and_takes_nothing_of_another() => OneThread.Run(async () =>
    {
        var settings = new Settings { Networks = [new() { Name = "One", Host = "a.test", Nick = "me" }, new() { Name = "Two", Host = "b.test", Nick = "me" }] };
        await using var t = InChannel(out _, settings);
        var all = t.App.AddWindow("all", Levels.SNotes)!;
        var two = t.App.AddWindow("two", Levels.SNotes, t.App.Networks[1])!;
        t.App.Networks[0].Handle(Said("x", "from one", null, MessageKind.Notice));
        t.App.Networks[1].Handle(Said("x", "from two", null, MessageKind.Notice));
        Assert.Equal(["from one"], Texts(all));
        Assert.Equal(["from two"], Texts(two));
        await t.App.RemoveNetworkAsync(t.App.Networks[1], forgetsHistory: true);
        Assert.Contains(two.Network, t.App.Networks);
    });

    [Fact]
    public void Removing_a_network_asks_only_about_what_there_is() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out _);
        var title = t.Network.Title;
        Assert.Equal(($"Remove {title}?", false), await t.App.AskBeforeRemovingAsync(t.Network));
        t.App.Secrets.Keep(Secrets.Account(t.Network.Config.Id), "pa55");
        Assert.Equal(($"Remove {title} and its saved passwords?", false), await t.App.AskBeforeRemovingAsync(t.Network));
        t.App.History.Add(t.Network.Config.Id, "bob", new StoredLine(Noon, LineKind.Message, "bob", "hi"));
        Assert.True((await t.App.AskBeforeRemovingAsync(t.Network)).HasHistory);
    });

    [Fact]
    public void Hidden_levels_and_errors_go_where_they_are_told() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a);
        t.App.Preferences.HiddenLevels = Levels.Joins;
        t.Network.Handle(new JoinedEvent("#a", new("cy"), false));
        t.Network.Handle(new PartedEvent("#a", new("cy"), "", false));
        Assert.Single(Texts(a));
        a.Hidden = Levels.Parts;
        t.Network.Handle(new PartedEvent("#a", new("ann"), "", false));
        Assert.Single(Texts(a));

        t.App.Preferences.ErrorsGo = RoutePlace.ServerAndCurrent;
        t.Network.Handle(new ServerReplyEvent(ReplySeverity.Error, "481", [], "No"));
        Assert.Equal("No", Texts(a)[^1]);
        Assert.Equal("No", Texts(t.Network.Server)[^1]);
    });

    [Fact]
    public void Ignores_by_level_channel_and_text() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a);
        Assert.True(await Type(t, "/ignore ann JOINS PARTS"));
        Assert.Equal(["! Ignoring ann, JOINS PARTS, on Net"], t.Listener.Take());
        Assert.True(await Type(t, "/ignore #a PUBLIC -pattern type*for my list"));
        Assert.True(await Type(t, "/ignore bob NO_ACT"));
        Assert.False(await Type(t, "/ignore cy CATS"));
        t.Network.Handle(Said("ann", "Type !go FOR MY LIST now"));
        t.Network.Handle(Said("ann", "for my list, type"));
        t.Network.Handle(new JoinedEvent("#a", new("ann"), false));
        Assert.Equal(["for my list, type"], a.Lines.Where(l => l.Level != Levels.ClientCrap && !l.IsSeparator).Select(l => l.Text));

        var b = t.Network.Open("#b", ConversationKind.Channel);
        t.Network.Handle(Said("bob", "hi", "#b"));
        Assert.Equal((1, 0), (Texts(b).Length, b.Unread));
        Assert.True(await Type(t, "/unignore ann"));
        Assert.False(t.Network.HasIgnored("ann"));
    });

    [Fact]
    public void Buffer_goes_by_its_older_names_too() => OneThread.Run(async () =>
    {
        // As it was saved before the command had this name. What the user made of one stays.
        var settings = new Settings
        {
            Networks = [new NetworkConfig { Name = "Net", Host = "irc.test", Nick = "me", Conversations = [new() { Name = "ann", IsOpenChat = true }] }],
            Aliases = new() { ["w"] = "/window $*", ["win"] = "/window list" },
            AliasesOffered = ["w", "win"]
        };
        await using var t = new TestApp(settings: settings);
        Assert.Equal(("/buffer $*", "/window list"), (settings.Aliases["w"], settings.Aliases["win"]));
        foreach (var name in new[] { "window", "w" })
        {
            Assert.True(await Type(t, $"/{name} new calls HILIGHT"));
            Assert.Equal("calls", t.App.Current!.Name);
            Assert.True(await Type(t, "/wc"));
            Assert.Empty(t.App.Windows);
        }

        Assert.True(await Type(t, "/help window"));
        Assert.True(await Type(t, "/win"));
        Assert.True(await Type(t, "/2"));
        Assert.Equal("ann", t.App.Current!.Name);
        Assert.True(await Type(t, "/wc Good night"));
        Assert.Null(t.Network.Find("ann"));
    });

    [Fact]
    public void Buffers_have_numbers_and_can_be_moved_named_and_closed() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a);
        var b = t.Network.Open("#b", ConversationKind.Channel);
        Assert.Equal([t.Network.Server, a, b], t.App.Numbered);
        Assert.True(await Type(t, "/buffer number 5"));
        Assert.Equal([t.Network.Server, b, null, null, a], t.App.Numbered);
        Assert.True(await Type(t, "/buffer new my calls HILIGHT MSGS"));
        Assert.Equal(("my calls", Levels.Hilight | Levels.Msgs), (t.App.Current!.Name, t.App.Current.Levels));
        Assert.True(await Type(t, "/win level -MSGS"));
        Assert.Equal(Levels.Hilight, t.App.Current.Levels);
        Assert.True(await Type(t, "/buffer name calls"));
        Assert.False(await Type(t, "hello"));
        Assert.True(await Type(t, "/buffer last"));
        Assert.Same(a, t.App.Current);
        Assert.False(await Type(t, "/buffer 4"));
        Assert.True(await Type(t, "/buffer 3"));
        Assert.Equal("calls", t.App.Current.Name);
        Assert.True(await Type(t, "/buffer close"));
        Assert.Empty(t.App.Windows);
        Assert.Empty(t.App.Settings.Windows);
        Assert.NotNull(t.App.Current);
    });

    [Fact]
    public void The_last_query_goes_round_from_the_newest_and_back() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out _);
        Assert.Null(t.App.NextQuery());
        foreach (var nick in new[] { "ann", "bob", "cy" })
        {
            _clock.Advance(TimeSpan.FromMinutes(1));
            t.Network.Handle(Said(nick, "psst", nick));
        }

        List<string> Press(int times) => [.. Enumerable.Range(0, times).Select(_ => (t.App.Current = t.App.NextQuery())!.Name)];
        var from = t.App.Current!.Name;
        Assert.Equal(["cy", "bob", "ann", from, "cy"], Press(5));

        // From a private chat it goes through the others, and ends there too.
        t.App.Current = t.Network.Find("ann");
        Assert.Equal(["cy", "bob", "ann", "cy"], Press(4));

        // With one, it goes there and back.
        await t.Network.CloseAsync(t.Network.Find("bob")!);
        await t.Network.CloseAsync(t.Network.Find("cy")!);
        t.App.Current = t.Network.Find(from);
        Assert.Equal(["ann", from, "ann", from], Press(4));

        // Gone to by hand, the only one leads back to where the user was.
        t.App.Current = t.Network.Find("ann");
        Assert.Equal([from, "ann", from], Press(3));
    });

    [Fact]
    public void Going_through_the_queries_survives_what_happens_meanwhile() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out _);
        void Writes(string nick)
        {
            _clock.Advance(TimeSpan.FromMinutes(1));
            t.Network.Handle(Said(nick, "psst", nick));
        }

        List<string> Press(int times) => [.. Enumerable.Range(0, times).Select(_ => (t.App.Current = t.App.NextQuery())!.Name)];
        foreach (var nick in new[] { "ann", "bob", "cy", "dan" })
        {
            Writes(nick);
        }

        // One is closed on the way: the others follow, and then the way back.
        var from = t.App.Current!.Name;
        Assert.Equal(["dan", "cy"], Press(2));
        await t.Network.CloseAsync(t.App.Current!);
        Assert.Equal(["bob", "ann", from], Press(3));

        // The first one is closed, and one that wasn't seen yet.
        Assert.Equal(["dan"], Press(1));
        await t.Network.CloseAsync(t.App.Current!);
        await t.Network.CloseAsync(t.Network.Find("bob")!);
        Assert.Equal(["ann", from], Press(2));

        // A new one comes next. What one has seen isn't gone to twice.
        Writes("bob");
        Writes("cy");
        Assert.Equal(["cy"], Press(1));
        Writes("eve");
        Writes("cy");
        Assert.Equal(["eve", "bob", "ann", from], Press(4));

        // Going elsewhere by hand begins anew from there.
        Assert.Equal(["cy", "eve"], Press(2));
        t.App.Current = t.Network.Server;
        Assert.Equal(["cy", "eve", "bob", "ann", t.Network.Server.Name], Press(5));

        // The place to go back to is closed meanwhile: there is another.
        t.App.Current = t.Network.Find(from);
        Assert.Equal(["cy", "eve", "bob", "ann"], Press(4));
        await t.Network.CloseAsync(t.Network.Find(from)!);
        Assert.Equal([t.Network.Server.Name], Press(1));

        // The last of them is closed on the way.
        foreach (var nick in new[] { "cy", "eve", "bob" })
        {
            await t.Network.CloseAsync(t.Network.Find(nick)!);
        }

        Assert.Equal(["ann"], Press(1));
        await t.Network.CloseAsync(t.App.Current!);
        Assert.Null(t.App.NextQuery());
    });

    [Fact]
    public void Settings_can_be_typed_and_wrong_ones_are_refused() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out _);
        Assert.True(await Type(t, "/set hide_levels joins parts"));
        Assert.Equal(Levels.Joins | Levels.Parts, t.App.Preferences.HiddenLevels);
        Assert.True(await Type(t, "/set hide_levels -joins"));
        Assert.Equal(Levels.Parts, t.App.Preferences.HiddenLevels);
        Assert.False(await Type(t, "/set hide_levels cats"));
        Assert.Equal(Levels.Parts, t.App.Preferences.HiddenLevels);
        Assert.False(await Type(t, "/set level all"));
        Assert.True(await Type(t, "/set window_check_level_first on"));
        Assert.True(t.App.Preferences.ChecksLevelFirst);
        Assert.False(await Type(t, "/set sound_flood -1"));
        t.Listener.Take();
        Assert.True(await Type(t, "/set speech_levels"));
        Assert.StartsWith("! speech_levels: ALL", Assert.Single(t.Listener.Take()), StringComparison.Ordinal);
    });

    [Fact]
    public void Times_follow_the_settings() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a);
        t.Network.Handle(Said("ann", "hi"));
        t.Network.Handle(new JoinedEvent("#a", new("cy"), false) { Time = _clock.GetUtcNow() });
        t.App.Preferences.TimeFormat = TimeFormat.Custom;
        t.App.Preferences.TimePattern = "'at' HH:mm";
        t.App.Preferences.TimeLevels = Levels.All & ~Levels.Joins;
        t.App.ApplyPreferences();
        var time = Noon.ToLocalTime().ToString("'at' HH:mm", System.Globalization.CultureInfo.CurrentCulture);
        Assert.Equal($"{time} op ann: hi", a.Lines[^2].Listed);
        Assert.Equal("", a.Lines[^1].ShownTime);
        Assert.Equal(LineKind.Day, a.Lines[0].Kind);

        t.App.Preferences.TimePattern = "\\";
        t.App.Preferences.ShowsDays = false;
        t.App.ApplyPreferences();
        Assert.NotEqual("", a.Lines[^2].ShownTime);
        Assert.DoesNotContain(a.Lines, l => l.Kind == LineKind.Day);
        t.App.Preferences.ShowsDays = true;
        t.App.ApplyPreferences();
        Assert.Single(a.Lines, l => l.Kind == LineKind.Day);
    });

    [Fact]
    public void Sounds_follow_what_happens_and_the_switches() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a);
        void Next() => _clock.Advance(TimeSpan.FromSeconds(20));
        t.Network.Handle(Said("ann", "hi"));
        Next();
        t.Network.Handle(Said("ann", "hi me"));
        Next();
        t.Network.Handle(Said("bob", "psst", "bob"));
        Next();
        t.Network.Handle(Said("NickServ", "You are now identified.", "NickServ", MessageKind.Notice));
        Next();
        t.Network.Handle(new KickedEvent("#a", "me", new IrcSource("ann"), "out", true));
        Assert.Equal([SoundEvent.Message, SoundEvent.Mention, SoundEvent.Private, SoundEvent.Identified, SoundEvent.Kicked], t.Sounds);

        // Another channel is silent unless all are wanted, but not when it mentions us.
        t.Sounds.Clear();
        var b = t.Network.Open("#b", ConversationKind.Channel);
        Next();
        t.Network.Handle(Said("ann", "hi", "#b"));
        t.App.Preferences.SoundPlace = SoundPlace.All;
        Next();
        t.Network.Handle(Said("ann", "hi", "#b", MessageKind.Notice));
        b.IsMuted = true;
        Next();
        t.Network.Handle(Said("ann", "me", "#b"));
        t.App.Preferences.SoundSwitches[SoundEvent.Message] = false;
        Next();
        t.Network.Handle(Said("ann", "hi"));
        t.App.Preferences.PlaysSounds = false;
        Next();
        t.Network.Handle(Said("ann", "me"));
        Assert.Equal([SoundEvent.Notice], t.Sounds);
        Assert.NotNull(a);
    });

    [Fact]
    public void A_netsplit_is_one_sound() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a);
        a.SetPeople([.. Enumerable.Range(0, 30).Select(i => new ChannelMember(new($"n{i}"), ""))]);
        for (var i = 0; i < 30; i++)
        {
            _clock.Advance(TimeSpan.FromMilliseconds(300));
            t.Network.Handle(new QuitEvent(new($"n{i}"), "a.net b.net", ["#a"], true));
        }

        Assert.Equal([SoundEvent.Netsplit], t.Sounds);
    });

    [Fact]
    public void A_flood_of_mentions_goes_quiet_until_it_is_over()
    {
        var p = new Preferences();
        var gate = new SoundGate(() => p, _clock);
        var heard = 0;
        for (var i = 0; i < 40; i++)
        {
            heard += gate.Lets(SoundEvent.Mention) ? 1 : 0;
            _clock.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.Equal(p.FloodCount, heard);
        Assert.True(gate.Lets(SoundEvent.OwnMessage));
        Assert.True(gate.Lets(SoundEvent.Kicked));
        _clock.Advance(TimeSpan.FromSeconds(p.FloodLull));
        Assert.True(gate.Lets(SoundEvent.Mention));
    }

    [Fact]
    public void Different_sounds_play_together_and_the_same_one_once()
    {
        var p = new Preferences();
        var gate = new SoundGate(() => p, _clock);

        // The server's notice of a quit, and the quit in two channels.
        Assert.True(gate.Lets(SoundEvent.SnoteExit));
        Assert.True(gate.Lets(SoundEvent.Quit));
        Assert.False(gate.Lets(SoundEvent.Quit));
        Assert.True(gate.Lets(SoundEvent.Message));
        Assert.True(gate.Lets(SoundEvent.Nick));

        // Four are enough at once, but not for what is important or has a pace of its own.
        Assert.False(gate.Lets(SoundEvent.Topic));
        Assert.True(gate.Lets(SoundEvent.Banned));
        Assert.True(gate.Lets(SoundEvent.Mention));
        _clock.Advance(TimeSpan.FromMilliseconds(p.SoundGap));
        Assert.True(gate.Lets(SoundEvent.Quit));
        Assert.True(gate.Lets(SoundEvent.Topic));

        // A longer time is for the same sound too.
        p.SoundGap = 1000;
        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(gate.Lets(SoundEvent.Quit));
        _clock.Advance(TimeSpan.FromMilliseconds(500));
        Assert.False(gate.Lets(SoundEvent.Quit));
        Assert.True(gate.Lets(SoundEvent.Join));

        // With none, any number of different ones, and still no sound twice at once.
        p.SoundGap = 0;
        _clock.Advance(TimeSpan.FromSeconds(1));
        SoundEvent[] many = [SoundEvent.Join, SoundEvent.Part, SoundEvent.Quit, SoundEvent.Nick, SoundEvent.Topic, SoundEvent.Message];
        Assert.All(many, sound => Assert.True(gate.Lets(sound)));
        Assert.All(many, sound => Assert.False(gate.Lets(sound)));

        // One at a time, or more than usual, for who likes that better.
        p.SoundGap = 250;
        p.SoundsTogether = 1;
        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal([SoundEvent.Join], many.Where(sound => gate.Lets(sound)));
        p.SoundsTogether = 5;
        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(many.Take(5), many.Where(sound => gate.Lets(sound)));
    }

    [Fact]
    public void Missed_mentions_are_one_sound()
    {
        var p = new Preferences();
        var gate = new SoundGate(() => p, _clock);
        var old = TimeSpan.FromHours(1);
        Assert.True(gate.Lets(SoundEvent.Private, old));
        _clock.Advance(TimeSpan.FromSeconds(20));
        Assert.False(gate.Lets(SoundEvent.Private, old));
        p.PlaysMissedSound = false;
        _clock.Advance(TimeSpan.FromMinutes(5));
        Assert.False(gate.Lets(SoundEvent.Private, old));
        p.LimitsSounds = false;
        Assert.True(gate.Lets(SoundEvent.Private, old));
    }

    [Theory]
    [InlineData("NickServ", "Password accepted - you are now recognized.", SoundEvent.Identified)]
    [InlineData("nickserv", "This nickname is registered. Please choose another", SoundEvent.Identify)]
    [InlineData("NickServ", "Invalid password for ann.", SoundEvent.IdentifyFailed)]
    [InlineData("MemoServ", "You have 1 new memo.", SoundEvent.Memo)]
    [InlineData("MemoServ", "You have no new memos.", null)]
    [InlineData("bob", "you are now identified", null)]
    public void Knows_what_services_mean(string sender, string text, SoundEvent? sound) => Assert.Equal(sound, Remarks.FromService(sender, text));

    [Fact]
    public void Own_commands_do_what_they_stand_for() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a);
        Assert.True(await Type(t, "/alias hide set hide_levels $*; set activity_levels $1-"));
        Assert.True(await Type(t, "/HIDE joins parts quits"));
        Assert.Equal((Levels.Joins | Levels.Parts | Levels.Quits, Levels.Parts | Levels.Quits),
            (t.App.Preferences.HiddenLevels, t.App.Preferences.ActivityLevels));

        // Inside itself, the name is AppleCat's own command. What is typed can't bring in another command.
        Assert.True(await Type(t, "/alias topic topic"));
        a.Topic = "Cats";
        t.Listener.Take();
        Assert.True(await Type(t, "/topic"));
        Assert.Equal(["! Cats"], t.Listener.Take());
        Assert.True(await Type(t, "/alias see alias $0"));
        Assert.False(await Type(t, "/see x;window"));
        Assert.Equal("! You have no command x;window", t.Listener.Take()[^1]);
        Assert.True(await Type(t, "/unalias see"));
        Assert.False(await Type(t, "/see x"));
    });

    [Fact]
    public void A_loop_of_own_commands_ends() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out _);
        await Type(t, "/alias one two");
        await Type(t, "/alias two one");
        Assert.False(await Type(t, "/one"));
    });

    [Theory]
    [InlineData("/msg NickServ identify me", "PRIVMSG NickServ :identify me")]
    [InlineData("ns identify me", "PRIVMSG NickServ :identify me")]
    [InlineData("MODE me +x", "MODE me +x")]
    [InlineData("/raw MODE me +x", "MODE me +x")]
    [InlineData("/msg NickServ", "")]
    [InlineData("NOTICE bob :hi there", "NOTICE bob :hi there")]
    [InlineData("PRIVMSG bob :hi there", "PRIVMSG bob :hi there")]
    public void Connect_commands_can_be_typed_like_others(string typed, string sent) => Assert.Equal(sent, ChatNetwork.ConnectLine(typed));

    private static Settings TwoNetworks() => new()
    {
        Networks = [new() { Name = "One", Host = "one.test", Nick = "me" }, new() { Name = "Two", Host = "two.test", Nick = "me", ConnectAtStart = false }],
        Preferences = new Preferences { ChecksLevelFirst = true },
    };

    [Fact]
    public void A_line_in_a_window_is_answered_where_it_is_from() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out _, TwoNetworks());
        var two = t.App.Networks[1];
        var b = two.Open("#b", ConversationKind.Channel);
        b.IsIn = true;
        var window = t.App.AddWindow("bob", Levels.Hilight | Levels.Msgs)!;
        t.App.Preferences.ChatLevels = Levels.None;
        two.Handle(Said("bob", "me: look", "#b") with { MessageId = "1" });
        two.Handle(Said("eve", "psst", "eve") with { MessageId = "2" });
        var lines = window.Lines.Where(l => l.IsChat).ToList();
        Assert.Equal([b, two.Server], lines.Select(l => ChatApp.HomeOf(window, l)));
        Assert.Equal(b, ChatApp.ReplyPlace(window, lines[0]));
        Assert.Equal((two, "eve"), (ChatApp.ReplyPlace(window, lines[1])!.Network, ChatApp.ReplyPlace(window, lines[1])!.Name));

        // It shares its name with a person, whose old messages aren't its own.
        t.App.History.Add(t.Network.Config.Id, "bob", new StoredLine(Noon.AddDays(-1), LineKind.Message, "bob", "secret"));
        Assert.Equal(0, await window.Network.LoadOlderAsync(window));
        Assert.DoesNotContain("secret", Texts(window));
    });

    [Fact]
    public void What_a_window_took_does_not_come_again_from_history() => OneThread.Run(async () =>
    {
        var settings = TwoNetworks();
        await using var t = InChannel(out var a, settings);
        var window = t.App.AddWindow("mentions", Levels.Hilight)!;
        t.Network.Handle(Said("ann", "hello") with { MessageId = "1" });
        _clock.Advance(TimeSpan.FromMinutes(1));
        var mention = Said("ann", "me: hi") with { MessageId = "2" };
        t.Network.Handle(mention);
        Assert.Equal("2", a.NewestBefore(_clock.GetUtcNow().AddMinutes(1))?.MessageId);
        t.Network.Handle(mention with { IsHistory = true });
        Assert.Equal(["hello"], Texts(a));
        Assert.Equal(["me: hi"], Texts(window));
    });

    [Fact]
    public void Typing_is_heard_in_the_background_unless_turned_off() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a);
        var sounds = 0;
        t.App.Sounded += s => sounds += s == SoundEvent.Typing ? 1 : 0;
        t.App.Preferences.LimitsSounds = false;
        Sounds.Switch(t.App.Preferences.SoundSwitches, SoundEvent.Typing, true);
        (int Spoken, int Played) Heard(string nick)
        {
            _clock.Advance(TimeSpan.FromSeconds(2));
            var (spoken, played) = (t.Listener.Said.Count(s => s.Contains("is typing", StringComparison.Ordinal)), sounds);
            t.Network.Handle(new TypingEvent(new IrcSource(nick, "u", "h"), "#a", Irc.Session.TypingState.Active));
            return (t.Listener.Said.Count(s => s.Contains("is typing", StringComparison.Ordinal)) - spoken, sounds - played);
        }

        t.App.IsActive = true;
        Assert.Equal((1, 1), Heard("ann"));
        t.App.IsActive = false;
        Assert.Equal((1, 1), Heard("bob"));
        Assert.True(await Type(t, "/set speech_typing_background off"));
        Assert.Equal((0, 1), Heard("cat"));
        Assert.True(await Type(t, "/set sound_typing_background off"));
        Assert.Equal((0, 0), Heard("dan"));

        // In front they are as before, and what isn't spoken in the background at all stays quiet.
        t.App.IsActive = true;
        Assert.Equal((1, 1), Heard("eve"));
        Assert.True(await Type(t, "/set speech_typing_background on"));
        t.App.IsActive = false;
        t.App.Preferences.SpeaksInBackground = false;
        Assert.Equal((0, 0), Heard("fay"));
    });

    [Fact]
    public void With_many_people_typing_only_their_number_is_shown() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a);
        string Typing(params string[] nicks)
        {
            foreach (var nick in nicks)
            {
                t.Network.Handle(new TypingEvent(new IrcSource(nick, "u", "h"), "#a", Irc.Session.TypingState.Active));
            }

            return a.TypingText;
        }

        Assert.Equal("ann is typing", Typing("ann"));
        Assert.Equal("ann and bob are typing", Typing("bob"));
        Assert.Equal("5 people are typing", Typing("cat", "dan", "eve"));

        // A change is seen at once, and everyone really is everyone.
        Assert.True(await Type(t, "/set typing_names all"));
        Assert.Equal("ann, bob, cat, dan and eve are typing", a.TypingText);
        Assert.True(await Type(t, "/set typing_names 4"));
        Assert.Equal("5 people are typing", a.TypingText);
        Assert.False(await Type(t, "/set typing_names some"));
        Assert.Equal(4, t.App.Preferences.MostTypingNames);
    });

    [Fact]
    public void Ignoring_some_lines_leaves_the_rest_alone() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a);
        Assert.True(await Type(t, "/ignore ann JOINS PARTS"));
        t.Network.Handle(new TypingEvent(new IrcSource("ann", "u", "h"), "#a", Irc.Session.TypingState.Active));
        Assert.NotEmpty(a.TypingText);
        Assert.True(await Type(t, "/ignore eve PUBLIC -pattern cats"));
        Assert.True(await Type(t, "/ignore eve PUBLIC -pattern dogs"));
        Assert.Equal(3, t.Network.Config.Ignored.Count);
        Assert.False(await Type(t, "/ignore bob -JOINS"));
        Assert.False(await Type(t, "/ignore bob NONE"));
        Assert.True(await Type(t, "/unignore eve"));
        Assert.Equal(["ann JOINS PARTS"], t.Network.Config.Ignored);
    });

    [Fact]
    public void A_window_outlives_the_network_it_was_for() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out _, TwoNetworks());
        var window = t.App.AddWindow("notes", Levels.SNotes, t.App.Networks[1])!;
        t.App.Current = window;
        Assert.False(t.App.Networks[1].IsShown);
        await t.App.RemoveNetworkAsync(t.App.Networks[1], forgetsHistory: false);
        Assert.Equal(window, t.App.Current);
        Assert.Equal(t.Network, window.Network);
        t.Network.Handle(Said("s", "notice", where: null, MessageKind.Notice));
        Assert.Equal(["notice"], Texts(window));
    });

    [Fact]
    public void Private_lines_replayed_into_a_window_are_unread_when_new() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out _);
        t.App.Preferences.ChatLevels = Levels.None;
        var window = t.App.AddWindow("private", Levels.Msgs)!;
        t.App.Current = t.Network.Server;
        t.Network.SeenBefore = Noon;
        t.Network.Handle(Said("bob", "old", "bob") with { IsHistory = true, Time = Noon.AddMinutes(-5) });
        t.Network.Handle(Said("bob", "new", "bob") with { IsHistory = true, Time = Noon.AddMinutes(5) });
        Assert.Equal(1, window.Unread);
    });

    [Fact]
    public void Lists_bans_where_they_belong() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a);
        t.Network.Handle(new ChannelListEvent("#a", 'b', [new("*!*@bad.test", "ann!u@h", null), new("eve!*@*", null, null)]));
        t.Network.Handle(new ChannelListEvent("#a", 'q', []));
        Assert.Equal(["1. *!*@bad.test, by ann", "2. eve!*@*", "#a: 2 bans", "#a: no quiets"], Texts(a));
        Assert.Equal(["#a: 2 bans", "#a: no quiets"], t.Listener.Take());
    });

    [Fact]
    public void A_network_renamed_on_the_bouncer_keeps_its_entry() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out _);
        t.Network.Config.Bouncer = BouncerKind.Soju;
        BouncerNetworkEvent Named(string name) => new(new BouncerNetwork("42",
            System.Collections.Immutable.ImmutableSortedDictionary<string, string>.Empty.Add("name", name)), false);
        t.Network.Handle(Named("libera"));
        var entry = t.App.AddBouncerNetwork(t.Network, t.Network.BouncerNetworks["42"]);
        Assert.Equal("42", entry.Config.BouncerNetworkId);
        t.Network.Handle(Named("Libera.Chat"));
        Assert.Equal("Libera.Chat", entry.Config.BouncerNetwork);
    });

    [Fact]
    public void Says_again_what_was_said_last_and_channel_names_as_words() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out _);
        t.App.Preferences.SpeaksPlainNames = true;
        t.App.Preferences.SpeaksOtherChannels = true;
        t.Network.Open("#my_cats", ConversationKind.Channel);
        t.Network.Handle(Said("ann", "hi", "#my_cats"));
        t.App.Announcer.Repeat();
        t.App.Announcer.Repeat();
        Assert.Equal(["ann on my cats: hi", "! ann on my cats: hi", "! ann on my cats: hi"], t.Listener.Take());
    });

    [Fact]
    public void Reads_the_conversations_that_were_chosen() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out _);
        t.Network.Open("#b", ConversationKind.Channel);
        t.Network.Handle(new ReadyEvent());
        _clock.Advance(TimeSpan.FromSeconds(30));
        List<string> Heard()
        {
            t.Listener.Take();
            t.Network.Handle(Said("ann", "here"));
            t.Network.Handle(Said("ann", "there", "#b"));
            t.Network.Handle(new ServerReplyEvent(ReplySeverity.Info, "265", [], "5 users online"));
            return [.. t.Listener.Take().Select(s => s.Contains("there", StringComparison.Ordinal) ? "other" : s.Contains("here", StringComparison.Ordinal) ? "current" : "server")];
        }

        Assert.Equal(SpokenPlaces.CurrentAndServers, t.App.Preferences.SpokenPlaces);
        foreach (var (places, heard) in new (SpokenPlaces, string[])[]
        {
            (SpokenPlaces.Current, ["current"]), (SpokenPlaces.CurrentAndServers, ["current", "server"]),
            (SpokenPlaces.All, ["current", "other", "server"]), (SpokenPlaces.AllButServers, ["current", "other"]),
        })
        {
            t.App.Preferences.SpokenPlaces = places;
            Assert.Equal(places, t.App.Preferences.SpokenPlaces);
            Assert.Equal(heard, Heard());
        }

        // What was chosen for one conversation goes first.
        t.Network.Server.SpeaksWhenNotOpen = true;
        Assert.Contains("server", Heard());
        t.App.Preferences.SpokenPlaces = SpokenPlaces.All;
        t.Network.Server.SpeaksWhenNotOpen = false;
        Assert.DoesNotContain("server", Heard());

        // Mentions are heard whatever was chosen.
        t.App.Preferences.SpokenPlaces = SpokenPlaces.Current;
        t.Network.Handle(Said("ann", "me!", "#b"));
        Assert.Equal(["ann on #b: me!"], t.Listener.Take());
    });
}
