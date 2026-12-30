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

using System.Collections.Immutable;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace AppleCat.Core;

/// <summary>What runs the commands of /exec on Windows. Elsewhere it is /bin/sh.</summary>
public enum ExecShell
{
    Cmd,
    PowerShell,
}

/// <summary>When it is told that a program ended.</summary>
public enum ExecEnding
{
    Always,

    /// <summary>Only with another code than 0.</summary>
    Failed,
    Never,
}

/// <summary>The programs that were started with /exec.</summary>
internal sealed class ExecPrograms(ChatApp app)
{
    internal const string CommandVariable = "APPLECAT_EXEC";

    private readonly List<ExecProcess> _running = [];

    public ImmutableArray<ExecProcess> Running => [.. _running];

    /// <summary>By its number, as 0 or %0, or by the name it was given.</summary>
    public ExecProcess? Find(string which)
    {
        which = which.TrimStart('%');
        return _running.Find(r => r.Name.Length > 0 && r.Name.Equals(which, StringComparison.OrdinalIgnoreCase))
            ?? _running.Find(r => r.Number.ToString(CultureInfo.InvariantCulture) == which);
    }

    /// <summary>Starts one, and gives what went wrong, or null.</summary>
    public string? Start(ExecRequest request, Conversation where)
    {
        if (app.IsTrial)
        {
            return "There are no programs in a trial";
        }

        Process? started;
        try
        {
            var (how, wrong) = Described(request);
            if (wrong is not null)
            {
                return wrong;
            }

            started = Process.Start(how);
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException or PlatformNotSupportedException)
        {
            return $"It couldn't be started. {e.Message}";
        }

        if (started is null)
        {
            return "It couldn't be started";
        }

        // The lowest free number, so that the usual one program is always the same.
        var number = Enumerable.Range(0, _running.Count + 1).First(n => _running.TrueForAll(r => r.Number != n));
        var running = new ExecProcess(number, request, where, started, new(request.Most ?? app.Preferences.ExecShown, request.Most ?? app.Preferences.ExecSent, app.Preferences.ExecEnding));
        _running.Add(running);
        _ = FollowAsync(running);
        return null;
    }

    /// <summary>Nothing that was started here goes on without AppleCat.</summary>
    public void CloseAll() => _running.ToList().ForEach(r => r.Close());

    private async Task FollowAsync(ExecProcess running)
    {
        try
        {
            await running.FollowAsync();
        }
#pragma warning disable CA1031 // It must be off the list, and the user hears what went wrong.
        catch (Exception e)
#pragma warning restore CA1031
        {
            app.Report(e);
        }
        finally
        {
            _running.Remove(running);
        }
    }

    /// <summary>What to start, or why that can't be.</summary>
    internal (ProcessStartInfo How, string? Wrong) Described(ExecRequest request)
    {
        // One that isn't a whole path would be counted from wherever AppleCat was started.
        var folder = app.Preferences.ExecFolder is var set && Path.IsPathFullyQualified(set) && Directory.Exists(set) ? set : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var how = new ProcessStartInfo
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            WorkingDirectory = folder,
        };
        if (request.IsDirect)
        {
            var (words, unfit) = ExecValues.ForWords(request.Command, w => Programs.IsBatch(Programs.Find(w, folder) ?? w));
            if (unfit is not null)
            {
                return (how, Unfit(unfit));
            }

            if (Programs.Find(words[0], folder) is not { } program)
            {
                return (how, "It couldn't be started. " + NotFound(words[0], folder));
            }

            how.FileName = program;
            words.Skip(1).ToList().ForEach(how.ArgumentList.Add);
            return (how, null);
        }

        // What others wrote gets to the program beside the command, or not at all.
        var reader = !OperatingSystem.IsWindows() ? ExecReader.Sh : app.Preferences.ExecShell == ExecShell.PowerShell ? ExecReader.PowerShell : ExecReader.Cmd;
        var (command, wrong) = ExecValues.For(reader, request.Command, (name, value) => how.Environment[name] = value);
        if (wrong is not null)
        {
            return (how, Unfit(wrong));
        }

        if (!OperatingSystem.IsWindows())
        {
            how.FileName = "/bin/sh";
            how.ArgumentList.Add("-c");
            how.ArgumentList.Add(command);
        }
        else if (app.Preferences.ExecShell == ExecShell.PowerShell)
        {
            how.FileName = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            foreach (var word in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-Command", "[Console]::OutputEncoding = [Text.Encoding]::UTF8; " + command })
            {
                how.ArgumentList.Add(word);
            }
        }
        else
        {
            // The Command Prompt writes UTF-8 only when that was set before it started, so one starts another.
            // The command goes in a variable, which is filled in after the first has read its own line, so
            // that quotes and signs in it are only for the second. With /s only the outer quotes go.
            // Both by their whole paths, since a name alone would be looked for in the open folder first.
            how.FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            how.Arguments = $"/d /v:on /s /c \"\"{Path.Combine(Environment.SystemDirectory, "chcp.com")}\" 65001 >nul & \"{how.FileName}\" /d /v:off /s /c \"!{CommandVariable}!\"\"";
            how.Environment[CommandVariable] = command;
        }

        return (how, null);
    }

    private static string Unfit(string why) => $"It wasn't started. {why}. See /help exec";

    private static string NotFound(string name, string folder) =>
        Programs.HasFolder(name) ? $"There is no program {name}{(Path.IsPathFullyQualified(name) ? "" : $" in {folder}")}"
        : Programs.Find("./" + name, folder) is null ? $"{name} isn't installed"
        : $"{name} isn't installed. To start the one in {folder}, type ./{name}";
}
