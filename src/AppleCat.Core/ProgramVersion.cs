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

using System.Reflection;
using NuGet.Versioning;

namespace AppleCat.Core;

/// <summary>Versions such as 1.2.0 and 1.3.0-dev.42, of AppleCat and of scripts and plugins.</summary>
public static class ProgramVersion
{
    /// <summary>The version that this was built as, without the commit that follows a plus.</summary>
    public static string Of(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        return (assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "").Split('+')[0];
    }

    /// <summary>Whether one version comes after another. Never when either can't be read as a version.</summary>
    public static bool IsNewer(string version, string than) =>
        NuGetVersion.TryParse(version, out var one) && NuGetVersion.TryParse(than, out var other) && one > other;

    /// <summary>Whether AppleCat is new enough. A development build counts as the version that it leads to.</summary>
    internal static bool Meets(string needs, string has) =>
        NuGetVersion.TryParse(needs, out var least) && NuGetVersion.TryParse(has, out var own) && own.Version >= least.Version;
}
