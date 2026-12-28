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
        ["on", "off", "2", "7", "30", "450", "0.5", "x", "ALL -JOINS", "HH:mm", "#112233", "a; b", "50%", "Arial", "+i", @"C:\x", "/x", "/say x", "1000-2000", "https://example.org/x", "%Y.log", "{message} from {nick}",
         "1200-2000", "120", string.Concat(Enumerable.Repeat("ab", 32)), typeof(OptionTests).Assembly.Location];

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
                var before = properties.ConvertAll(p => Of(p, its));
                setting.Write(its, value);
                changed.UnionWith(properties.Where((p, i) => Of(p, its) != before[i]).Select(p => p.Name));
            }
        }

        return changed;
    }

    private static List<string> Missing<T>(HashSet<string> changed, params string[] others) =>
        [.. typeof(T).GetProperties().Where(p => p is { CanRead: true, CanWrite: true } && p.SetMethod!.IsPublic).Select(p => p.Name).Except(changed).Except(others).Order(StringComparer.Ordinal)];

    [Fact]
    public void Every_setting_has_a_command()
    {
        // These have commands of their own: /bind, /log, /ignore, /dnd, /soundprofile and /soundtheme. Own is what one system adds. DeletesClosedHistory is only read from old files.
        Assert.Empty(Missing<Preferences>(
            Changed(Options.Program), "Keys", "CommandKeys", "ExtraLogs", "Ignored", "QuietUntil", "QuietHours", "QuietHoursBegan", "SoundsOfPeople", "OldPersonSounds", "IsQuietAway", "OwnSoundProfiles", "Own", "SoundTheme", "DeletesClosedHistory"));

        // And these /join, /friend and /ignore. The others are what AppleCat keeps for itself.
        Assert.Empty(Missing<NetworkConfig>(
            Changed(Options.Network), "AlsoSpoken", "Channels", "Friends", "Ignored",
            "Id", "BouncerNetworkId", "CaseMapping", "ChatsSeenUpTo", "SeenUpTo", "Conversations", "NickServAddress", "OtrFingerprint", "OtrInstance", "OtrKeys", "Requests", "TimedModes"));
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
        var usual = DebugReport.Of(t.App, "");
        t.App.OwnSettings = [new("own_speech", "Speaks through", ["reader", "service"], p => p.Own.GetValueOrDefault("test.speech", "reader"), (p, v) =>
        {
            if (v is not ("reader" or "service"))
            {
                return "reader or service";
            }

            p.Own["test.speech"] = v;
            return null;
        }) { Section = "tests" }];
        Task<bool> Type(string text) => Commands.TypedAsync(t.App, t.Network.Server, text);

        Assert.DoesNotContain("own_speech", usual, StringComparison.Ordinal);
        Assert.False(await Type("/set own_speech nothing"));
        Assert.True(await Type("/set own_speech service"));
        Assert.Equal("service", t.App.Preferences.Own["test.speech"]);
        Assert.Contains("own_speech: service", DebugReport.Of(t.App, ""), StringComparison.Ordinal);
        var completion = Completion.Start(t.Network.Server, "/set -section te", 16)!;
        completion.Move(1);
        Assert.StartsWith("tests", completion.Chosen, StringComparison.Ordinal);
        Assert.Equal("service", t.App.Preferences.Copy().Own["test.speech"]);
        Assert.True(await Type("/set -default own_speech"));
        Assert.Equal("reader", t.App.OwnSettings[0].Read(t.App.Preferences));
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
