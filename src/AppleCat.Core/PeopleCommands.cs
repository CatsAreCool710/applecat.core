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
using AppleCat.Irc.Session;

namespace AppleCat.Core;

/// <summary>A command that runs again and again.</summary>
public sealed class CommandTimer
{
    public required string Name { get; init; }

    public required string Text { get; init; }

    public required TimeSpan Every { get; init; }

    public required Conversation Where { get; set; }

    /// <summary>How often it still runs, or 0 for until it is stopped.</summary>
    public int Left { get; set; }

    internal long At { get; set; }

    /// <summary>A script started it.</summary>
    internal bool IsOfScript { get; init; }

    /// <summary>What it does, without a password that is in it.</summary>
    public string Shown => Commands.HasSecret(Text) ? "a command with a password" : ExecValues.Settle(Text);

    /// <summary>"tea: every 4 minutes, once more, /speak Tea is ready".</summary>
    public string Spoken => $"{Name}: every {Wording.Duration(Every)}, {(Left == 0 ? "until stopped" : Left == 1 ? "once more" : $"{Left} more times")}, {Shown}";
}

/// <summary>Tables for the commands. They have a class of their own so that they are there before the commands are.</summary>
file static class Tables
{
    /// <summary>What people's programs can be asked, each a command.</summary>
    public static readonly string[] Questions = ["finger", "userinfo", "clientinfo", "source"];

    /// <summary>Commands that go to the server as they are: the name, how many words come before a text, and what they do.</summary>
    public static readonly (string Name, string Usage, int Words, string About)[] ToServer =
    [
        ("admin", "[SERVER]", 1, "Asks who runs the server"),
        ("info", "[SERVER]", 1, "Asks about the server's program"),
        ("rules", "", 0, "Asks for the server's rules"),
        ("map", "", 0, "Lists the network's servers"),
        ("links", "", 1, "Lists how the servers are connected"),
        ("stats", "LETTER [SERVER]", 2, "Asks the server for figures"),
        ("uptime", "", 0, "Asks how long the server has been up"),
        ("userhost", "NICK…", 5, "Asks for the user@host of nicks"),
        ("ison", "NICK…", 20, "Asks which of these nicks are online"),
        ("silence", "[+MASK or -MASK]", 1, "Has the server hold back someone's messages, or lists whose"),
        ("accept", "[NICK]", 1, "Lets someone write to you while you only take messages from some"),
        ("monitor", "[+, -, C, L or S] [NICKS]", 2, "Has the server watch for nicks"),
        ("register", "ACCOUNT EMAIL PASSWORD", 2, "Makes an account, on servers that do that themselves. * for your nick or no email"),
        ("verify", "ACCOUNT CODE", 1, "Finishes making an account"),
        ("persistence", "GET, or SET ON, OFF or DEFAULT", 2, "Stays on the server while you are gone, on Ergo"),
        ("metadata", "TARGET COMMAND [KEY] [VALUE]", 3, "Asks for or changes facts the server keeps"),
        ("oper", "NAME PASSWORD", 1, "Becomes a server operator"),
        ("kill", "NICK REASON", 1, "Disconnects someone from the network"),
        ("gzline", "ADDRESS TIME REASON, or -ADDRESS", 2, "Bans an IP address from the whole network, on UnrealIRCd, or lifts the ban"),
        ("tempshun", "NICK REASON, or -NICK", 1, "Has the server ignore someone until they disconnect, on UnrealIRCd, or lifts that"),
        ("wallops", "MESSAGE", 0, "Writes to everyone who gets wallops"),
        ("globops", "MESSAGE", 0, "Writes to all server operators"),
        ("locops", "MESSAGE", 0, "Writes to this server's operators"),
        ("operwall", "MESSAGE", 0, "Writes to all server operators"),
        ("sajoin", "NICK CHANNEL", 2, "Makes someone join a channel"),
        ("sapart", "NICK CHANNEL [REASON]", 2, "Makes someone leave a channel"),
        ("sanick", "NICK NEWNICK", 2, "Changes someone's nick"),
        ("samode", "CHANNEL MODES", 10, "Changes a channel's modes without being in it"),
        ("rehash", "", 1, "Has the server read its settings again"),
        ("sconnect", "SERVER [PORT [OTHERSERVER]]", 3, "Has servers connect to each other"),
        ("squit", "SERVER REASON", 1, "Takes a server off the network"),
        ("trace", "[SERVER or NICK]", 1, "Asks how the way to a server or person goes"),
        ("servlist", "[MASK [TYPE]]", 2, "Lists the network's services"),
        ("squery", "SERVICE MESSAGE", 1, "Writes to a service of the network"),
        ("die", "[PASSWORD]", 1, "Shuts the server down"),
        ("restart", "[PASSWORD]", 1, "Starts the server again"),
    ];
}

