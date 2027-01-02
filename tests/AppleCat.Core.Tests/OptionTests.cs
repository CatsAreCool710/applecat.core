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

using System.Reflection;
using System.Text.Json;
using AppleCat.Core;

namespace AppleCat.Core.Tests;

/// <summary>Everything that can be set in a window can be set by typing.</summary>
public class OptionTests
{
    /// <summary>What to try with each setting, so that some of it is taken by any kind.</summary>
    private static readonly string[] _tries =
        ["60", "on", "off", "2", "7", "30", "450", "0.5", "x", "ALL -JOINS", "HH:mm", "#112233", "a; b", "50%", "Arial", "+i", @"C:\x", "/x", "/say x", "1000-2000", "https://example.org/x", "utf-8", "%Y.log", "{message} from {nick}",
         "1200-2000", "120", "/!", "custom nick", "ann = red", string.Concat(Enumerable.Repeat("ab", 32)), typeof(OptionTests).Assembly.Location, Path.Combine(AppContext.BaseDirectory, "Sounds", "mention.wav")];

    /// <summary>The names of the properties that some setting changes.</summary>
    private static HashSet<string> Changed<T>(IEnumerable<NamedSetting<T>> settings) where T : new()
    {
        var properties = typeof(T).GetProperties().Where(p => p is { CanRead: true, CanWrite: true } && p.SetMethod!.IsPublic).ToList();
        string Of(PropertyInfo p, T its) => JsonSerializer.Serialize(p.GetValue(its), p.PropertyType);
        var changed = new HashSet<string>();
        foreach (var setting in settings)
        {
            foreach (var value in setting.Choices.Concat(_tries).Append(""))
            {
                var its = new T();
                if (its is Preferences preferences)
                {
                    // The proxy can't be turned on without one.
                    preferences.ProxyHost = "proxy.test";
                }

                var before = properties.ConvertAll(p => Of(p, its));
                setting.Write(its, value);
                changed.UnionWith(properties.Where((p, i) => Of(p, its) != before[i]).Select(p => p.Name));
            }
        }

        return changed;
    }

    private static List<string> Missing<T>(HashSet<string> changed, params string[] others) =>
        [.. typeof(T).GetProperties().Where(p => p is { CanRead: true, CanWrite: true } && p.SetMethod!.IsPublic).Select(p => p.Name).Except(changed).Except(others).Order(StringComparer.Ordinal)];

