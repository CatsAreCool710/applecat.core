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
using AppleCat.Core;
using AppleCat.Core.Extensions;
using Microsoft.Win32;

namespace SystemInfo;

/// <summary>Tells about the computer, when the user asks for it.</summary>
public sealed class SystemInfoPlugin : IPlugin
{
    public void Start(Extension applecat)
    {
        ArgumentNullException.ThrowIfNull(applecat);
        var processor = Processor();
        var version = Environment.OSVersion.Version;
        applecat.AddVariable("sysname", "the system, such as Windows", () => OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "macOS" : "Linux");

        // Windows still counts 11 as 10, with a higher last number.
        applecat.AddVariable("sysrelease", "its version, such as 11", () =>
            OperatingSystem.IsWindows() ? version.Build >= 22000 ? "11" : version.Major.ToString(CultureInfo.InvariantCulture) : version.ToString());
        applecat.AddVariable("sysbuild", "its build, such as 26100", () => version.Build.ToString(CultureInfo.InvariantCulture));
        applecat.AddVariable("sysarch", "the kind of processor, such as X64", () => RuntimeInformation.OSArchitecture.ToString());
        applecat.AddVariable("cpu", "the computer's processor", () => processor);
        applecat.AddVariable("cores", "how many threads the processor runs at once", () => Environment.ProcessorCount.ToString(CultureInfo.InvariantCulture));
        applecat.AddVariable("memory", "how much memory it has", () => Gigabytes(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes));
        applecat.AddVariable("storage", "free and total space on the system drive", Storage);
        applecat.AddVariable("uptime", "how long the computer has been on", () => Length(TimeSpan.FromMilliseconds(Environment.TickCount64)));
        applecat.AddCommand("sysinfo", "[-me]", "Tells this conversation about your computer. With -me, only you", c =>
            c.TellAsync($"$sysname $sysrelease ($sysbuild, $sysarch), {(processor.Length > 0 ? "$cpu, " : "")}$cores threads, $memory memory, $storage, up $uptime"));
    }

    private static string Processor()
    {
        if (OperatingSystem.IsWindows())
        {
            return (Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", null) as string)?.Trim() ?? "";
        }

        try
        {
            return OperatingSystem.IsLinux() && File.ReadLines("/proc/cpuinfo").FirstOrDefault(l => l.StartsWith("model name", StringComparison.Ordinal)) is { } line
                ? line[(line.IndexOf(':', StringComparison.Ordinal) + 1)..].Trim() : "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    private static string Storage()
    {
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory) is { Length: > 0 } root ? root : "/");
            return $"{Gigabytes(drive.AvailableFreeSpace)} free of {Gigabytes(drive.TotalSize)}";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return "";
        }
    }

    private static string Gigabytes(long bytes) => string.Create(CultureInfo.InvariantCulture, $"{bytes / (double)(1 << 30):0} GB");

    private static string Length(TimeSpan time) => time.Days > 0 ? $"{time.Days}d {time.Hours}h" : time.Hours > 0 ? $"{time.Hours}h {time.Minutes}m" : $"{time.Minutes}m";
}
