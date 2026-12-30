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
using System.Text;
using System.Text.Json;

namespace AppleCat.Core.Extensions;

/// <summary>
/// A script or plugin in one file to pass on: a zip file that ends in .applecat, with package.json
/// and the files. It is all in memory, so that what the user was shown is what is installed.
/// </summary>
public sealed class ExtensionPackage
{
    /// <summary>What the names of packages end in.</summary>
    public const string Ending = ".applecat";

    private const long MostBytes = 200 << 20;
    private const int MostFiles = 2000;

    private readonly Dictionary<string, byte[]> _files;

    private ExtensionPackage(ExtensionInfo info, Dictionary<string, byte[]> files)
    {
        Info = info;
        _files = files;
    }

    public ExtensionInfo Info { get; }

    /// <summary>The file that has to be there: the library or the script.</summary>
    private string Main => Info.Name + (Info.IsPlugin ? ".dll" : ".js");

    /// <summary>Where a script's package has its pictures, sounds and other files.</summary>
    internal const string Beside = "files/";

    /// <summary>Stands for the script itself among its files, whatever it is called.</summary>
    internal const string Script = ".js";

    /// <summary>The SHA-256 of the package on AppleCat's site, once it was got from there and checked. Empty for one from a file.</summary>
    internal string Sha256OnSite { get; init; } = "";

    /// <summary>The same package, which is known to be the site's.</summary>
    internal ExtensionPackage FromSite(string sha256) => new(Info, _files) { Sha256OnSite = sha256 };

    /// <summary>What is written when it is installed.</summary>
    internal IEnumerable<KeyValuePair<string, byte[]>> Installed => Info.IsPlugin ? _files.Append(new(ExtensionInfo.FileName, Info.Write()))
        : _files.Where(f => f.Key.StartsWith(Beside, StringComparison.OrdinalIgnoreCase)).Select(f => new KeyValuePair<string, byte[]>(Beside + f.Key[Beside.Length..], f.Value)).Prepend(new(Script, _files[Main]));

    /// <summary>The files that come with it besides its own code, by the names that it uses for them.</summary>
    internal IEnumerable<string> FilesBeside =>
        (Info.IsPlugin ? _files.Keys.Where(f => Path.GetExtension(f).ToUpperInvariant() is not (".DLL" or ".PDB" or ".JSON" or ".XML" or ".SO" or ".DYLIB" or ".EXE" or ".MD" or ""))
            : _files.Keys.Where(f => f.StartsWith(Beside, StringComparison.OrdinalIgnoreCase)).Select(f => f[Beside.Length..]))
        .Where(f => !_terms.Any(t => Path.GetFileName(f).StartsWith(t, StringComparison.OrdinalIgnoreCase)));

    /// <summary>What files with licenses are called, which say themselves what they are.</summary>
    private static readonly string[] _terms = ["license", "copying", "notice"];

    /// <summary>What a script uses, as a sentence goes on after "Uses": what can be seen of it before it runs.</summary>
    public static string UsesInWords(IReadOnlyCollection<string> uses) => uses.Count == 0 ? "nothing that AppleCat can see" : Wording.And(uses);

    /// <summary>What a script uses outside AppleCat. A plugin can use anything.</summary>
    public IReadOnlyCollection<string> Uses => Info.IsPlugin ? [] : ScriptFacts.Of(Source).Uses;

    private string Source => Encoding.UTF8.GetString(_files[Main]).TrimStart('\uFEFF');

    /// <summary>Reads a package and changes nothing. An <see cref="InvalidDataException"/> says what is wrong with it.</summary>
    public static ExtensionPackage Open(string path)
    {
        using var file = File.OpenRead(path);
        return Open(file);
    }

    /// <summary>The same with a package that isn't in a file.</summary>
    public static ExtensionPackage Open(Stream package)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        using var zip = new ZipArchive(package, ZipArchiveMode.Read, leaveOpen: true);
        if (zip.Entries.Count > MostFiles)
        {
            throw new InvalidDataException("The package has too many files.");
        }

        var left = MostBytes;
        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            if (name.EndsWith('/'))
            {
                continue;
            }