    [Theory]
    [InlineData("http://example.org", false)]
    [InlineData("https://example.org", true)]
    [InlineData("", true)]
    public void The_site_chosen_for_uploads_is_one_that_can_be_used(string text, bool works)
    {
        var option = Options.Program.Single(o => o.Name == "upload_site");
        var p = new Preferences { UploadSite = "https://previous.test" };
        var why = option.Write(p, text);
        Assert.Equal(works, why is null);
        if (!works)
        {
            Assert.Contains("https", why, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Equal(works ? text : "https://previous.test", p.UploadSite);
    }

    [Theory]
    [InlineData("utf-8", true)]
    [InlineData("cp1251", true)]
    [InlineData("nonsense", false)]
    [InlineData("", true)]
    public void The_chosen_encoding_is_one_that_can_be_used(string text, bool works)
    {
        var option = Options.Network.Single(o => o.Name == "encoding");
        var config = new NetworkConfig { OldEncoding = "utf-8" };
        var why = option.Write(config, text);
        Assert.Equal(works, why is null);
        if (!works)
        {
            Assert.Contains("encoding", why, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Equal(works ? text : "utf-8", config.OldEncoding);
    }

    [Theory]
    [InlineData("cp1251", 1251)]
    [InlineData("CP1251", 1251)]
    [InlineData("windows-1251", 1251)]
    [InlineData("utf-8", 65001)]
    public void The_network_uses_the_encoding_chosen_by_name(string name, int code) =>
        Assert.Equal(code, ChatNetwork.EncodingOf(name).CodePage);

    [Fact]
    public void The_network_window_refuses_an_encoding_that_is_not_available()
    {
        var config = new NetworkConfig { Host = "irc.example.org", Nick = "me", OldEncoding = "nonsense" };
        Assert.Equal(nameof(config.OldEncoding), NetworkEdits.WhyNot(config, false)?.Field);
    }

    [Theory]
    [InlineData("/set")]
    [InlineData("/network set")]
    [InlineData("/chanset")]
    public void Each_list_of_levels_can_be_turned_off_and_put_back(string command) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var cats = t.Network.Open("#cats", ConversationKind.Channel);
        async Task Try<T>(IEnumerable<NamedSetting<T>> settings, Func<T> read)
        {
            foreach (var option in settings.Where(o => o.TakesLevels))
            {
                var usual = option.Read(read());
                async Task Set(string what) => Assert.True(await Commands.TypedAsync(t.App, cats, command + " " + what), t.App.Announcer.Last);
                await Set(option.Name + " ALL");
                Assert.Equal("ALL", option.Read(read()));
                await Set("-clear " + option.Name);
                Assert.Equal("NONE", option.Read(read()));
                await Set("-default " + option.Name);
                Assert.Equal(usual, option.Read(read()));
            }
        }

        if (command == "/set")
        {
            await Try(Options.Program, () => t.App.Preferences);
        }
        else if (command == "/network set")
        {
            await Try(Options.Network, () => t.Network.Config);
        }
        else
        {
            await Try(Options.Here, () => cats);
        }
    });

    [Fact]
    public void A_network_can_clear_and_restore_the_levels_it_gets_from_the_program() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        async Task Type(string text) => Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, text), t.App.Announcer.Last);
        await Type("/set autocreate_query_level MSGS");
        await Type("/network set -clear autocreate_query_level");
        Assert.Equal(Levels.None, t.Network.Preferences.ChatLevels);
        await Type("/network set -default autocreate_query_level");
        Assert.Equal(Levels.Msgs, t.Network.Preferences.ChatLevels);
        Assert.DoesNotContain("autocreate_query_level", t.Network.Config.Own.Keys);
    });

    [Fact]
    public void Clear_and_default_can_come_after_the_name_too() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var cats = t.Network.Open("#cats", ConversationKind.Channel);
        async Task Type(string text) => Assert.True(await Commands.TypedAsync(t.App, cats, text), t.App.Announcer.Last);
        await Type("/set away_nick $N|away");
        await Type("/set away_nick -CLEAR");
        Assert.Empty(t.App.Preferences.AwayNick);
        await Type("/network set away_nick ${N}_out");
        await Type("/network set away_nick -default");
        Assert.Empty(t.Network.Config.AwayNick);
        await Type("/chanset #cats levels ALL");
        await Type("/chanset #cats levels -clear");
        Assert.Equal(Levels.None, cats.Levels);
        await Type("/chanset #cats levels -default");
        Assert.Null(cats.Config!.Levels);
        await Type("/set away_message -clear tomorrow");
        Assert.Equal("-clear tomorrow", t.App.Preferences.AwayMessage);
    });

    [Theory]
    [InlineData("/set")]
    [InlineData("/network set")]
    public void An_away_nick_must_still_be_a_nick(string command) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Task<bool> Type(string nick) => Commands.TypedAsync(t.App, t.Network.Server, command + " away_nick " + nick);
        Assert.True(await Type("${N}|away"));
        Assert.True(await Type("$N_afk"));
        foreach (var wrong in new[] { "-lunch", "5$N", "#ann", "ann,ben", "${N}:away", "ann!user", "ann@host" })
        {
            Assert.False(await Type(wrong), wrong);
        }

        Assert.Equal("$N_afk", command == "/set" ? t.App.Preferences.AwayNick : t.Network.Config.AwayNick);
    });

    [Theory]
    [InlineData("/set", "$K")]
    [InlineData("/set", "$notset")]
    [InlineData("/network set", "$K")]
    [InlineData("/network set", "$notset")]
    public void Variables_in_an_away_nick_must_be_known_and_fit(string command, string wrong) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.App.AddVariable("my", "suffix", "The end of a nick", () => "out", this);
        Task<bool> Type(string nick) => Commands.TypedAsync(t.App, t.Network.Server, command + " away_nick " + nick);
        Assert.True(await Type("$N|${my.suffix}"));
        Assert.Equal("me|out", t.Network.AwayNick.Of("me"));
        Assert.False(await Type(wrong));
        Assert.Equal("me|out", t.Network.AwayNick.Of("me"));
    });

    [Fact]
    public void Network_speech_levels_go_back_to_following_the_program() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        async Task Type(string text) => Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, text), t.App.Announcer.Last);
        await Type("/set speech_levels MSGS");
        await Type("/network set -clear speech_levels");
        Assert.Equal(Levels.None, t.Network.SpokenLevels);
        await Type("/network set -default speech_levels");
        Assert.Equal(Levels.Msgs, t.Network.SpokenLevels);
        await Type("/set speech_levels JOINS");
        Assert.Equal(Levels.Joins, t.Network.SpokenLevels);
    });

    [Fact]
    public void A_buffer_follows_later_changes_after_its_own_setting_is_put_back() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var cats = t.Network.Open("#cats", ConversationKind.Channel);
        async Task Type(string text) => Assert.True(await Commands.TypedAsync(t.App, cats, text), t.App.Announcer.Last);
        await Type("/chanset speech_not_open on");
        await Type("/chanset #cats smart_filter on");
        await Type("/set smart_filter on");
        await Type("/chanset -default smart_filter");
        await Type("/chanset -default speech_not_open");
        await Type("/set smart_filter off");
        Assert.False(cats.HidesIdleTraffic);
        Assert.Null(cats.Config!.HidesIdleTraffic);
        Assert.Null(cats.IsAskedWhenNotOpen);
        await Type("/set window_default_level JOINS");
        await Type("/chanset levels ALL");
        await Type("/chanset -default levels");
        Assert.Null(cats.Config.Levels);
        Assert.Equal(Levels.Joins, cats.Levels);
        await Type("/set window_default_level MSGS");
        Assert.Equal(Levels.Msgs, cats.Levels);
        await Type("/chanset log on");
        await Type("/chanset -default log");
        Assert.Null(cats.Config.Logs);
        Assert.False(await Commands.TypedAsync(t.App, cats, "/chanset -default no_such_setting"));
    });

    [Fact]
    public void Every_setting_has_a_command()
    {
        // These have commands of their own: /bind, /log, /ignore, /dnd, /soundprofile, /soundtheme and /colortheme. OfSystem is what one system adds. DeletesClosedHistory is only read from old files.
        Assert.Empty(Missing<Preferences>(
            Changed(Options.Program), "Keys", "CommandKeys", "ExtraLogs", "Ignored", "QuietUntil", "QuietHours", "QuietHoursBegan", "SoundsOfPeople", "OldPersonSounds", "IsQuietAway", "OwnSoundProfiles", "OfSystem", "SoundTheme", "ColorTheme", "DeletesClosedHistory"));

        // And these /join, /friend, /ignore, /buffer status and /buffer protect. The others are what AppleCat keeps for itself.
        Assert.Empty(Missing<NetworkConfig>(
            Changed(Options.Network), "AlsoSpoken", "Channels", "Friends", "Ignored", "Blocked", "HidesStatus", "ProtectsStatus",
            "Id", "BouncerNetworkId", "CaseMapping", "ChatsSeenUpTo", "SeenUpTo", "Conversations", "KnownLogin", "NickServAddress", "OldAddressKind", "OldLocalAddress", "OldUseProxy", "OtrChats", "OtrFingerprint", "OtrInstance", "OtrKeys", "Requests", "TimedModes", "ToldOfPassword"));
    }

    [Theory]
    [InlineData(null, "0.1.0-dev.57", true)]
    [InlineData(null, "0.1.0", false)]
    [InlineData(UpdateChannel.Stable, "0.1.0-dev.57", false)]
    [InlineData(UpdateChannel.Dev, "0.1.0", true)]
    public void Updates_are_of_the_kind_that_is_installed_or_was_chosen(UpdateChannel? chosen, string version, bool takesDev) =>
        Assert.Equal(takesDev, new Preferences { UpdateChannel = chosen }.TakesDev(version));

    [Fact]
    public void A_system_can_have_settings_of_its_own() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.App.Current = t.Network.Server;
        var its = t.App.Preferences;
        var choice = Options.OfSystem("tests", "speech_through", "What speaks", "auto", "orca", "fenrir");
        var text = Options.OfSystem("tests", "speech_socket", "Where it listens");
        Assert.Equal("speech_through is auto, orca or fenrir", choice.Write(its, "radio"));
        Task<bool> Type(string line) => Commands.TypedAsync(t.App, t.Network.Server, line);
        Assert.False(await Type("/set speech_through fenrir"));

        t.App.SystemSettings = [choice, text, Options.OfSystem("tests", "speech_loud", "Speaks louder", "off", "on")];
        Assert.False(await Type("/set speech_through radio"));
        Assert.True(await Type("/set speech_through Fenrir"));
        Assert.True(await Type("/set speech_socket /run/one.sock"));
        Assert.True(await Type("/toggle speech_loud"));
        Assert.Equal(["fenrir", "/run/one.sock", "on"], t.App.SystemSettings.Select(o => o.Read(its.Copy())));

        // What a text says is left out of the report, as with others.
        var report = DebugReport.Of(t.App, "");
        Assert.Contains("speech_through: fenrir", report, StringComparison.Ordinal);
        Assert.Contains("speech_socket: changed", report, StringComparison.Ordinal);
        var completion = Completion.Start(t.Network.Server, "/set -section tes", 17)!;
        completion.Move(1);
        Assert.StartsWith("tests", completion.Chosen, StringComparison.Ordinal);

        Assert.True(await Type("/set -default speech_through"));
        Assert.True(await Type("/toggle speech_loud"));
        Assert.Null(text.Write(its, ""));
        Assert.Empty(its.OfSystem);
        its.OfSystem["speech_through"] = "gone since";
        Assert.Equal("auto", choice.Read(its));
    });

    [Fact]
    public void The_update_channel_is_set_by_name()
    {
        var its = new Preferences();
        var setting = Options.Program.First(s => s.Name == "update_channel");
        Assert.Null(setting.Write(its, "stable"));
        Assert.Equal((UpdateChannel.Stable, "stable"), (its.UpdateChannel, setting.Read(its)));
        Assert.Null(setting.Write(its, "dev"));
        Assert.Equal("dev", setting.Read(its));
        Assert.NotNull(setting.Write(its, "newest"));
    }
}
