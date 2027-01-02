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
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AppleCat.Core;

/// <summary>What is in a backup.</summary>
public sealed record BackupContents(bool HasHistory, bool HasScripts, bool HasPasswords)
{
    /// <summary>The folders in it, as the user knows them. What is in those now is replaced as a whole.</summary>
    public string Folders { get; init; } = "";

    public HistoryLimits Limits { get; init; } = new(0, 0, 0, 0);

    private string Retention()
    {
        var text = HasHistory ? "" : " Your history stays.";
        if (Limits.Days > 0)
        {
            text += $" The backup keeps history for {Wording.Count(Limits.Days, "day", "days")}.";
        }

        if (Limits.EventDays > 0)
        {
            text += $" It keeps events for {Wording.Count(Limits.EventDays, "day", "days")}.";
        }

        if (Limits.Megabytes > 0)
        {
            text += $" It keeps up to {Limits.Megabytes} MB of history.";
        }

        if (Limits.LogDays > 0)
        {
            text += $" It keeps text logs for {Wording.Count(Limits.LogDays, "day", "days")} after the last line.";
        }

        return text + (!HasHistory || Limits.LogDays > 0 ? " Shorter limits for files you keep here wait for your agreement." : "");
    }

    /// <summary>What restoring it does, to say before.</summary>
    public string Replaces => $"This replaces: settings{(Folders.Length > 0 ? ", " + Folders : "")}{(HasHistory ? ", history" : "")}. "
        + $"What you have now is kept in the folder {Backup.Replaced}, beside your settings, until the next time you restore." + Retention();
}

/// <summary>The password isn't the one that the backup was made with.</summary>
public sealed class WrongPasswordException : Exception
{
    public WrongPasswordException()
        : base("The password is wrong")
    {
    }

    public WrongPasswordException(string message)
        : base(message)
    {
    }

    public WrongPasswordException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>
/// The user's settings and scripts in one zip file, with the history and passwords if they want
/// that. Passwords are encrypted with one of the user's own (PKCS #12), as what protects them on
/// this computer works nowhere else.
/// </summary>
public static class Backup
{
    private const string SettingsName = "settings.json";
    private const string HistoryName = "history.db";
    private const string PasswordsName = "passwords.p12";
    private static readonly string[] _scriptFolders = ["scripts", "plugins"];

    /// <summary>Where the certificates are that AppleCat made.</summary>
    internal const string Certificates = "certificates";

    /// <summary>Where the sound themes are.</summary>
    internal const string Themes = "themes";
    internal const string OwnSounds = "sounds";

    private static readonly string[] _folders = [.. _scriptFolders, Certificates, Themes, OwnSounds, ColorThemes.Folder];

    private static readonly (string Folder, string Name)[] _folderNames =
    [
        ("scripts", "scripts"), ("plugins", "plugins"), (OwnSounds, "people sounds"), (Themes, "sound themes"), (ColorThemes.Folder, "color themes"), (Certificates, "your certificates"),
    ];

    /// <summary>Where a backup waits to be used by the next start.</summary>
    private const string Waiting = "restore";

    /// <summary>Where that puts what was there before.</summary>
    public const string Replaced = "before-restore";

    /// <summary>One that makes guessing the password slow.</summary>
    private static readonly PbeParameters _encryption = new(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 600_000);

    /// <summary>Marks the secret in the file as ours. From the numbers made of a random UUID.</summary>
    private static readonly Oid _kind = new("2.25.187440964530821673359407265921768421937");

    /// <summary>Where a backup goes when nothing else was chosen, under a name that isn't there yet.</summary>
    public static string UsualPath(ChatApp app, string? folder = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        folder ??= Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) is { Length: > 0 } documents && Directory.Exists(documents) ? documents : app.DataFolder;
        var name = Path.Combine(folder, string.Create(CultureInfo.InvariantCulture, $"AppleCat backup {app.Clock.GetLocalNow():yyyy-MM-dd}"));
        var path = name + ".zip";
        for (var number = 2; File.Exists(path); number++)
        {
            path = $"{name} ({number}).zip";
        }

        return path;
    }

    /// <summary>What to say after a backup was made without some of the certificates, or nothing when it has all.</summary>
    public static string LeftOut(int certificates) => certificates == 0 ? ""
        : $", and without {Wording.Count(certificates, "certificate", "certificates")} whose key isn't protected. Only a backup with a password can have {(certificates == 1 ? "it" : "them")}";

