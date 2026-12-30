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

using System.Security.Cryptography;
using System.Text;

namespace AppleCat.Core.Extensions;

/// <summary>Where a script or plugin came from. One without this was made here, or put in the folder by hand.</summary>
public sealed class ExtensionOrigin
{
    /// <summary>The SHA-256 over its files as they were installed, in hexadecimal. Empty when AppleCat didn't install them.</summary>
    public string Files { get; set; } = "";

    /// <summary>It came from AppleCat's site, and not from a file.</summary>
    public bool IsFromSite { get; set; }

    /// <summary>The SHA-256 of the package on the site that it was last compared with, so that it is got only once for that.</summary>
    public string Compared { get; set; } = "";
}

/// <summary>What the user made or changed is never lost to an update: it is noticed by its files, and kept before anything takes its place.</summary>
public sealed partial class ExtensionList
{
    /// <summary>The folder, among the scripts and among the plugins, with what others took the place of.</summary>
    internal const string Kept = "before-update";

    /// <summary>What systems put into folders that someone looks at, which nobody made.</summary>
    private static readonly string[] _litter = [".DS_Store", "Thumbs.db", "desktop.ini"];

    /// <summary>For lists, which ask again and again: how the files looked when their sum was made.</summary>
    private readonly Dictionary<(string Name, bool IsPlugin), (string Look, string Sum)> _sums = [];

    private string FolderOf(bool isPlugin) => isPlugin ? PluginFolder : ScriptFolder;

    /// <summary>Where the files are that an update or a file took the place of.</summary>
    public string KeptFolder(bool isPlugin) => Path.Combine(FolderOf(isPlugin), Kept);

