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
using System.Text.RegularExpressions;

namespace AppleCat.Core;

/// <summary>A sound that the user imported. The name has no spaces, so that commands can take it.</summary>
public sealed record OwnSound(string Name, string Path);

/// <summary>The user's own sounds. AppleCat keeps copies, so they still play when the files they came from are gone, and backups have them.</summary>
public static partial class OwnSounds
{
    private const long MostOfOne = 5 * 1024 * 1024;
    private const int MostOfZip = 200;
    private const int LongestName = 40;

    /// <summary>
    /// The kinds of files that can be sounds: those that Windows, the Mac and Linux all play, so that
    /// what someone shares is heard everywhere.
    /// </summary>
    public static ImmutableArray<string> Kinds { get; } = ["wav", "mp3", "flac", "ogg", "opus"];

    /// <summary>Kinds that could be added before. Those that are here stay.</summary>
    private static readonly string[] _former = ["m4a"];

    /// <summary>What /personsound and /own_sounds understand in the place of a name.</summary>
    private static readonly string[] _taken = ["choose", "off", "play", "pause", "resume", "add", "remove", "rename", "list", "import"];

    /// <summary>All of them, by name.</summary>
    public static ImmutableArray<OwnSound> List(string dataFolder)
    {
        var folder = Path.Combine(dataFolder, Backup.OwnSounds);
        try
        {
            return !Directory.Exists(folder) ? []
                : [.. Directory.EnumerateFiles(folder).Where(f => IsSound(f) || IsFormer(f)).Select(f => new OwnSound(Path.GetFileNameWithoutExtension(f), f)).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public static OwnSound? Find(string dataFolder, string name) => List(dataFolder).FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether a file is of a kind that plays everywhere.</summary>
    public static bool IsSound(string path) => Kinds.Contains(EndingOf(path));

    private static bool IsFormer(string path) => _former.Contains(EndingOf(path));

    private static string EndingOf(string path) => Path.GetExtension(path).TrimStart('.').ToLowerInvariant();

    /// <summary>Why a sound can't have this name, or null.</summary>
    public static string? WhyNot(string dataFolder, string name, string now = "")
    {
        ArgumentNullException.ThrowIfNull(name);
        return !Fine().IsMatch(name) || name.Length > LongestName ? $"A name has up to {LongestName} letters, digits and _, and no spaces"
            : _taken.Contains(name, StringComparer.OrdinalIgnoreCase) || PersonSounds.Named(name) is not null ? $"{name} already means something else. Choose another name"
            : !name.Equals(now, StringComparison.OrdinalIgnoreCase) && Find(dataFolder, name) is not null ? $"There is a sound called {name} already"
            : null;
    }

    /// <summary>
    /// Copies a sound, or all that are in a zip file, and gives what was added. One that was added before
    /// isn't added again. Throws <see cref="InvalidDataException"/> when there is nothing to add.
    /// </summary>
    public static ImmutableArray<OwnSound> Add(string dataFolder, string path)
    {
        if (!Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase))
        {
            using var file = File.OpenRead(path);
            return !IsSound(path) ? throw new InvalidDataException($"It isn't a sound file. These are: {Phrases.Join(Kinds)}")
                : [Keep(dataFolder, Path.GetFileName(path), Read(file) ?? throw new InvalidDataException("It is larger than 5 MB, or empty"))];
        }

        using var zip = ZipFile.OpenRead(path);
        var added = ImmutableArray.CreateBuilder<OwnSound>();

        // Only the name of the file counts, so nothing gets out of the folder.
        foreach (var entry in zip.Entries.Where(e => IsSound(e.Name)).Take(MostOfZip))
        {
            using var file = entry.Open();
            if (Read(file) is { } bytes)
            {
                added.Add(Keep(dataFolder, entry.Name, bytes));
            }
        }

        return added.Count > 0 ? added.ToImmutable() : throw new InvalidDataException("It has no sounds in it");
    }

    /// <summary>All of it, or null when it is empty or too much. A zip file can say less than there is, so it is counted here.</summary>
    private static byte[]? Read(Stream from)
    {
        using var to = new MemoryStream();
        var part = new byte[81920];
        for (int count; (count = from.Read(part)) > 0;)
        {
            if (to.Length + count > MostOfOne)
            {
                return null;
            }

            to.Write(part, 0, count);
        }

        return to.Length == 0 ? null : to.ToArray();
    }

    private static OwnSound Keep(string dataFolder, string file, byte[] bytes)
    {
        var name = NotFine().Replace(Path.GetFileNameWithoutExtension(file), "_").Trim('_');
        name = name.Length == 0 ? "sound" : name.Length > LongestName - 4 ? name[..(LongestName - 4)] : name;
        for (var i = 1; ; i++)
        {
            var one = i == 1 ? name : $"{name}_{i}";
            if (Find(dataFolder, one) is { } there)
            {
                if (new FileInfo(there.Path).Length == bytes.Length && File.ReadAllBytes(there.Path).AsSpan().SequenceEqual(bytes))
                {
                    return there;
                }
            }
            else if (WhyNot(dataFolder, one) is null)
            {
                var folder = Directory.CreateDirectory(Path.Combine(dataFolder, Backup.OwnSounds)).FullName;
                var to = Path.Combine(folder, one + Path.GetExtension(file).ToLowerInvariant());
                File.WriteAllBytes(to, bytes);
                return new(one, to);
            }
        }
    }

    /// <summary>Gives a sound another name, also where people have it.</summary>
    public static void Rename(string dataFolder, Preferences preferences, OwnSound sound, string name)
    {
        ArgumentNullException.ThrowIfNull(sound);
        ArgumentNullException.ThrowIfNull(preferences);
        File.Move(sound.Path, Path.Combine(Path.GetDirectoryName(sound.Path)!, name + Path.GetExtension(sound.Path)));
        preferences.SoundsOfPeople = [.. preferences.SoundsOfPeople.Select(p => p.Has(sound) ? p with { Sound = name } : p)];
    }

    /// <summary>Deletes AppleCat's copy.</summary>
    public static void Remove(OwnSound sound)
    {
        ArgumentNullException.ThrowIfNull(sound);
        File.Delete(sound.Path);
    }

    [GeneratedRegex(@"^[\p{L}\p{Nd}][\p{L}\p{Nd}_]*$", RegexOptions.CultureInvariant)]
    private static partial Regex Fine();

    [GeneratedRegex(@"[^\p{L}\p{Nd}]+", RegexOptions.CultureInvariant)]
    private static partial Regex NotFine();
}