    private static string CommandsLeftOut(Settings original, Settings copy)
    {
        var networks = original.Networks.Zip(copy.Networks).Where(pair => pair.First.CommandsOnConnect.Count > pair.Second.CommandsOnConnect.Count)
            .Select(pair => pair.First.ToString()).ToList();
        var aliases = original.Aliases.Count - copy.Aliases.Count;
        var keys = original.Preferences.CommandKeys.Count - copy.Preferences.CommandKeys.Count;
        List<string> missing = [];
        if (networks.Count > 0)
        {
            missing.Add("the commands of " + Wording.And(networks));
        }

        if (aliases > 0)
        {
            missing.Add(Wording.Count(aliases, "alias", "aliases"));
        }

        if (keys > 0)
        {
            missing.Add(Wording.Count(keys, "key", "keys"));
        }

        return missing.Count == 0 ? "" : $". To include {Wording.And(missing)}, make a backup with a password";
    }

    /// <summary>
    /// Makes a backup. Without a <paramref name="password"/> there are no passwords in it, and no
    /// certificates whose key is open in their file. Returns how many of those were left out.
    /// </summary>
    public static async Task<int> CreateAsync(ChatApp app, string path, bool hasHistory, string? password) =>
        (await CreateWithReportAsync(app, path, hasHistory, password)).Certificates;

    /// <summary>Makes a backup and gives the rest of the sentence that begins with "Backup saved": whether passwords are in it, and what was left out.</summary>
    public static async Task<(int Certificates, string Told)> CreateWithReportAsync(ChatApp app, string path, bool hasHistory, string? password)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (await app.SaveNowAsync() is { } problem)
        {
            app.TellProblem("Settings couldn't be saved: " + problem);
        }

        // What has passwords in it goes with the passwords, as in the file of the settings.
        var settings = app.WithoutSecrets();
        settings.IsRunning = false;
        var secrets = string.IsNullOrEmpty(password) ? null
            : app.Secrets.Names.Select(n => (Name: n, Secret: app.Secrets.Find(n))).Where(s => s.Secret is not null).ToDictionary(s => s.Name, s => s.Secret!);
        var told = secrets is null ? ", without saved passwords" : WithPasswords(app.Secrets, secrets.Count);
        var leftOut = 0;
        var commands = secrets is null ? CommandsLeftOut(app.Settings, settings) : "";
        List<string> missing = [];

