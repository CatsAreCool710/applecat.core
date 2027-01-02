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

using System.Globalization;
using AppleCat.Core;
using AppleCat.Irc.Session;
using Microsoft.Extensions.Time.Testing;

namespace AppleCat.Core.Tests;

public sealed class StoreTests : IDisposable
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
    private readonly string _folder = Directory.CreateTempSubdirectory("applecat-test-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static StoredLine Line(int minute, string text, string? id = null, string sender = "ann") =>
        new(Noon.AddMinutes(minute), LineKind.Message, sender, text, id);

    [Fact]
    public async Task Whatever_keeps_the_history_from_opening_is_told_and_nothing_waits_for_it()
    {
        // As when the library of SQLite is missing, which is no error of SQLite's own.
        await using var store = new HistoryStore(null, canSearch: true, () => throw new TypeInitializationException("SQLite", new DllNotFoundException("no e_sqlite3")));
        await store.ReadyAsync().WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        Assert.Equal("Messages can't be kept: no e_sqlite3", store.TakeProblem());
        Assert.Empty(await store.LatestAsync("net", "#a", 10));
    }

    [Fact]
    public void A_network_edit_keeps_what_happened_while_the_window_was_open() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var live = t.Network.Config;
        live.Channels.AddRange([new() { Name = "#first" }, new() { Name = "#removed" }]);
        live.Friends.AddRange(["ann", "bob"]);
        live.Ignored.Add("one");
        var before = live.Copy();
        var after = before.Copy();
        live.Channels.Add(new() { Name = "#invited" });
        live.Channels[0].IsLeft = true;
        live.Friends.Remove("ann");
        live.Friends.Add("bea");
        live.Ignored.Add("two");
        live.RealName = "My name";
        NetworkEdits.SetJoinsOnConnect(live, "#first", false);
        after.Name = "Edited";
        after.Channels.RemoveAt(1);
        after.Channels.Add(new() { Name = "#new" });
        after.Friends.Remove("bob");
        after.Friends.Add("kim");
        after.Ignored[0] = "one JOINS";
        NetworkEdits.Change(t.Network, before, after, new Dictionary<string, string>());
        var result = t.Network.Config;
        Assert.Equal("Edited", result.Name);
        Assert.Equal("My name", result.RealName);
        Assert.Equal(["#first", "#invited", "#new"], result.Channels.Select(c => c.Name).Order(StringComparer.Ordinal));
        Assert.True(result.Channels[0].IsLeft);
        Assert.False(NetworkEdits.JoinsOnConnect(result, "#first"));
        Assert.Equal(["bea", "kim"], result.Friends.Order(StringComparer.Ordinal));
        Assert.Equal(["one JOINS", "two"], result.Ignored.Order(StringComparer.Ordinal));
    });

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
    public void Going_back_to_the_newest_message_is_turned_on_once()
    {
        var path = Path.Combine(_folder, "settings.json");
        File.WriteAllText(path, """{ "Version": 8, "Preferences": { "ListStartsAtNewest": false } }""");
        Assert.True(new SettingsStore(_folder).Load().Preferences.ListStartsAtNewest);

        // Who turns it off after that keeps it so.
        File.WriteAllText(path, """{ "Version": 9, "Preferences": { "ListStartsAtNewest": false } }""");
        Assert.False(new SettingsStore(_folder).Load().Preferences.ListStartsAtNewest);
    }

    [Fact]
    public void Promises_are_remembered()
    {
        var promise = new Irc.Net.SecurePromise(6697, TimeSpan.FromDays(30), Noon.AddDays(30));
        new PromiseStore(_folder).Keep("irc.example.org", promise);
        Assert.Equal(promise, new PromiseStore(_folder).Find("IRC.example.org"));
    }

    [Theory]
    [InlineData("history_days")]
    [InlineData("event_days")]
    [InlineData("history_size")]
    [InlineData("log_days")]
    public void A_script_cannot_agree_to_a_shorter_history(string setting) => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: _folder);
        Directory.CreateDirectory(t.App.Extensions.ScriptFolder);
        File.WriteAllText(Path.Combine(t.App.Extensions.ScriptFolder, "changes.js"), $$"""
            applecat.command("shorten", () => {
              try { applecat.set("{{setting}}", "7"); }
              catch (error) { applecat.speak(String(error)); }
            });
            """);
        Assert.Null(t.App.Extensions.Load("changes", isPlugin: false));
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/shorten"));
        Assert.Contains(t.Listener.Said, s => s.Contains($"/set {setting} 7 -yes", StringComparison.Ordinal));
        var p = t.App.Preferences;
        Assert.Equal((0, 0, 0, 0), (p.HistoryDays, p.EventDays, p.HistoryMegabytes, p.LogDays));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Lines_arriving_after_the_question_are_not_part_of_the_answer(bool inSettings) => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: _folder);
        var id = t.Network.Config.Id;
        var old = t.App.Clock.GetUtcNow().AddDays(-10);
        t.App.History.Add(id, "ann", new StoredLine(old, LineKind.Message, "ann", "counted"));
        Assert.False(await Commands.TypedAsync(t.App, t.Network.Server, "/set history_days 7"));
        if (inSettings)
        {
            Assert.Null(await t.App.KeepLessAsync(await t.App.WouldForgetAsync(new HistoryLimits(0, 0, 0, 15))));
        }
        else
        {
            Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/set log_days 15"));
        }

        t.App.History.Add(id, "ann", new StoredLine(old.AddMinutes(1), LineKind.Message, "ann", "just imported"));
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/set history_days 7 -yes"));
        Assert.Equal("just imported", Assert.Single(await t.App.History.LatestAsync(id, "ann", 3)).Text);
    });

    [Theory]
    [InlineData("history_days")]
    [InlineData("event_days")]
    [InlineData("history_size")]
    [InlineData("log_days")]
    public void An_unapproved_limit_is_reported_once_even_after_a_restart(string setting) => OneThread.Run(async () =>
    {
        var first = new Settings { Networks = [new NetworkConfig { Name = "Net", Host = "irc.test", Nick = "me" }] };
        await using (var t = new TestApp(settings: first, folder: _folder))
        {
            var limit = Options.All(t.App).Single(o => o.Name == setting);
            Assert.Null(limit.Write(t.App.Preferences, "7"));
            t.App.ApplyPreferences();
            await t.Until(() => t.Listener.Said.Any(NamesSetting), "the first question", 10);
            t.App.ApplyPreferences();
            Assert.Single(t.Listener.Said, NamesSetting);
            Assert.Equal(new HistoryLimits(0, 0, 0, 0), t.App.Settings.AgreedLimits);
            new SettingsStore(_folder).Save(t.App.Settings);
        }

        var loaded = new SettingsStore(_folder).Load();
        await using var next = new TestApp(settings: loaded, folder: _folder);
        next.App.Preferences.ConnectsAtStart = false;
        await next.App.StartAsync();
        Assert.Single(next.Listener.Said, NamesSetting);
        Assert.True(await Commands.TypedAsync(next.App, next.Network.Server, $"/set {setting} 7 -yes"));
        Assert.Equal(HistoryLimits.Of(next.App.Preferences), next.App.Settings.AgreedLimits);

        bool NamesSetting(string text) => text.Contains($"/set {setting} 7 -yes", StringComparison.Ordinal);
    });

    [Fact]
    public void One_question_counts_each_line_once_and_only_old_files() => OneThread.Run(async () =>
    {
        var now = DateTimeOffset.UtcNow;
        var path = Path.Combine(_folder, "active.txt");
        File.WriteAllText(path, "old log");
        File.SetLastWriteTimeUtc(path, now.AddDays(-10).UtcDateTime);
        File.WriteAllLines(Path.Combine(_folder, "own-logs.txt"), [path]);
        await using var t = new TestApp(folder: _folder);
        var id = t.Network.Config.Id;
        for (var i = 0; i < 4000; i++)
        {
            var age = i < 100 ? 40 : 10;
            t.App.History.Add(id, "ann", new StoredLine(now.AddDays(-age).AddSeconds(i),
                i % 2 == 0 ? LineKind.Traffic : LineKind.Message, "ann", $"{i} {new string('x', 300)}"));
        }

        var change = await t.App.WouldForgetAsync(new HistoryLimits(30, 7, 1, 7));
        Assert.Null(change.Problem);
        Assert.InRange(change.Lines, 2051, 3999);
        Assert.Equal(1, change.Files);
        Assert.Contains("lines of history and 1 log file for good", change.Question, StringComparison.Ordinal);
        File.AppendAllText(path, "more");
        t.App.History.Add(id, "ann", new StoredLine(now.AddDays(-90), LineKind.Message, "ann", "newly imported"));
        Assert.Null(await t.App.KeepLessAsync(change));
        Assert.Equal(4001 - change.Lines, (await t.App.History.ListAsync()).Single(l => l.Name == "ann").Count);
        Assert.True(File.Exists(path));
        Assert.Single(await t.App.History.SearchAsync("newly imported"));
    });

    [Fact]
    public void Changing_two_limits_quickly_still_asks_about_each_one_once() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: _folder);
        var p = t.App.Preferences;
        p.HistoryDays = 7;
        t.App.ApplyPreferences();
        p.EventDays = 2;
        t.App.ApplyPreferences();
        await t.Until(() => t.Listener.Said.Any(s => s.Contains("/set event_days 2 -yes", StringComparison.Ordinal)), "the second question", 10);
        Assert.Single(t.Listener.Said, s => s.Contains("/set history_days 7 -yes", StringComparison.Ordinal));
    });

    [Fact]
    public void Only_one_answer_can_change_the_limits_at_a_time() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: _folder);
        var id = t.Network.Config.Id;
        t.App.History.Add(id, "ann", new StoredLine(t.App.Clock.GetUtcNow().AddDays(-10), LineKind.Message, "ann", "counted"));
        var first = await t.App.WouldForgetAsync(new HistoryLimits(7, 0, 0, 0));
        var other = await t.App.WouldForgetAsync(new HistoryLimits(0, 0, 0, 3));
        var accepting = t.App.KeepLessAsync(first);
        Assert.NotNull(await t.App.KeepLessAsync(other));
        Assert.Null(await accepting);
        Assert.Equal(first.Limits, t.App.Settings.AgreedLimits);
    });

    [Fact]
    public void A_setting_cannot_shorten_history_without_a_decision() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: _folder);
        var id = t.Network.Config.Id;
        t.App.History.Add(id, "ann", new StoredLine(t.App.Clock.GetUtcNow().AddDays(-10), LineKind.Message, "ann", "mine"));
        t.App.Preferences.HistoryDays = 7;
        t.App.ApplyPreferences();
        Assert.Equal(1, await t.App.WouldForgetAsync(7, 0, 0));
        Assert.Single(await t.App.History.LatestAsync(id, "ann", 3));
        await t.Until(() => t.Listener.Said.Any(s => s.Contains("/set history_days 7 -yes", StringComparison.Ordinal)), "the question", 10);
        t.App.ApplyPreferences();
        Assert.Single(t.Listener.Said, s => s.Contains("/set history_days 7 -yes", StringComparison.Ordinal));
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/set history_days 7 -yes"));
        Assert.Empty(await t.App.History.LatestAsync(id, "ann", 3));
    });

    [Fact]
    public void A_failed_count_cannot_take_the_place_of_consent() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: _folder, history: new HistoryStore(_folder));
        await t.App.History.ReadyAsync();
        Assert.NotNull(t.App.History.Problem);
        Assert.False(await Commands.TypedAsync(t.App, t.Network.Server, "/set history_days 7"));
        Assert.Equal(0, t.App.Preferences.HistoryDays);
        Assert.Contains(t.Network.Server.Lines, l => l.Text.Contains("history can't be read", StringComparison.Ordinal));
    });

    [Fact]
    public void Only_the_old_logs_in_the_question_are_deleted() => OneThread.Run(async () =>
    {
        var now = DateTimeOffset.UtcNow;
        var files = new[] { 2, 10, 31 }.Select(days =>
        {
            var path = Path.Combine(_folder, $"{days}.txt");
            File.WriteAllText(path, "old log");
            File.SetLastWriteTimeUtc(path, now.AddDays(-days).UtcDateTime);
            return path;
        }).ToList();
        File.WriteAllLines(Path.Combine(_folder, "own-logs.txt"), files);
        await using var t = new TestApp(folder: _folder);
        Assert.False(await Commands.TypedAsync(t.App, t.Network.Server, "/set log_days 3"));
        Assert.Contains(t.Network.Server.Lines, l => l.Text.Contains("2 log files", StringComparison.Ordinal));
        Assert.All(files, file => Assert.True(File.Exists(file)));
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/set log_days 3 -yes"));
        await t.Until(() => !File.Exists(files[1]) && !File.Exists(files[2]), "the two old logs", 10);
        Assert.True(File.Exists(files[0]));
    });

    [Fact]
    public void An_old_settings_file_keeps_the_limit_already_in_use() => OneThread.Run(async () =>
    {
        var config = new NetworkConfig { Name = "Net", Host = "irc.test", Nick = "me" };
        var settings = new Settings { Networks = [config], Preferences = new Preferences { HistoryDays = 7 } };
        await using var t = new TestApp(settings: settings, folder: _folder);
        var now = t.App.Clock.GetUtcNow();
        t.App.History.Add(config.Id, "ann", new StoredLine(now.AddDays(-10), LineKind.Message, "ann", "old"));
        t.App.History.Add(config.Id, "ann", new StoredLine(now, LineKind.Message, "ann", "new"));
        t.App.Preferences.ConnectsAtStart = false;
        await t.App.StartAsync();
        Assert.Equal("new", Assert.Single(await t.App.History.LatestAsync(config.Id, "ann", 2)).Text);
    });

    [Fact]
    public void A_check_with_a_time_in_the_future_is_due() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(checksForUpdates: true);
        var future = t.App.Clock.GetUtcNow().AddDays(90);
        Assert.True(t.App.IsTimeToCheck(future, UpdateCheck.Daily));
        Assert.True(t.App.IsTimeToCheck(future, UpdateCheck.Weekly));
        Assert.True(t.App.IsTimeToCheck(future, UpdateCheck.AtStart));
    });

    [Theory]
    [InlineData(90, "tag")]
    [InlineData(21, "reply")]
    [InlineData(90, "day")]
    public void Age_limits_wait_until_the_date_can_be_trusted(int days, string how) => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(Noon.AddDays(days));
        var config = new NetworkConfig { Name = "Net", Host = "irc.test", Nick = "me" };
        var settings = new Settings { Networks = [config], Preferences = new Preferences { HistoryDays = 7, LogDays = 7 } };
        var file = Path.Combine(_folder, "old.txt");
        File.WriteAllText(file, "old log");
        File.SetLastWriteTimeUtc(file, Noon.UtcDateTime);
        File.WriteAllLines(Path.Combine(_folder, "own-logs.txt"), [file]);
        await using var t = new TestApp(settings: settings, clock: clock, folder: _folder);
        t.App.History.Add(config.Id, "ann", Line(0, "still here"));
        t.App.Preferences.ConnectsAtStart = false;
        await t.App.StartAsync();
        var now = clock.GetUtcNow();
        var reply = new ServerReplyEvent(ReplySeverity.Info, "265", [], "5 users online") { Time = now };
        var tagged = reply with { Tags = reply.Tags.Add("time", now.ToString("O", CultureInfo.InvariantCulture)) };
        t.Network.Handle(reply);
        t.Network.Handle(tagged with { IsHistory = true });
        t.Network.Handle(reply with { Tags = reply.Tags.Add("time", Noon.ToString("O", CultureInfo.InvariantCulture)) });
        Assert.Single(await t.App.History.LatestAsync(config.Id, "ann", 1));
        Assert.True(File.Exists(file));
        if (how == "day")
        {
            clock.Advance(TimeSpan.FromDays(1));
            t.App.Tick();
        }
        else
        {
            t.Network.Handle(how == "tag" ? tagged : reply with { Code = "391", Text = now.ToString("R", CultureInfo.InvariantCulture) });
        }

        await t.Until(() => !File.Exists(file), "cleaning the log after the date is known", 10);
        Assert.Empty(await t.App.History.LatestAsync(config.Id, "ann", 1));
    });

    [Fact]
    public void An_answer_cannot_use_a_clock_that_is_still_in_doubt() => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var t = new TestApp(clock: clock, folder: _folder);
        var id = t.Network.Config.Id;
        t.App.History.Add(id, "ann", new StoredLine(clock.GetUtcNow().AddDays(-90), LineKind.Message, "ann", "still here"));
        t.App.Preferences.ConnectsAtStart = false;
        await t.App.StartAsync();
        t.Network.Handle(new ServerReplyEvent(ReplySeverity.Info, "391", [], clock.GetUtcNow().ToString("HH:mm:ss zzz", CultureInfo.InvariantCulture)));
        Assert.False(await Commands.TypedAsync(t.App, t.Network.Server, "/set history_days 7 -yes"));
        Assert.False(await Commands.TypedAsync(t.App, t.Network.Server, "/set log_days 7 -yes"));
        Assert.Equal(0, t.App.Preferences.HistoryDays);
        Assert.Equal(0, t.App.Preferences.LogDays);
        Assert.Single(await t.App.History.LatestAsync(id, "ann", 1));
    });

    [Fact]
    public void A_day_of_uptime_also_rechecks_the_pending_limits() => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(Noon.AddDays(90));
        var config = new NetworkConfig { Name = "Net", Host = "irc.test", Nick = "me" };
        var settings = new Settings
        {
            Networks = [config],
            Preferences = new Preferences { HistoryDays = 7 },
            AgreedLimits = new HistoryLimits(0, 0, 0, 0),
        };
        await using var t = new TestApp(settings: settings, clock: clock, folder: _folder);
        t.App.History.Add(config.Id, "ann", Line(0, "still here"));
        t.App.Preferences.ConnectsAtStart = false;
        await t.App.StartAsync();
        Assert.DoesNotContain(t.Listener.Said, s => s.Contains("/set history_days 7 -yes", StringComparison.Ordinal));
        clock.Advance(TimeSpan.FromDays(1));
        t.App.Tick();
        await t.Until(() => t.Listener.Said.Any(s => s.Contains("/set history_days 7 -yes", StringComparison.Ordinal)), "the deferred question", 5);
        Assert.Single(await t.App.History.LatestAsync(config.Id, "ann", 1));
    });

    [Fact]
    public void A_clock_far_ahead_of_the_history_does_not_clear_it_on_starting() => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(Noon.AddDays(90));
        var config = new NetworkConfig { Name = "Net", Host = "irc.test", Nick = "me" };
        var settings = new Settings { Networks = [config], Preferences = new Preferences { HistoryDays = 30 } };
        await using var t = new TestApp(settings: settings, clock: clock, folder: _folder);
        t.App.History.Add(config.Id, "ann", Line(0, "still here"));
        t.App.Preferences.ConnectsAtStart = false;
        await t.App.StartAsync();
        Assert.Equal("still here", Assert.Single(await t.App.History.LatestAsync(config.Id, "ann", 1)).Text);
    });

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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void History_without_text_search_keeps_messages_until_search_is_available_again(bool existing) => OneThread.Run(async () =>
    {
        var path = Path.Combine(_folder, "history.db");
        var limit = TestContext.Current.CancellationToken;
        if (existing)
        {
            await using var before = new HistoryStore(path);
            before.Add("n", "#old", Line(1, "yesterday"));
            before.Add("n", "#a", Line(2, "earlier"));
            Assert.Single(await before.SearchAsync("yesterday").WaitAsync(limit));
        }

        await using (var writing = new HistoryStore(path, canSearch: false))
        {
            await writing.ReadyAsync().WaitAsync(limit);
            Assert.Null(writing.Problem);
            Assert.Contains("FTS5", writing.TakeProblem(), StringComparison.Ordinal);
            if (existing)
            {
                Assert.Equal(1, await writing.ForgetAsync("n", "#old").WaitAsync(limit));
            }

            writing.Add("n", "#a", Line(3, "c\u0002ats\u0002"));
            Assert.Empty(await writing.SearchAsync("cats").WaitAsync(limit));
            Assert.Contains("FTS5", writing.TakeProblem(), StringComparison.Ordinal);
            var kept = await writing.LatestAsync("n", "#a", 10).WaitAsync(limit);
            Assert.Equal(existing ? 2 : 1, kept.Length);
            Assert.Null(writing.Problem);
        }

        await using var after = new HistoryStore(path);
        Assert.Single(await after.SearchAsync("cats").WaitAsync(limit));
        Assert.Equal(existing ? 1 : 0, (await after.SearchAsync("earlier").WaitAsync(limit)).Length);
        Assert.Empty(await after.SearchAsync("yesterday").WaitAsync(limit));
        Assert.Null(after.Problem);
        Assert.Null(after.TakeProblem());
    });

    [Fact]
    public void Links_and_nicks_can_still_be_found_without_full_text_search() => OneThread.Run(async () =>
    {
        await using var store = new HistoryStore(null, canSearch: false);
        store.Add("n", "#a", Line(1, "https://example.org/"));
        store.Add("n", "#b", Line(2, "hello", sender: "bea"));
        var limit = TestContext.Current.CancellationToken;
        var links = await store.SearchAsync(new SearchWords { HasLink = true }, null, null, null, 10).WaitAsync(limit);
        Assert.Equal("https://example.org/", Assert.Single(links).Line.Text);
        Assert.Equal("hello", Assert.Single(await store.SearchAsync("", sender: "bea").WaitAsync(limit)).Line.Text);
        Assert.Null(store.Problem);
    });

    [Fact]
    public void A_missing_search_index_does_not_hide_a_failed_write() => OneThread.Run(async () =>
    {
        var path = Path.Combine(_folder, "history.db");
        await using var store = new HistoryStore(path, canSearch: false);
        var limit = TestContext.Current.CancellationToken;
        await store.ReadyAsync().WaitAsync(limit);
        Assert.Contains("FTS5", store.TakeProblem(), StringComparison.Ordinal);
        using (var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path};Pooling=False"))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "CREATE TRIGGER full BEFORE INSERT ON lines BEGIN SELECT RAISE(ABORT, 'full'); END";
            command.ExecuteNonQuery();
        }

        store.Add("n", "#a", Line(1, "missing"));
        Assert.Empty(await store.SearchAsync("missing").WaitAsync(limit));
        Assert.Contains("full", store.Problem, StringComparison.Ordinal);
        Assert.Contains("full", store.TakeProblem(), StringComparison.Ordinal);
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
