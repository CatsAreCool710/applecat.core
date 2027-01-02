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

namespace AppleCat.Core;

/// <summary>What AppleCat keeps in its data folder, by name, for those who want all of it gone.</summary>
public static class OwnData
{
    // Each with what is beside it while it is written, and older copies, by the ends that those have.
    private static readonly string[] _files = ["settings.json", "history.db", "secrets.json", "secrets.key", "secure-servers.json", "words.lex", "errors.log", "restore.zip", "log-files.txt", "own-logs.txt", "away.json", "running.lock", "loading.txt"];
    private static readonly string[] _ends = [".new", ".old", ".broken", "-wal", "-shm", "-journal"];
    private static readonly string[] _folders = ["scripts", "plugins", Backup.Certificates, Backup.Themes, Backup.OwnSounds, ColorThemes.Folder, "restore", "restore.new", "update", Backup.Replaced];

    /// <summary>Not every file whose name only begins like one of ours: the user can have put that there.</summary>
    private static bool IsOurs(string file)
    {
        // Locked passwords that were put aside can have a number too.
        if (file.TrimEnd("0123456789".ToCharArray()) is var plain && plain.EndsWith(".locked", StringComparison.OrdinalIgnoreCase))
        {
            file = plain[..^".locked".Length];
        }

        while (!_files.Contains(file, StringComparer.OrdinalIgnoreCase))
        {
            if (_ends.FirstOrDefault(e => file.EndsWith(e, StringComparison.OrdinalIgnoreCase)) is not { } end)
            {
                return false;
            }

            file = file[..^end.Length];
        }

        return true;
    }

    /// <summary>
    /// Deletes these and nothing else, and then the folder, if nothing else is in it. A folder that
    /// isn't AppleCat's is left alone. Returns what couldn't be deleted.
    /// </summary>
    public static IReadOnlyList<string> Delete(string folder)
    {
        List<string> left = [];
        if (!Path.IsPathFullyQualified(folder) || !(File.Exists(Path.Combine(folder, "settings.json")) || File.Exists(Path.Combine(folder, "history.db"))))
        {
            return left;
        }

        void Try(string path, Action delete)
        {
            try
            {
                delete();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                left.Add(path);
            }
        }

        foreach (var file in Directory.GetFiles(folder).Where(f => IsOurs(Path.GetFileName(f))))
        {
            Try(file, () => File.Delete(file));
        }

        foreach (var inner in _folders.Select(n => new DirectoryInfo(Path.Combine(folder, n))).Where(d => d.Exists).Concat(Backup.Unfinished(folder).Select(d => new DirectoryInfo(d))).ToList())
        {
            // Where a folder is only a link to another, the link goes and what it leads to stays.
            Try(inner.FullName, () => inner.Delete(recursive: inner.LinkTarget is null));
        }

        if (!Directory.EnumerateFileSystemEntries(folder).Any())
        {
            Try(folder, () => Directory.Delete(folder));
        }

        return left;
    }
}
