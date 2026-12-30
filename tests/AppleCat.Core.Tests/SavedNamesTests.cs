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
using System.Text.Json.Serialization.Metadata;
using AppleCat.Core;

namespace AppleCat.Core.Tests;

/// <summary>What people have saved goes on working when AppleCat is updated.</summary>
public sealed class SavedNamesTests
{
    private static readonly string List = typeof(SavedNamesTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(m => m.Key == "SavedNames").Value!;

    [Fact]
    public void Newer_settings_stay_as_they_are_through_edits_and_two_saves() => OneThread.Run(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("applecat-newer-").FullName;
        try
        {
            var path = Path.Combine(folder, "settings.json");
            File.WriteAllText(path, """
                {
                  "Version":8,"Outside":{"Items":[1,null,"one"]},
                  "Preferences":{"ConnectsAtStart":false,"history_foo":22},
                  "Networks":[{"Name":"First","ConnectAtStart":false,"NewNumber":33,
                    "Channels":[{"Name":"#cats","NewChoice":"later"}],
                    "Conversations":[{"Name":"#cats","NewSize":44}]}],
                  "Windows":[{"Name":"Two","NewPlace":55}]
                }
                """);
            var store = new SettingsStore(folder);
            var settings = (await store.LoadAsync()).Copy();
            await using var t = new TestApp(settings: settings, folder: folder);
            var changed = t.Network.Config.Copy();
            changed.Name = "Second";
            NetworkEdits.Change(t.Network, changed, new Dictionary<string, string>());
            settings.Preferences.SoundVolume = 51;
            store.Save(settings);
            store.Save(settings);
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var all = document.RootElement;
            var network = all.GetProperty("Networks")[0];
            Assert.Equal("Second", network.GetProperty("Name").GetString());
            Assert.Equal(51, all.GetProperty("Preferences").GetProperty("SoundVolume").GetInt32());
            Assert.Equal(22, all.GetProperty("Preferences").GetProperty("history_foo").GetInt32());
            Assert.Equal(JsonValueKind.Null, all.GetProperty("Outside").GetProperty("Items")[1].ValueKind);
            Assert.Equal(33, network.GetProperty("NewNumber").GetInt32());
            Assert.Equal("later", network.GetProperty("Channels")[0].GetProperty("NewChoice").GetString());
            Assert.Equal(44, network.GetProperty("Conversations")[0].GetProperty("NewSize").GetInt32());
            Assert.Equal(55, all.GetProperty("Windows")[0].GetProperty("NewPlace").GetInt32());
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    });

    [Theory]
    [InlineData("/set history_foo")]
    [InlineData("/set history_foo 3")]
    public void Asking_about_a_newer_setting_says_why_it_isnt_here(string command) => OneThread.Run(async () =>
    {
        var settings = JsonSerializer.Deserialize("""
            {"Preferences":{"ConnectsAtStart":false,"history_foo":21},"Networks":[{"Name":"One","ConnectAtStart":false}]}
            """, SettingsJson.Default.Settings)!;
        await using var t = new TestApp(settings: settings);
        Assert.False(await Commands.TypedAsync(t.App, t.Network.Server, command));
        Assert.Contains(t.Listener.Said, line => line.Contains("history_foo belongs to a newer version of AppleCat", StringComparison.Ordinal));
    });

    [Fact]
    public void No_name_that_people_have_saved_goes_away()
    {
        var names = new HashSet<string>();
        Saved(typeof(Settings), [], names);
        names.UnionWith(Commands.All.Select(c => "/" + c.Name));

        // These stand for a command that has another name now.
        names.UnionWith(DefaultAliases.All.Select(a => "/" + a.Key));
        names.UnionWith(Variables.All.Select(v => "$" + v.Name));
        names.UnionWith(Options.Program.SelectMany(o => o.OldNames.Prepend(o.Name)).Concat(SettingWords.Names).Select(n => "/set " + n));
        names.UnionWith(Options.Network.Select(o => "/network set " + o.Name));
        names.UnionWith(Options.Here.Select(o => "/chanset " + o.Name));
        SavedNames.Check(List, "", names);
    }

    [Fact]
    public void One_that_went_away_is_told_of()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, "# Names\nSystemInfo $sysname\nSystemInfo $cpu\nNowPlaying $track\n");
            SavedNames.Check(file, "SystemInfo ", ["SystemInfo $sysname", "SystemInfo $cpu"]);
            var problem = Assert.ThrowsAny<Exception>(() => SavedNames.Check(file, "SystemInfo ", ["SystemInfo $os", "SystemInfo $cpu"]));
            Assert.Contains("they would stop working: SystemInfo $sysname.", problem.Message, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(file);
        }
    }

    /// <summary>The names in the settings file, and of the choices in it.</summary>
    private static void Saved(Type type, HashSet<Type> seen, HashSet<string> names)
    {
        if (!seen.Add(type))
        {
            return;
        }

        if (type.IsEnum)
        {
            names.UnionWith(Enum.GetNames(type).Select(n => $"{type.Name}: {n}"));
            return;
        }

        if (SettingsJson.Default.GetTypeInfo(type) is not { } info)
        {
            return;
        }

        foreach (var part in new[] { info.ElementType, info.KeyType, Nullable.GetUnderlyingType(type) }.OfType<Type>())
        {
            Saved(part, seen, names);
        }

        foreach (var property in info.Properties)
        {
            names.Add($"{type.Name}.{property.Name}");
            Saved(property.PropertyType, seen, names);
        }
    }
}
