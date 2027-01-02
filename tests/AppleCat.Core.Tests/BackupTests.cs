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
    public void A_backup_uses_the_same_date_in_another_calendar() => OneThread.Run(async () =>
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(new DateTimeOffset(2026, 12, 28, 15, 0, 0, TimeSpan.Zero));
        await using var t = new TestApp(clock: clock);
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("th-TH");
        Assert.Equal(In("AppleCat backup 2026-12-28.zip"), Backup.UsualPath(t.App, _folder));
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_file_in_use_is_backed_up_when_readable_and_named_otherwise(bool readable) => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: _folder);
        t.App.Current = t.Network.Server;
        Directory.CreateDirectory(In("scripts"));
        Directory.CreateDirectory(In("plugins"));
        File.WriteAllText(In("scripts", "a.js"), "1");
        File.WriteAllText(In("plugins", "data.txt"), "data");
        var path = In("my backup.zip");
        using (new FileStream(In("plugins", "data.txt"), FileMode.Open, FileAccess.Write, readable ? FileShare.ReadWrite : FileShare.None))
        {
            Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, $"/backup create {path}"), t.App.Announcer.Last);
        }

        using var zip = ZipFile.OpenRead(path);
        Assert.NotNull(zip.GetEntry("settings.json"));
        Assert.NotNull(zip.GetEntry("history.db"));
        Assert.NotNull(zip.GetEntry("scripts/a.js"));
        var file = zip.GetEntry("plugins/data.txt");
        if (readable)
        {
            Assert.NotNull(file);
            using var reader = new StreamReader(file.Open());
            Assert.Equal("data", reader.ReadToEnd());
            Assert.DoesNotContain("data.txt", t.App.Announcer.Last, StringComparison.Ordinal);
        }
        else
        {
            Assert.Null(file);
            Assert.Contains("plugins/data.txt", t.App.Announcer.Last, StringComparison.Ordinal);
        }
    });

    [Fact]
    public void A_file_that_cannot_be_read_to_the_end_is_left_out_in_full() => OneThread.Run(async () =>
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        await using var t = new TestApp(folder: _folder);
        Directory.CreateDirectory(In("scripts"));
        var file = In("scripts", "notes.txt");
        File.WriteAllBytes(file, new byte[100_000]);
        var path = In("my backup.zip");
        using (var held = new FileStream(file, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
        {
            held.Lock(99_999, 1);
            var report = await Backup.CreateWithReportAsync(t.App, path, true, null);
            Assert.Contains("scripts/notes.txt", report.Told, StringComparison.Ordinal);
        }

        using var zip = ZipFile.OpenRead(path);
        Assert.Null(zip.GetEntry("scripts/notes.txt"));
        Assert.NotNull(zip.GetEntry("settings.json"));
        Assert.NotNull(zip.GetEntry("history.db"));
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_backup_cannot_shorten_the_life_of_existing_messages_or_logs(bool withHistory) => OneThread.Run(async () =>
    {
        var now = DateTimeOffset.UtcNow;
        var net = new NetworkConfig { Name = "Net", Host = "irc.test", Nick = "me" };
        var settings = new Settings { Networks = [net], Preferences = new Preferences { HistoryDays = 7, LogDays = 7 } };
        var path = In("old.zip");
        Directory.CreateDirectory(In("one"));
        await using (var source = new TestApp(settings: settings, folder: In("one")))
        {
            AddLines(source.App.History);
            await Backup.CreateAsync(source.App, path, withHistory, null);
        }

        var folder = Directory.CreateDirectory(In("two")).FullName;
        var log = In("two", "mine.txt");
        File.WriteAllText(log, "old log");
        File.SetLastWriteTimeUtc(log, now.AddDays(-10).UtcDateTime);
        File.WriteAllLines(In("two", "own-logs.txt"), [log]);
        var database = In("two", "history.db");
        await using (var old = new HistoryStore(database))
        {
            AddLines(old);
        }

        var here = new Settings { Networks = [net] };
        new SettingsStore(folder).Save(here);
        await Backup.PrepareAsync(path, folder, null, _ => throw new InvalidOperationException(), HistoryLimits.Of(here.Preferences));
        Backup.Finish(folder);
        var restored = new SettingsStore(folder).Load();
        await using var t = new TestApp(history: new HistoryStore(database), settings: restored, folder: folder);
        t.App.Preferences.ConnectsAtStart = false;
        await t.App.StartAsync();
        Assert.Equal(withHistory ? 3 : 43, (await t.App.History.LatestAsync(net.Id, "ann", 50)).Length);
        Assert.True(File.Exists(log));
        Assert.Contains(t.Listener.Said, s => s.Contains("/set log_days 7 -yes", StringComparison.Ordinal));
        if (!withHistory)
        {
            Assert.Contains(t.Listener.Said, s => s.Contains("40 lines of history", StringComparison.Ordinal));
            Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/set history_days 7 -yes"));
            Assert.Equal(3, (await t.App.History.LatestAsync(net.Id, "ann", 50)).Length);
        }

        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/set log_days 7 -yes"));
        await t.Until(() => !File.Exists(log), "the old log", 10);
        var description = Backup.Look(path).Replaces;
        Assert.Contains("7 days", description, StringComparison.Ordinal);
        Assert.Equal(!withHistory, description.Contains("Your history stays", StringComparison.Ordinal));

        void AddLines(HistoryStore history)
        {
            for (var i = 0; i < 43; i++)
            {
                history.Add(net.Id, "ann", new StoredLine(now.AddDays(i < 40 ? -10 : 0), LineKind.Message, "ann", $"line {i}"));
            }
        }
    });

    [Fact]
    public void A_backup_names_the_commands_it_left_out() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: _folder);
        t.App.Current = t.Network.Server;
        const string Command = "/msg NickServ IDENTIFY example";
        t.Network.Config.CommandsOnConnect = ["/join #a", Command];
        t.App.Settings.Aliases["mine"] = Command;
        t.App.Settings.Aliases["hello"] = "/say hello";
        t.App.Preferences.CommandKeys["F9"] = Command;
        t.App.Preferences.CommandKeys["F8"] = "/join #a";

        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, $"/backup create -nohistory {In("plain backup.zip")}"));
        var answer = t.App.Announcer.Last;
        Assert.Contains("commands of Net", answer, StringComparison.Ordinal);
        Assert.Contains("1 alias", answer, StringComparison.Ordinal);
        Assert.Contains("1 key", answer, StringComparison.Ordinal);
        Assert.DoesNotContain("example", answer, StringComparison.Ordinal);

        var copy = In("all settings.zip");
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, $"/backup create -nohistory -password abc {copy}"));
        Assert.EndsWith($"Backup saved to {copy}, with your saved passwords", t.App.Announcer.Last, StringComparison.Ordinal);
    });

    [Fact]
    public void A_backup_says_when_it_has_no_passwords() => OneThread.Run(async () =>
    {
        var system = new SystemKeys("keyring", "In the keyring", []);
        var folder = Directory.CreateDirectory(In("one")).FullName;
        var secrets = new MovableSecrets(folder, system);
        Assert.Null(secrets.Change(PasswordStorage.Password, "cats"));
        secrets.Keep("net/account", "sesame");
        secrets.Keep("net/server", "sesame too");

        await using (var locked = new TestApp(folder: folder, secrets: new MovableSecrets(folder, system)))
        {
            var (_, told) = await Backup.CreateWithReportAsync(locked.App, In("locked.zip"), hasHistory: false, "abc");
            Assert.StartsWith(", but without your saved passwords, because they can't be read now. Your saved passwords are locked", told, StringComparison.Ordinal);
        }

        await using var open = new TestApp(folder: folder, secrets: secrets);
        Assert.Equal(", with your saved passwords", (await Backup.CreateWithReportAsync(open.App, In("open.zip"), hasHistory: false, "abc")).Told);

        // One of them is damaged.
        var file = Path.Combine(folder, "secrets.json");
        var all = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file))!;
        all["net/server"] = "AAAA";
        File.WriteAllText(file, all.ToJsonString());
        var half = new MovableSecrets(folder, system);
        Assert.True(half.Unlock("cats"));
        await using var partly = new TestApp(folder: folder, secrets: half);
        Assert.Equal(", with your saved passwords, but 1 of them can't be read on this computer and isn't in it",
            (await Backup.CreateWithReportAsync(partly.App, In("half.zip"), hasHistory: false, "abc")).Told);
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

    [Theory]
    [InlineData("history.db")]
    [InlineData("settings.json")]
    public void A_file_in_use_leaves_the_whole_restore_for_the_next_start(string held)
    {
        if (!OperatingSystem.IsWindows())
        {
            // Other systems can move a file that is open.
            return;
        }

        Directory.CreateDirectory(In("restore"));
        foreach (var part in new[] { "history.db", "history.db-wal", "history.db-shm", "settings.json", "settings.json.old" })
        {
            File.WriteAllText(In(part), "old " + part);
        }

        File.WriteAllText(In("restore", "history.db"), "new history");
        File.WriteAllText(In("restore", "settings.json"), "new settings");
        Directory.CreateDirectory(In("scripts"));
        Directory.CreateDirectory(In("restore", "scripts"));
        File.WriteAllText(In("scripts", "old.js"), "old");
        File.WriteAllText(In("restore", "scripts", "new.js"), "new");
        using (var file = File.OpenRead(In("restore", held)))
        using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
        using (limit.Token.Register(file.Dispose))
        {
            var start = TimeProvider.System.GetTimestamp();
            Assert.ThrowsAny<IOException>(() => Backup.Finish(_folder));
            Assert.Equal("old history.db", File.ReadAllText(In("history.db")));
            Assert.Equal("old history.db-wal", File.ReadAllText(In("history.db-wal")));
            Assert.Equal("old history.db-shm", File.ReadAllText(In("history.db-shm")));
            Assert.Equal("old settings.json", File.ReadAllText(In("settings.json")));
            Assert.Equal("old settings.json.old", File.ReadAllText(In("settings.json.old")));
            Assert.True(File.Exists(In("scripts", "old.js")));
            Assert.True(File.Exists(In("restore", "scripts", "new.js")));
            Assert.True(TimeProvider.System.GetElapsedTime(start) >= TimeSpan.FromSeconds(2));
        }

        Backup.Finish(_folder);
        Assert.Equal("new history", File.ReadAllText(In("history.db")));
        Assert.Equal("new settings", File.ReadAllText(In("settings.json")));
        Assert.Equal("old " + held, File.ReadAllText(In(Backup.Replaced, held)));
        Assert.True(File.Exists(In("scripts", "new.js")));
        Assert.False(Directory.Exists(In("restore")));
    }

    [Theory]
    [InlineData("history.db")]
    [InlineData("settings.json")]
    public void Several_starts_after_a_broken_restore_keep_every_copy(string part)
    {
        Directory.CreateDirectory(In("restore"));
        Directory.CreateDirectory(In(Backup.Replaced));
        File.WriteAllText(In("restore", "history.db"), "new history");
        File.WriteAllText(In("restore", "settings.json"), "new settings");
        File.WriteAllText(In(Backup.Replaced, part), "original");
        File.WriteAllText(In(Backup.Replaced, part + ".between"), "first");
        File.WriteAllText(In(part), "second");
        for (var i = 0; i < 3; i++)
        {
            Backup.Finish(_folder);
        }

        Assert.Equal("new history", File.ReadAllText(In("history.db")));
        Assert.Equal("new settings", File.ReadAllText(In("settings.json")));
        Assert.Equal("original", File.ReadAllText(In(Backup.Replaced, part)));
        Assert.Equal("first", File.ReadAllText(In(Backup.Replaced, part + ".between")));
        Assert.Equal("second", File.ReadAllText(In(Backup.Replaced, part + ".between.2")));
    }

    [Theory]
    [InlineData("history.db", "-wal", "-shm")]
    [InlineData("settings.json", ".old", ".old")]
    public void Files_that_go_together_keep_the_same_name_after_an_interrupted_restore(string part, string extra, string held)
    {
        Directory.CreateDirectory(In("restore"));
        Directory.CreateDirectory(In(Backup.Replaced));
        File.WriteAllText(In("restore", "settings.json"), "new settings");
        File.WriteAllText(In("restore", part), "new");
        File.WriteAllText(In(Backup.Replaced, part), "original");
        File.WriteAllText(In(Backup.Replaced, part + ".between" + held), "earlier");
        File.WriteAllText(In(part), "second");
        File.WriteAllText(In(part + extra), "with the second");

        Backup.Finish(_folder);

        Assert.False(File.Exists(In(Backup.Replaced, part + extra)));
        Assert.Equal("original", File.ReadAllText(In(Backup.Replaced, part)));
        Assert.Equal("earlier", File.ReadAllText(In(Backup.Replaced, part + ".between" + held)));
        Assert.Equal("second", File.ReadAllText(In(Backup.Replaced, part + ".between.2")));
        Assert.Equal("with the second", File.ReadAllText(In(Backup.Replaced, part + ".between.2" + extra)));
    }

    [Fact]
    public void A_second_restore_that_cannot_start_leaves_the_first_one_whole() => OneThread.Run(async () =>
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var path = await MakeAsync(hasHistory: false, password: null);
        Directory.CreateDirectory(In("two", "restore"));
        var first = In("two", "restore", "history.db");
        var second = In("two", "restore", "settings.json");
        File.WriteAllText(first, "waiting history");
        File.WriteAllText(second, "{}");
        using (File.OpenRead(second))
        {
            var error = await Assert.ThrowsAnyAsync<Exception>(() => Backup.PrepareAsync(path, In("two"), null, _ => new MemorySecretStore()));
            Assert.True(error is IOException or UnauthorizedAccessException);
        }

        Backup.Finish(In("two"));
        Assert.Equal("waiting history", File.ReadAllText(In("two", "history.db")));
        Assert.Equal("{}", File.ReadAllText(In("two", "settings.json")));
    });

    [Fact]
    public void Another_restore_keeps_what_an_unfinished_one_moved() => OneThread.Run(async () =>
    {
        var path = await MakeAsync(hasHistory: true, password: null);
        for (var i = 0; i < 2; i++)
        {
            Directory.CreateDirectory(In("two", "restore"));
            Directory.CreateDirectory(In("two", Backup.Replaced));
            File.WriteAllText(In("two", "restore", "settings.json"), "{}");
            File.WriteAllText(In("two", Backup.Replaced, "settings.json"), "{}");
            File.WriteAllText(In("two", Backup.Replaced, "history.db"), "old " + i);
            await Backup.PrepareAsync(path, In("two"), null, _ => new MemorySecretStore());
        }

        Backup.Finish(In("two"));
        var saved = Directory.GetDirectories(In("two"), Backup.Replaced + "-*");
        Assert.Equal(["old 0", "old 1"], saved.Select(d => File.ReadAllText(Path.Combine(d, "history.db"))).Order(StringComparer.Ordinal));
        Assert.StartsWith("SQLite", File.ReadAllText(In("two", "history.db")), StringComparison.Ordinal);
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
