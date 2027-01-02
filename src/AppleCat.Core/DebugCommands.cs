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

using System.Diagnostics;
using System.Globalization;
using AppleCat.Core.Extensions;
using AppleCat.Irc.Protocol;

namespace AppleCat.Core;

/// <summary>Commands for finding out what goes wrong, and for people who make scripts, plugins and sound themes.</summary>
public static partial class Commands
{
    private const string DebugUsage = "[speech [on, off or NUMBER], events [NAME], sounds, hooks [NAME], time COMMAND, line [NUMBER], text TEXT, errors, memory, or off]";

    private static IEnumerable<Command> DebugCommands() =>
    [
        new("debug", DebugUsage, "Shows what goes on inside AppleCat: why something wasn't spoken or had no sound, the events that scripts get, all about a message, and more", Debug),
        new("rawlog", "[open [FILE], close or -window]", "Writes every line to and from the servers to a file, without passwords, or shows them. Alone, it says whether there is a file", RawLogOf),
        new("recv", "LINE", "Acts as if the server had sent a line, to try out a script, a sound or a filter", Receive),
    ];

    private static async Task<bool> Receive(CommandCall c)
    {
        if (c.Rest.Length == 0)
        {
            return await Usage(c, "recv");
        }

        return await c.Network.SimulateAsync(c.Rest) switch
        {
            true => true,
            false => await Problem(c, "That isn't a line of IRC. One looks like :ann!user@host PRIVMSG #cats :Hello"),
            null => await Problem(c, "Only while this network is connected"),
        };
    }

    private static Task<bool> RawLogOf(CommandCall c)
    {
        var log = c.App.RawLog;
        var (what, rest) = CommandCall.Split(c.Rest);
        switch (what.ToUpperInvariant())
        {
            case "":
                return Answer(c, log.Path is { } path ? $"The raw log goes to {path}" : "There is no raw log. /rawlog open begins one");
            case "OPEN":
                var file = rest.Length > 0 ? Uploads.PathOf(rest.Trim('"'))
                    : Path.Combine(c.App.LogFolder, $"raw {c.App.Clock.GetLocalNow().ToString("yyyy-MM-dd HH.mm.ss", CultureInfo.InvariantCulture)}.log");
                return log.Open(file) is { } wrong ? Problem(c, "No raw log: " + wrong)
                    : Answer(c, $"The raw log goes to {file}. It has everything that is said, but no passwords. /rawlog close ends it");
            case "-WINDOW" when rest.Length == 0:
                return OpenWindow(c, "raw", "rawlog");
            case "CLOSE" when log.Path is { } open:
                log.Close();
                return Answer(c, $"The raw log is closed. It is in {open}");
            case "CLOSE":
                return Problem(c, "There is no raw log");
            default:
                return Usage(c, "rawlog");
        }
    }

