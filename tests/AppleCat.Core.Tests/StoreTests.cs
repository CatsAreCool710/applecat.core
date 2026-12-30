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
        Assert.Equal(CommonNetworks.Count, settings.Networks.Count);
        Assert.Equal(settings.Networks.OrderBy(n => n.Name, StringComparer.OrdinalIgnoreCase), settings.Networks);
        Assert.Equal(settings.Networks.Count, settings.Networks.DistinctBy(n => n.Host).DistinctBy(n => n.Name.ToUpperInvariant()).Count());
        Assert.All(settings.Networks, n => Assert.Equal((n.UseTls ? 6697 : 6667, false, "", UriHostNameType.Dns), (n.Port, n.ConnectAtStart, n.Nick, Uri.CheckHostName(n.Host))));
        Assert.All(new[] { "Libera.Chat", "OFTC", "Rizon", "Stormux" }, name => Assert.True(settings.Networks.Single(n => n.Name == name).UseTls));
        settings.Networks.RemoveAll(n => n.Name != "Stormux");
        store.Save(settings);
        Assert.Equal(["Stormux"], new SettingsStore(_folder).Load().Networks.Select(n => n.Name));
    }

    [Fact]
    public void Who_goes_away_is_told_only_when_the_user_wants_it()
    {
        // The last version turned it on by itself. Before that, only the user did.
        foreach (var (version, isKept) in new[] { (6, true), (7, false), (8, true) })
        {
            new SettingsStore(_folder).Save(new Settings { Version = version, Preferences = new Preferences { ShowsAway = true } });
            Assert.Equal(isKept, new SettingsStore(_folder).Load().Preferences.ShowsAway);
        }

        Assert.False(new Preferences().ShowsAway);
    }

    [Fact]
    public void The_longer_list_is_added_once_and_mends_what_never_connected()
    {
        // As the first list was, without DALnet, which the user removed.
        var store = new SettingsStore(_folder);
        store.Save(new Settings
        {
            Version = 5,
            Networks =
        [
            new() { Name = "Work", Host = "irc.oftc.net", Nick = "ann" }, new() { Name = "QuakeNet", Host = "irc.quakenet.org", ConnectAtStart = false },
            new() { Name = "Undernet", Host = "irc.undernet.org", ConnectAtStart = false, Account = "ann" }, new() { Name = "Rizon", Host = "irc.rizon.net", ConnectAtStart = false },
        ]
        });
        var read = store.Load();
        Assert.Equal(["Work", "QuakeNet", "Undernet", "Rizon", "2600net"], read.Networks.Take(5).Select(n => n.Name));
        Assert.Equal((false, 6667), (read.Networks[1].UseTls, read.Networks[1].Port));
        Assert.Equal((true, 6697), (read.Networks[2].UseTls, read.Networks[2].Port));
        Assert.True(read.Networks[3].UseTls);
        Assert.DoesNotContain(read.Networks, n => n.Name is "DALnet" or "OFTC");
        Assert.Contains(read.Networks, n => n.Name == "hackint");
        read.Networks.RemoveRange(1, read.Networks.Count - 1);
        store.Save(read);
        Assert.Equal(["Work"], new SettingsStore(_folder).Load().Networks.Select(n => n.Name));
    }

    [Fact]
    public void The_list_can_have_only_the_networks_in_use() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(settings: new Settings
        {
            Networks =
        [
            new() { Name = "Rizon", Host = "irc.rizon.net", ConnectAtStart = false }, new() { Name = "Mine", Host = "irc.test", ConnectAtStart = false },
            new() { Name = "OFTC", Host = "irc.oftc.net", ConnectAtStart = false }, new() { Name = "Libera.Chat", Host = "irc.libera.chat", ConnectAtStart = false, Login = LoginKind.Password },
        ]
        });
        Assert.Equal(4, t.App.ListedNetworks.Count);
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/set networks_used_only on"));
        Assert.Equal(["Mine", "Libera.Chat"], t.App.ListedNetworks.Select(n => n.Title));

        // Past the one that isn't listed.
        Assert.True(t.App.MoveListedNetwork(t.App.ListedNetworks[1], -1));
        Assert.Equal(["Rizon", "Libera.Chat", "Mine", "OFTC"], t.App.Networks.Select(n => n.Title));
        Assert.False(t.App.MoveListedNetwork(t.App.ListedNetworks[0], -1));
    });

    [Fact]
    public void Settings_from_before_the_common_networks_get_them_without_doubles()
    {
        var store = new SettingsStore(_folder);
        store.Save(new Settings { Networks = [new NetworkConfig { Name = "Mine", Host = "IRC.libera.chat", Nick = "ann" }] });
        var networks = new SettingsStore(_folder).Load().Networks;
        Assert.Equal((CommonNetworks.Count, "Mine"), (networks.Count, networks[0].Name));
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

        File.WriteAllText(path, """{ "Version": 6, "Networks": [null, { "Channels": null }], "Preferences": { "TextScale": 1e9 } }""");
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
    public void A_message_can_be_added_again_while_the_old_one_is_going() => OneThread.Run(async () =>
    {
        await using var history = new HistoryStore(null);
        for (var i = 0; i < 12000; i++)
        {
            history.Add("n", "#old", Line(i, $"outgoing {i}"));
        }

        history.Add("n", "#old", Line(0, "first", "id"));
        history.Add("n", "#old", Line(1, "earlier", "echo"));
        var forgotten = history.ForgetAsync("n", "#old");
        history.Add("n", "#old", Line(11999, "outgoing 11999"));
        history.Add("n", "#old", Line(0, "replacement", "id"));
        var sent = Line(2, "sent");
        history.Add("n", "#old", sent);
        history.Confirm("n", "#old", sent, Noon.AddMinutes(3), "echo");
        Assert.Equal(12002, await forgotten.WaitAsync(TimeSpan.FromSeconds(45)));
        await history.FinishForgettingAsync().WaitAsync(TimeSpan.FromSeconds(45));
        var left = await history.LatestAsync("n", "#old", 5);
        Assert.Equal(["replacement", "sent", "outgoing 11999"], left.Select(l => l.Text));
        Assert.Equal("echo", left[1].MessageId);
    });

    [Fact]
    public void A_large_deletion_leaves_time_to_keep_new_messages() => OneThread.Run(async () =>
    {
        var path = Path.Combine(_folder, "history.db");
        var history = new HistoryStore(path);
        await using (history)
        {
            for (var i = 0; i < 60000; i++)
            {
                history.Add("n", "#old", Line(i, $"vanishedword {i} some words in the old message"));
            }

            history.Add("n", "#other", Line(0, "here"));
            await history.ReadyAsync().WaitAsync(TimeSpan.FromMinutes(2));
            var forgotten = history.ForgetAsync("n", "#old");
            for (var i = 0; i < 50; i++)
            {
                history.Add("n", "#old", Line(i, $"new message {i}"));
            }

            var other = history.LatestAsync("n", "#other", 1);
            Assert.Equal("here", Assert.Single(await other.WaitAsync(TimeSpan.FromSeconds(1))).Text);
            Assert.Equal(60000, await forgotten.WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.Equal(50, (await history.LatestAsync("n", "#old", 100)).Length);
            Assert.Empty(await history.SearchAsync("vanishedword"));
            Assert.Equal(50, (await history.ListAsync()).Single(s => s.Name == "#old").Count);
            await history.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        }

        await using var again = new HistoryStore(path);
        Assert.Equal(50, (await again.LatestAsync("n", "#old", 100)).Length);
        Assert.Empty(await again.SearchAsync("vanishedword"));
        await again.FinishForgettingAsync().WaitAsync(TimeSpan.FromMinutes(2));
        Assert.Empty(await again.SearchAsync("vanishedword"));
        await again.DisposeAsync();
        Assert.Equal(-1, File.ReadAllBytes(path).AsSpan().IndexOf("vanishedword"u8));
        Assert.Null(again.Problem);
    });

    [Theory]
    [InlineData(10, false)]
    [InlineData(5, false)]
    [InlineData(5, true)]
    public void The_size_limit_deletes_only_the_number_shown(int megabytes, bool longerAtEnd) => OneThread.Run(async () =>
    {
        var path = Path.Combine(_folder, "history.db");
        var bytes = megabytes * 1024L * 1024L;
        await using (var history = new HistoryStore(path))
        {
            for (var i = 0; i < 60000; i++)
            {
                var message = longerAtEnd && i >= 59000 ? new string('x', 2200) : "some words of an ordinary message";
                history.Add("n", "#a", Line(i, $"{i} {message}"));
            }

            var count = await history.CountForgottenAsync(null, null, bytes).WaitAsync(TimeSpan.FromMinutes(2));
            Assert.True(count > 0);
            history.ShrinkTo(bytes);
            // Housekeeping can run again while the first deletion is still in progress.
            history.ShrinkTo(bytes);
            var left = Assert.Single(await history.ListAsync().WaitAsync(TimeSpan.FromMinutes(2)));
            Assert.Equal(count, 60000 - left.Count);
            Assert.Equal(Noon.AddMinutes(59999), left.Last);
            await history.FinishForgettingAsync().WaitAsync(TimeSpan.FromMinutes(2));
        }

        Assert.InRange(new FileInfo(path).Length, bytes * 85 / 100, bytes * 105 / 100);
    });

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
