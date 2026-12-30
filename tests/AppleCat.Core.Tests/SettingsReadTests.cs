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

/// <summary>Opening settings that aren't all readable and keeping what was there.</summary>
public sealed class SettingsReadTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("applecat-reading-").FullName;

    private string FileName => Path.Combine(_folder, "settings.json");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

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
}
