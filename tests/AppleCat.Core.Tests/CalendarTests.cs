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

namespace AppleCat.Core.Tests;

public sealed class CalendarTests
{
    [Fact]
    public void Saved_times_are_the_same_in_every_culture()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            var at = new DateTimeOffset(2026, 12, 28, 20, 5, 9, TimeSpan.FromHours(2));
            foreach (var culture in CultureInfo.GetCultures(CultureTypes.AllCultures))
            {
                CultureInfo.CurrentCulture = culture;
                Assert.Equal("-until 2026-12-28T18:05:09Z", IgnoredLines.WriteUntil(at));
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void Old_years_and_time_separators_are_repaired_on_both_ignore_lists()
    {
        var folder = Directory.CreateTempSubdirectory("applecat-calendar-");
        try
        {
            var store = new SettingsStore(folder.FullName);
            var settings = new Settings { Networks = [new NetworkConfig { Name = "Net" }] };
            string[] saved = ["a PUBLIC -until 2569-12-28T20:05:09Z -pattern *cats*", "b -until 2039-12-28T20.05.09Z", "c -until 1405-12-28T20:05:09Z", "d -pattern -until later", "e -until 2571-02-29T20.05.09Z"];
            settings.Preferences.Ignored = [.. saved];
            settings.Networks[0].Ignored = [.. saved];
            store.Save(settings);
            var loaded = store.Load();
            string[] expected = ["a PUBLIC -until 2026-12-28T20:05:09Z -pattern *cats*", "b -until 2039-12-28T20:05:09Z", "d -pattern -until later", "e -until 2028-02-29T20:05:09Z"];
            Assert.Equal(expected, loaded.Preferences.Ignored);
            Assert.Equal(expected, loaded.Networks.First(n => n.Name == "Net").Ignored);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_pattern_in_the_mask_does_not_hide_the_end_time()
    {
        var fixedEntry = IgnoredLines.Repair("cat-pattern -until 2569-12-28T20:05:09Z -pattern cats", 2026, out var unreadable);
        Assert.False(unreadable);
        Assert.Equal("cat-pattern -until 2026-12-28T20:05:09Z -pattern cats", fixedEntry);
    }

    [Fact]
    public void An_unreadable_end_is_over_instead_of_forever()
    {
        Assert.Empty(IgnoredLines.Current(["a -until bad", "b -until"], DateTimeOffset.UtcNow));
    }

    [Fact]
    public void A_problem_with_several_end_times_is_told_once() => OneThread.Run(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("applecat-calendar-");
        try
        {
            var store = new SettingsStore(folder.FullName);
            store.Save(new Settings
            {
                Networks = [new NetworkConfig { Name = "Net", ConnectAtStart = false, Ignored = ["ann -until unreadable"] }],
                Preferences = new Preferences { ConnectsAtStart = false, Ignored = ["bob -until"] },
            });
            var heard = new Listener();
            await using var app = new ChatApp(store.Load(), store, new MemorySecretStore(), new Irc.Net.MemorySecurePromiseStore(), new HistoryStore(null), heard)
            {
                DataFolder = folder.FullName,
                UsualLogFolder = folder.FullName,
                IsActive = true,
            };
            await app.StartAsync();
            Assert.Single(heard.Said, s => s.Contains("couldn't read", StringComparison.Ordinal) && s.Contains("ignore", StringComparison.Ordinal));
            Assert.Empty(app.Preferences.Ignored);
            Assert.Empty(app.Networks.First(n => n.Config.Name == "Net").Config.Ignored);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    });

    [Fact]
    public void Dates_written_inside_other_text_have_a_culture()
    {
        var source = Path.Combine(Path.GetDirectoryName(Here())!, "../../src/AppleCat.Core");
        string[] formats = [":yyyy", ":HH", ":dd"];
        foreach (var path in Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories))
        {
            if (Path.GetRelativePath(source, path).Split(Path.DirectorySeparatorChar)[0] is "obj" or "bin")
            {
                continue;
            }

            foreach (var line in File.ReadLines(path))
            {
                if (line.Contains("$\"", StringComparison.Ordinal) && formats.Any(format => line.Contains(format, StringComparison.Ordinal)))
                {
                    Assert.True(line.Contains("CultureInfo.InvariantCulture, $\"", StringComparison.Ordinal), $"{Path.GetFileName(path)}: {line}");
                }
            }
        }
    }

    private static string Here([System.Runtime.CompilerServices.CallerFilePath] string file = "") => file;
}