    private static async Task<bool> Debug(CommandCall c)
    {
        var app = c.App;
        var (what, rest) = CommandCall.Split(c.Rest);
        switch (what.ToUpperInvariant())
        {
            case "":
                return await Answer(c, $"Events are {Now(app.Debugging.ShowsEvents)}, sounds are {Now(app.Debugging.ShowsSounds)}, what isn't spoken is {Now(app.Hearing.IsShown)}, and {(app.RawLog.Path is null ? "there is no raw log" : "a raw log is written")}. /help debug has more");
            case "OFF":
                app.Debugging.ShowEvents(null);
                app.Debugging.ShowSounds(null);
                app.Hearing.Show(null);
                return await Answer(c, "Events, sounds and what isn't spoken aren't shown any more");
            case "SPEECH" when rest.Equals("on", StringComparison.OrdinalIgnoreCase):
                app.Hearing.Show(c.Conversation);
                return await Answer(c, "What isn't spoken or has no sound is shown here, with the reason. /debug speech off ends it");
            case "SPEECH" when rest.Equals("off", StringComparison.OrdinalIgnoreCase):
                app.Hearing.Show(null);
                return await Answer(c, "What isn't spoken isn't shown any more. /debug speech alone still has the last of it");
            case "SPEECH":
                var most = 20;
                if (rest.Length > 0 && (!int.TryParse(rest, NumberStyles.None, CultureInfo.InvariantCulture, out most) || most == 0))
                {
                    return await Usage(c, "debug");
                }

                var (held, all) = app.Hearing.Held(most);
                app.Write(c.Conversation,
                [
                    .. app.Hearing.Now(),
                    all == 0 ? "Nothing was held back since AppleCat started" : held.Count == all ? "Held back:" : $"Held back, {held.Count} of {all}. /debug speech {all} has them all:",
                    .. held,
                ]);
                return true;
            case "EVENTS" when rest.Equals("off", StringComparison.OrdinalIgnoreCase):
                app.Debugging.ShowEvents(null);
                return await Answer(c, "Events aren't shown any more");
            case "EVENTS" when rest.Equals("list", StringComparison.OrdinalIgnoreCase):
                app.Write(c.Conversation, [string.Join(", ", EventKinds.All.Order(StringComparer.Ordinal))]);
                return true;
            case "EVENTS":
                if (rest.Length > 0 && !EventKinds.All.Contains(rest, StringComparer.OrdinalIgnoreCase))
                {
                    return await Problem(c, $"There is no event {rest}. /debug events list has them all");
                }

                app.Debugging.ShowEvents(c.Conversation, rest);
                return await Answer(c, $"{(rest.Length > 0 ? $"Events called {rest}" : "Events")} are shown here, and not spoken. /debug events off ends it");
            case "SOUNDS" when rest.Equals("off", StringComparison.OrdinalIgnoreCase):
                app.Debugging.ShowSounds(null);
                return await Answer(c, "Sounds aren't shown any more");
            case "SOUNDS":
                app.Debugging.ShowSounds(c.Conversation);
                return await Answer(c, "Each sound is shown here, with why it didn't play. /debug sounds off ends it");
            case "HOOKS":
                var wanted = app.Extensions.Loaded.Where(e => rest.Length == 0 || e.Name.Equals(rest, StringComparison.OrdinalIgnoreCase)).ToList();
                app.Write(c.Conversation, wanted.Count == 0 ? [rest.Length == 0 ? "No scripts or plugins are loaded" : $"{rest} isn't loaded"] : wanted.Select(e => $"{e.Name}: {e.Describe()}"));
                return wanted.Count > 0 || rest.Length == 0;
            case "TIME" when rest.Length > 0:
                var command = rest.StartsWith('/') ? rest : "/" + rest;
                var began = Stopwatch.GetTimestamp();
                var isDone = await TypedAsync(app, c.Conversation, command);

                // One with a password isn't told again.
                await Answer(c, $"{(HasSecret(app, c.Conversation, command) ? "/" + CommandCall.Split(command[1..]).First : command)} took {Milliseconds(Stopwatch.GetElapsedTime(began))}");
                return isDone;
            case "LINE":
                if (rest.Length > 0 && (!int.TryParse(rest, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number == 0))
                {
                    return await Usage(c, "debug");
                }

                number = rest.Length == 0 ? 1 : int.Parse(rest, CultureInfo.InvariantCulture);
                if (RecentMessages.At(c.Conversation, number) is not { } line)
                {
                    return await Problem(c, $"There is no line {number}");
                }

                app.Write(c.Conversation, About(line).ToList());
                return true;
            case "TEXT" when rest.Length > 0:
                var found = Debugging.Characters(rest).ToList();
                app.Write(c.Conversation, [$"{Wording.Count(rest.EnumerateRunes().Count(), "character", "characters")}, {(found.Count == 0 ? "all of them ordinary" : $"{found.Count} worth a look")}", .. found]);
                return true;
            case "ERRORS":
                var mistakes = app.Extensions.Mistakes;
                app.Write(c.Conversation,
                [
                    .. mistakes.Select(m => $"{app.Wording.Time(m.At)} {m.Name}: {m.Text}"),
                    mistakes.IsEmpty ? "No script or plugin made a mistake since AppleCat started" : Wording.Count(mistakes.Length, "mistake", "mistakes"),
                    .. ErrorLog.Path is { } log ? [$"AppleCat's own errors are in {log}"] : Array.Empty<string>(),
                ]);
                return true;
            case "MEMORY":
                using (var process = Process.GetCurrentProcess())
                {
                    var lines = app.Conversations.Sum(w => w.Lines.Count);
                    app.Write(c.Conversation,
                    [
                        $"Memory: {Phrases.Size(OwnMemory.Used())}, of which {Phrases.Size(GC.GetTotalMemory(forceFullCollection: false))} is AppleCat's own data",
                        $"{Wording.Count(lines, "line", "lines")} in {Wording.Count(app.Conversations.Count(), "buffer", "buffers")}",
                        $"{Wording.Count(process.Threads.Count, "thread", "threads")}, {Wording.Count(GC.CollectionCount(2), "full cleanup", "full cleanups")}",
                        $"Running for {Phrases.Duration(DateTime.Now - process.StartTime)}",
                    ]);
                }

                return true;
            default:
                return await Usage(c, "debug");
        }

        static string Now(bool isOn) => isOn ? "shown" : "not shown";
    }

    internal static string Milliseconds(TimeSpan time) => time.TotalMilliseconds.ToString(time.TotalMilliseconds < 100 ? "0.0" : "0", CultureInfo.InvariantCulture) + " ms";

    /// <summary>All that is known of a line.</summary>
    private static IEnumerable<string> About(ChatLine line)
    {
        yield return $"{line.Kind}: {line.PlainText}";
        yield return $"Levels: {LevelText.Write(line.Level)}";
        yield return $"Time: {line.Time.ToString("O", CultureInfo.InvariantCulture)}{(line.ArrivedAt is { } arrived ? $", and it came at {arrived.ToString("O", CultureInfo.InvariantCulture)}" : "")}";
        if (line.Sender.Length > 0)
        {
            yield return $"From: {line.Sender}{(line.Role.Length > 0 ? $", {line.Role}" : "")}{(line.Note.Length > 0 ? $", {line.Note}" : "")}";
        }

        if (line.MessageId is { Length: > 0 } id)
        {
            yield return $"Message ID: {id}";
        }

        if (line.ReplyTo is { Length: > 0 } to)
        {
            yield return $"Reply to: {to}";
        }

        var marks = new[]
        {
            (line.IsOwn, "yours"), (line.IsMention, "a mention"), (line.IsHistory, "from history"), (line.IsEncrypted, "encrypted"), (line.IsDeleted, "deleted"),
            (line.IsPrivateInChannel, "only for you"), (line.RelayedBy.Length > 0, $"relayed by {line.RelayedBy}"),
        }.Where(m => m.Item1).Select(m => m.Item2).ToList();
        if (marks.Count > 0)
        {
            yield return "It is " + Wording.And(marks);
        }

        yield return $"Spoken: {line.Spoken}";
        if (!line.IsDeleted)
        {
            foreach (var character in Debugging.Characters(line.Text))
            {
                yield return "Character " + character;
            }
        }
    }
}
