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

/// <summary>How much has a sound. Each has those of the one before too.</summary>
public enum SoundPreset
{
    None,
    Essentials,
    Conversations,
    Channels,
    ComingsAndGoings,
    Everything,
}

/// <summary>Turns on the sounds that go together.</summary>
public static class SoundPresets
{
    private static readonly SoundEvent[][] Steps =
    [
        [
            SoundEvent.Connected, SoundEvent.Disconnected, SoundEvent.ConnectFailed, SoundEvent.SendFailed, SoundEvent.IdentifyFailed, SoundEvent.DccFailed,
            SoundEvent.Mention, SoundEvent.HighlightWord, SoundEvent.Private, SoundEvent.Kicked,
        ],
        [
            SoundEvent.Message, SoundEvent.Action, SoundEvent.Notice, SoundEvent.Reacted, SoundEvent.Invite, SoundEvent.Banned, SoundEvent.Locked, SoundEvent.Memo,
            SoundEvent.DccOffer, SoundEvent.DccDone, SoundEvent.NotifyOnline, SoundEvent.NotifyOffline, SoundEvent.Identified, SoundEvent.Encrypted, SoundEvent.Unencrypted,
        ],
        [
            SoundEvent.Op, SoundEvent.Deop, SoundEvent.Voice, SoundEvent.Devoice, SoundEvent.Topic, SoundEvent.Knock, SoundEvent.OwnMessage, SoundEvent.OwnAction,
            SoundEvent.OwnNotice, SoundEvent.OwnPrivate, SoundEvent.OwnReaction, SoundEvent.OwnKick, SoundEvent.Identify,
        ],
        [SoundEvent.Join, SoundEvent.Part, SoundEvent.Quit, SoundEvent.Kick, SoundEvent.Nick, SoundEvent.Netsplit],
    ];

    /// <summary>What a preset turns on.</summary>
    public static ImmutableHashSet<SoundEvent> Of(SoundPreset preset) =>
        preset == SoundPreset.Everything ? [.. Sounds.All.Select(s => s.Event)] : [.. Steps.Take((int)preset).SelectMany(s => s)];

    /// <summary>Uses a preset. None turns sounds off, and leaves which ones there are.</summary>
    public static void Use(Preferences preferences, SoundPreset preset)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        preferences.PlaysSounds = preset != SoundPreset.None;
        if (preset == SoundPreset.None)
        {
            return;
        }

        var wanted = Of(preset);
        foreach (var sound in Sounds.All)
        {
            Sounds.Switch(preferences.SoundSwitches, sound.Event, wanted.Contains(sound.Event));
        }
    }

    /// <summary>The preset that the sounds are as, or null when the user has chosen others.</summary>
    public static SoundPreset? Now(bool playsSounds, Func<SoundEvent, bool> isOn)
    {
        if (!playsSounds)
        {
            return SoundPreset.None;
        }

        var on = Sounds.All.Select(s => s.Event).Where(isOn).ToImmutableHashSet();
        return Enum.GetValues<SoundPreset>().Skip(1).Where(p => on.SetEquals(Of(p))).Select(p => (SoundPreset?)p).FirstOrDefault();
    }

    public static SoundPreset? Now(Preferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        return Now(preferences.PlaysSounds, s => Sounds.IsOn(preferences, s));
    }

    public static string NameOf(SoundPreset? preset) => preset switch
    {
        null => "Your own choice",
        SoundPreset.ComingsAndGoings => "Comings and goings",
        _ => preset.ToString()!,
    };
}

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
    private const string About = "theme.txt";
    private const long MostOfSound = 5 * 1024 * 1024;
    private const long MostOfAll = 50 * 1024 * 1024;
    private const int MostOfAbout = 16 * 1024;

    private static readonly string[] Endings = [".wav", ".ogg", ".mp3", ".flac", ".m4a", ".opus"];
    private static readonly ImmutableDictionary<string, SoundEvent> ByFile = Sounds.All.ToImmutableDictionary(s => s.File, s => s.Event, StringComparer.OrdinalIgnoreCase);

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
                if (Endings.Contains(ending) && ByFile.TryGetValue(Path.GetFileNameWithoutExtension(entry.Name), out var sound) && !known.Contains(sound)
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
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }

            Directory.Move(newer, folder);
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

        using var zip = new ZipArchive(new FileStream(path, FileMode.Create, FileAccess.ReadWrite), ZipArchiveMode.Create);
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

    private static (string Name, string Author, string Description)? Read(string text)
    {
        string Line(string name, int most) => text.TrimStart('\uFEFF').Split('\n').Select(l => l.Trim())
            .FirstOrDefault(l => l.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase)) is { } line && line[(name.Length + 1)..].Trim() is var value && value.Length <= most ? value : "";
        var (name, author) = (Line("Name", 80), Line("Author", 80));
        return name.Length == 0 || author.Length == 0 ? null : (name, author, Line("Description", 200));
    }
}
