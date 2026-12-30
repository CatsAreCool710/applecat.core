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

using System.Collections.Immutable;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace AppleCat.Core;

/// <summary>Sounds that go together, from a zip file. What it has none for keeps AppleCat's own.</summary>
public sealed record SoundTheme(string Id, string Name, string Author, string Description, ImmutableDictionary<SoundEvent, string> Files)
{
    public string Title => $"{Name}, by {Author}";
}

/// <summary>
/// The sound themes that the user added. A theme is a zip file with a sound for each event that has
/// one, named after it, such as own_message.wav, and a theme.txt with a line Name: and one Author:.
/// </summary>
public static class SoundThemes
{
    internal const string About = "theme.txt";

    /// <summary>How long its name can be, in characters.</summary>
    public const int LongestName = 80;

    internal const long MostOfSound = 5 * 1024 * 1024;
    private const long MostOfAll = 50 * 1024 * 1024;
    private const int MostOfAbout = 16 * 1024;

    private static readonly ImmutableDictionary<string, SoundEvent> ByFile = Sounds.All.ToImmutableDictionary(s => s.File, s => s.Event, StringComparer.OrdinalIgnoreCase);

    /// <summary>The event that a sound is for, by the name of its file.</summary>
    internal static SoundEvent? EventOf(string file) => ByFile.TryGetValue(Path.GetFileNameWithoutExtension(file), out var sound) ? sound : null;

