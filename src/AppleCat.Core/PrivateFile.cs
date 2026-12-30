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

/// <summary>
/// Files that nobody else who uses this computer may read: settings, messages, passwords. Windows
/// keeps others out of the user's folder. Elsewhere a file says so itself.
/// </summary>
internal static class PrivateFile
{
    private const UnixFileMode OnlyUser = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    /// <summary>Opens a new file for writing.</summary>
    public static FileStream Create(string path, bool replaces = true)
    {
        var options = new FileStreamOptions { Mode = replaces ? FileMode.Create : FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = OnlyUser;
        }

        var file = new FileStream(path, options);
        try
        {
            Protect(path);
            return file;
        }
        catch
        {
            file.Dispose();
            if (!replaces)
            {
                File.Delete(path);
            }

            throw;
        }
    }

    /// <summary>Makes an empty file if there is none, and one that is there private. For what others write, such as SQLite.</summary>
    public static void Prepare(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        if (!File.Exists(path))
        {
            Create(path, replaces: false).Dispose();
            return;
        }

        foreach (var part in new[] { path, path + "-wal", path + "-shm" }.Where(File.Exists))
        {
            Protect(part);
        }
    }

    /// <summary>One that was made before this was done, too.</summary>
    private static void Protect(string path)
    {
        if (!OperatingSystem.IsWindows() && File.GetUnixFileMode(path) != OnlyUser)
        {
            File.SetUnixFileMode(path, OnlyUser);
        }
    }
}