    /// <summary>What it is called here, which can have other capitals, or null when there is none.</summary>
    private string? Known(string name, bool isPlugin) => Available(isPlugin).FirstOrDefault(n => n.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Why the user has to be asked before the one from AppleCat's site takes the place of the one that is here, or null
    /// when that one is just as the site gave it, or there is none.
    /// </summary>
    internal string? WhyAsk(ExtensionInfo info, bool isSure = true)
    {
        if (Known(info.Name, info.IsPlugin) is not { } known)
        {
            return null;
        }

        var origin = app.Settings.Extensions.GetValueOrDefault(known)?.Origin;
        if (IsUnknown(origin) && IsOfSite(info) && !LooksChanged(known, info.IsPlugin))
        {
            // From before origins were noted, and an older version than the site has. An update still keeps a copy of it.
            return null;
        }

        var isAsItCame = origin is { Files.Length: > 0 } && SumOf(known, info.IsPlugin, isSure) == origin.Files;
        return origin is { IsFromSite: true, Files.Length: > 0 } ? (isAsItCame ? null : $"You changed {known} since you got it from AppleCat's site")
            : isAsItCame ? $"Your {known} came from a file, and not from AppleCat's site"
            : $"Your {known} is one that you made or changed, as far as AppleCat can tell";
    }

    /// <summary>
    /// Whether a file was written to after it was put there. In doubt it says so, as for a script that was updated before,
    /// which Windows gives the date of the first one.
    /// </summary>
    private bool LooksChanged(string name, bool isPlugin)
    {
        try
        {
            return FilesOf(FolderOf(isPlugin), name, isPlugin).Any(f => File.GetLastWriteTimeUtc(f.Path) - File.GetCreationTimeUtc(f.Path) > TimeSpan.FromMinutes(1));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>What the user is asked before that, with where their files are afterwards, or null.</summary>
    internal string? Question(ExtensionInfo info, bool isSure = true) =>
        WhyAsk(info, isSure) is { } why ? $"{why}. Version {info.Version} from the site takes its place, and your files are kept in {KeptFolder(info.IsPlugin)}" : null;

    /// <summary>The same, when nobody asked them.</summary>
    internal string? Refusal(ExtensionInfo info) => WhyAsk(info) is { } why
        ? $"{why}, so it stays as it is. To put version {info.Version} from the site in its place, type /{info.Kind} install {info.Name} -yes. Your files are then kept in {KeptFolder(info.IsPlugin)}" : null;

    /// <summary>
    /// What to ask before a library from a file takes the place of the one that is here, which all scripts that need it
    /// use from then on. Null when there is none, or that one came from a file as well.
    /// </summary>
    internal string? Question(ExtensionPackage package)
    {
        var info = package.Info;
        if (!info.IsLibrary || package.Sha256OnSite.Length > 0 || Known(info.Name, isPlugin: false) is not { } known
            || app.Settings.Extensions.GetValueOrDefault(known)?.Origin is { IsFromSite: false, Files.Length: > 0 })
        {
            return null;
        }

        var users = UsersOf(known);
        return $"The library {known} {InfoOf(known, isPlugin: false).Version} that you have didn't come from a file. {info.Version} from this file takes its place"
            + (users.Count == 0 ? ", for every script that needs it" : $" for {Wording.And(users)}, and for every other script that needs it");
    }

    /// <summary>Which ones stay as they are although there is something newer, and how to have that.</summary>
    internal string StayWords(IReadOnlyList<CatalogItem> own)
    {
        var (isOne, first) = (own.Count == 1, own[0].Info);
        return $"{Wording.And([.. own.Select(i => i.Info.Name)])} {(isOne ? "isn't as it" : "aren't as they")} came from AppleCat's site, so {(isOne ? "it stays" : "they stay")} as {(isOne ? "it is" : "they are")}. "
            + $"To put version {first.Version} of {first.Name} in place of yours, type /{first.Kind} update {first.Name} -yes. Your files are then kept in {KeptFolder(first.IsPlugin)}";
    }

    /// <summary>Whether the site's one is about the same thing, and not only called the same: it came from there, or is by the same author.</summary>
    internal bool IsOfSite(ExtensionInfo info) => Known(info.Name, info.IsPlugin) is { } known
        && (app.Settings.Extensions.GetValueOrDefault(known)?.Origin is { IsFromSite: true, Files.Length: > 0 }
            || (InfoOf(known, info.IsPlugin).Author is { Length: > 0 } author && author.Equals(info.Author, StringComparison.OrdinalIgnoreCase)));

    /// <summary>Whether the one that is here hasn't been compared with this package of the site yet, which may be just the same.</summary>
    internal bool CanCompare(CatalogItem item) => Known(item.Info.Name, item.Info.IsPlugin) is { } known && InfoOf(known, item.Info.IsPlugin).Version == item.Info.Version
        && app.Settings.Extensions.GetValueOrDefault(known)?.Origin is var origin && origin?.Compared != item.Sha256
        && (IsUnknown(origin) || WhyAsk(item.Info, isSure: false) is not null);

    /// <summary>It was here before origins were noted, and hasn't been compared with the site since.</summary>
    private static bool IsUnknown(ExtensionOrigin? origin) => origin is null or { Files.Length: 0, Compared.Length: 0 };

    /// <summary>Notes that one from before is the site's, when it has the same files. True when it does.</summary>
    internal bool Compare(ExtensionPackage package)
    {
        var info = package.Info;
        if (Known(info.Name, info.IsPlugin) is not { } known)
        {
            return false;
        }

        var sum = SumOf(package);
        var isSame = SumOf(known, info.IsPlugin) == sum;
        var origin = ConfigOf(known).Origin ??= new();
        origin.Compared = package.Sha256OnSite;
        if (isSame)
        {
            (origin.Files, origin.IsFromSite) = (sum, true);
        }

        app.SaveSoon();
        return isSame;
    }

    private void NoteOrigin(ExtensionPackage package)
    {
        var config = ConfigOf(Known(package.Info.Name, package.Info.IsPlugin) ?? package.Info.Name);
        (config.RemovedAt, config.WasPlugin) = (null, null);
        config.Origin = new() { Files = SumOf(package), IsFromSite = package.Sha256OnSite.Length > 0, Compared = package.Sha256OnSite };
        app.SaveSoon();
    }

    private void ForgetOrigin(string name)
    {
        if (app.Settings.Extensions.GetValueOrDefault(name) is { Origin: not null } config)
        {
            config.Origin = null;
            app.SaveSoon();
        }
    }

    /// <summary>
    /// Copies the files of one that isn't as it was installed, before others take their place, and says where they are.
    /// Those that were kept before stay too. Returns what is wrong, or null.
    /// </summary>
    private string? Keep(ExtensionInfo next)
    {
        var (name, isPlugin) = (Known(next.Name, next.IsPlugin) ?? next.Name, next.IsPlugin);
        try
        {
            var files = FilesOf(FolderOf(isPlugin), name, isPlugin);
            var sum = files.Count == 0 ? "" : SumOf(files);
            if (files.Count == 0 || app.Settings.Extensions.GetValueOrDefault(name)?.Origin is { Files.Length: > 0 } origin && origin.Files == sum)
            {
                return null;
            }

            var place = Path.Combine(KeptFolder(isPlugin), name);
            for (var number = 2; Directory.Exists(place) && SumOf(FilesOf(place, name, isPlugin)) != sum; number++)
            {
                // No script or plugin can have a space in its name, so this is never the place of another.
                place = Path.Combine(KeptFolder(isPlugin), $"{name} {number}");
            }

            if (!Directory.Exists(place))
            {
                // All of it or nothing, also when AppleCat ends in the middle.
                var half = place + ".new";
                ExtensionPackage.Delete(half);
                foreach (var (_, path) in files)
                {
                    var target = Path.Combine(half, Path.GetRelativePath(FolderOf(isPlugin), path));
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Copy(path, target);
                }

                Directory.Move(half, place);
            }

            TellHere($"The {name} that you had is kept in {place}");
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            app.Report(e);
            return $"The {name} that you have couldn't be copied to {KeptFolder(isPlugin)}, so nothing was changed: {e.Message.TrimEnd('.')}";
        }
    }

    /// <summary>Says something beside the answer to what the user does: where a command was typed, or with the network.</summary>
    private void TellHere(string text)
    {
        if (app.CommandNow is { } command)
        {
            app.Unhush();
            app.Reply(command.Conversation, text);
        }
        else
        {
            app.Inform(text);
        }
    }

    /// <summary>The files of one in a folder, by the names that they have in its package. The library or script itself has the name of its file.</summary>
    private static List<(string Name, string Path)> FilesOf(string folder, string name, bool isPlugin)
    {
        var (script, own) = (Path.Combine(folder, name + ".js"), Path.Combine(folder, name));
        List<(string, string)> files = [];
        if (!isPlugin && File.Exists(script))
        {
            files.Add((ExtensionPackage.Script, script));
        }

        if (Directory.Exists(own))
        {
            files.AddRange(Directory.EnumerateFiles(own, "*", SearchOption.AllDirectories).Where(f => !_litter.Contains(Path.GetFileName(f), StringComparer.OrdinalIgnoreCase))
                .Select(f => ((isPlugin ? "" : ExtensionPackage.Beside) + Path.GetRelativePath(own, f).Replace('\\', '/'), f)));
        }

        return files;
    }

    /// <summary>The sum over its files, or null when they can't be read.</summary>
    private string? SumOf(string name, bool isPlugin, bool isSure = true)
    {
        try
        {
            var files = FilesOf(FolderOf(isPlugin), name, isPlugin);
            var look = isSure ? "" : string.Join('\n', files.Select(f => new FileInfo(f.Path)).Select(f => $"{f.FullName}|{f.Length}|{f.LastWriteTimeUtc.Ticks}"));
            if (!isSure && _sums.TryGetValue((name, isPlugin), out var known) && known.Look == look)
            {
                return known.Sum;
            }

            var sum = SumOf(files);
            if (!isSure)
            {
                _sums[(name, isPlugin)] = (look, sum);
            }

            return sum;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        catch (ArgumentException)
        {
            // A name that isn't text, which nothing that AppleCat installed has.
            return null;
        }
    }

    private static string SumOf(List<(string Name, string Path)> files) => SumOf(files.Select(f =>
    {
        using var file = new FileStream(f.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return (f.Name, SHA256.HashData(file));
    }));

    private static string SumOf(ExtensionPackage package) =>
        SumOf(package.Installed.Where(f => !_litter.Contains(Path.GetFileName(f.Key), StringComparer.OrdinalIgnoreCase)).Select(f => (f.Key, SHA256.HashData(f.Value))));

    private static string SumOf(IEnumerable<(string Name, byte[] Sum)> files)
    {
        using var all = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        // A Mac can write the letters of a name in another way than they were given.
        foreach (var (name, sum) in files.Select(f => (Name: f.Name.Normalize(), f.Sum)).OrderBy(f => f.Name, StringComparer.Ordinal))
        {
            all.AppendData(Encoding.UTF8.GetBytes(name + "\0"));
            all.AppendData(sum);
        }

        return Convert.ToHexString(all.GetHashAndReset());
    }
}