    /// <summary>Begins a theme: a folder with its theme.txt, and a list of the names that sounds can have.</summary>
    public static void Begin(string folder, string author)
    {
        if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any())
        {
            throw new IOException("There is something in that folder already");
        }

        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, About), $"Name: {Path.GetFileName(Path.TrimEndingDirectorySeparator(folder))}\nAuthor: {author}\nDescription: \n");
        File.WriteAllLines(Path.Combine(folder, "names.txt"),
        [
            "Put a sound here for each event that you want, named after it, such as mention.wav.",
            $"It can be {Phrases.Join(OwnSounds.Kinds, "or")}. What has none keeps AppleCat's own sound.",
            "This list stays out of the theme.",
            .. Sounds.All.GroupBy(s => s.Group).SelectMany(g => new[] { "", g.Key }.Concat(g.Select(s => $"{s.File}: {s.Name}"))),
        ]);
    }

    /// <summary>Makes a theme of a folder with sounds and a theme.txt.</summary>
    public static void Pack(string folder, string path)
    {
        var (name, author, description) = Read(File.ReadAllText(Path.Combine(folder, About))) ?? throw new InvalidDataException("Its theme.txt needs a line that starts with Name: and one with Author:");
        var files = Directory.EnumerateFiles(folder).Where(f => OwnSounds.IsSound(f) && EventOf(f) is not null && new FileInfo(f).Length <= MostOfSound)
            .GroupBy(f => EventOf(f)!.Value).ToDictionary(g => g.Key, g => g.Order(StringComparer.OrdinalIgnoreCase).First());
        if (files.Count == 0)
        {
            throw new InvalidDataException("It has no sounds that AppleCat knows the names of");
        }

        Make(path, name, author, description, files);
    }

    /// <summary>All themes that were added, by name.</summary>
    public static ImmutableArray<SoundTheme> List(string dataFolder)
    {
        var folder = Path.Combine(dataFolder, Backup.Themes);
        return !Directory.Exists(folder) ? []
            : [.. Directory.EnumerateDirectories(folder).Where(f => Path.GetExtension(f).Length == 0).Select(f => Find(dataFolder, Path.GetFileName(f))).OfType<SoundTheme>().OrderBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>One of them, or null when it isn't there.</summary>
    public static SoundTheme? Find(string dataFolder, string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        if (id.Length == 0 || id != Path.GetFileName(id))
        {
            return null;
        }

        var folder = Path.Combine(dataFolder, Backup.Themes, id);
        try
        {
            var files = ImmutableDictionary.CreateBuilder<SoundEvent, string>();
            foreach (var file in Directory.EnumerateFiles(folder))
            {
                if (ByFile.TryGetValue(Path.GetFileNameWithoutExtension(file), out var sound))
                {
                    files.TryAdd(sound, file);
                }
            }

            return Read(File.ReadAllText(Path.Combine(folder, About))) is var (name, author, description) ? new SoundTheme(id, name, author, description, files.ToImmutable()) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Adds a theme, in place of one with the same name and author. Throws
    /// <see cref="InvalidDataException"/> when the file isn't one.
    /// </summary>
    public static SoundTheme Add(string dataFolder, string path)
    {
        if (Directory.Exists(path))
        {
            var packed = Path.Combine(Path.GetTempPath(), $"applecat-theme-{Guid.NewGuid():N}.zip");
            try
            {
                Pack(path, packed);
                return Add(dataFolder, packed);
            }
            finally
            {
                File.Delete(packed);
            }
        }

        using var zip = ZipFile.OpenRead(path);
        var about = zip.Entries.FirstOrDefault(e => e.Name.Equals(About, StringComparison.OrdinalIgnoreCase)) ?? throw new InvalidDataException("It has no theme.txt, so it isn't a sound theme");
        var (name, author, _) = Read(Encoding.UTF8.GetString(Unpack(about, MostOfAbout) ?? [])) ?? throw new InvalidDataException("Its theme.txt needs a line that starts with Name: and one with Author:");
        var id = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{name}\n{author}".ToUpperInvariant())).AsSpan(0, 8));
        var folder = Path.Combine(dataFolder, Backup.Themes, id);
        var newer = folder + ".new";
        if (Directory.Exists(newer))
        {
            Directory.Delete(newer, recursive: true);
        }

        Directory.CreateDirectory(newer);
        try
        {
            var left = MostOfAll;
            var known = new HashSet<SoundEvent>();
            foreach (var entry in zip.Entries)
            {
                // Only the name counts, and only names that are known, so nothing gets out of the folder.
                var ending = Path.GetExtension(entry.Name).ToLowerInvariant();
                if (OwnSounds.IsSound(entry.Name) && ByFile.TryGetValue(Path.GetFileNameWithoutExtension(entry.Name), out var sound) && !known.Contains(sound)
                    && Unpack(entry, Math.Min(MostOfSound, left)) is { } bytes)
                {
                    known.Add(sound);
                    left -= bytes.Length;
                    File.WriteAllBytes(Path.Combine(newer, Sounds.Of(sound).File + ending), bytes);
                }
            }

            if (known.Count == 0)
            {
                throw new InvalidDataException("It has no sounds that AppleCat knows the names of");
            }

            File.WriteAllBytes(Path.Combine(newer, About), Unpack(about, MostOfAbout)!);
            var old = folder + ".old";
            if (Directory.Exists(old))
            {
                Directory.Delete(old, recursive: true);
            }

            if (Directory.Exists(folder))
            {
                Directory.Move(folder, old);
            }

            try
            {
                Directory.Move(newer, folder);
            }
            catch
            {
                if (Directory.Exists(old))
                {
                    Directory.Move(old, folder);
                }

                throw;
            }

            if (Directory.Exists(old))
            {
                try
                {
                    Directory.Delete(old, recursive: true);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // The new theme is whole. Try the old folder again the next time.
                }
            }
        }
        catch
        {
            Directory.Delete(newer, recursive: true);
            throw;
        }

        return Find(dataFolder, id) ?? throw new IOException("The theme couldn't be read again");
    }

    /// <summary>The files to play: the user's own, and the theme's for the rest. What is in neither has AppleCat's sound.</summary>
    public static IReadOnlyDictionary<SoundEvent, string> FilesOf(string dataFolder, string themeId, IReadOnlyDictionary<SoundEvent, string> own)
    {
        ArgumentNullException.ThrowIfNull(own);
        var files = Find(dataFolder, themeId)?.Files ?? ImmutableDictionary<SoundEvent, string>.Empty;
        return files.SetItems(own.Where(f => File.Exists(f.Value)));
    }

    /// <summary>Where the sounds of a theme are that was added.</summary>
    public static string FolderOf(string dataFolder, SoundTheme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        return Path.Combine(dataFolder, Backup.Themes, Path.GetFileName(theme.Id));
    }

    /// <summary>Deletes the copy that was made of a theme.</summary>
    public static void Remove(string dataFolder, SoundTheme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        Directory.Delete(Path.Combine(dataFolder, Backup.Themes, Path.GetFileName(theme.Id)), recursive: true);
    }

    /// <summary>Makes a theme of the user's own files, for others.</summary>
    public static void Make(string path, string name, string author, string description, IReadOnlyDictionary<SoundEvent, string> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        var text = $"Name: {ChatNetwork.OneLine(name)}\nAuthor: {ChatNetwork.OneLine(author)}\n{(description.Length > 0 ? $"Description: {ChatNetwork.OneLine(description)}\n" : "")}";
        if (Read(text) is null)
        {
            throw new InvalidDataException("A theme needs a name and an author of up to 80 characters");
        }

        // Someone else's computer may not play it, and they would hear nothing.
        if (files.Where(f => File.Exists(f.Value) && !OwnSounds.IsSound(f.Value)).Select(f => Sounds.Of(f.Key).Name).Order(StringComparer.CurrentCulture).ToList() is { Count: > 0 } others)
        {
            throw new InvalidDataException($"A theme can have {Phrases.Join(OwnSounds.Kinds)} files, which play on every system. The sound for {Phrases.Join(others)} is of another kind");
        }

        ThemeFile.Write(path, next => Pack(next, text, files));
    }

    private static void Pack(string path, string text, IReadOnlyDictionary<SoundEvent, string> files)
    {
        using var zip = new ZipArchive(new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite), ZipArchiveMode.Create);
        using (var about = new StreamWriter(zip.CreateEntry(About).Open()))
        {
            about.Write(text);
        }

        foreach (var (sound, file) in files.Where(f => File.Exists(f.Value)))
        {
            zip.CreateEntryFromFile(file, Sounds.Of(sound).File + Path.GetExtension(file).ToLowerInvariant());
        }
    }

    /// <summary>What an entry holds, or null when that is too much, whatever the zip says about it.</summary>
    private static byte[]? Unpack(ZipArchiveEntry entry, long most)
    {
        if (entry.Length > most)
        {
            return null;
        }

        using var from = entry.Open();
        using var to = new MemoryStream();
        var buffer = new byte[81920];
        while (from.Read(buffer) is > 0 and var count)
        {
            if (to.Length + count > most)
            {
                return null;
            }

            to.Write(buffer, 0, count);
        }

        return to.ToArray();
    }

    internal static (string Name, string Author, string Description)? Read(string text)
    {
        string Line(string name, int most) => text.TrimStart('\uFEFF').Split('\n').Select(l => l.Trim())
            .FirstOrDefault(l => l.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase)) is { } line && line[(name.Length + 1)..].Trim() is var value && value.Length <= most ? value : "";
        var (name, author) = (Line("Name", 80), Line("Author", 80));
        return name.Length == 0 || author.Length == 0 ? null : (name, author, Line("Description", 200));
    }
}
