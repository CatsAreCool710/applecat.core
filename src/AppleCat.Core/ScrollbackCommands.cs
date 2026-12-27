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
using System.Text;
using System.Text.RegularExpressions;

namespace AppleCat.Core;

/// <summary>The commands for what was said before: finding, listing, going back and logs.</summary>
public static partial class Commands
{
    private static IEnumerable<Command> ScrollbackCommands() =>
    [
        new("find", "[-older or -newer] [WORDS]", "Goes to the last message here with these words, and further back each time, or forward with -newer. from:ann finds the messages of ann. Alone, to the last that mentions you", FindHere),
        new("lastlog", "[-before N] [-after N] [-count] [-case] [-regex] [-events] [-server] [-LEVEL] [TEXT] [COUNT]",
            "Lists what was said here with a text, oldest first, from as far back as is kept. With -server, from what a soju bouncer keeps", LastLog),
        new("gsearch", "WORDS", "Lists the messages with these words from every conversation, oldest first", async c =>
        {
            if (c.Rest.Length == 0)
            {
                return await Usage(c, "gsearch");
            }

            var found = await c.App.History.SearchAsync(c.Rest, limit: 100);
            foreach (var one in found.Reverse())
            {
                var network = c.App.Networks.FirstOrDefault(n => n.Config.Id == one.NetworkId)?.Title;
                Show(c, $"{(network is null ? "" : network + " ")}{one.Conversation}: {TextLog.Write(one.Line)}", one.Line.Secrecy != Secrecy.None);
            }

            return await Answer(c, found.IsEmpty ? "Nothing found" : Listed(c, (found.Length == 100 ? "The newest " : "") + Wording.Count(found.Length, "message", "messages")));
        }),
        new("scrollback", "goto TIME OR DAY, unread, home, end, older or clear", "Goes back to a time, such as 14:05, yesterday or 2026-11-30, or to the first unread, first or last line", Scrollback),
        new("log", "[on, off, where, file NAME, list, open FILE [LEVELS] or close NUMBER]",
            "Shows or changes whether this conversation is logged to a text file, or keeps more logs: open [-network NAME] [-targets #a,#b] FILE [LEVELS]", Log),
        new("export", "[-days NUMBER] [-messages] [-nohosts] [-all] [FILE or FOLDER]", "Writes everything kept from this conversation to a text file", Export),
        new("deletehistory", "[CONVERSATION] [-yes]", "Deletes everything kept from a conversation on this computer. Without -yes it only says how much there is", DeleteHistory),
        new("urls", "[COUNT]", "Lists the newest links here", c =>
        {
            var most = int.TryParse(c.Rest, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : 10;
            var links = c.Conversation.Lines.Where(l => l is { IsChat: true, IsDeleted: false })
                .SelectMany(l => c.App.LinksOf(l, c.Network.Rules).Select(k => (Line: l, Link: k))).TakeLast(most).ToList();
            foreach (var (line, link) in links)
            {
                Show(c, $"{line.Sender}: {link.Target}", line.IsSecret);
            }

            return Answer(c, links.Count == 0 ? "No links here" : $"{Wording.Count(links.Count, "link", "links")} listed");
        }),
        new("wc", "[REASON]", "Closes this conversation, and leaves the channel", async c =>
        {
            if (c.Conversation.Kind == ConversationKind.Server)
            {
                return await Problem(c, "The network itself can't be closed");
            }

            await c.Network.CloseAsync(c.Conversation, c.Rest);
            return true;
        }),
    ];

    private static async Task<bool> FindHere(CommandCall c)
    {
        var (flag, after) = CommandCall.Split(c.Rest);
        var isNewer = flag.Equals("-newer", StringComparison.OrdinalIgnoreCase);
        var isAgain = isNewer || flag.Equals("-older", StringComparison.OrdinalIgnoreCase);
        var words = isAgain ? after : c.Rest;
        if ((!isAgain || words.Length > 0 || !Finding.HasStarted(c.Conversation)) && c.Conversation.Search?.Text != words)
        {
            Finding.Start(c.Conversation, words);
        }

        return await c.App.Finding.AgainAsync(c.Conversation, isNewer) is not { } problem || await Problem(c, problem);
    }

    private static async Task<bool> LastLog(CommandCall c)
    {
        int before = 0, after = 0;
        bool isCount = false, hasCase = false, isPattern = false, hasEvents = false, isServer = false;
        var levels = Levels.None;
        var rest = c.Rest;
        while (rest.StartsWith('-'))
        {
            var (flag, next) = CommandCall.Split(rest);
            switch (flag.ToUpperInvariant())
            {
                case "-BEFORE" or "-AFTER":
                    var (number, more) = CommandCall.Split(next);
                    if (!int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n > 100)
                    {
                        return await Usage(c, "lastlog");
                    }

                    (before, after, next) = flag.Equals("-BEFORE", StringComparison.OrdinalIgnoreCase) ? (n, after, more) : (before, n, more);
                    break;
                case "-COUNT":
                    isCount = true;
                    break;
                case "-CASE":
                    hasCase = true;
                    break;
                case "-REGEX" or "-REGEXP":
                    isPattern = true;
                    break;
                case "-EVENTS":
                    hasEvents = true;
                    break;
                case "-SERVER":
                    isServer = true;
                    break;
                case "--":
                    rest = next;
                    goto done;
                default:
                    if (LevelText.Find(flag[1..]) is not { } level)
                    {
                        return await Problem(c, $"There is no level {flag[1..]}. To look for it, put -- before it");
                    }

                    levels |= level;
                    break;
            }

            rest = next;
        }

    done:
        // A number at the end is how many to list, but alone it is a text to look for.
        var most = 100;
        if (rest.LastIndexOf(' ') is > 0 and var space && int.TryParse(rest[(space + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var last) && last > 0)
        {
            (rest, most) = (rest[..space].TrimEnd(), last);
        }

        if (rest.Length == 0 && levels == Levels.None && !hasEvents)
        {
            return await Usage(c, "lastlog");
        }

        Regex? pattern = null;
        if (isPattern)
        {
            try
            {
                // This kind can't be made to take forever by a clever message.
                pattern = new Regex(rest, RegexOptions.NonBacktracking | RegexOptions.CultureInvariant | (hasCase ? 0 : RegexOptions.IgnoreCase));
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException)
            {
                return await Problem(c, "That pattern can't be used: " + e.Message);
            }
        }

        var here = c.Conversation;
        if (isServer)
        {
            var answer = ImmutableArray<Irc.Session.MessageEvent>.Empty;
            if (!await c.Network.SendAsync(async irc => answer = await irc.SearchAsync(rest, here is { IsTalk: true, Kind: not ConversationKind.Direct } ? here.Name : null, limit: Math.Min(most, 100))))
            {
                return false;
            }

            foreach (var e in answer.OrderBy(e => e.Time))
            {
                Show(c, (here.IsTalk ? "" : e.Conversation + " ") + TextLog.Write(new StoredLine(e.Time, LineKind.Message, e.Sender.Name, e.Text)), e.IsEncrypted);
            }

            return await Answer(c, answer.IsEmpty ? "Nothing found" : Listed(c, Wording.Count(answer.Length, "line", "lines")));
        }

        bool Fits(StoredLine l)
        {
            var isEvent = l.Kind > LineKind.Notice;
            if (l.IsDeleted || (levels != Levels.None ? (l.Level & levels) == Levels.None : isEvent && !hasEvents))
            {
                return false;
            }

            var text = Irc.Text.FormattedText.Strip(l.Text);
            var whole = isEvent ? text : $"{l.Sender} {text}";
            return pattern?.IsMatch(whole) ?? whole.Contains(rest, hasCase ? StringComparison.Ordinal : StringComparison.CurrentCultureIgnoreCase);
        }

        // What is here first, and before that what is kept.
        var shown = here.Lines.Where(l => !l.IsSeparator && l.Level != Levels.ClientCrap).Select(StoredLine.Of).ToList();
        var found = Around(shown, Fits, before, after, isCount ? int.MaxValue : most, out var count);
        if (here.IsTalk && (isCount || count < most))
        {
            // The oldest line here can be kept from the same moment as some that aren't.
            var oldest = shown.FirstOrDefault();
            bool FitsToo(StoredLine l) => Fits(l) && !(oldest is not null && l.Time.ToUnixTimeMilliseconds() == oldest.Time.ToUnixTimeMilliseconds()
                && shown.TakeWhile(o => o.Time <= l.Time.AddMilliseconds(1)).Any(o => o.Kind == l.Kind && o.Sender == l.Sender && o.Text == l.Text));
            var older = await c.App.History.FindAsync(
                c.Network.Config.Id, c.Network.HistoryKey(here.Name), FitsToo, here.OldestStored ?? shown.FirstOrDefault(), before, after, isCount ? int.MaxValue : most - count);
            count += older.Count;
            found.InsertRange(0, older.Lines);
        }

        if (!isCount)
        {
            foreach (var line in found)
            {
                Show(c, line is null ? "--" : TextLog.Write(line), line is { Secrecy: not Secrecy.None });
            }
        }

        return await Answer(c, count == 0 ? "Nothing found" : isCount ? $"{Wording.Count(count, "line", "lines")}"
            : Listed(c, (count >= most ? "The newest " : "") + Wording.Count(count, "line", "lines")));
    }

    /// <summary>The newest lines that fit, with those around them, oldest first. Null stands between groups that don't touch.</summary>
    internal static List<StoredLine?> Around(List<StoredLine> lines, Func<StoredLine, bool> fits, int before, int after, int most, out int count)
    {
        var hits = new List<int>();
        for (var i = lines.Count - 1; i >= 0 && hits.Count < most; i--)
        {
            if (fits(lines[i]))
            {
                hits.Add(i);
            }
        }

        hits.Reverse();
        count = hits.Count;
        var found = new List<StoredLine?>();
        var next = 0;
        foreach (var hit in hits)
        {
            var start = Math.Max(next, hit - before);
            if (before + after > 0 && found.Count > 0 && start > next)
            {
                found.Add(null);
            }

            next = Math.Max(next, Math.Min(lines.Count, hit + after + 1));
            for (var i = start; i < next; i++)
            {
                found.Add(lines[i]);
            }
        }

        return found;
    }

    private static async Task<bool> Scrollback(CommandCall c)
    {
        var (what, rest) = CommandCall.Split(c.Rest);
        var here = c.Conversation;
        switch (what.ToUpperInvariant())
        {
            case "GOTO" when rest.Length > 0:
                if (TypedTime.Parse(rest, c.App.Clock.GetUtcNow()) is not { } time)
                {
                    return await Problem(c, $"{rest} isn't a time or a day. Type it as in 14:05, 2026-11-30 or 2026-11-30 14:05");
                }

                await c.Network.LoadBackToAsync(here, time);
                if (here.Lines.FirstOrDefault(l => l.Time >= time && !l.IsSeparator) is not { } line)
                {
                    return await Problem(c, $"Nothing here since {Wording.Moment(time)}");
                }

                c.App.GoToLine(here, line);
                return true;
            case "UNREAD":
                return c.App.Finding.GoToFirstUnread(here) || await Problem(c, "Nothing unread here");
            case "HOME":
                await c.Network.LoadBackToAsync(here, DateTimeOffset.MinValue);
                if (here.Lines.FirstOrDefault() is not { } first)
                {
                    return await Problem(c, "Nothing here");
                }

                c.App.GoToLine(here, first);
                return true;
            case "END":
                if (here.Lines.LastOrDefault() is not { } last)
                {
                    return await Problem(c, "Nothing here");
                }

                c.App.GoToLine(here, last);
                return true;
            case "OLDER":
                return await LoadOlderAsync(c.App, here) >= 0;
            case "CLEAR":
                here.Clear();
                c.App.Announcer.Answer("Cleared");
                return true;
            default:
                return await Usage(c, "scrollback");
        }
    }

    private static async Task<bool> Log(CommandCall c)
    {
        var (what, rest) = CommandCall.Split(c.Rest);
        var logs = c.App.Preferences.ExtraLogs;
        switch (what.ToUpperInvariant())
        {
            case "LIST":
                foreach (var (index, log) in logs.Index())
                {
                    Show(c, $"{index + 1}. {log}");
                }

                return await Answer(c, logs.Count == 0 ? "No more logs" : Listed(c, Wording.Count(logs.Count, "more log", "more logs")));
            case "OPEN":
                if (ExtraLog.Read(rest, out var problem) is null)
                {
                    return await Problem(c, problem!);
                }

                c.App.Preferences.ExtraLogs = [.. logs.Where(l => l != rest), rest];
                c.App.SaveSoon();
                return await Answer(c, $"Logging to {rest}");
            case "CLOSE":
                if (!int.TryParse(rest, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number < 1 || number > logs.Count)
                {
                    return await Problem(c, "Type the number that /log list has for it");
                }

                c.App.Preferences.ExtraLogs = [.. logs.Where((_, index) => index != number - 1)];
                c.App.SaveSoon();
                return await Answer(c, $"No longer logging to {logs[number - 1]}");
            case "" or "ON" or "OFF" or "WHERE" or "FILE" when !c.Conversation.IsTalk:
                return await Problem(c, "Only channels and private chats are logged");
            case "ON" or "OFF":
                c.Conversation.IsLogged = what.Equals("on", StringComparison.OrdinalIgnoreCase);
                break;
            case "FILE":
                if (rest.Length > 0 && LogStyle.WhyNotName(rest) is { } wrong)
                {
                    return await Problem(c, wrong);
                }

                (c.Conversation.LogName, c.Conversation.IsLogged) = (rest.Length > 0 ? rest : null, true);
                break;
            case "" or "WHERE":
                break;
            default:
                return await Usage(c, "log");
        }

        return await Answer(c, c.Conversation.IsLogged ? $"Logged to {c.App.LogPath(c.Conversation)}" : "Not logged");
    }

    private static async Task<bool> Export(CommandCall c)
    {
        var here = c.Conversation;
        var rest = c.Rest;
        var (choice, isAll) = (new ExportChoice(), false);
        while (rest.StartsWith('-'))
        {
            var (option, after) = CommandCall.Split(rest);
            rest = after;
            switch (option.ToUpperInvariant())
            {
                case "-ALL":
                    isAll = true;
                    break;
                case "-MESSAGES":
                    choice = choice with { IsOnlyMessages = true };
                    break;
                case "-NOHOSTS":
                    choice = choice with { HidesAddresses = true };
                    break;
                case "-DAYS" when CommandCall.Split(rest) is var (number, left) && int.TryParse(number, out var days) && days is > 0 and < 100_000:
                    (choice, rest) = (choice with { Since = c.App.Clock.GetUtcNow().AddDays(-days) }, left);
                    break;
                default:
                    return await Usage(c, "export");
            }
        }

        if (!isAll && !here.IsTalk)
        {
            return await Problem(c, "Only channels and private chats can be exported");
        }

        // A name alone is a file in the user's own folder. The program's folder is no place for it.
        var path = rest.Trim('"', ' ') is { Length: > 0 } typed ? Uploads.PathOf(typed) : "";
        if (isAll)
        {
            path = path.Length > 0 ? path : Path.Combine(c.App.LogFolder, $"Export {c.App.Clock.GetLocalNow():yyyy-MM-dd HH.mm}");
            var (files, wrong) = await c.App.ExportAllAsync(c.Network.Config.Id, path, choice);
            return wrong is null ? await Answer(c, $"{Wording.Count(files, "conversation", "conversations")} written to {path}") : await Problem(c, wrong);
        }

        if (path.Length == 0)
        {
            path = c.App.ExportPath(c.Network.Title, here.Name);
        }

        if (File.Exists(path))
        {
            return await Problem(c, $"There is a file {path} already");
        }

        var (count, problem) = await c.App.ExportAsync(c.Network.Config.Id, c.Network.HistoryKey(here.Name), path, choice);
        return problem is null ? await Answer(c, $"{Wording.Count(count, "line", "lines")} written to {path}") : await Problem(c, problem);
    }

    /// <summary>It can't be undone, so the word for it is asked for.</summary>
    private static async Task<bool> DeleteHistory(CommandCall c)
    {
        var words = CommandCall.Words(c.Rest).ToList();
        var isSure = words.RemoveAll(w => w.Equals("-yes", StringComparison.OrdinalIgnoreCase)) > 0;
        var key = words.Count > 0 ? c.Network.HistoryKey(words[0]) : c.Conversation.IsTalk ? c.Network.HistoryKey(c.Conversation.Name) : null;
        if (key is null || words.Count > 1)
        {
            return await Usage(c, "deletehistory");
        }

        var name = words.Count > 0 ? words[0] : c.Conversation.Name;
        var count = (await c.App.History.ListAsync()).FirstOrDefault(s => s.NetworkId == c.Network.Config.Id && s.Name == key)?.Count ?? 0;
        if (count == 0)
        {
            return await Problem(c, $"No history for {name}");
        }

        if (!isSure)
        {
            return await Answer(c, $"{name} has {Wording.Count(count, "line", "lines")} in the history. To delete them for good, type /deletehistory {name} -yes");
        }

        c.App.DeleteHistory(c.Network.Config.Id, key);
        return await Answer(c, $"{Wording.Count(count, "line", "lines")} deleted from the history of {name}");
    }
}
