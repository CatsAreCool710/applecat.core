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

using System.IO.Compression;

namespace AppleCat.Core.Tests;

public sealed class BackupTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("applecat-backup-").FullName;

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    private string In(params string[] parts) => Path.Combine([_folder, .. parts]);

    private async Task<string> MakeAsync(bool hasHistory, string? password)
    {
        Directory.CreateDirectory(In("one", "scripts", "deep"));
        File.WriteAllText(In("one", "scripts", "deep", "a.js"), "1");
        await using var history = new HistoryStore(In("one", "history.db"));
        await using var t = new TestApp(history: history, folder: In("one"), settings: new Settings { IsRunning = true, Preferences = new() { SoundVolume = 42 } });
        t.Secrets.Keep("net/account", "correct horse ü");
        await history.ReadyAsync();
        var path = In("backup.zip");
        await Backup.CreateAsync(t.App, path, hasHistory, password);
        Assert.Equal([path], Directory.EnumerateFiles(_folder));
        return path;
    }

    [Fact]
    public void A_certificate_is_found_on_every_system() => OneThread.Run(async () =>
    {
        // As it was saved on Windows before, and as it is saved now.
        Directory.CreateDirectory(In("one", "certificates"));
        File.WriteAllText(In("one", "certificates", "a.pfx"), "x");
        File.WriteAllText(In("one", "settings.json"), """{"Networks":[{"Name":"Net","CertificateFile":"certificates\\a.pfx"},{"Name":"Own","CertificateFile":"D:\\keys\\a.pfx"},{"Name":"None","CertificateFile":null}]}""");
        var settings = new SettingsStore(In("one")).Load();
        Assert.Equal(["certificates/a.pfx", @"D:\keys\a.pfx", ""], settings.Networks.Take(3).Select(n => n.CertificateFile));

        await using var t = new TestApp(folder: In("one"), settings: settings);
        Assert.True(File.Exists(t.App.Networks[0].CertificatePath));
        var (made, password) = OwnCertificate.MakeFor(t.App, t.App.Networks[0].Config);
        Assert.StartsWith("certificates/", made, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(In("one"), made)));
        var (copied, _) = OwnCertificate.CopyFor(t.App, new NetworkConfig { Id = "other" }, Path.Combine(In("one"), made), "", password);
        Assert.StartsWith("certificates/other-", copied, StringComparison.Ordinal);
    });

    [Fact]
    public void Everything_comes_back_on_another_computer() => OneThread.Run(async () =>
    {
        var path = await MakeAsync(hasHistory: true, "secret");
        Assert.Equal(new BackupContents(true, true, true) { Folders = "scripts" }, Backup.Look(path));
        using (var zip = ZipFile.OpenRead(path))
        using (var reader = new StreamReader(zip.GetEntry("passwords.p12")!.Open()))
        {
            Assert.DoesNotContain("horse", reader.ReadToEnd(), StringComparison.Ordinal);
        }

        Directory.CreateDirectory(In("two", "scripts"));
        File.WriteAllText(In("two", "scripts", "old.js"), "old");
        File.WriteAllText(In("two", "history.db"), "old");
        File.WriteAllText(In("two", "history.db-wal"), "old");
        new SettingsStore(In("two")).Save(new Settings { Preferences = new() { SoundVolume = 7 } });
        var secrets = new MemorySecretStore();
        await Backup.PrepareAsync(path, In("two"), "secret", _ => secrets);
        Assert.Equal("correct horse ü", secrets.Find("net/account"));
        Assert.Equal(7, new SettingsStore(In("two")).Load().Preferences.SoundVolume);

        Backup.Finish(In("two"));
        var settings = new SettingsStore(In("two")).Load();
        Assert.Equal(42, settings.Preferences.SoundVolume);
        Assert.False(settings.IsRunning);
        Assert.Equal("1", File.ReadAllText(In("two", "scripts", "deep", "a.js")));
        Assert.False(File.Exists(In("two", "scripts", "old.js")));
        Assert.False(File.Exists(In("two", "history.db-wal")));
        Assert.StartsWith("SQLite", File.ReadAllText(In("two", "history.db")), StringComparison.Ordinal);
        Assert.Equal("old", File.ReadAllText(In("two", Backup.Replaced, "scripts", "old.js")));
        Assert.Equal("old", File.ReadAllText(In("two", Backup.Replaced, "history.db-wal")));
        Assert.Equal(7, new SettingsStore(In("two", Backup.Replaced)).Load().Preferences.SoundVolume);
        Assert.False(Directory.Exists(In("two", "restore")));
        Backup.Finish(In("two"));
    });

    [Fact]
    public void Passwords_are_left_out_or_left_alone_without_one() => OneThread.Run(async () =>
    {
        Assert.Equal(new BackupContents(false, true, false) { Folders = "scripts" }, Backup.Look(await MakeAsync(hasHistory: false, null)));
        var path = await MakeAsync(hasHistory: false, "secret");
        Directory.CreateDirectory(In("two"));
        File.WriteAllText(In("two", "secrets.json"), "mine");
        await Backup.PrepareAsync(path, In("two"), null, _ => throw new InvalidOperationException());
        Backup.Finish(In("two"));
        Assert.Equal("mine", File.ReadAllText(In("two", "secrets.json")));
    });

    [Fact]
    public void A_wrong_password_or_another_file_changes_nothing() => OneThread.Run(async () =>
    {
        var path = await MakeAsync(hasHistory: false, "secret");
        Directory.CreateDirectory(In("two"));
        await Assert.ThrowsAsync<WrongPasswordException>(() => Backup.PrepareAsync(path, In("two"), "Secret", _ => new MemorySecretStore()));
        Assert.Empty(Directory.EnumerateFileSystemEntries(In("two")));

        void Zip(string name, params (string Name, string Text)[] files)
        {
            using var zip = ZipFile.Open(In(name), ZipArchiveMode.Create);
            foreach (var (inside, text) in files)
            {
                using var writer = new StreamWriter(zip.CreateEntry(inside).Open());
                writer.Write(text);
            }
        }

        Zip("other.zip", ("a.txt", "a"));
        Zip("broken.zip", ("settings.json", "{ broken"));
        Zip("outside.zip", ("settings.json", "{}"), ("scripts/../../../outside.txt", "a"));
        await Assert.ThrowsAsync<InvalidDataException>(() => Backup.PrepareAsync(In("other.zip"), In("two"), null, _ => new MemorySecretStore()));
        await Assert.ThrowsAsync<InvalidDataException>(() => Backup.PrepareAsync(In("broken.zip"), In("two"), null, _ => new MemorySecretStore()));
        await Assert.ThrowsAsync<InvalidDataException>(() => Backup.PrepareAsync(In("outside.zip"), In("two"), null, _ => new MemorySecretStore()));
        Assert.Empty(Directory.EnumerateFileSystemEntries(In("two")));
        Assert.False(File.Exists(In("outside.txt")));
    });

    [Fact]
    public void A_folder_of_the_user_with_that_name_stays() => OneThread.Run(async () =>
    {
        var path = await MakeAsync(hasHistory: false, password: null);
        Directory.CreateDirectory(In("two", Backup.Replaced));
        File.WriteAllText(In("two", Backup.Replaced, "my notes.txt"), "mine");
        await Backup.PrepareAsync(path, In("two"), null, _ => new MemorySecretStore());
        Backup.Finish(In("two"));
        Assert.Equal("mine", File.ReadAllText(Assert.Single(Directory.GetFiles(In("two"), "my notes.txt", SearchOption.AllDirectories))));
    });

    [Fact]
    public void One_that_was_broken_off_goes_on_and_loses_nothing()
    {
        Directory.CreateDirectory(In("restore"));
        Directory.CreateDirectory(In(Backup.Replaced, "scripts"));
        File.WriteAllText(In(Backup.Replaced, "scripts", "old.js"), "old");
        File.WriteAllText(In("restore", "settings.json"), "{}");
        File.WriteAllText(In("settings.json"), "before");
        Backup.Finish(_folder);
        Assert.Equal("{}", File.ReadAllText(In("settings.json")));
        Assert.Equal("before", File.ReadAllText(In(Backup.Replaced, "settings.json")));
        Assert.Equal("old", File.ReadAllText(In(Backup.Replaced, "scripts", "old.js")));
    }
}
