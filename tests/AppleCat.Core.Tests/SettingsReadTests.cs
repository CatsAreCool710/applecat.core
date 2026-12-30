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

using System.Text.Json;
using System.Text.Json.Nodes;
using AppleCat.Core;

namespace AppleCat.Core.Tests;

/// <summary>Opening settings that aren't all readable and keeping what was there.</summary>
public sealed class SettingsReadTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("applecat-reading-").FullName;

    private string FileName => Path.Combine(_folder, "settings.json");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task Only_a_folder_with_no_settings_gets_new_defaults()
    {
        var store = new SettingsStore(_folder);
        var fresh = await store.LoadAsync();
        Assert.True(store.IsNew);

        store.Save(fresh);
        Assert.False(store.Load().Preferences.KeepsRunning);
        Assert.False(store.IsNew);

        fresh.Preferences.KeepsRunning = true;
        store.Save(fresh);
        Assert.True(store.Load().Preferences.KeepsRunning);
        Assert.False(store.IsNew);

        File.Delete(FileName);
        Assert.False(store.Load().Preferences.KeepsRunning);
        Assert.True(store.IsOlder);
        Assert.False(store.IsNew);

        File.WriteAllText(FileName + ".old", "{");
        _ = store.Load();
        Assert.NotNull(store.Problem);
        Assert.False(store.IsNew);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_busy_file_is_kept_before_it_can_be_replaced(bool hasEarlier)
    {
        var store = new SettingsStore(_folder);
        if (hasEarlier)
        {
            store.Save(new Settings { LastVersion = "earlier" });
        }

        store.Save(new Settings { LastVersion = "current" });
        var before = File.ReadAllBytes(FileName);
        var opening = new SettingsStore(_folder);
        Settings used;
        using (var busy = File.Open(FileName, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            used = opening.Load();
            Assert.Equal(hasEarlier, opening.IsOlder);
            Assert.NotNull(opening.Problem);
            Assert.False(opening.HasCopy);
            Assert.Throws<IOException>(() => opening.Save(used));
            Assert.Equal(hasEarlier ? "earlier" : "", used.LastVersion);
            Assert.False(File.Exists(FileName + ".broken"));
        }

        used.LastVersion = "later";
        opening.Save(used);
        opening.Save(used);
        Assert.True(opening.HasCopy);
        Assert.Equal(before, File.ReadAllBytes(FileName + ".broken"));
        Assert.Equal("later", new SettingsStore(_folder).Load().LastVersion);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Starting_names_a_copy_only_when_the_file_was_kept(bool hasEarlier, bool canCopy)
    {
        var store = new SettingsStore(_folder);
        Assert.Null(store.ReadingProblem);
        File.WriteAllText(FileName, "{");
        if (hasEarlier)
        {
            File.WriteAllText(FileName + ".old", "{}");
        }

        if (!canCopy)
        {
            Directory.CreateDirectory(FileName + ".broken");
        }

        _ = await store.LoadAsync();
        Assert.Equal(canCopy, File.Exists(FileName + ".broken"));
        var text = Assert.IsType<string>(store.ReadingProblem);
        Assert.Contains(Assert.IsType<string>(store.Problem), text, StringComparison.Ordinal);
        Assert.Contains(hasEarlier ? "the ones saved before" : "the defaults", text, StringComparison.Ordinal);
        Assert.Equal(canCopy, text.Contains($"A copy of the file is in {_folder}", StringComparison.Ordinal));
        if (!canCopy)
        {
            Assert.Contains("No copy was made at startup.", text, StringComparison.Ordinal);
        }

        File.WriteAllText(FileName, "{}");
        _ = await store.LoadAsync();
        Assert.Null(store.ReadingProblem);
    }

    [Fact]
    public void What_could_be_read_is_used_when_a_copy_cannot_be_made()
    {
        var store = new SettingsStore(_folder);
        const string Text = """{"LastVersion":"here","Preferences":{"SoundVolume":"unknown"}}""";
        File.WriteAllText(FileName, Text);
        Directory.CreateDirectory(FileName + ".broken");
        var settings = store.Load();
        Assert.Equal("here", settings.LastVersion);
        Assert.Single(store.Skipped);
        Assert.DoesNotContain(".broken", store.SkippedText, StringComparison.Ordinal);
        Assert.False(store.IsOlder);
        Assert.Throws<IOException>(() => store.Save(settings));
        Assert.Equal(Text, File.ReadAllText(FileName));
        Directory.Delete(FileName + ".broken");
        store.Save(settings);
        Assert.Equal(Text, File.ReadAllText(FileName + ".broken"));
    }

    [Fact]
    public async Task A_second_file_in_use_at_start_is_read_before_its_first_change()
    {
        var path = Path.Combine(_folder, "secure-servers.json");
        var first = new Irc.Net.SecurePromise(6697, TimeSpan.FromDays(30), DateTimeOffset.UtcNow.AddDays(30));
        new PromiseStore(_folder).Keep("one.test", first);
        PromiseStore next;
        using (var busy = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var store = new SettingsStore(_folder);
            (_, next) = await store.LoadForStartAsync().WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
            next.Keep("three.test", first);
        }

        next.Keep("two.test", first);
        var saved = new PromiseStore(_folder);
        Assert.Equal(first, saved.Find("one.test"));
        Assert.Equal(first, saved.Find("two.test"));
        Assert.Equal(first, saved.Find("three.test"));
    }

    [Theory]
    [InlineData("Ann's layout")]
    [InlineData(@"one\two")]
    public void A_name_with_punctuation_still_leads_to_the_unreadable_value(string name)
    {
        var store = new SettingsStore(_folder);
        var text = """{"LastVersion":"here","Layouts":{"name":{"Places":[{"Name":"#here","Number":"bad"}]}}}"""
            .Replace("name", name.Replace(@"\", @"\\", StringComparison.Ordinal), StringComparison.Ordinal);
        File.WriteAllText(FileName, text);
        var settings = store.Load();
        Assert.Null(store.Problem);
        Assert.Equal("here", settings.LastVersion);
        Assert.Equal("#here", Assert.Single(settings.Layouts[name].Places).Name);
        Assert.EndsWith("Number", Assert.Single(store.Skipped), StringComparison.Ordinal);
        Assert.Equal(text, File.ReadAllText(FileName + ".broken"));
    }

    [Fact]
    public void The_last_of_two_values_wins_and_the_first_is_kept_in_the_copy()
    {
        var store = new SettingsStore(_folder);
        const string Text = """{"LastVersion":"first","LastVersion":"last","Preferences":{"SoundVolume":"unknown"}}""";
        File.WriteAllText(FileName, Text);
        var settings = store.Load();
        Assert.Equal("last", settings.LastVersion);
        Assert.Contains("LastVersion", store.Skipped);
        Assert.Contains("Preferences.SoundVolume", store.Skipped);
        Assert.Equal(Text, File.ReadAllText(FileName + ".broken"));
    }

    [Fact]
    public void One_unreadable_setting_can_be_on_more_than_a_hundred_networks()
    {
        var store = new SettingsStore(_folder);
        var entries = Enumerable.Range(1, 105).Select(i => $$"""{"Name":"N{{i}}","Port":"unknown"}""");
        var text = $$"""{"Version":8,"Networks":[{{string.Join(',', entries)}}]}""";
        File.WriteAllText(FileName, text);
        var settings = store.Load();
        Assert.Equal(105, store.Skipped.Count);
        Assert.Equal("N105", settings.Networks.Last().Name);
        Assert.All(settings.Networks, n => Assert.Equal(6697, n.Port));
        Assert.Equal(text, File.ReadAllText(FileName + ".broken"));
    }

    [Fact]
    public void Missing_parts_leave_the_other_settings_in_use() => OneThread.Run(async () =>
    {
        var store = new SettingsStore(_folder);
        File.WriteAllText(FileName, """
            {
              "Version":8,"LastVersion":"here","Later":null,
              "Networks":[null,{"Name":"test","ConnectAtStart":false,"Own":null,"Requests":null,"CaseMapping":null,
                "Channels":[null,{"Name":null},{"Name":"#here"}],"CommandsOnConnect":[null,"kept"]}],
              "Windows":[{"Name":"one","Places":null}],"Window":{"OpenNetwork":null},
              "Aliases":{"gone":null,"keep":"yes"},
              "Preferences":{"ConnectsAtStart":false,"CommandMarks":null,"CommandKeys":{"gone":null}}
            }
            """);
        var settings = store.Load();
        settings.AliasesOffered = [.. DefaultAliases.All.Select(a => a.Key)];
        await using var t = new TestApp(settings: settings, folder: _folder);
        await t.App.StartAsync();
        t.App.Tick();
        store.Save(settings);
        var again = store.Load();
        var network = Assert.Single(again.Networks);
        Assert.Equal("test", network.Name);
        Assert.Empty(network.Own);
        Assert.Empty(network.Requests);
        Assert.NotNull(network.CaseMapping);
        Assert.Contains(network.Channels, c => c.Name == "#here");
        Assert.Equal("kept", Assert.Single(network.CommandsOnConnect));
        Assert.Empty(Assert.Single(again.Windows).Places);
        Assert.Empty(again.Window.OpenNetwork);
        Assert.Empty(again.Later);
        Assert.Equal("yes", Assert.Single(again.Aliases).Value);
        Assert.Equal("/", again.Preferences.CommandMarks);
        Assert.Empty(again.Preferences.CommandKeys);
        Assert.Empty(t.Failures);
    });

    [Fact]
    public void A_missing_value_at_each_place_still_allows_the_app_to_start_tick_and_save() => OneThread.Run(async () =>
    {
        var sample = new Settings
        {
            Version = 8,
            LastVersion = "earlier",
            SkippedVersion = "later",
            Preferences = new() { ConnectsAtStart = false, MentionWords = ["here"] },
            Networks = [new()
            {
                Name = "test",
                ConnectAtStart = false,
                Friends = ["bob"],
                Channels = [new() { Name = "#here" }],
                Conversations = [new() { Name = "ann" }],
                CommandsOnConnect = ["kept"],
            }],
            Aliases = new() { ["one"] = "here" },
            Windows = [new() { Name = "two" }],
            Layouts = new() { ["three"] = new() { Places = [new() { Name = "#here" }] } },
        };
        var all = JsonSerializer.SerializeToNode(sample, SettingsJson.Default.Settings)!;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromMinutes(2));
        foreach (var place in WithOneMissing(all))
        {
            await File.WriteAllTextAsync(FileName, all.ToJsonString(), limit.Token);
            var store = new SettingsStore(_folder);
            var settings = await store.LoadAsync();
            Assert.True(store.Problem is null, $"{place}: {store.Problem}");
            Assert.Equal(place == "$.LastVersion" ? "" : "earlier", settings.LastVersion);
            Assert.Equal(place == "$.SkippedVersion" ? "" : "later", settings.SkippedVersion);
            settings.Preferences.ConnectsAtStart = false;
            settings.Networks.ForEach(n => n.ConnectAtStart = false);
            await using var t = new TestApp(settings: settings, folder: _folder);
            await t.App.StartAsync();
            t.App.Tick();
            await store.SaveAsync(settings);
            Assert.Empty(t.Failures);
        }
    });

    private static IEnumerable<string> WithOneMissing(JsonNode value)
    {
        if (value is JsonArray list)
        {
            for (var i = 0; i < list.Count; i++)
            {
                if (list[i] is { } item)
                {
                    foreach (var child in Change(item, current => list[i] = current))
                    {
                        yield return child;
                    }
                }
            }
        }
        else if (value is JsonObject some)
        {
            string[] apart = ["Account", "Certificate", "Encrypt", "Fingerprint", "Fish", "Key", "Login", "NickServ", "Otr", "Password", "Proxy", "Sasl", "Secret", "Secure", "Tls", "Trusted"];
            foreach (var (name, item) in some.ToArray())
            {
                if (item is null || apart.Any(s => name.Contains(s, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                foreach (var child in Change(item, current => some[name] = current))
                {
                    yield return child;
                }
            }
        }

        static IEnumerable<string> Change(JsonNode item, Action<JsonNode?> put)
        {
            var path = item.GetPath();
            put(null);
            yield return path;
            put(item);
            foreach (var child in WithOneMissing(item))
            {
                yield return child;
            }
        }
    }
}