/// <summary>More commands: for many places at once, for hearing what is going on, and for channel and server operators.</summary>
public static partial class Commands
{
    private static IEnumerable<Command> PeopleCommands() =>
    [
        new("amsg", "MESSAGE", "Says something in every channel you are in on this network", c => Everywhere(c, MessageKind.Message)),
        new("ame", "ACTION", "Does something in every channel you are in on this network", c => Everywhere(c, MessageKind.Action)),
        new("allchan", "COMMAND", "Runs a command in every channel you are in on this network", c =>
            RunIn(c, "allchan", c.Network.Conversations.Where(w => w is { Kind: ConversationKind.Channel, IsIn: true }))),
        new("foreach", "channel, query, server or buffer COMMAND", "Runs a command in every channel, private chat, network or buffer there is", ForEach),
        new("allserv", "COMMAND", "Runs a command on every network you are connected to", c =>
            RunIn(c, "allserv", c.App.Networks.Where(n => n.IsConnected).Select(n => n.Server))),
        new("timer", "[NAME TIMES SECONDS COMMAND, NAME off, or off]", "Runs a command every so often, that many times, or with 0 until stopped. Alone, it lists them", Timer),
        new("schedule", "[TIME MESSAGE, or list, edit, move, remove or send, with a NUMBER]", "Sends a message to this channel or chat at a time. Alone, it lists those that wait", Schedule),
        new("echo", "TEXT", "Shows a line here that only you see", c =>
        {
            if (c.Rest.Length == 0)
            {
                return Usage(c, "echo");
            }

            Show(c, c.Rest);
            return Yes;
        }),
        new("speak", "TEXT", "Speaks a text", c => c.Rest.Length == 0 ? Usage(c, "speak") : Answer(c, c.Rest)),
        new("hilight", "[-network or -channel] [WORD or -WORD]", "Adds a word that counts as a mention everywhere, on this network or in this channel, takes one away, or lists them", Highlight, "highlight"),
        new("dehilight", "WORD", "Takes away a word that counts as a mention", c => c.Rest.Length == 0
            ? Usage(c, "dehilight") : Highlight(c.With("-" + c.Rest)), "dehighlight"),

        new("last", "[NUMBER]", "Reads the newest message here, or one before it: 2 is the second newest", c =>
        {
            var number = c.Rest.Length == 0 ? 1 : int.TryParse(c.Rest, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
            return number == 0 ? Usage(c, "last")
                : c.Conversation.Buffer.Lines.Where(l => l.IsChat).Reverse().ElementAtOrDefault(number - 1) is { } line
                    ? Answer(c, line.Listed) : Problem(c, "There aren't that many messages here");
        }),
        new("catchup", "[NUMBER]", "Reads what you haven't read here, up to 20 messages or as many as you say", c =>
        {
            var most = 20;
            if (c.Rest.Length > 0 && (!int.TryParse(c.Rest, NumberStyles.None, CultureInfo.InvariantCulture, out most) || most < 1))
            {
                return Usage(c, "catchup");
            }

            var first = c.Conversation.Buffer.FirstUnread is { } unread ? c.Conversation.Buffer.Lines.IndexOf(unread) : -1;
            var lines = first < 0 ? [] : c.Conversation.Buffer.Lines.Skip(first).Where(l => l.IsChat).ToList();
            return lines.Count == 0 ? Answer(c, "Nothing unread here")
                : Answer(c, string.Join(". ", lines.Take(most).Select(l => l.Spoken)) + (lines.Count > most ? $". {lines.Count - most} more" : ""));
        }),
        new("unread", "", "Says which buffers have unread messages", c =>
        {
            var unread = c.App.Conversations.Where(w => w.Unread > 0).Select(w => w.Spoken).ToList();
            return Answer(c, unread.Count == 0 ? "Nothing unread" : string.Join(". ", unread));
        }),
        new("missed", "[CHANNEL or NICK]", "Says how much came while you were gone, from whom, and how often you were mentioned. With a channel or nick, what you missed there last, also after opening it", c =>
        {
            if (c.Rest.Length == 0)
            {
                return Answer(c, Missed.List(c.App) is { Count: > 0 } all ? string.Join(". ", all) : Missed.In(c.Conversation) is { } last ? "Nothing new. Before that, " + last : "Nothing missed");
            }

            return c.Network.Find(c.Rest) is not { } where ? Problem(c, $"{c.Rest} isn't open") : Answer(c, Missed.In(where) ?? $"Nothing missed in {where.Title}");
        }),
        new("bookmark", "[NUMBER] [NOTE]", "Keeps the last message, or the line that many back, in your bookmarks, with a note if you like", c =>
        {
            var (first, rest) = CommandCall.Split(c.Rest);
            var hasNumber = int.TryParse(first.TrimStart('-'), NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0;
            return (hasNumber ? RecentMessages.At(c.Conversation, number) : c.Conversation.Buffer.Lines.LastOrDefault(l => l is { IsChat: true, IsDeleted: false })) is not { } line ? Problem(c, hasNumber ? $"There is no message {number}" : "No message")
                : c.App.Bookmarks.Add(c.Conversation, line, hasNumber ? rest : c.Rest) is { } wrong ? Problem(c, wrong) : Answer(c, $"Bookmarked: {Wording.Shorten(c.App.Wording.Line(line, TimePlace.None), 80)}");
        }),
        new("bookmarks", "[TEXT, goto NUMBER, copy NUMBER, note NUMBER TEXT or remove NUMBER]", "Lists your bookmarks, the newest first, or goes to one or copies it", SavedMessages),
        new("layout", "[save [-yes] [NAME], load NAME, remove [-yes] NAME, reset or list]",
            "Saves the numbers of all buffers, the pins and the windows of their own under a name, to go back to with load. save alone keeps every number as it is now, and reset lets them follow the list again", Layout),
        Alone("count", "Counts the users here, and the ops and voices among them", c =>
        {
            var people = c.Conversation.People;
            string Many(char sign, string one, string many) => people.Count(p => p.Status.StartsWith(sign)) is > 0 and var n ? ", " + Wording.Count(n, one, many) : "";
            return c.Conversation.Kind != ConversationKind.Channel ? Problem(c, "This isn't a channel")
                : Answer(c, Wording.Count(people.Count, "user", "users") + Many('~', "owner", "owners") + Many('&', "admin", "admins")
                    + Many('@', "op", "ops") + Many('%', "halfop", "halfops") + Many('+', "voiced", "voiced"));
        }),
        new("unreact", "EMOJI", "Takes back your reaction to the last message that has it", c =>
        {
            var reaction = CommandCall.Split(c.Rest).First;
            return reaction.Length == 0 ? Usage(c, "unreact")
                : c.Conversation.Buffer.Lines.LastOrDefault(l => l.Reactions.Any(r => r.Text == reaction && r.Nicks.Contains(ChatApp.HomeOf(c.Conversation, l).Network.Nick, c.Network.Names))) is { } line
                    ? c.Network.ReactAsync(c.Conversation, line, reaction) : Problem(c, "You haven't reacted with that here");
        }),
        new("redact", "[NUMBER]", "Deletes your last message, on servers that can. With a number, the one that many back, which can be someone else's when you are an op", c =>
        {
            var hasNumber = int.TryParse(c.Rest.TrimStart('-'), NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0;
            if (c.Rest.Length > 0 && !hasNumber)
            {
                return Usage(c, "redact");
            }

            var line = hasNumber ? RecentMessages.At(c.Conversation, number) : c.Conversation.Buffer.Lines.LastOrDefault(l => l is { IsChat: true, IsOwn: true, IsDeleted: false, MessageId: not null });
            return line is { IsChat: true, IsDeleted: false, MessageId: not null } && ChatApp.HomeOf(c.Conversation, line) is var home && home.Network.CanDelete && (line.IsOwn || home.IsOperator)
                ? c.Network.DeleteAsync(c.Conversation, line) : Problem(c, hasNumber ? $"Message {number} can't be deleted" : "There is nothing of yours here that can be deleted");
        }),

        new("upload", "[FILE, -keep [FILE], stop, or -import [-yes] SHAREX FILE]", "Sends a file to the server or your upload site, and gives you the link. Alone, it says how far files are. -import takes an upload site from a ShareX file", async c =>
        {
            var running = c.App.Uploads.Running;
            if (c.Rest.Length == 0)
            {
                return await Answer(c, running.Count == 0 ? "No uploads" : string.Join(", ", running.Select(u => $"{u.Name}: {u.Percent}%")));
            }

            if (c.Rest.Equals("stop", StringComparison.OrdinalIgnoreCase))
            {
                running.ToList().ForEach(u => u.Stop());
                return running.Count > 0 || await Answer(c, "No uploads");
            }

            var (first, rest) = CommandCall.Split(c.Rest);
            if (first.Equals("-import", StringComparison.OrdinalIgnoreCase))
            {
                return await ImportUploadSite(c, rest);
            }

            return first.Equals("-keep", StringComparison.OrdinalIgnoreCase)
                ? rest.Length == 0 ? await c.App.Uploads.SendHeldBackAsync(c.Conversation, tellsNotEncrypted: true) : await c.App.Uploads.SendFileAsync(c.Conversation, rest.Trim('"'), keepsHidden: true, tellsNotEncrypted: true)
                : await c.App.Uploads.SendFileAsync(c.Conversation, c.Rest.Trim('"'), tellsNotEncrypted: true);
        }),
        new("paste", "FILE, or -text TEXT", "Puts a text on the paste site in the settings, and gives you the link", async c =>
        {
            if (c.Rest.Length == 0)
            {
                return await Usage(c, "paste");
            }

            const string Typed = "-text ";
            return c.Rest.StartsWith(Typed, StringComparison.OrdinalIgnoreCase) ? await c.App.Uploads.PasteAsync(c.Conversation, c.Rest[Typed.Length..].Trim())
                : await c.App.Uploads.PasteFileAsync(c.Conversation, c.Rest.Trim('"'));
        }),
        new("dcc", "[chat [-secure] NICK, send [-secure] NICK FILE, get [-new] [NICK] [FILE], close [chat] [NICK] [FILE], show [NICK] [FILE], trust [[-remove] ACCOUNT], list, or clear]", "Talks straight to someone, or sends and receives files, over DCC. show opens the folder of a file. Alone, lists them", Files),
        new("pin", "[up or down]", "Keeps this buffer above the others, or moves it among those that are", c => Pin(c, true)),
        new("unpin", "", "Puts this buffer back among the others", c => Pin(c, false)),
        new("invites", ExceptionUsage, "Lists the invite exceptions of a channel (+I), or adds or removes some", c => Exceptions(c, 'I', "invites"), "invexlist"),
        .. Tables.Questions.Select(n => new Command(n, "[NICK]", $"Asks someone's program for its {n.ToUpperInvariant()} answer", c => Ctcp(c, n))),
        new("nctcp", "NICK COMMAND [TEXT]", "Sends a CTCP reply", c =>
        {
            var (nick, rest) = CommandCall.Split(c.Rest);
            var (command, text) = CommandCall.Split(rest);
            return command.Length == 0 ? Usage(c, "nctcp")
                : c.Network.SendAsync("NOTICE", nick, $"\u0001{(command.ToUpperInvariant() + " " + ChatNetwork.OneLine(text)).TrimEnd()}\u0001");
        }),

        new("playback", "[COMMAND]", "Asks ZNC again for what was said here, or tells its playback module something, such as LIST or CLEAR #channel", c =>
            c.Rest.Length > 0 ? c.Network.SendAsync("ZNC", "*playback", c.Rest)
            : c.Conversation.IsTalk ? c.Network.PlayAgainAsync(c.Conversation.Name) : Usage(c, "playback")),
        new("controlpanel", "COMMAND", "Sends a command to ZNC's controlpanel module", c => c.Rest.Length == 0
            ? Usage(c, "controlpanel") : c.Network.SayToAsync("*controlpanel", c.Rest, MessageKind.Message, null)),

        new("kline", BanLineUsage, "Bans an address from the server", c => BanLine(c, ServerBanKind.KLine)),
        new("gline", BanLineUsage, "Bans an address from the network", c => BanLine(c, ServerBanKind.GLine)),
        new("zline", "ADDRESS [TIME] REASON, or -ADDRESS", "Bans an IP address, or lifts the ban", c => BanLine(c, ServerBanKind.ZLine)),
        new("dline", "ADDRESS [TIME] REASON, or -ADDRESS", "Bans an IP address, on servers with dline, or lifts the ban", c => BanLine(c, ServerBanKind.DLine)),
        new("eline", BanLineUsage, "Excepts an address from bans", c => BanLine(c, ServerBanKind.ELine)),
        new("qline", "NICK [TIME] REASON, or -NICK", "Forbids a nick, or allows it again", c => BanLine(c, ServerBanKind.QLine)),
        new("shun", BanLineUsage, "Has the server ignore someone", c => BanLine(c, ServerBanKind.Shun)),

        .. Tables.ToServer.Select(s => new Command(s.Name, s.Usage, s.About, c =>
        {
            var words = CommandCall.Words(c.Rest);
            if (s.Name == "accept" && words.Length == 0)
            {
                return c.Network.SendAsync("ACCEPT", "*");
            }

            if (s.Name == "monitor" && words is ["+" or "-", ..])
            {
                var names = string.Join(',', words.Skip(1).SelectMany(w => w.Split(',', StringSplitOptions.RemoveEmptyEntries)));
                return names.Length == 0 ? Usage(c, s.Name) : c.Network.SendAsync("MONITOR", words[0], names);
            }

            if (words.Length == 0 && s.Usage.Length > 0 && s.Usage[0] != '[')
            {
                return Usage(c, s.Name);
            }

            // What comes after the first words is one text.
            var rest = c.Rest;
            var first = new List<string>();
            while (first.Count < s.Words && rest.Length > 0)
            {
                (var word, rest) = CommandCall.Split(rest);
                first.Add(word);
            }

            return c.Network.SendAsync(s.Name == "sconnect" ? "CONNECT" : s.Name.ToUpperInvariant(), rest.Length > 0 ? [.. first, ChatNetwork.OneLine(rest)] : [.. first]);
        })),
    ];

    private const string BanLineUsage = "MASK [TIME] REASON, or -MASK";

    /// <summary>
    /// A server ban. The time can be before or after the address, and goes where this kind of server
    /// wants it: in the wrong place it would be part of the reason, and the ban for good.
    /// </summary>
    private static Task<bool> BanLine(CommandCall c, ServerBanKind kind)
    {
        static bool IsTime(string word) => word == "0" || (char.IsAsciiDigit(word.FirstOrDefault()) && ServerBans.WhyNotTime(word) is null);

        var name = kind.ToString().ToLowerInvariant();
        var (first, rest) = CommandCall.Split(c.Rest);
        if (first.Length == 0)
        {
            return Usage(c, name);
        }

        if (rest.Length == 0)
        {
            // Without anything else, servers list one, or take it away.
            return Send(first.Length > 1 && first[0] == '-' ? ServerBans.Remove(kind, c.Network.ServerProgram, first[1..]) : [name.ToUpperInvariant(), first]);
        }

        var (second, after) = CommandCall.Split(rest);
        var (whom, time, reason) = IsTime(first) ? (second, first, after) : IsTime(second) ? (first, second, after) : (first, "", rest);
        return Send(ServerBans.Add(kind, c.Network.ServerProgram, whom, time == "0" ? "" : time, ChatNetwork.OneLine(reason)));

        Task<bool> Send(ImmutableArray<string> words) => c.Network.SendAsync(words[0], [.. words.Skip(1)]);
    }

    /// <summary>Takes an upload site from a ShareX file, once the user saw where files go then.</summary>
    private static async Task<bool> ImportUploadSite(CommandCall c, string typed)
    {
        var (first, rest) = CommandCall.Split(typed);
        var isSure = first.Equals("-yes", StringComparison.OrdinalIgnoreCase);
        var path = (isSure ? rest : typed).Trim('"');
        if (path.Length == 0)
        {
            return await Usage(c, "upload");
        }

        ShareXSite site;
        try
        {
            site = ShareXSite.Open(Uploads.PathOf(path));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return await Problem(c, e.Message);
        }

        if (!isSure)
        {
            return await Answer(c, $"{site.Says}. To use it, type /upload -import -yes {path}");
        }

        site.Use(c.App);
        return await Answer(c, $"Your upload site is {new Uri(site.Address).Host} now" + (site.Key.Length == 0 ? "" : ". Its key is kept with your passwords, so you can delete the file"));
    }

    private static async Task<bool> Everywhere(CommandCall c, MessageKind kind)
    {
        if (c.Rest.Length == 0)
        {
            return await Usage(c, kind == MessageKind.Action ? "ame" : "amsg");
        }

        var channels = c.Network.Conversations.Where(w => w is { Kind: ConversationKind.Channel, IsIn: true }).ToList();
        var isDone = true;
        foreach (var channel in channels)
        {
            // One that can't be reached doesn't keep it from the others.
            isDone &= await c.Network.SayAsync(channel, c.Rest, kind);
        }

        return channels.Count > 0 ? isDone : await Problem(c, "You aren't in any channel here");
    }

    private static Task<bool> ForEach(CommandCall c)
    {
        var (what, command) = CommandCall.Split(c.Rest);
        var all = c.App.Networks.SelectMany(n => n.Conversations);
        IEnumerable<Conversation>? places = what.ToUpperInvariant() switch
        {
            "CHANNEL" => all.Where(w => w is { Kind: ConversationKind.Channel, IsIn: true }),
            "QUERY" => all.Where(w => w.IsPrivate),
            "SERVER" or "NETWORK" => c.App.Networks.Where(n => n.IsConnected).Select(n => n.Server),
            "BUFFER" or "WINDOW" => c.App.Networks.Where(n => n.IsShown).Select(n => n.Server).Concat(all).Distinct(),
            _ => null,
        };
        return places is null || command.Length == 0 ? Usage(c, "foreach") : RunIn(c.With(command), "foreach", places, fills: true);
    }

    private static Command? ForShown(ChatApp app, Conversation where, string text, ImmutableHashSet<string> within)
    {
        while (text.StartsWith("/^", StringComparison.Ordinal))
        {
            text = Bare(text);
        }

        var (name, rest) = CommandCall.Split(text[1..]);
        if (AliasBody(app, name, within) is not { } body)
        {
            return Find(app, name) is { IsForShown: true } menu ? menu : null;
        }

        within = within.Add(name.ToUpperInvariant());
        foreach (var part in SplitCommands(body))
        {
            if (ForShown(app, where, AliasPart(part, rest, where, within), within) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static async Task<bool> RunIn(CommandCall c, string name, IEnumerable<Conversation> places, bool fills = false)
    {
        if (c.Rest.Length == 0)
        {
            return await Usage(c, name);
        }

        var all = places.ToList();
        if (all.Count == 0)
        {
            return await Problem(c, "There is nowhere to run it");
        }

        await c.App.Extensions.PrepareAsync(fills ? c.Rest : "");
        var command = "/" + c.Rest.TrimStart('/');
        var calls = all.Select(place => (Place: place, Text: fills ? FillTyped(command, place) : command)).ToList();
        foreach (var (place, text) in calls)
        {
            // Check all the parts of an alias before doing the first one.
            if (ForShown(c.App, place, text, []) is { } menu)
            {
                return await Problem(c, $"/{menu.Name} is for the buffer that you are in, so it can't be done in others");
            }
        }

        var isDone = true;
        foreach (var (place, text) in calls)
        {
            isDone &= await DoAsync(c.App, place, text);
        }

        return isDone;
    }

    private static Task<bool> Pin(CommandCall c, bool isPinned)
    {
        if (!c.Conversation.IsTalk)
        {
            return Problem(c, "Only channels and private chats can be pinned");
        }

        if (isPinned && c.Rest.ToUpperInvariant() is { Length: > 0 } way)
        {
            return way is not ("UP" or "DOWN") ? Usage(c, "pin") : !c.Conversation.IsPinned ? Problem(c, $"{c.Conversation.Title} isn't pinned")
                : c.Network.MovePin(c.Conversation, way == "UP")
                    ? Answer(c, $"{c.Conversation.Title} moved {way.ToLowerInvariant()}") : Problem(c, way == "UP" ? "It is the first of them" : "It is the last of them");
        }

        c.Conversation.IsPinned = isPinned;
        return Answer(c, $"{c.Conversation.Title} is {(isPinned ? "pinned" : "not pinned")}");
    }

    private static Task<bool> Timer(CommandCall c)
    {
        var timers = c.App.Timers;
        var (name, rest) = CommandCall.Split(c.Rest);
        if (name.Length == 0)
        {
            foreach (var timer in timers)
            {
                Show(c, timer.Spoken);
            }

            return Answer(c, timers.Count == 0 ? "No timers" : Listed(c, Wording.Count(timers.Count, "timer", "timers")));
        }

        static bool IsOff(string text) => text.Equals("off", StringComparison.OrdinalIgnoreCase);
        if (IsOff(name) && rest.Length == 0)
        {
            c.App.StopTimers();
            return Answer(c, "No timers now");
        }

        if (IsOff(rest))
        {
            return c.App.StopTimer(name)
                ? Answer(c, $"{name} is stopped") : Problem(c, $"There is no timer {name}");
        }

        var (times, after) = CommandCall.Split(rest);
        var (seconds, text) = CommandCall.Split(after);
        if (!int.TryParse(times, NumberStyles.None, CultureInfo.InvariantCulture, out var count)
            || !int.TryParse(seconds, NumberStyles.None, CultureInfo.InvariantCulture, out var every) || every < 1 || text.Length == 0)
        {
            return Usage(c, "timer");
        }

        text = Meant(text, c.App.Preferences);
        if (!text.StartsWith('/'))
        {
            text = "/" + text;
        }

        var command = CommandCall.Split(Bare(text)[1..]).First;
        if (Find(c.App, command) is null && !c.App.Settings.Aliases.Keys.Any(a => a.Equals(command, StringComparison.OrdinalIgnoreCase)))
        {
            return Problem(c, "Which command? To say something, use /say TEXT");
        }

        var replaces = timers.Any(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        c.App.StartTimer(name, text, TimeSpan.FromSeconds(every), count, c.Conversation);
        return Answer(c, replaces ? $"{name} is started in place of the one before" : $"{name} is started");
    }

    private static Task<bool> Highlight(CommandCall c)
    {
        var (first, rest) = CommandCall.Split(c.Rest);
        var isNetwork = first.Equals("-network", StringComparison.OrdinalIgnoreCase);
        var isChannel = first.Equals("-channel", StringComparison.OrdinalIgnoreCase);
        if (isChannel && c.Conversation.Kind != ConversationKind.Channel)
        {
            return Problem(c, "This isn't a channel");
        }

        var config = c.Network.Config;
        var here = c.Conversation.Kind == ConversationKind.Channel ? c.Conversation : null;
        var typed = isNetwork || isChannel ? rest : c.Rest;
        if (typed.Length == 0)
        {
            var all = new[] { ("everywhere", (IReadOnlyList<string>)c.App.Preferences.MentionWords), ("on " + c.Network.Title, config.MentionWords), ("in " + here?.Name, here?.MentionWords ?? []) }
                .Where(w => w.Item2.Count > 0).Select(w => $"{string.Join(", ", w.Item2)} {w.Item1}").ToList();
            return Answer(c, all.Count == 0 ? "No words besides your nick" : string.Join("; ", all));
        }

        var words = isChannel ? [.. here!.MentionWords] : isNetwork ? config.MentionWords : c.App.Preferences.MentionWords;
        var isRemoval = typed[0] == '-';
        var word = isRemoval ? typed[1..].Trim() : typed;
        var place = isChannel ? " in " + here!.Name : isNetwork ? " on " + c.Network.Title : "";
        var known = words.Find(w => w.Equals(word, StringComparison.OrdinalIgnoreCase));
        if (word.Length == 0 || isRemoval == known is null)
        {
            return Problem(c, isRemoval ? $"{word} isn't one of your words{place}" : $"{word} is one of your words already{place}");
        }

        if (isRemoval)
        {
            words.Remove(known!);
        }
        else
        {
            words.Add(word);
        }

        if (isChannel)
        {
            here!.MentionWords = words;
        }

        c.App.ApplyPreferences();
        return Answer(c, (isRemoval ? $"{word} no longer counts as a mention" : $"{word} counts as a mention") + place);
    }

    private static async Task<bool> Files(CommandCall c)
    {
        var (verb, rest) = CommandCall.Split(c.Rest);
        bool? isSecure = null;
        if (verb.ToUpperInvariant() is "SEND" or "CHAT" && CommandCall.Split(rest) is ({ } flag, var after) && flag.Equals("-secure", StringComparison.OrdinalIgnoreCase))
        {
            (isSecure, rest) = (true, after);
        }

        var startsOver = verb.Equals("get", StringComparison.OrdinalIgnoreCase) && CommandCall.Split(rest).First.Equals("-new", StringComparison.OrdinalIgnoreCase);
        if (startsOver)
        {
            rest = CommandCall.Split(rest).After;
        }

        var (nick, name) = CommandCall.Split(rest);
        name = name.Trim().Trim('"');
        var files = c.App.Files;
        var chats = c.App.DirectChats;
        switch (verb.ToUpperInvariant())
        {
            case "" or "LIST":
                return await Answer(c, files.All.Count + chats.All.Count == 0 ? "No file transfers or direct chats" : string.Join(". ", chats.All.Cast<object>().Concat(files.All)));
            case "CHAT":
                nick = nick.Length > 0 ? nick : c.Conversation.Nick;
                if (nick.Length == 0)
                {
                    return await Usage(c, "dcc");
                }

                // It lasts as long as they talk.
                _ = c.Network.WatchAsync(chats.StartAsync(c.Network, nick, isSecure));
                return true;
            case "TRUST":
                return await Trust(c, rest);
            case "CLEAR":
                files.Clear();
                return await Answer(c, "Finished transfers cleared");
            case "SEND":
                // In a private chat, it is clear who gets it.
                if (c.Conversation.IsPrivate && rest.Length > 0 && File.Exists(Uploads.PathOf(rest.Trim('"'))))
                {
                    (nick, name) = (c.Conversation.Nick, rest.Trim('"'));
                }

                return name.Length == 0 ? await Usage(c, "dcc") : await files.OfferAsync(c.Network, nick, name, isSecure);
            case "GET" or "RESUME":
                if (files.Offered(c.Network, nick, name) is { } offered)
                {
                    return await files.AcceptAsync(offered, startsOver);
                }

                if (!startsOver && name.Length == 0 && chats.Offered(c.Network, nick) is { } asked)
                {
                    _ = c.Network.WatchAsync(chats.AcceptAsync(asked));
                    return true;
                }

                return await Problem(c, "No such file is offered");
            case "SHOW":
                return files.All.LastOrDefault(t => t.IsHere && t.Network == c.Network && (nick.Length == 0 || c.Network.Names.Equals(t.Nick, nick))
                    && (name.Length == 0 || t.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) is not { } shown ? await Problem(c, "No such file")
                    : c.App.Client?.ShowInFolder(shown.Path) == true ? await Answer(c, $"Showing {shown.Name}") : await Answer(c, $"{shown.Name} is in {Path.GetDirectoryName(shown.Path)}");
            case "CLOSE" or "REJECT" or "STOP":
                var isChat = nick.Equals("chat", StringComparison.OrdinalIgnoreCase);
                var other = isChat ? name : nick;
                other = other.Length > 0 || c.Conversation.Kind != ConversationKind.Direct ? other : c.Conversation.Nick;
                var chat = name.Length > 0 && !isChat ? null : other.Length > 0 ? chats.With(c.Network, other) : chats.All.LastOrDefault(d => d.Network == c.Network);
                if (isChat)
                {
                    return chat is null ? await Problem(c, "No such direct chat") : await CloseChat(c, chat);
                }

                var meant = files.All.LastOrDefault(t => !t.IsOver && t.Network == c.Network && (nick.Length == 0 || c.Network.Names.Equals(t.Nick, nick))
                    && (name.Length == 0 || t.Name.Equals(name, StringComparison.OrdinalIgnoreCase)));
                if (meant is null && chat is not null)
                {
                    return await CloseChat(c, chat);
                }

                if (meant is null)
                {
                    return await Problem(c, "No such transfer");
                }

                var wasOffered = meant.State == TransferState.Offered;
                files.Stop(meant);
                return !wasOffered || await Answer(c, $"{meant.Title} declined");
            default:
                return await Usage(c, "dcc");
        }
    }

    private static Task<bool> CloseChat(CommandCall c, DirectChat chat)
    {
        var wasOffered = chat.State == DirectChatState.Offered;
        c.App.DirectChats.Close(chat);
        return wasOffered ? Answer(c, $"Direct chat with {chat.Nick} declined") : Yes;
    }

    private static Task<bool> Layout(CommandCall c)
    {
        var (what, name) = CommandCall.Split(c.Rest);
        var layouts = c.App.Layouts;
        var verb = what.ToUpperInvariant();
        if (verb is "SAVE" or "REMOVE" && name.Length > 0)
        {
            var (first, after) = CommandCall.Split(name);
            var isSure = first.Equals("-yes", StringComparison.OrdinalIgnoreCase);
            if (isSure || first == "--")
            {
                name = after;
                if (name.Length == 0)
                {
                    return Usage(c, "layout");
                }
            }

            if (!isSure && layouts.Has(name))
            {
                return verb == "SAVE"
                    ? Problem(c, $"Layout {name} is there already. /layout save -yes {name} writes over it")
                    : Problem(c, $"/layout remove -yes {name} removes it for good");
            }
        }

        switch (verb)
        {
            case "" or "LIST":
                return Answer(c, layouts.Names.Count == 0 ? "No saved layouts" : string.Join(", ", layouts.Names));
            case "SAVE" when name.Length == 0:
                layouts.KeepNumbers();
                return Answer(c, "Every buffer keeps its number");
            case "SAVE":
                layouts.Save(name);
                return Answer(c, $"Layout {name} saved");
            case "LOAD" when name.Length > 0:
                return layouts.Use(name) ? Answer(c, $"Layout {name}") : Problem(c, $"There is no layout {name}");
            case "REMOVE" when name.Length > 0:
                return layouts.Remove(name) ? Answer(c, $"Layout {name} removed") : Problem(c, $"There is no layout {name}");
            case "RESET":
                layouts.FreeNumbers();
                return Answer(c, "Buffers are numbered as in the list");
            default:
                return Usage(c, "layout");
        }
    }

    private static async Task<bool> Schedule(CommandCall c)
    {
        var later = c.App.Later;
        var (what, rest) = CommandCall.Split(c.Rest);
        var verb = what.ToUpperInvariant();
        if (verb is "" or "LIST")
        {
            var all = later.Shown = later.All;
            foreach (var (index, message) in all.Index())
            {
                Show(c, $"{index + 1}. {later.Describe(message)}");
            }

            return await Answer(c, all.Count == 0 ? "No messages wait. /schedule 18:30 hello sends one then" : Listed(c, Wording.Count(all.Count, "message", "messages")));
        }

        var now = c.App.Clock.GetUtcNow();
        if (verb is "EDIT" or "MOVE" or "REMOVE" or "SEND")
        {
            var (which, after) = CommandCall.Split(rest);
            if (!int.TryParse(which, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || (after.Length == 0) != (verb is "REMOVE" or "SEND"))
            {
                return await Usage(c, "schedule");
            }

            var all = later.Shown ?? later.All;
            if (number < 1 || number > all.Count)
            {
                return await Problem(c, $"There is no message {number}");
            }

            var message = all[number - 1];
            if (!c.App.Settings.Later.Contains(message))
            {
                return await Problem(c, $"Message {number} was sent already or removed");
            }

            switch (verb)
            {
                case "EDIT":
                    return later.Edit(message, after) is { } wrong ? await Problem(c, wrong) : await Answer(c, later.Describe(message));
                case "MOVE" when LaterMessages.ReadTime(after, now) is { } time:
                    return later.Move(message, time) is { } gone ? await Problem(c, gone) : await Answer(c, later.Describe(message));
                case "MOVE":
                    return await Problem(c, WhichTime);
                case "REMOVE":
                    return later.Remove(message) ? await Answer(c, $"Removed: {message.Text}") : await Problem(c, "It was sent or removed meanwhile");
                default:
                    return await later.SendAsync(message) is not { } problem || await Problem(c, problem);
            }
        }

        if (LaterMessages.Read(c.Rest, now) is not var (at, text))
        {
            return await Problem(c, WhichTime);
        }

        return text.Length == 0 ? await Usage(c, "schedule")
            : later.Add(c.Conversation, text, at) is { } reason ? await Problem(c, reason)
            : await Answer(c, $"Goes to {c.Conversation.Title} {Wording.Coming(at, now)}: {text}");
    }

    private const string WhichTime = "That is no time to come. Begin with one such as 10m, 18:30, tomorrow 9:00 or friday 18:00";

    private static async Task<bool> SavedMessages(CommandCall c)
    {
        var all = await c.App.Bookmarks.ListAsync();
        var (what, rest) = CommandCall.Split(c.Rest);
        var (which, note) = CommandCall.Split(rest);
        if (what.ToUpperInvariant() is "GOTO" or "COPY" or "NOTE" or "REMOVE" && int.TryParse(which, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
        {
            if (number < 1 || number > all.Length)
            {
                return await Problem(c, $"There is no bookmark {number}");
            }

            var bookmark = all[number - 1];
            switch (what.ToUpperInvariant())
            {
                case "GOTO":
                    return await c.App.OpenAsync(bookmark.Found, c.Asked) is not null || await Problem(c, "The message isn't in the history any more. The bookmark still has it");
                case "COPY":
                    return await Ask(c.With(bookmark.ToString()), WindowRequest.Copy);
                case "NOTE":
                    c.App.Bookmarks.Note(bookmark, note);
                    return await Answer(c, note.Length == 0 ? "Note removed" : $"Note: {note}");
                default:
                    c.App.Bookmarks.Remove(bookmark);
                    return await Answer(c, "Bookmark removed");
            }
        }

        var fits = all.Index().Where(b => c.Rest.Length == 0 || b.Item.ToString().Contains(c.Rest, StringComparison.CurrentCultureIgnoreCase)).ToList();
        foreach (var (index, bookmark) in fits)
        {
            Show(c, $"{index + 1}. {bookmark}");
        }

        return await Answer(c, fits.Count > 0 ? Listed(c, Wording.Count(fits.Count, "bookmark", "bookmarks"))
            : c.Rest.Length > 0 ? "No bookmark with that" : "No bookmarks. /bookmark keeps the last message");
    }
}
