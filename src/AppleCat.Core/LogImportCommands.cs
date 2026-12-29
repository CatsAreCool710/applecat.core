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
using System.Globalization;

namespace AppleCat.Core;

/// <summary>Taking over old text logs into the history: /import_log.</summary>
public static partial class Commands
{
    private const string YesAfter = " -yes";

    private static ImmutableArray<Command> LogImportCommands() =>
    [
        new("import_log", "[-network NAME] [-buffer NAME] [-year YEAR] FILE [-yes], or -stop", "Puts an old text log into the history. Without -yes it only says what is in it", ImportLog),
    ];

    /// <summary>What was typed after /import_log. The path is all that comes after the options.</summary>
    internal static (string? Network, string? Buffer, string? Year, bool IsSure, bool IsStop, string Path) ReadImportLog(string text)
    {
        string? network = null, buffer = null, year = null;
        var (isSure, isStop) = (false, false);
        var rest = text.TrimStart();
        while (true)
        {
            var (option, after) = CommandCall.Split(rest);
            switch (option.ToUpperInvariant())
            {
                case "-NETWORK":
                    (network, rest) = TakeValue(after);
                    continue;
                case "-BUFFER":
                    (buffer, rest) = TakeValue(after);
                    continue;
                case "-YEAR":
                    (year, rest) = TakeValue(after);
                    continue;
                case "-YES":
                    (isSure, rest) = (true, after);
                    continue;
                case "-STOP":
                    (isStop, rest) = (true, after);
                    continue;
            }

            // After what was typed before, only this has to be added.
            if (rest.TrimEnd().EndsWith(YesAfter, StringComparison.OrdinalIgnoreCase))
            {
                (isSure, rest) = (true, rest.TrimEnd()[..^YesAfter.Length].TrimEnd());
            }

            return (network, buffer, year, isSure, isStop, rest is ['"', _, .., '"'] ? rest[1..^1] : rest);
        }
    }

    private static async Task<bool> ImportLog(CommandCall c)
    {
        var (networkName, buffer, yearText, isSure, isStop, typed) = ReadImportLog(c.Rest.TrimEnd());
        if (isStop)
        {
            return c.App.StopImportingLog() ? await Answer(c, "Stopping") : await Problem(c, "No log is being imported");
        }

        if (typed.Length == 0 || typed.StartsWith('-') || buffer is { Length: 0 })
        {
            return await Usage(c, "import_log");
        }

        ChatNetwork? network = null;
        if (networkName is not null && (network = NamedNetwork(c.App, networkName)) is null)
        {
            return await Problem(c, $"There is no network {networkName}");
        }

        int? year = null;
        if (yearText is not null)
        {
            if (!int.TryParse(yearText, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number < 1980 || number > c.App.Clock.GetLocalNow().Year)
            {
                return await Problem(c, $"{yearText} isn't a year that a log can be from");
            }

            year = number;
        }

        string path;
        try
        {
            path = Uploads.PathOf(typed);
        }
        catch (ArgumentException e)
        {
            return await Problem(c, e.Message);
        }

        var name = Path.GetFileName(path);
        var said = c.App.Clock.GetTimestamp();
        var progress = new Progress<int>(percent =>
        {
            // A long one is heard from now and then.
            if (c.App.IsImportingLog && percent < 100 && c.App.Clock.GetElapsedTime(said) >= TimeSpan.FromSeconds(10))
            {
                said = c.App.Clock.GetTimestamp();
                c.App.Announcer.Problem($"{name}: {percent}%");
            }
        });
        var found = await c.App.LookAtLogAsync(path, new LogChoice(network, buffer, year), progress);
        if (found.Problem is { } wrong)
        {
            return await Problem(c, wrong);
        }

        if (found.Needs != LogNeeds.None)
        {
            return await Problem(c, Missing(found, name));
        }

        var where = $"{found.Buffer} on {found.Network!.Title}";
        if (!isSure)
        {
            var again = $"/import_log -network {CommandOptions.Quoted(found.Network.Title)} -buffer {found.Buffer}{(year is null ? "" : $" -year {yearText}")} {typed} -yes";
            return await Answer(c, $"{WhatIsIn(found, name)}, for {where}.{Notes(c.App, found)} Nothing was changed yet. To put them into the history, type {again}");
        }

        var done = await c.App.ImportLogAsync(found, progress);
        var result = $"{Wording.Count(done.Added, "line", "lines")} added to the history of {where}{(done.Known > 0 ? $", {Wording.Count(done.Known, "line was", "lines were")} there already" : "")}";
        return done.Problem is { } failed ? await Problem(c, done.Added > 0 ? $"{failed}. {result}" : failed)
            : await Answer(c, done.IsStopped ? $"Stopped. {result}. The same command goes on from there" : result + (done.Added > 0 && found.TooOld > 0 ? "." + Notes(c.App, found with { LeftOut = 0 }).TrimEnd('.') : ""));
    }

    private static string WhatIsIn(LogFound found, string name) =>
        $"{name} has {Wording.Count(found.Lines, "line", "lines")}{(found.Events > 0 ? $", with {Wording.Count(found.Events, "event", "events")} such as joins among them" : "")}, "
        + (found.First == found.Last ? $"from {Wording.Moment(found.First)}" : $"from {Wording.Moment(found.First)} to {Wording.Moment(found.Last)}");

    /// <summary>What to add to the command, when the log doesn't say all that has to be known.</summary>
    private static string Missing(LogFound found, string name)
    {
        var parts = new List<string>();
        if (found.Needs.HasFlag(LogNeeds.Network))
        {
            parts.Add("-network with the network it is from");
        }

        if (found.Needs.HasFlag(LogNeeds.Buffer))
        {
            parts.Add(found.Buffers.Length == 0 ? "-buffer with the channel or nick it is from"
                : $"-buffer with one of {string.Join(", ", found.Buffers.Take(20))}{(found.Buffers.Length > 20 ? $" and {found.Buffers.Length - 20} more" : "")}");
        }

        if (found.Needs.HasFlag(LogNeeds.Year))
        {
            parts.Add("-year with the year of its first line, as its days have none");
        }

        return $"{(found.Lines > 0 ? WhatIsIn(found, name) + ". " : "")}To import {name}, add {string.Join(", and ", parts)}";
    }

    /// <summary>What someone should know before the lines are in the history.</summary>
    private static string Notes(ChatApp app, LogFound found)
    {
        var text = found.LeftOut > 0 ? $" {Wording.Count(found.LeftOut, "other line", "other lines")} can't be imported." : "";
        if (found.TooOld > 0)
        {
            var (days, events) = (app.Preferences.HistoryDays, app.Preferences.EventDays);
            var settings = string.Join(" and ", new[] { days > 0 ? "/set history_days 0" : "", events > 0 ? "/set event_days 0" : "" }.Where(s => s.Length > 0));
            text += $" {Wording.Count(found.TooOld, "line is", "lines are")} older than what is kept, and would soon be deleted again. {settings} keeps everything.";
        }

        return app.Preferences.HistoryMegabytes is > 0 and var most ? $"{text} The history can take {most} MB, and the oldest lines go first." : text;
    }
}
