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

public sealed class StoreTests : IDisposable
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
    private readonly string _folder = Directory.CreateTempSubdirectory("applecat-test-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static StoredLine Line(int minute, string text, string? id = null, string sender = "ann") =>
        new(Noon.AddMinutes(minute), LineKind.Message, sender, text, id);

    [Fact]
    public void Settings_come_back_as_they_were()
    {
        var store = new SettingsStore(_folder);
        var settings = new Settings();
        settings.Networks.Add(new NetworkConfig { Name = "Net", Host = "irc.example.org", Nick = "ann", Channels = [new() { Name = "#cats", HasKey = true }] });
        settings.Preferences.Theme = ThemeChoice.Dark;
        settings.Preferences.Keys["next"] = "Ctrl+N";
        settings.Preferences.SpokenLevels = Levels.All & ~Levels.Joins;
        settings.Preferences.SoundSwitches[SoundEvent.Join] = false;
        settings.Preferences.SoundFiles[SoundEvent.OwnMessage] = "mine.wav";
        settings.Windows.Add(new WindowConfig { Name = "calls", Levels = Levels.Hilight | Levels.Msgs, Number = 9 });
        settings.Networks[0].Ignored.Add("bob JOINS PARTS");
        settings.Aliases["wii"] = "whois $0 $0";
        store.Save(settings);
        store.Save(settings);
        var back = new SettingsStore(_folder).Load();
        Assert.Equal("#cats", back.Networks[0].Channels[0].Name);
        Assert.Equal(settings.Networks[0].Id, back.Networks[0].Id);
        Assert.Equal((ThemeChoice.Dark, "Ctrl+N"), (back.Preferences.Theme, back.Preferences.Keys["next"]));
        Assert.True(double.IsNaN(back.Window.Left));
        Assert.Equal(Levels.All & ~Levels.Joins, back.Preferences.SpokenLevels);
        Assert.False(back.Preferences.SoundSwitches[SoundEvent.Join]);
        Assert.Equal("mine.wav", back.Preferences.SoundFiles[SoundEvent.OwnMessage]);
        Assert.Equal((Levels.Hilight | Levels.Msgs, 9), (back.Windows[0].Levels, back.Windows[0].Number));
        Assert.Equal("whois $0 $0", back.Aliases["wii"]);
        var text = File.ReadAllText(Path.Combine(_folder, "settings.json"));
        Assert.Contains("\"ALL -JOINS\"", text, StringComparison.Ordinal);
        Assert.Contains("\"MSGS HILIGHT\"", text, StringComparison.Ordinal);
    }

    [Fact]
    public void The_common_networks_are_there_once_and_stay_away_when_removed()
    {
        var store = new SettingsStore(_folder);
        var settings = store.Load();
        Assert.Equal(
            ["Stormux", "AfterNET", "Libera.Chat", "Rizon", "Undernet", "EFnet", "QuakeNet", "DALnet"], settings.Networks.Select(n => n.Name));
        Assert.All(settings.Networks, n => Assert.Equal((6697, true, false, ""), (n.Port, n.UseTls, n.ConnectAtStart, n.Nick)));
        settings.Networks.RemoveRange(1, 7);
        store.Save(settings);
        Assert.Equal(["Stormux"], new SettingsStore(_folder).Load().Networks.Select(n => n.Name));
    }

    [Fact]
    public void Settings_from_before_the_common_networks_get_them_without_doubles()
    {
        var store = new SettingsStore(_folder);
        store.Save(new Settings { Networks = [new NetworkConfig { Name = "Mine", Host = "IRC.libera.chat", Nick = "ann" }] });
        var networks = new SettingsStore(_folder).Load().Networks;
        Assert.Equal((8, "Mine"), (networks.Count, networks[0].Name));
        Assert.DoesNotContain(networks, n => n.Name == "Libera.Chat");
    }

    [Fact]
    public void Broken_settings_give_way_to_the_last_good_ones()
    {
        var store = new SettingsStore(_folder);
        store.Save(new Settings { Version = 2, Networks = [new NetworkConfig { Name = "One" }] });
        store.Save(new Settings { Version = 2, Networks = [new NetworkConfig { Name = "Two" }] });
        var path = Path.Combine(_folder, "settings.json");
        File.WriteAllText(path, "{ not json");
        var second = new SettingsStore(_folder);
        Assert.Equal("One", second.Load().Networks[0].Name);
        Assert.NotNull(second.Problem);
        Assert.True(File.Exists(path + ".broken"));

        File.WriteAllText(path, """{ "Version": 2, "Networks": [null, { "Channels": null }], "Preferences": { "TextScale": 1e9 } }""");
        var odd = new SettingsStore(_folder).Load();
        Assert.Empty(Assert.Single(odd.Networks).Channels);
        Assert.Equal(4, odd.Preferences.TextScale);
    }

    [Fact]
    public void Promises_are_remembered()
    {
        var promise = new Irc.Net.SecurePromise(6697, TimeSpan.FromDays(30), Noon.AddDays(30));
        new PromiseStore(_folder).Keep("irc.example.org", promise);
        Assert.Equal(promise, new PromiseStore(_folder).Find("IRC.example.org"));
    }

    [Fact]
    public void History_pages_back_and_keeps_each_message_once() => OneThread.Run(async () =>
    {
        var path = Path.Combine(_folder, "history.db");
        await using (var store = new HistoryStore(path))
        {
            for (var i = 0; i < 10; i++)
            {
                store.Add("n", "#a", Line(i, $"m{i}", $"id{i}"));
                store.Add("n", "#a", Line(i, $"m{i}", $"id{i}"));
            }

            store.Add("n", "#a", Line(10, "no id"));
            store.Add("n", "#a", Line(10, "no id"));
            store.Add("n", "#b", Line(20, "other"));
            store.Add("other", "#a", Line(30, "other"));
        }

        await using var again = new HistoryStore(path);
        var last = await again.LatestAsync("n", "#a", 4);
        Assert.Equal(["m7", "m8", "m9", "no id"], last.Select(l => l.Text));
        var before = await again.LatestAsync("n", "#a", 100, last[0]);
        Assert.Equal(["m0", "m1", "m2", "m3", "m4", "m5", "m6"], before.Select(l => l.Text));
        Assert.Equal(Noon.AddMinutes(20), await again.NewestAsync("n"));
        Assert.Null(await again.NewestAsync("nothing"));
        Assert.Null(again.Problem);
    });

    [Fact]
    public void Searches_whatever_is_typed() => OneThread.Run(async () =>
    {
        await using var store = new HistoryStore(null);
        store.Add("n", "#a", Line(1, "The café has cats", "1"));
        store.Add("n", "#b", Line(2, "dogs and cats", "2", "Bob"));
        store.Add("n", "#b", Line(3, "just dogs", "3"));
        async Task<string> Find(string text, string? where = null, string? sender = null) =>
            string.Join('|', (await store.SearchAsync(text, "n", where, sender)).Select(f => f.Line.Text));
        Assert.Equal("dogs and cats|The café has cats", await Find("cat"));
        Assert.Equal("The café has cats", await Find("CATS cafe"));
        Assert.Equal("dogs and cats", await Find("cats", "#b"));
        Assert.Equal("dogs and cats", await Find("dogs", null, "bob"));
        foreach (var odd in new[] { "\"", "* OR", "cats\" OR \"dogs", "NEAR(", "-", "", "text:x", "😺" })
        {
            await Find(odd);
        }

        Assert.Null(store.Problem);
        store.Delete("n", "#b", "2");
        store.Rename("n", "#a", "#c");
        Assert.Equal("The café has cats", await Find("cats", "#c"));
        Assert.True((await store.LatestAsync("n", "#b", 9))[0].IsDeleted);
        store.ForgetBefore(Noon.AddMinutes(2));
        Assert.Equal("", await Find("cats"));
        store.Forget("n", null);
        Assert.Empty(await store.LatestAsync("n", "#b", 9));
    });

    [Fact]
    public void A_history_that_cant_be_opened_is_a_problem_not_a_crash() => OneThread.Run(async () =>
    {
        var path = Path.Combine(_folder, "history.db");
        Directory.CreateDirectory(path);
        await using var store = new HistoryStore(path);
        store.Add("n", "#a", Line(1, "x"));
        Assert.Empty(await store.LatestAsync("n", "#a", 5));
        Assert.NotNull(store.Problem);
    });
}
