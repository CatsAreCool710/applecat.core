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

namespace AppleCat.Core;

/// <summary>/exec, which runs a program and shows what it writes, or sends it.</summary>
public static partial class Commands
{
    private static IEnumerable<Command> ProgramCommands() =>
    [
        new("exec", "[-] [-nosh] [-out, -msg TARGET or -notice TARGET] [-name NAME] [-quiet] [-limit LINES] COMMAND, -close NUMBER, -window NUMBER, -in NUMBER TEXT, or -SIGNAL NUMBER",
            "Runs a program, and shows what it writes or sends it. Alone, it lists those that are running", Exec),
    ];

    /// <summary>What can follow a word of /exec, for Tab.</summary>
    internal static IEnumerable<string>? AfterExec(ChatApp app, IReadOnlyList<string> words) =>
        words[^1] is "-close" or "-in" or "-window"
            ? app.Programs.Running.Select(r => "%" + r.Number.ToString(CultureInfo.InvariantCulture)).Concat(app.Programs.Running.Select(r => r.Name).Where(n => n.Length > 0))
            : words.Skip(1).All(w => w.StartsWith('-')) ? ExecRequest.Options : null;

    private static async Task<bool> Exec(CommandCall c)
    {
        var (request, wrong) = ExecRequest.Read(c.Rest);
        if (wrong is not null)
        {
            return await Problem(c, wrong);
        }

        if (c.App.IsHushed)
        {
            request = request with { IsHushed = true, IsSilent = true, IsQuiet = true };
        }

        var programs = c.App.Programs;
        if (request.Running == ExecRequest.Everything)
        {
            // What has to stop has to stop at once, without looking up its number.
            var all = programs.Running;
            programs.CloseAll();
            return !all.IsEmpty || await Problem(c, "No program is running");
        }

        if (request.Running.Length > 0)
        {
            return programs.Find(request.Running) is { } running ? await ChangeProgram(c, request, running)
                : await Problem(c, $"No program {request.Running} is running. /exec lists them");
        }

        if (request.Command.Length == 0)
        {
            if (c.Rest.Trim().Length > 0)
            {
                return await Problem(c, "Which command? It goes after the options");
            }

            c.App.Write(c.Conversation, programs.Running.IsEmpty ? ["No program is running"]
                : programs.Running.Select(r => $"%{r.Number} {(r.Name.Length > 0 ? r.Name + ": " : "")}{r.Command}, for {Phrases.Duration(c.App.Clock.GetUtcNow() - r.StartedAt)}"));
            return true;
        }

        if (request.To == ExecTarget.Here && !c.Conversation.IsTalk)
        {
            return await Problem(c, "There is nobody to send it to here. Open a channel or a chat first, or use -msg");
        }

        if (request.Name.Length > 0 && programs.Find(request.Name) is not null)
        {
            return await Problem(c, $"A program called {request.Name} is already running");
        }

        return programs.Start(request, c.Conversation) is not { } failed || await Problem(c, failed);
    }

    private static async Task<bool> ChangeProgram(CommandCall c, ExecRequest request, ExecProcess running)
    {
        if (request.MovesHere)
        {
            running.Where = c.Conversation;
            return await Answer(c, $"{running.Title} is shown here now");
        }

        if (request.Signal.Length == 0)
        {
            var (line, wrong) = ExecValues.ForInput(request.Command, running.Command);
            return wrong is not null ? await Problem(c, wrong) : await running.WriteAsync(line) || await Problem(c, $"{running.Title} takes no more text");
        }

        // Windows has no signals, and "kill" is the one that nothing can refuse.
        if (request.Signal is "close" or "kill" || OperatingSystem.IsWindows())
        {
            running.Close();
        }
        else
        {
            return running.Signal(request.Signal) is not { } failed || await Problem(c, failed);
        }

        return true;
    }
}