            if (!name.Split('/').All(IsPart) || files.ContainsKey(name))
            {
                throw new InvalidDataException($"The package has a file with a name that can't be used: {Wording.Shorten(FormattedName(entry.FullName))}");
            }

            // What the zip file says about sizes isn't to be trusted.
            using var from = entry.Open();
            using var into = new MemoryStream();
            var part = new byte[81920];
            for (int read; (read = from.Read(part)) > 0; into.Write(part, 0, read))
            {
                if ((left -= read) < 0)
                {
                    throw new InvalidDataException("The package is too large.");
                }
            }

            files[name] = into.ToArray();
        }

        if (!files.Remove(ExtensionInfo.FileName, out var about))
        {
            throw new InvalidDataException("This isn't an AppleCat package: it has no package.json.");
        }

        ExtensionInfo info;
        try
        {
            info = ExtensionInfo.Read(about);
        }
        catch (JsonException e)
        {
            throw new InvalidDataException("The package's package.json has a mistake: " + e.Message, e);
        }

        return Checked(new(info, files));
    }

    /// <summary>
    /// Packs a script, with what its first comments say about it. A folder with the script's name beside
    /// it has its pictures, sounds and other files.
    /// </summary>
    public static ExtensionPackage OfScript(string file)
    {
        var name = Path.GetFileNameWithoutExtension(file);
        var source = File.ReadAllBytes(file);
        var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase) { [name + ".js"] = source };
        var beside = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(file))!, name);
        if (Directory.Exists(beside))
        {
            foreach (var other in Directory.EnumerateFiles(beside, "*", SearchOption.AllDirectories))
            {
                files[Beside + Path.GetRelativePath(beside, other).Replace('\\', '/')] = File.ReadAllBytes(other);
            }
        }

        return Checked(new(ExtensionInfo.OfScript(name, Encoding.UTF8.GetString(source).TrimStart('\uFEFF')), files));
    }

    /// <summary>Packs the folder of a plugin, which has package.json in it.</summary>
    public static ExtensionPackage OfPlugin(string folder)
    {
        var files = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(folder, f).Replace('\\', '/'), File.ReadAllBytes, StringComparer.OrdinalIgnoreCase);
        return files.Remove(ExtensionInfo.FileName, out var about) ? Checked(new(ExtensionInfo.Read(about), files))
            : throw new InvalidDataException("There is no package.json in " + folder);
    }

    public void Save(string path)
    {
        using var zip = new ZipArchive(File.Create(path), ZipArchiveMode.Create);

        // The same package comes out the same each time, so it can be compared.
        foreach (var (name, bytes) in _files.OrderBy(f => f.Key, StringComparer.Ordinal).Prepend(new(ExtensionInfo.FileName, Info.Write())))
        {
            var entry = zip.CreateEntry(name, CompressionLevel.SmallestSize);
            entry.LastWriteTime = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            using var into = entry.Open();
            into.Write(bytes);
        }
    }

    /// <summary>Puts a plugin in a folder of its own, or a script in the folder of scripts, in place of an older one.</summary>
    internal void PutIn(string folder) => ReplaceIn(folder, Info.Name, waits: false)(false);

    /// <summary>Returns the last step, which can put the previous files back if loading fails.</summary>
    internal Action<bool> ReplaceIn(string folder, string name, bool waits)
    {
        Directory.CreateDirectory(folder);
        var place = Path.Combine(folder, name);
        if (Info.IsPlugin)
        {
            return Swap(place, waits, Installed);
        }

        var file = Path.Combine(folder, name + ".js");
        var fresh = $"{file}.{Guid.NewGuid():N}.new";
        var old = fresh + ".old";
        void PutScript()
        {
            if (File.Exists(file))
            {
                File.Replace(fresh, file, old);
            }
            else
            {
                File.Move(fresh, file);
            }
        }

        Action<bool> finish;
        try
        {
            File.WriteAllBytes(fresh, _files[Main]);
            finish = Swap(place, waits, _files.Where(f => f.Key.StartsWith(Beside, StringComparison.OrdinalIgnoreCase))
                .Select(f => new KeyValuePair<string, byte[]>(f.Key[Beside.Length..], f.Value)), () => Retry(PutScript, fresh, waits));
        }
        finally
        {
            File.Delete(fresh);
        }

        return undo =>
        {
            if (undo && File.Exists(old))
            {
                File.Move(old, file, overwrite: true);
            }
            else
            {
                File.Delete(undo ? file : old);
            }

            finish(undo);
        };
    }

    /// <summary>
    /// On Windows no folder can be moved while anything reads a file in it, such as a script that has
    /// just begun with its word list, or a virus scanner. That is over in a moment.
    /// </summary>
    private static void Retry(Action move, string from, bool waits)
    {
        for (var left = waits ? 20 : 0; ; left--)
        {
            try
            {
                move();
                return;
            }
            catch (Exception e) when (left > 0 && Path.Exists(from) && (e is IOException or UnauthorizedAccessException))
            {
                Thread.Sleep(50);
            }
        }
    }

    /// <summary>
    /// Puts files in a folder in place of all that is there. A full disk leaves the old ones as they
    /// were, and so does <paramref name="finish"/> when it fails.
    /// </summary>
    private static Action<bool> Swap(string place, bool waits, IEnumerable<KeyValuePair<string, byte[]>> files, Action? finish = null)
    {
        void Move(string from, string to) => Retry(() => Directory.Move(from, to), from, waits);

        var (fresh, old) = (place + ".new", place + ".old");
        var hasFresh = false;

        void Restore()
        {
            if (hasFresh)
            {
                Delete(place);
            }

            if (Directory.Exists(old) && !Directory.Exists(place))
            {
                Move(old, place);
            }
        }

        Delete(fresh);
        try
        {
            Delete(old);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Something of the one before is still in use, so this one needs another name.
            old = $"{place}.{Guid.NewGuid():N}.old";
        }

        try
        {
            foreach (var (name, bytes) in files)
            {
                var file = Path.Combine(fresh, name);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllBytes(file, bytes);
            }

            if (Directory.Exists(place))
            {
                Move(place, old);
            }

            try
            {
                if (Directory.Exists(fresh))
                {
                    Move(fresh, place);
                    hasFresh = true;
                }

                finish?.Invoke();
            }
            catch
            {
                Restore();
                throw;
            }
        }
        finally
        {
            Delete(fresh);
        }

        return undo =>
        {
            if (undo)
            {
                Restore();
                return;
            }

            try
            {
                Delete(old);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Something of it is still in use. The next time takes it away.
            }
        };
    }

    internal static void Delete(string folder)
    {
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static ExtensionPackage Checked(ExtensionPackage package)
    {
        var info = package.Info;
        if (info.Kind is not ("script" or "plugin"))
        {
            throw new InvalidDataException("The package doesn't say whether it is a script or a plugin.");
        }

        if (!ExtensionInfo.IsName(info.Name))
        {
            throw new InvalidDataException($"\"{Wording.Shorten(info.Name)}\" can't be the name of a {info.Kind}. Letters, digits, - and _ can be in it.");
        }

        // A plugin can have a library for each system in place of one for all, in a folder such as linux.
        if (!package._files.ContainsKey(package.Main)
            && !(info.IsPlugin && !info.Systems.IsDefaultOrEmpty && info.Systems.All(s => package._files.ContainsKey($"{s}/{package.Main}"))))
        {
            throw new InvalidDataException($"The package has no {package.Main}. It may be made for a newer AppleCat: look for updates, and try again.");
        }

        if (info.Files.FirstOrDefault(f => !package._files.ContainsKey(info.IsPlugin ? f.Name : Beside + f.Name)) is { } missing)
        {
            throw new InvalidDataException($"The package says that {missing.Name} comes with it, but it isn't there.");
        }

        if (!info.IsPlugin && ScriptFacts.Of(package.Source).Problem is { } problem)
        {
            throw new InvalidDataException(problem == ScriptFacts.TooDeep ? $"{info.Name} is nested too deeply to be read" : "The script has a mistake: " + problem);
        }

        return package;
    }

    /// <summary>Part of a path that stays inside, on every system.</summary>
    private static bool IsPart(string part) =>
        part.Length > 0 && part[^1] is not ('.' or ' ') && !part.Any(c => char.IsControl(c) || "<>:\"|?*".Contains(c, StringComparison.Ordinal));

    private static string FormattedName(string name) => new([.. name.Select(c => char.IsControl(c) ? '?' : c)]);
}
