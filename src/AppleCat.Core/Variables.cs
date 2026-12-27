// AppleCat, an accessible IRC client for Windows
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
using System.Text.RegularExpressions;

namespace AppleCat.Core;

/// <summary>
/// The variables in CTCP replies, in messages for leaving and the like, and in aliases, such as
/// $J for AppleCat's version. The short names are those that are common.
/// </summary>
public static partial class Variables
{
    /// <summary>Each one and what it stands for.</summary>
    public static IReadOnlyList<(string Name, string About)> All { get; } =
    [
        ("J", "AppleCat's version"), ("N", "your nick"), ("Y", "your real name there"), ("Z", "the time, in UTC through a proxy"),
        ("network", "the network"), ("app", "AppleCat and its version"), ("sysname", "the system, such as Windows"), ("sysrelease", "its version, such as 11"),
        ("sysarch", "the kind of processor, such as x64"), ("cores", "how many processors it has"), ("memory", "how much memory it has"),
        ("uptime", "how long the computer has been on"), ("locale", "your language, such as en-US"),
    ];

    /// <summary>Fills them in. A name that isn't one stays as it is, and $$ is a dollar sign.</summary>
    public static string Fill(string text, ChatNetwork network)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(network);
        return Names().Replace(text, m => m.Value == "$$" ? "$" : ValueOf(m.Groups[1].Value, network) ?? m.Value);
    }

    /// <summary>What one stands for, or null for a name that isn't one. Any thread may ask.</summary>
    internal static string? ValueOf(string name, ChatNetwork network) => name switch
    {
        "J" => ChatApp.Version,
        "N" => network.Nick,
        "Y" => network.Config.RealName is { Length: > 0 } name1 ? name1 : network.Nick,
        "Z" => Time(network),
        "network" => network.Title,
        "app" => "AppleCat " + ChatApp.Version,
        "sysname" => OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "macOS" : OperatingSystem.IsLinux() ? "Linux" : RuntimeInformation.OSDescription,
        "sysrelease" => Release(),
        "sysarch" => Lower(RuntimeInformation.OSArchitecture.ToString()),
        "cores" => Environment.ProcessorCount.ToString(CultureInfo.InvariantCulture),
        "memory" => string.Create(CultureInfo.InvariantCulture, $"{GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (double)(1 << 30):0} GB"),
        "uptime" => Uptime(TimeSpan.FromMilliseconds(Environment.TickCount64)),
        "locale" => CultureInfo.InstalledUICulture.Name,
        _ => null,
    };

    private static string Lower(string text) => text.ToLowerInvariant();

    /// <summary>The time with how far it is from UTC. A proxy is there to hide where we are.</summary>
    private static string Time(ChatNetwork network)
    {
        var now = network.App.Clock.GetUtcNow();
        return network.Config.UseProxy
            ? now.ToString("ddd MMM dd HH:mm:ss yyyy 'UTC'", CultureInfo.InvariantCulture)
            : now.ToLocalTime().ToString("ddd MMM dd HH:mm:ss yyyy zzz", CultureInfo.InvariantCulture);
    }

    /// <summary>Windows still counts 11 as 10, with a higher last number.</summary>
    private static string Release()
    {
        var version = Environment.OSVersion.Version;
        return OperatingSystem.IsWindows() ? version.Build >= 22000 ? "11" : version.Major.ToString(CultureInfo.InvariantCulture) : version.ToString();
    }

    private static string Uptime(TimeSpan time) => time.Days > 0 ? $"{time.Days}d {time.Hours}h" : $"{time.Hours}h {time.Minutes}m";

    [GeneratedRegex(@"\$(?:\$|([A-Za-z]+)\b)")]
    private static partial Regex Names();
}
