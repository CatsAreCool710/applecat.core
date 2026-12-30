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
/// Finds the programs that are installed. Whoever starts one asks here first and gives
/// <see cref="System.Diagnostics.Process"/> the whole path, since a name alone could also be a file
/// in the folder that AppleCat was started from:
/// <code>
/// if (Programs.Find("xdg-open") is not { } program)
/// {
///     return "It couldn't be opened, because xdg-open isn't installed";
/// }
///
/// Process.Start(new ProcessStartInfo(program, [target]) { UseShellExecute = false });
/// </code>
/// </summary>
public static class Programs
{
    /// <summary>What Windows starts by itself, in the order that it looks for them.</summary>
    private static readonly string[] _endings = [".com", ".exe"];

    /// <summary>What the Command Prompt runs, which reads the words after it in its own way.</summary>
    private static readonly string[] _batchEndings = [".cmd", ".bat"];

    /// <summary>Where the system's own programs are, for when nothing says where to look.</summary>
    private static readonly string[] _usual = ["/usr/local/bin", "/usr/bin", "/bin", "/usr/sbin", "/sbin"];

    /// <summary>
    /// The whole path of a program, or null when it isn't installed. It looks in the folders of PATH,
    /// and on Windows in the system's own before them. The current folder never counts, nor does
    /// AppleCat's own.
    /// </summary>
    /// <param name="name">
    /// Such as notify-send. On Windows .exe can be left out. A batch file is only found with its .cmd or
    /// .bat, as the Command Prompt runs it and gives signs such as &amp; in its words a meaning. One with
    /// a folder in it has to be a whole path, and is given back when it can be run.
    /// </param>
    public static string? Find(string name) => Find(name, null, Environment.GetEnvironmentVariable("PATH"));

    /// <summary>The same for a name that the user gave, where one such as ./notify or tools/notify is counted from a folder of theirs.</summary>
    /// <param name="name">A name alone isn't looked for in that folder.</param>
    /// <param name="folder">A whole path, or nothing is found there.</param>
    public static string? Find(string name, string folder) => Find(name, folder, Environment.GetEnvironmentVariable("PATH"));

    internal static string? Find(string name, string? folder, string? path)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name.Length == 0 || name.Contains('\0', StringComparison.Ordinal))
        {
            return null;
        }

        if (HasFolder(name))
        {
            return Path.IsPathFullyQualified(name) ? Runnable(name, isNamed: true)
                : folder is not null && Path.IsPathFullyQualified(folder) ? Runnable(Path.GetFullPath(name, folder), isNamed: true) : null;
        }

        return Folders(path).Select(f => Runnable(Path.Join(f, name), isNamed: false)).FirstOrDefault(p => p is not null);
    }

    /// <summary>Whether a name says in which folder the program is. C:notify does, too: the one that is open on C:.</summary>
    internal static bool HasFolder(string name) => OperatingSystem.IsWindows() ? name.AsSpan().ContainsAny('/', '\\', ':') : name.Contains('/', StringComparison.Ordinal);

    /// <summary>Whether the Command Prompt would run it.</summary>
    internal static bool IsBatch(string program) => OperatingSystem.IsWindows() && HasEnding(program.TrimEnd(' ', '.'), _batchEndings);

    private static bool HasEnding(string program, string[] endings) => Array.Exists(endings, e => program.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    private static IEnumerable<string> Folders(string? path)
    {
        // One that isn't a whole path, or is empty, would mean the current folder.
        var set = (path ?? "").Split(Path.PathSeparator).Select(f => OperatingSystem.IsWindows() ? f.Trim().Trim('"') : f).Where(f => Path.IsPathFullyQualified(f));
        return OperatingSystem.IsWindows() ? [Environment.SystemDirectory, Environment.GetFolderPath(Environment.SpecialFolder.Windows), .. set] : set.DefaultIfEmpty("").SelectMany(f => f.Length > 0 ? [f] : _usual);
    }

    /// <param name="path">A whole path.</param>
    /// <param name="isNamed">The user said which file, so it can have any ending.</param>
    private static string? Runnable(string path, bool isNamed)
    {
        if (!OperatingSystem.IsWindows())
        {
            return CanRun(path) ? path : null;
        }

        return HasEnding(path, _endings) || HasEnding(path, _batchEndings) ? File.Exists(path) ? path : null
            : _endings.Select(e => path + e).FirstOrDefault(File.Exists) ?? (isNamed && File.Exists(path) ? path : null);
    }

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private static bool CanRun(string path)
    {
        const UnixFileMode Any = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
        try
        {
            return File.Exists(path) && (File.GetUnixFileMode(File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path) & Any) != 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
