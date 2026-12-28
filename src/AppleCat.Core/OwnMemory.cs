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
using System.Runtime.InteropServices;

namespace AppleCat.Core;

/// <summary>How much memory the program takes, counted the way that people see it on their system.</summary>
internal static partial class OwnMemory
{
    // What a Mac tells is 37 numbers in this form. The tenth is the footprint, which Activity Monitor shows.
    private const int Form = 4;
    private const int Numbers = 37;
    private const int Footprint = 9;

    /// <summary>What all programs share isn't counted on a Mac and on Linux, as it would be there without AppleCat too.</summary>
    public static long Used()
    {
        if (OperatingSystem.IsMacOS())
        {
            var usage = new ulong[Numbers];
            if (proc_pid_rusage(Environment.ProcessId, Form, usage) == 0)
            {
                return (long)usage[Footprint];
            }
        }
        else if (OperatingSystem.IsLinux())
        {
            try
            {
                if (OfStatus(File.ReadLines("/proc/self/status")) is > 0 and var own)
                {
                    return own;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // The usual number is better than none.
            }
        }

        return Environment.WorkingSet;
    }

    /// <summary>What Linux says about a program: its own memory, what it shares on purpose, and what of it is on the drive.</summary>
    internal static long OfStatus(IEnumerable<string> lines) => lines
        .Select(l => l.Split(':', 2))
        .Where(p => p is ["RssAnon" or "RssShmem" or "VmSwap", _])
        .Sum(p => long.TryParse(p[1].Trim().Split(' ')[0], CultureInfo.InvariantCulture, out var size) ? size * 1024 : 0);

    [LibraryImport("libSystem.dylib")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int proc_pid_rusage(int process, int form, [Out] ulong[] usage);
}
