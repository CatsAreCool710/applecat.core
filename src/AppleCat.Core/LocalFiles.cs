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

/// <summary>Paths that come out of files from others.</summary>
internal static class LocalFiles
{
    /// <summary>
    /// A file on this computer. Opening one on another computer makes Windows log in there, so a path
    /// that somebody else may have written is only opened when it can't lead away. What the user
    /// types or chooses may be anywhere.
    /// </summary>
    public static bool IsHere(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (path is ['/' or '\\', '/' or '\\', ..])
        {
            return false;
        }

        if (!OperatingSystem.IsWindows())
        {
            return true;
        }

        try
        {
            // Everything else has other ways to say the name of a computer.
            return IsOnDrive(path) && IsOnDrive(Path.GetFullPath(path)) && new DriveInfo(path[..1]).DriveType is not (DriveType.Network or DriveType.NoRootDirectory or DriveType.Unknown);
        }
        catch (Exception e) when (e is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsOnDrive(string path) => path.Length > 2 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is ('\\' or '/');
}