        // Beside the backup, where there is room for it, under names that nobody else has there.
        var mark = $"{path}.{Guid.NewGuid():N}";
        var (newer, history) = (mark + ".new", mark + ".history");
        try
        {
            if (hasHistory)
            {
                await app.History.CopyToAsync(history);
            }

            await Task.Run(() =>
            {
                HashSet<string> open = [];
                var certificates = Path.Combine(app.DataFolder, Certificates);
                foreach (var file in Directory.Exists(certificates) ? Directory.EnumerateFiles(certificates, "*", SearchOption.AllDirectories) : [])
                {
                    if (HasOpenKey(file))
                    {
                        // As good as a password, so it goes with those.
                        open.Add(file);
                        secrets?.Add(KeyFile + Path.GetRelativePath(app.DataFolder, file).Replace('\\', '/'), Convert.ToBase64String(File.ReadAllBytes(file)));
                    }
                }

                leftOut = secrets is null ? open.Count : 0;
                var partial = false;
                using (var zip = new ZipArchive(PrivateFile.Create(newer, replaces: false), ZipArchiveMode.Create))
                {
                    using (var entry = zip.CreateEntry(SettingsName).Open())
                    {
                        SettingsStore.Write(entry, settings);
                    }

                    var buffer = new byte[81920];
                    foreach (var folder in _folders.Select(f => Path.Combine(app.DataFolder, f)).Where(Directory.Exists))
                    {
                        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Where(f => !open.Contains(f)))
                        {
                            var name = Path.GetRelativePath(app.DataFolder, file).Replace('\\', '/');
                            if (!IsScript(name))
                            {
                                zip.CreateEntryFromFile(file, name);
                            }
                            else if (!AddFile(zip, file, name, buffer, out var started))
                            {
                                missing.Add(name);
                                partial |= started;
                            }
                        }
                    }

                    if (hasHistory)
                    {
                        zip.CreateEntryFromFile(history, HistoryName);
                    }

                    if (secrets is not null)
                    {
                        using var entry = zip.CreateEntry(PasswordsName, CompressionLevel.NoCompression).Open();
                        entry.Write(Encrypt(secrets, password!));
                    }
                }

                // A file that stopped reading part way through mustn't be restored in pieces.
                if (partial)
                {
                    using var clean = ZipFile.Open(newer, ZipArchiveMode.Update);
                    foreach (var name in missing)
                    {
                        clean.GetEntry(name)?.Delete();
                    }
                }

                File.Move(newer, path, overwrite: true);
            });
        }
        finally
        {
            File.Delete(history);
            File.Delete(newer);
        }

        var files = missing.Count == 0 ? "" : $". AppleCat couldn't read {Wording.And(missing)} and left {(missing.Count == 1 ? "it" : "them")} out";
        return (leftOut, told + LeftOut(leftOut) + commands + files);
    }

    /// <summary>What a backup with a password says of the passwords in it. Some may not be readable now, and then it lacks them.</summary>
    private static string WithPasswords(ISecretStore from, int read)
    {
        // A store that can't read what is there can't tell either what there is.
        if (from.MayHave(Guid.NewGuid().ToString()))
        {
            return $", but without your saved passwords, because they can't be read now. {from.Problem}. Make another backup when they can";
        }

        var unread = from.Names.Count - read;
        return ", with your saved passwords" + (unread <= 0 ? "" : $", but {Wording.Count(unread, "of them", "of them")} can't be read on this computer and {(unread == 1 ? "isn't" : "aren't")} in it");
    }

    // A script may still be writing to its files. Only a problem reading one of those
    // can leave it out. A problem writing to the backup must always stop the whole thing.
    private static bool AddFile(ZipArchive zip, string path, string name, byte[] buffer, out bool started)
    {
        started = false;
        FileStream source;
        DateTime time;
        try
        {
            time = File.GetLastWriteTime(path);
            source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        using (source)
        {
            var entry = zip.CreateEntry(name);
            started = true;
            if (time.Year is >= 1980 and <= 2107)
            {
                entry.LastWriteTime = time;
            }

            using var to = entry.Open();
            // A file in use can keep growing while we read it.
            long left = -1;
            do
            {
                int read;
                try
                {
                    if (left < 0)
                    {
                        left = source.Length;
                    }

                    read = source.Read(buffer, 0, (int)Math.Min(left, buffer.Length));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    return false;
                }

                if (read == 0)
                {
                    return left == 0;
                }

                to.Write(buffer, 0, read);
                left -= read;
            }
            while (left > 0);

            return true;
        }
    }

    /// <summary>Marks a file among the passwords.</summary>
    private const string KeyFile = "file:";

    /// <summary>Whoever gets the file has the key in it, without a password.</summary>
    private static bool HasOpenKey(string file)
    {
        var bytes = File.ReadAllBytes(file);
        if (System.Text.Encoding.Latin1.GetString(bytes) is var text && text.Contains("PRIVATE KEY-----", StringComparison.Ordinal))
        {
            return text.Replace("ENCRYPTED PRIVATE KEY-----", "", StringComparison.Ordinal).Contains("PRIVATE KEY-----", StringComparison.Ordinal)
                && !text.Contains("Proc-Type: 4,ENCRYPTED", StringComparison.Ordinal);
        }

        try
        {
            _ = Pkcs8PrivateKeyInfo.Decode(bytes, out _);
            return true;
        }
        catch (CryptographicException)
        {
            // The other form that has keys in it.
        }

        try
        {
            using var certificate = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadPkcs12(bytes, null);
            return certificate.HasPrivateKey;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    private static HistoryLimits LimitsOf(ZipArchiveEntry settings)
    {
        try
        {
            using var stream = settings.Open();
            using var json = JsonDocument.Parse(stream);
            if (json.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("Its settings can't be read");
            }

            json.RootElement.TryGetProperty(nameof(Settings.Preferences), out var p);
            int Number(string name) => p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out var value)
                && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var count) ? count : 0;
            return new(Number(nameof(Preferences.HistoryDays)), Number(nameof(Preferences.EventDays)),
                Number(nameof(Preferences.HistoryMegabytes)), Number(nameof(Preferences.LogDays)));
        }
        catch (JsonException e)
        {
            throw new InvalidDataException("Its settings can't be read", e);
        }
    }

    /// <summary>What is in a file. Throws an <see cref="InvalidDataException"/> when it isn't a backup.</summary>
    public static BackupContents Look(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        return zip.GetEntry(SettingsName) is not { } settings ? throw new InvalidDataException("It isn't an AppleCat backup")
            : new(zip.GetEntry(HistoryName) is not null, zip.Entries.Any(e => IsScript(NameOf(e))), zip.GetEntry(PasswordsName) is not null)
            {
                Limits = settings.Length == 0 ? new(0, 0, 0, 0) : LimitsOf(settings),
                Folders = string.Join(", ", _folderNames.Where(f => zip.Entries.Any(e => NameOf(e).StartsWith(f.Folder + "/", StringComparison.Ordinal))).Select(f => f.Name)),
            };
    }

    /// <summary>
    /// Gets a backup ready, for the next start to use: nothing that is in use can be replaced.
    /// Without a password, those saved here stay.
    /// </summary>
    /// <param name="path">The backup.</param>
    /// <param name="dataFolder">Where AppleCat keeps its data.</param>
    /// <param name="password">What the passwords in it are encrypted with, or null to leave them.</param>
    /// <param name="protect">Makes what keeps passwords in a folder on this computer.</param>
    /// <param name="current">The limits agreed to here, or null to keep everything here until asked.</param>
    public static Task PrepareAsync(string path, string dataFolder, string? password, Func<string, ISecretStore> protect, HistoryLimits? current = null)
    {
        ArgumentNullException.ThrowIfNull(protect);
        return Task.Run(() =>
        {
            // Under a name that nobody else has there.
            var (ready, waiting) = (Path.Combine(dataFolder, $"{Waiting}.{Guid.NewGuid():N}.new"), Path.Combine(dataFolder, Waiting));
            if (Directory.Exists(waiting) && !IsWaiting(waiting) && Directory.EnumerateFileSystemEntries(waiting).Any())
            {
                throw new IOException($"The folder {waiting} is in the way. Move it to another place first");
            }

            try
            {
                Directory.CreateDirectory(ready);
                var passwords = Unpack(path, ready);
                var store = new SettingsStore(ready);
                var restored = store.Load();
                if (store.Problem is { } problem)
                {
                    throw new InvalidDataException("Its settings can't be read: " + problem);
                }

                // Text logs stay here. Only the history that came with the backup can keep its own limits.
                var here = current ?? new HistoryLimits(0, 0, 0, 0);
                var agreed = File.Exists(Path.Combine(ready, HistoryName))
                    ? (restored.AgreedLimits ?? HistoryLimits.Of(restored.Preferences)) with { LogDays = here.LogDays }
                    : here;
                var file = Path.Combine(ready, SettingsName);
                var all = JsonNode.Parse(File.ReadAllText(file)) as JsonObject ?? throw new InvalidDataException("Its settings can't be read");
                all[nameof(Settings.AgreedLimits)] = JsonSerializer.SerializeToNode(agreed, SettingsJson.Default.HistoryLimits);
                File.WriteAllText(file, all.ToJsonString(SettingsJson.Default.Options));

                if (passwords is not null && !string.IsNullOrEmpty(password))
                {
                    var secrets = protect(ready);
                    foreach (var (name, secret) in Decrypt(passwords, password))
                    {
                        if (name.StartsWith(KeyFile, StringComparison.Ordinal))
                        {
                            PutKey(ready, name[KeyFile.Length..], secret);
                        }
                        else
                        {
                            secrets.Keep(name, secret);
                        }
                    }

                    if (secrets.Problem is { } trouble)
                    {
                        throw new IOException(trouble);
                    }
                }

                // Move a previous restore aside in one piece until the new one is ready.
                var unfinished = IsWaiting(waiting);
                var previous = waiting + $"-{Guid.NewGuid():N}";
                if (Directory.Exists(waiting))
                {
                    Move(waiting, previous);
                }

                try
                {
                    var replaced = Path.Combine(dataFolder, Replaced);
                    if (Directory.Exists(replaced) && (unfinished || !IsWaiting(replaced)) && Directory.EnumerateFileSystemEntries(replaced).Any())
                    {
                        // The only copy of a file can be here, or the whole folder can be the user's own.
                        Move(replaced, $"{replaced}-{Guid.NewGuid():N}");
                    }
                    else
                    {
                        Clear(replaced);
                    }

                    Move(ready, waiting);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    if (Directory.Exists(previous))
                    {
                        Move(previous, waiting);
                    }

                    throw;
                }

                try
                {
                    Clear(previous);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // The new one is in place. What was left of the old one stays under its other name.
                }
            }
            finally
            {
                Clear(ready);
            }
        });
    }

    /// <summary>What was being unpacked as the program ended. Only the program gives such names.</summary>
    internal static List<string> Unfinished(string dataFolder) =>
        [.. Directory.EnumerateDirectories(dataFolder, Waiting + ".*.new").Where(d => Guid.TryParseExact(Path.GetFileName(d)[(Waiting.Length + 1)..^4], "N", out _))];

    /// <summary>It has what every backup has, and so isn't a folder of the user's own.</summary>
    private static bool IsWaiting(string folder) => File.Exists(Path.Combine(folder, SettingsName));

    /// <summary>Puts a certificate with its key back where it was.</summary>
    private static void PutKey(string folder, string name, string content)
    {
        var place = Path.GetFullPath(Path.Combine(folder, Certificates)) + Path.DirectorySeparatorChar;
        var file = Path.GetFullPath(Path.Combine(folder, name));
        if (!file.StartsWith(place, StringComparison.Ordinal))
        {
            throw new InvalidDataException("It has a file that would go outside AppleCat's folder");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        using var to = PrivateFile.Create(file);
        to.Write(Convert.FromBase64String(content));
    }

    private const int MostFiles = 100_000;
    private const int MostPasswordBytes = 16 * 1024 * 1024;

    /// <summary>
    /// Takes out what is AppleCat's and leaves the rest. What a file says about its sizes can be
    /// wrong, so no more than that is written. Gives the passwords, still encrypted.
    /// </summary>
    private static byte[]? Unpack(string path, string into)
    {
        _ = Look(path);
        using var zip = ZipFile.OpenRead(path);
        var root = Path.GetFullPath(into) + Path.DirectorySeparatorChar;
        var wanted = zip.Entries.Select(e => (Entry: e, Name: NameOf(e)))
            .Where(e => !e.Name.EndsWith('/') && (e.Name is SettingsName or HistoryName || _folders.Any(f => e.Name.StartsWith(f + "/", StringComparison.Ordinal)))).ToList();
        if (wanted.Count > MostFiles)
        {
            throw new InvalidDataException("It has too many files for a backup");
        }

        if (wanted.Sum(e => e.Entry.Length) is var needed && Room(into) is { } room && needed > room)
        {
            throw new IOException($"There isn't enough room: it needs {Uploads.Size(needed)}, and {Uploads.Size(room)} are free");
        }

        foreach (var (entry, name) in wanted)
        {
            var file = Path.GetFullPath(Path.Combine(into, name));
            if (!file.StartsWith(root, StringComparison.Ordinal))
            {
                throw new InvalidDataException("It has a file that would go outside AppleCat's folder");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            using var from = entry.Open();
            using var to = PrivateFile.Create(file);
            Copy(from, to, entry.Length);
        }

        if (zip.GetEntry(PasswordsName) is not { } kept)
        {
            return null;
        }

        using var secrets = kept.Open();
        using var bytes = new MemoryStream();
        Copy(secrets, bytes, MostPasswordBytes);
        return bytes.ToArray();
    }

    private static void Copy(Stream from, Stream to, long most)
    {
        var part = new byte[81920];
        for (int read; (read = from.Read(part)) > 0; to.Write(part, 0, read))
        {
            if ((most -= read) < 0)
            {
                throw new InvalidDataException("One of its files is larger than it says");
            }
        }
    }

    /// <summary>How much fits on the disk of a folder, or null when it doesn't say.</summary>
    private static long? Room(string folder)
    {
        try
        {
            return new DriveInfo(Path.GetFullPath(folder)).AvailableFreeSpace;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Puts a backup that waits in place, and what it replaces in <see cref="Replaced"/>. For the
    /// start, before anything is read. When it is broken off, the next start goes on with it.
    /// </summary>
    public static void Finish(string dataFolder)
    {
        var (waiting, replaced) = (Path.Combine(dataFolder, Waiting), Path.Combine(dataFolder, Replaced));
        if (Directory.Exists(dataFolder))
        {
            foreach (var left in Unfinished(dataFolder))
            {
                try
                {
                    Directory.Delete(left, recursive: true);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // It goes the next time.
                }
            }
        }

        if (!IsWaiting(waiting))
        {
            return;
        }

        Directory.CreateDirectory(replaced);

        // The settings come last: as long as they are there, it isn't finished.
        var moved = new Stack<(string From, string To)>();
        void Put(string from, string to)
        {
            Move(from, to);
            moved.Push((from, to));
        }

        try
        {
            foreach (var from in Directory.EnumerateFileSystemEntries(waiting).OrderBy(f => Path.GetFileName(f) == SettingsName).ToList())
            {
                var name = Path.GetFileName(from);
                string[] parts = name switch
                {
                    HistoryName => ["", "-wal", "-shm"],
                    SettingsName => ["", ".old"],
                    _ => [""],
                };
                var place = PlaceFor(Path.Combine(replaced, name), parts);
                foreach (var part in parts)
                {
                    var old = Path.Combine(dataFolder, name + part);
                    if (Path.Exists(old))
                    {
                        Put(old, place + part);
                    }
                }

                Put(from, Path.Combine(dataFolder, name));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The program will start anyway. Give it back its settings and history together.
            Exception? problem = null;
            while (moved.TryPop(out var step))
            {
                try
                {
                    Move(step.To, step.From);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    problem ??= error;
                }
            }

            if (problem is not null)
            {
                throw new IOException($"{e.Message} Some files couldn't be put back: {problem.Message}", e);
            }

            throw;
        }

        Directory.Delete(waiting);
    }

    // What is here already is the original. A start in between may have written another copy.
    private static string PlaceFor(string path, string[] parts)
    {
        bool Taken(string name) => parts.Any(part => Path.Exists(name + part));
        if (!Taken(path))
        {
            return path;
        }

        var place = path + ".between";
        for (var number = 2; Taken(place); number++)
        {
            place = $"{path}.between.{number}";
        }

        return place;
    }

    private static void Move(string from, string to)
    {
        var start = TimeProvider.System.GetTimestamp();
        while (true)
        {
            try
            {
                Directory.Move(from, to);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && TimeProvider.System.GetElapsedTime(start) < TimeSpan.FromSeconds(2))
            {
                Thread.Sleep(50);
            }
        }
    }

    /// <summary>Its name with /, as Windows takes both. One that leads elsewhere by dots isn't from us, and could pass for something else.</summary>
    private static string NameOf(ZipArchiveEntry entry)
    {
        var name = entry.FullName.Replace('\\', '/');
        return name.Split('/').Any(p => p is "." or "..") ? throw new InvalidDataException("It has a file that would go to another place than it says") : name;
    }

    private static bool IsScript(string name) => _scriptFolders.Any(f => name.StartsWith(f + "/", StringComparison.Ordinal));

    private static void Clear(params string[] folders)
    {
        foreach (var folder in folders.Where(Directory.Exists))
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static byte[] Encrypt(Dictionary<string, string> secrets, string password)
    {
        var text = JsonSerializer.SerializeToUtf8Bytes(secrets);
        var writer = new System.Formats.Asn1.AsnWriter(System.Formats.Asn1.AsnEncodingRules.DER);
        writer.WriteOctetString(text);
        var contents = new Pkcs12SafeContents();
        contents.AddSecret(_kind, writer.Encode());
        var builder = new Pkcs12Builder();
        builder.AddSafeContentsEncrypted(contents, password, _encryption);
        builder.SealWithMac(password, _encryption.HashAlgorithm, _encryption.IterationCount);
        return builder.Encode();
    }

    private static Dictionary<string, string> Decrypt(byte[] data, string password)
    {
        try
        {
            var file = Pkcs12Info.Decode(data, out _);
            if (!file.VerifyMac(password))
            {
                throw new WrongPasswordException();
            }

            foreach (var contents in file.AuthenticatedSafe)
            {
                contents.Decrypt(password);
                if (contents.GetBags().OfType<Pkcs12SecretBag>().FirstOrDefault(b => b.GetSecretType().Value == _kind.Value) is { } bag)
                {
                    var text = new System.Formats.Asn1.AsnReader(bag.SecretValue, System.Formats.Asn1.AsnEncodingRules.DER).ReadOctetString();
                    return JsonSerializer.Deserialize<Dictionary<string, string>>(text) ?? [];
                }
            }
        }
        catch (Exception e) when (e is CryptographicException or JsonException or System.Formats.Asn1.AsnContentException)
        {
            throw new InvalidDataException("Its passwords can't be read: " + e.Message, e);
        }

        throw new InvalidDataException("There are no passwords in it that can be read");
    }
}
