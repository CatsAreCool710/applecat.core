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

using System.Buffers;
using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using AppleCat.Irc.Protocol;
using AppleCat.Irc.Session;

namespace AppleCat.Core;

/// <summary>Things a command asks the window for.</summary>
public enum WindowRequest
{
    Help,
    Search,
    ChannelList,

    /// <summary>Open a link.</summary>
    Browse,

    /// <summary>Put text on the clipboard.</summary>
    Copy,

    /// <summary>Open the settings, at the page with this title if there is one.</summary>
    Settings,

    /// <summary>Show the report about faults, for the user to read and copy.</summary>
    DebugReport,

    /// <summary>Open a message by itself, to read by letter, word and line. The text is its number, 1 for the newest.</summary>
    View,
}

/// <summary>What a command was given: where it was typed, and what came after its name.</summary>
public sealed class CommandCall(ChatApp app, Conversation conversation, string rest)
{
    public ChatApp App => app;

    public Conversation Conversation => conversation;

    public ChatNetwork Network => conversation.Network;

    /// <summary>Everything after the name.</summary>
    public string Rest { get; } = rest.Trim();

    /// <summary>The channel it is about: the first word if that is one, or the open one. Takes the word away.</summary>
    internal (string? Channel, string Text) TakeChannel()
    {
        var (first, rest) = Split(Rest);
        return Network.Rules.IsChannel(first) ? (first, rest)
            : (conversation.Kind == ConversationKind.Channel ? conversation.Name : null, Rest);
    }

    /// <summary>The lines it has listed so far, to be read when they aren't too many.</summary>
    internal List<string> Listed { get; init; } = [];

    /// <summary>Some of them were encrypted, and an answer may reach scripts.</summary>
    internal bool HasListedSecrets { get; set; }

    /// <summary>The same place, with other words.</summary>
    internal CommandCall With(string text) => new(app, conversation, text) { Space = Space, Listed = Listed };

    /// <summary>Where the variables of the script or plugin are whose command it is.</summary>
    internal string? Space { get; init; }

    /// <summary>
    /// Fills in the variables of a text and says it here, as an action when it starts with /me. What
    /// is in [brackets] is left out when a variable in it is empty. Only the user gets it with -me
    /// somewhere after the command, and where there is nobody to say it to. It is a line in the message list either way.
    /// </summary>
    public Task<bool> TellAsync(string text) => app.TellAsync(conversation, text, Words(Rest).Contains("-me", StringComparer.OrdinalIgnoreCase), Space);

    /// <summary>Adds a line here that only the user sees, without speaking it. An answer after that only sums up, and is spoken and not shown.</summary>
    public void Show(string text)
    {
        Network.Tell(conversation, LineKind.Info, Levels.ClientCrap, text, isSaid: false);
        Listed.Add(text);
    }

    internal static (string First, string After) Split(string text)
    {
        var space = text.AsSpan().IndexOfAny(" \t\r\n");
        return space < 0 ? (text, "") : (text[..space], text[(space + 1)..].TrimStart());
    }

    internal static string[] Words(string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
}

/// <summary>Something that can be typed after a slash. <paramref name="Run"/> says whether it could be done.</summary>
public sealed record Command(string Name, string Usage, string About, Func<CommandCall, Task<bool>> Run, params string[] Aliases);

/// <summary>Everything that can be typed after a slash.</summary>
public static partial class Commands
{
    public static ImmutableArray<Command> All { get; } =
    [
        new("help", "[COMMAND or TOPIC, or topics]", "Lists the commands by category, or tells how to use one, with examples", HelpWith, "commands"),

        new("join", "CHANNEL [KEY]", "Joins a channel, or the one you were last invited to", Join),
        new("part", "[CHANNEL] [REASON]", "Parts a channel and closes it", Part),
        new("close", "[NAME]", "Closes this conversation, or another one, and parts the channel", async c =>
        {
            if ((c.Rest.Length == 0 ? c.Conversation : c.Network.Find(c.Rest)) is not { } closed)
            {
                return await Problem(c, $"{c.Rest} isn't open here");
            }

            await c.Network.CloseAsync(closed);
            return true;
        }),
        new("query", "NICK [MESSAGE]", "Opens a private chat", Query),
        new("goto", "NAME", "Goes to a conversation", c =>
        {
            if (c.Rest.Length == 0 || c.App.Search(c.Rest) is not [{ } found, ..])
            {
                return Problem(c, $"There is no conversation {Wording.Shorten(c.Rest, 40)}");
            }

            c.App.Current = found;
            return Yes;
        }),
        new("window", "[NUMBER or COMMAND]", "Goes to a window by number, or: new NAME [LEVELS], close, name NAME, level [LEVELS], "
            + "hidelevel [LEVELS], server [NETWORK or all], number N, move [up, down, first, last or N], goto NAME, last, next, prev, active, list", Window),
        .. SettingCommands(),
        .. NetworkCommands(),
        .. EncryptionCommands(),
        .. ReplyCommands(),
        .. ExtensionCommands(),
        .. OperatorCommands(),

        new("msg", "NAME MESSAGE", "Sends a message to a nick or channel", c => Send(c, MessageKind.Message)),
        new("me", "ACTION", "Sends an action", c => !c.Conversation.IsTalk || c.Rest.Length == 0
            ? Usage(c, "me") : c.Network.SayAsync(c.Conversation, c.Rest, MessageKind.Action)),
        new("notice", "NAME MESSAGE", "Sends a notice", c => Send(c, MessageKind.Notice)),
        new("say", "MESSAGE", "Sends text without running it as a command", c => c.Rest.Length == 0 && c.Conversation.IsTalk ? Usage(c, "say") : Say(c.Conversation, c.Rest, null)),
        new("title", "[NUMBER]", "Looks up the title of the last link, or of the link in the message that many back", async c =>
        {
            var number = 0;
            if (c.Rest.Length > 0 && (!int.TryParse(c.Rest.TrimStart('-'), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out number) || number < 1))
            {
                return await Usage(c, "title");
            }

            var line = number > 0 ? RecentMessages.At(c.Conversation, number) : c.Conversation.Lines.LastOrDefault(l => LinkPreviews.LinkIn(l) is not null);
            return line is null ? await Problem(c, number > 0 ? $"There is no message {number}" : "There is no link here")
                : await Answer(c, await c.App.LinkPreviews.AskAsync(ChatApp.HomeOf(c.Conversation, line), line));
        }),
        new("picture", "[NUMBER]", "Shows the picture of the last link in a window, or of the link in the message that many back", async c =>
        {
            var number = 0;
            if (c.Rest.Length > 0 && !(int.TryParse(c.Rest, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out number) && number > 0))
            {
                return await Usage(c, "picture");
            }

            var line = number > 0 ? RecentMessages.At(c.Conversation, number)
                : c.Conversation.Lines.LastOrDefault(l => l is { IsDeleted: false } && (l.Preview is { Image.IsEmpty: false } || LinkPreviews.LinkIn(l) is not null));
            return line is null ? await Problem(c, number > 0 ? $"There is no message {number}" : "There is no link here")
                : await c.App.ShowPictureAsync(ChatApp.HomeOf(c.Conversation, line), line) is not { } problem || await Problem(c, problem);
        }),
        new("reply", "[-NUMBER] MESSAGE", "Replies to the last message that mentions you, or the last one. With a number, such as -3, to the one that many back", c =>
        {
            var (number, text) = Numbered(c.Rest);
            return text.Length == 0 ? Usage(c, "reply")
                : (number is { } back ? RecentMessages.At(c.Conversation, back) : Latest(c)) is { IsChat: true, IsDeleted: false } line && ChatApp.ReplyPlace(c.Conversation, line) is { } where
                    ? Say(where, text, line) : Problem(c, number is null ? "There is nothing here to reply to" : $"Message {number} can't be replied to");
        }),
        new("react", "[-NUMBER] EMOJI", "Reacts to the last message, or to the one that many back", c =>
        {
            var (number, text) = Numbered(c.Rest);
            return text.Length == 0 ? Usage(c, "react")
                : (number is { } back ? RecentMessages.At(c.Conversation, back) : c.Conversation.Lines.LastOrDefault(l => l is { IsChat: true, IsOwn: false, MessageId: not null }))
                    is { IsChat: true, IsDeleted: false } line ? c.Network.ReactAsync(c.Conversation, line, CommandCall.Split(text).First)
                    : Problem(c, number is null ? "There is nothing here to react to" : $"Message {number} can't be reacted to");
        }),
        new("copy", "[NUMBER]", "Copies the last message, or the one that many back", c =>
            c.Rest.Length > 0 && !(int.TryParse(c.Rest, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var back) && back > 0) ? Usage(c, "copy")
                : RecentMessages.At(c.Conversation, c.Rest.Length == 0 ? 1 : int.Parse(c.Rest, System.Globalization.CultureInfo.InvariantCulture)) is { } line
                    ? Ask(c.With(c.App.Wording.Copied(line)), WindowRequest.Copy) : Problem(c, "No message")),
        new("view", "[NUMBER]", "Opens the last message, or the one that many back, in a window where you can read it by letter, word and line", c =>
        {
            var back = 1;
            return c.Rest.Length > 0 && !(int.TryParse(c.Rest, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out back) && back > 0) ? Usage(c, "view")
                : RecentMessages.At(c.Conversation, back) is null ? Problem(c, "No message")
                : Ask(c.With(back.ToString(System.Globalization.CultureInfo.InvariantCulture)), WindowRequest.View);
        }),
        new("unfold", "", "Shows each of the newest joins, parts and quits here that are in one line, or all of the newest long message", c =>
        {
            switch (c.Conversation.Lines.LastOrDefault(l => !l.Group.IsEmpty || l.IsFolded))
            {
                case { IsFolded: true } folded:
                    folded.Unfold();
                    return Answer(c, folded.Listed);
                case { } group:
                    return Answer(c, $"{c.Conversation.ShowEach(group)} lines");
                default:
                    return Problem(c, "Nothing here is in a group or folded");
            }
        }),
        new("cancel", "", "Cancels queued messages", c => c.Network.CancelSendingAsync()),

        new("topic", "[CHANNEL] [TOPIC]", "Shows or changes the topic. A - alone removes it", Topic),
        new("names", "[-ops] [-halfops] [-voices] [-normal] [-count] [CHANNEL]",
            "Lists the nicks in a channel, or only some, and how many there are. With -count, only how many", Names),
        new("cycle", "[CHANNEL] [REASON]", "Parts a channel and joins it again", Cycle, "rejoin"),
        new("detach", "[CHANNEL]", "Detaches from a channel: your bouncer stays in it, and joining again shows what you missed", c =>
            c.TakeChannel().Channel is { } channel ? c.Network.SendAsync(irc => irc.DetachAsync(channel)) : Usage(c, "detach")),
        new("knock", "CHANNEL [MESSAGE]", "Asks for an invite to a channel", c =>
        {
            var (channel, text) = CommandCall.Split(c.Rest);
            return channel.Length == 0 ? Usage(c, "knock")
                : text.Length == 0 ? c.Network.SendAsync("KNOCK", channel) : c.Network.SendAsync("KNOCK", channel, ChatNetwork.OneLine(text));
        }),
        new("invite", "NICK [CHANNEL]", "Invites someone to a channel", c => CommandCall.Words(c.Rest) switch
        {
            [var nick, var channel, ..] => c.Network.SendAsync("INVITE", nick, channel),
            [var nick] when c.Conversation.Kind == ConversationKind.Channel => c.Network.SendAsync("INVITE", nick, c.Conversation.Name),
            [] => Invitations(c),
            _ => Usage(c, "invite"),
        }),
        new("kick", "[CHANNEL] NICK [REASON]", "Kicks someone from the channel", Kick),
        new("bans", "[CHANNEL] [NICK or TEXT]", "Lists the bans of a channel, or only those that fit someone or have a text in them",
            c => c.TakeChannel().Text.Length > 0 ? FindBans(c) : ListOf(c, 'b', "bans"), "banlist"),
        new("quiets", "[CHANNEL]", "Lists the mutes of a channel (+q)", c => ListOf(c, 'q', "quiets"), "quietlist"),
        new("exceptions", "[CHANNEL]", "Lists the ban exceptions of a channel (+e)", c => ListOf(c, 'e', "exceptions"), "exceptlist"),
        new("op", "[CHANNEL] NICK…", "Gives op (+o)", c => Status(c, 'o', true)),
        new("deop", "[CHANNEL] NICK…", "Removes op (-o)", c => Status(c, 'o', false), "dop"),
        new("halfop", "[CHANNEL] NICK…", "Gives halfop (+h)", c => Status(c, 'h', true)),
        new("dehalfop", "[CHANNEL] NICK…", "Removes halfop (-h)", c => Status(c, 'h', false)),
        new("voice", "[CHANNEL] NICK…", "Gives voice (+v)", c => Status(c, 'v', true)),
        new("devoice", "[CHANNEL] NICK…", "Removes voice (-v)", c => Status(c, 'v', false)),
        new("mode", "[NAME] [MODES]", "Shows or changes channel or user modes", Mode),
        new("list", "[TEXT]", "Lists the network's channels, or those with a text in their name or topic", c => Ask(c, WindowRequest.ChannelList)),

        new("whois", "[SERVER OR NICK] NICK", "Looks up a user", c => (c.Rest.Length > 0 ? CommandCall.Words(c.Rest)
            : c.Conversation.IsPrivate ? [c.Conversation.Nick] : null) is { } nicks
                ? c.Network.SendAsync("WHOIS", [.. nicks.Take(2)]) : Usage(c, "whois")),
        new("whowas", "NICK", "Looks up a user who left", c => c.Rest.Length > 0
            ? c.Network.SendAsync("WHOWAS", CommandCall.Split(c.Rest).First) : Usage(c, "whowas")),
        new("ctcp", "NICK COMMAND [TEXT]", "Sends a CTCP request, such as VERSION or TIME", c =>
        {
            var (nick, rest) = CommandCall.Split(c.Rest);
            var (command, text) = CommandCall.Split(rest);
            return command.Length == 0 ? Usage(c, "ctcp")
                : c.Network.SendAsync("PRIVMSG", nick, $"\u0001{(command.ToUpperInvariant() + " " + ChatNetwork.OneLine(text)).TrimEnd()}\u0001");
        }),
        new("ping", "[NICK]", "Sends a CTCP PING and shows the reply time", c => Ctcp(c, "ping")),
        new("version", "[NICK]", "Sends a CTCP VERSION request", c => Ctcp(c, "version")),
        new("time", "[NICK]", "Sends a CTCP TIME request. Without a nick, asks the server", c =>
            c.Rest.Length == 0 && !c.Conversation.IsPrivate ? c.Network.SendAsync("TIME") : Ctcp(c, "time")),
        new("who", "[MASK]", "Lists users, those here or by a mask", c => c.Rest.Length > 0
            ? c.Network.SendAsync("WHO", CommandCall.Words(c.Rest))
            : c.Conversation.IsTalk ? c.Network.SendAsync("WHO", c.Conversation.IsPrivate ? c.Conversation.Nick : c.Conversation.Name) : Usage(c, "who")),
        new("slap", "NICK", "Slaps someone around a bit with a large trout", c => !c.Conversation.IsTalk || c.Rest.Length == 0
            ? Usage(c, "slap") : c.Network.SayAsync(c.Conversation, $"slaps {c.Rest} around a bit with a large trout", MessageKind.Action)),
        new("bridge", "[NICK]", "Marks a nick as a relay bot, so its messages show who sent them, or lists relay bots", c => Bridge(c, true)),
        new("unbridge", "NICK", "Unmarks a relay bot", c => Bridge(c, false)),
        new("requests", "[accept, refuse or ignore] [NICK]", "Shows who wrote to you without being known, and takes or refuses their messages", Requests, "request"),
        new("friend", "[NICKS]", "Adds friends and tells you when they go online or offline, or lists friends", c => Friend(c, true), "notify"),
        new("unfriend", "NICKS", "Removes friends", c => Friend(c, false)),

        new("nick", "NICK", "Changes your nick", c => c.Rest.Length == 0 ? Usage(c, "nick")
            : c.Network.SendAsync(irc => irc.ChangeNickAsync(CommandCall.Split(c.Rest).First))),
        new("away", "[-time 30m] [REASON]", "Sets you away, for as long as you like or for a time. Without anything, sets you back when you are away", c =>
            ReadAway(c) is not { } away ? NoTime(c) : c.Rest.Length == 0 && c.Network.IsAway ? c.Network.ComeBackAsync() : c.Network.GoAwayAsync(away.Reason, away.Time)),
        new("awaylist", "[CHANNEL]", "Lists who is away in a channel, for how long and why", c =>
        {
            if ((c.Rest.Length == 0 ? c.Conversation : c.Network.Find(c.Rest)) is not { Kind: ConversationKind.Channel, IsIn: true } where)
            {
                return Usage(c, "awaylist");
            }

            var count = c.Network.ListAway(where, t => Show(c, t));
            return Answer(c, count == 0 ? $"Nobody is known to be away in {where.Title}" : $"{count} away in {where.Title}");
        }),
        new("back", "", "Sets you back from away", c => c.Network.ComeBackAsync()),
        new("awaytell", "[on, off or list]", "Tells this channel when you go away with /away and when you are back, or stops that. With list, says which channels are told", TellAway),

        new("connect", "[NETWORK or ADDRESS] [PORT] [PASSWORD]", "Connects to this network, another of yours, or any server by its address", async c =>
        {
            if (c.Rest.Length > 0)
            {
                return await (IsNetwork(c.App, c.Rest) || !c.Rest.Contains('.', StringComparison.Ordinal) ? Network(c.With("connect " + c.Rest)) : Server(c));
            }

            await c.Network.ConnectAsync();
            return true;
        }),
        new("disconnect", "[REASON]", "Disconnects from this network", async c =>
        {
            await c.Network.DisconnectAsync(c.Rest.Length > 0 ? c.Rest : null);
            return true;
        }, "quit"),
        new("reconnect", "", "Disconnects and connects again", async c =>
        {
            await c.Network.DisconnectAsync();
            await c.Network.ConnectAsync();
            return true;
        }),
        new("lag", "[all]", "Measures the lag to the server, or to every connected network", LagAsync, "lagcheck"),
        new("setname", "NAME", "Changes your real name, on servers that allow it", c => c.Rest.Length == 0
            ? Usage(c, "setname") : c.Network.SendAsync("SETNAME", ChatNetwork.OneLine(c.Rest))),
        new("lusers", "", "Asks how many users are on the network", c => c.Network.SendAsync("LUSERS")),
        new("motd", "", "Asks for the server's message of the day", c => c.Network.AskMotdAsync(CommandCall.Split(c.Rest).First)),
        new("cap", "[info, on NAME, off NAME or request NAMES]", "Lists what the server offers besides plain IRC (IRCv3 capabilities) and what is in use, or turns one on or off", Capability),
        new("again", "[NUMBER]", "Speaks again what was spoken last, or that many back", c =>
            c.Rest.Length == 0 ? Said(c, 1) : int.TryParse(c.Rest, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var back) && back > 0 ? Said(c, back) : Usage(c, "again")),
        new("alias", "[NAME] [TEXT], -NAME, or defaults", "Makes a command of your own, changes it, or removes it with a - before the name. "
            + "defaults brings back those that came with AppleCat. $0 is the first word after it, $1- the second and all after, $* all, "
            + "$C the channel, $N your nick and more in /variables; a ; goes between commands. Alone, it lists them", Alias),
        new("unalias", "NAME", "Removes an alias", c =>
        {
            var name = c.Rest.TrimStart('/');
            return c.App.Settings.Aliases.Keys.FirstOrDefault(k => k.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } known
                && c.App.Settings.Aliases.Remove(known) ? Saved(c, $"/{known} is gone") : Problem(c, $"You have no command {name}");
        }),
        new("raw", "LINE", "Sends a raw IRC line", Raw, "quote"),

        new("debugreport", "", "Shows a report about AppleCat to send to whoever looks into a fault. It has no messages, names or passwords", c => Ask(c, WindowRequest.DebugReport)),
        new("search", "[WORDS]", "Searches the history on this computer", c => Ask(c, WindowRequest.Search)),
        new("history", "", "Loads older messages", async c =>
        {
            var count = await LoadOlderAsync(c.App, c.Conversation);
            return count >= 0;
        }),
        new("clear", "[all]", "Clears what is on screen here, or in every conversation. The history stays", c =>
        {
            var all = c.Rest.Equals("all", StringComparison.OrdinalIgnoreCase);
            foreach (var one in all ? [.. c.App.Conversations] : new[] { c.Conversation })
            {
                one.Clear();
            }

            c.App.Announcer.Speak(all ? "All cleared" : "Cleared");
            return Yes;
        }),
        new("ftts", "[on, off, here or background]", "Turns all speech on or off. With here, only for this conversation, and with background, only while AppleCat is in the background", c =>
        {
            var p = c.App.Preferences;
            var word = c.Rest.ToUpperInvariant();
            if (word == "HERE")
            {
                c.Conversation.Speaks = !c.Conversation.Speaks;
                return Answer(c, c.Conversation.SpeechText);
            }

            if (word is not ("" or "ON" or "OFF" or "BACKGROUND"))
            {
                return Usage(c, "ftts");
            }

            if (word == "BACKGROUND")
            {
                p.SpeaksInBackground = !p.SpeaksInBackground;
            }
            else
            {
                p.Speaks = word == "ON" || (word.Length == 0 && !p.Speaks);
            }

            c.App.ApplyPreferences();
            return Answer(c, word == "BACKGROUND" ? $"Speech in the background {(p.SpeaksInBackground ? "on" : "off")}" : $"Speech {(p.Speaks ? "on" : "off")}");
        }, "tts"),
        new("speech", "[CHANNEL] [on or off]", "Turns speech on or off for this conversation or another. Mentions are still spoken", c =>
        {
            var (first, rest) = CommandCall.Split(c.Rest);
            var where = c.Network.Find(first);
            var word = (where is null ? c.Rest : rest).ToUpperInvariant();
            where ??= c.Conversation;
            if (word is not ("" or "ON" or "OFF"))
            {
                return Usage(c, "speech");
            }

            if (c.Rest.Length == 0 || word.Length > 0)
            {
                where.Speaks = word.Length == 0 ? !where.Speaks : word == "ON";
            }

            return Answer(c, where.SpeechText);
        }),
        new("login", "[ACCOUNT PASSWORD]", "Logs in to your account now, without connecting again. Alone, it uses the login that is set for the network", c =>
        {
            var (account, password) = CommandCall.Split(c.Rest);
            return account.Length == 0 ? c.Network.LogInAsync()
                : password.Length == 0 ? Usage(c, "login") : c.Network.LogInAsync(account, password);
        }),
        new("profile", "[DETAIL TEXT, -clear DETAIL, or NICK]", "Changes what others can read about you, such as your pronouns, or shows what someone says about themselves", Profile),
        new("spam", "[on, off or clear]", "Turns spam protection on or off, or lists what it caught last", c =>
        {
            var word = c.Rest.ToUpperInvariant();
            if (word is "ON" or "OFF")
            {
                c.App.Preferences.GuardsSpam = word == "ON";
                c.App.ApplyPreferences();
                return Answer(c, $"Spam protection {word.ToLowerInvariant()}");
            }

            if (word == "CLEAR")
            {
                c.Network.Spam.Forget();
                return Answer(c, "Forgotten");
            }

            return word.Length > 0 ? Usage(c, "spam")
                : Answer(c, $"Spam protection {(c.App.Preferences.GuardsSpam ? "on" : "off")}. " + (c.Network.Spam.Caught is { Count: > 0 } caught
                    ? string.Join(". ", caught.TakeLast(20).Select(m => $"{m.Time.ToLocalTime().ToString("t", CultureInfo.CurrentCulture)} {m.Nick}{(m.Conversation == m.Nick ? "" : " on " + m.Conversation)}: {Wording.Shorten(m.Text, 100)}, {char.ToLowerInvariant(m.Reason[0])}{m.Reason[1..]}"))
                    : "Nothing caught"));
        }),
        new("typing", "[on or off]", "Turns telling others that you are typing on or off", c => Turn(c, "Typing notifications", p => p.SendsTyping, (p, v) => p.SendsTyping = v)),
        new("bitlbee", "COMMAND", "Sends a command to BitlBee, which connects other chats to IRC", c => c.Rest.Length == 0 ? Usage(c, "bitlbee")
            : c.Network.SayToAsync("root", c.Rest, MessageKind.Message, null)),
        new("bot", "[on or off]", "Marks you as a bot on this network, or no longer", MarkAsBot),
        Service("ns", "NickServ"),
        Service("cs", "ChanServ"),
        Service("ms", "MemoServ"),
        Service("hs", "HostServ"),
        Service("bs", "BotServ"),
        Service("as", "AuthServ"),
        Service("x3", "X3"),
        new("bouncer", "[use, add host=ADDRESS name=NAME… import=yes, change NAME WHAT=VALUE…, remove, on, off, import or logout NAME, login NAME ACCOUNT PASSWORD, trust NAME FINGERPRINT or none, commands NAME COMMAND; COMMAND, "
            + "away NAME on or off, channel [CHANNEL] relay=, reattach=, detach= or after=, certificate [add, list or remove FINGERPRINT], users, user add NAME PASSWORD [admin], "
            + "user remove, on or off NAME, notice TEXT, or status]",
            "Lists or changes the networks of soju or ZNC. Put quotes around a value with spaces", Bouncer),
        new("soundprofile", "[NAME, save NAME or remove NAME]", "Lists the sound profiles, chooses which sounds are on, or saves the ones that are as your own profile", SoundProfileOf),
        new("soundtheme", "[NAME, default, add FILE or FOLDER, remove NAME, new FOLDER, check [FOLDER], pack FOLDER [FILE], or play [NAME]]", "Lists your sound themes, chooses one or adds one, and helps to make one", SoundThemeOf),
        new("colortheme", "[NAME, default, save NAME, add FILE, export NAME [FILE] or remove NAME]", "Lists the color themes, chooses one, or keeps your colors as one", ColorThemeOf),
        new("colors", "[all]", "Shows the colors for messages with their numbers", ColorsOf),
        new("certificate", "[make, add, or trust [FINGERPRINT or none]]", "Shows your certificate for this network, makes one, has your account take it as a login, or trusts the server's", Certificate, "cert"),
        new("bouncerserv", "COMMAND", "Sends a command to soju", c => c.Rest.Length == 0 ? Usage(c, "bouncerserv")
            : c.Network.SayToAsync("BouncerServ", c.Rest, MessageKind.Message, null), "soju"),
        new("znc", "COMMAND", "Sends a command to ZNC", c => c.Rest.Length == 0 ? Usage(c, "znc")
            : c.Network.SayToAsync("*status", c.Rest, MessageKind.Message, null)),
        .. PeopleCommands(),
        .. ShortCommands(),
        .. ScrollbackCommands(),
        .. ProgramCommands(),
        .. DebugCommands(),
        .. AlertCommands(),
    ];

    private static readonly ImmutableDictionary<string, Command> ByName = All
        .SelectMany(c => c.Aliases.Prepend(c.Name).Select(n => (Name: n, Command: c)))
        .ToImmutableDictionary(c => c.Name, c => c.Command, StringComparer.OrdinalIgnoreCase);

    /// <summary>A command by its name or another name for it. What the interface can do comes last, and of that first what scripts and plugins put there, which can be told what it is for.</summary>
    public static Command? Find(ChatApp app, string name) => app.Extensions.FindCommand(name) ?? (ByName.GetValueOrDefault(name) is { } own && Needs.WhyNot(app, own.Name) is null ? own : null)
        ?? (app.Extensions.Actions.Concat(ActionsOf(app)).FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } action
            ? new Command(action.Name, action.RunOn is null ? "" : action.Place switch { ActionPlace.Message => "[NUMBER]", ActionPlace.Nick => "[NICK]", _ => "" }, action.About, c => Act(c, action)) : null);

    /// <summary>
    /// Does what is in a menu. What is in that of messages or nicks can be told which one: the last message
    /// or any by its number, as with /view, or a nick. That is how a terminal has it, without menus.
    /// </summary>
    private static Task<bool> Act(CommandCall c, ClientAction action)
    {
        if (action.RunOn is not { } runOn || action.Place is not (ActionPlace.Message or ActionPlace.Nick))
        {
            return action.Run() ? Yes : Problem(c, "Not available now");
        }

        // Their menus have nothing of scripts there either.
        if (c.Network.IsHiddenFromScripts(c.Conversation.Name))
        {
            return Problem(c, "Scripts can't see this conversation");
        }

        ActionTarget on;
        if (action.Place == ActionPlace.Nick)
        {
            // In a private chat it is about the other one, unless it says who.
            var nick = CommandCall.Split(c.Rest).First is { Length: > 0 } named ? named : c.Conversation.IsPrivate ? c.Conversation.Name : "";
            if (nick.Length == 0)
            {
                return Problem(c, $"Usage: /{action.Name} NICK");
            }

            on = new(c.Conversation, nick);
        }
        else
        {
            var number = 1;
            if (c.Rest.Length > 0 && (!int.TryParse(c.Rest, NumberStyles.None, CultureInfo.InvariantCulture, out number) || number < 1))
            {
                return Problem(c, $"Usage: /{action.Name} [NUMBER], such as 3 for the third last message");
            }

            // Without a number it is the last one that someone wrote, and not what AppleCat said since.
            if ((c.Rest.Length > 0 ? RecentMessages.At(c.Conversation, number) : c.Conversation.Lines.LastOrDefault(l => l is { IsChat: true, IsDeleted: false })) is not { } message)
            {
                return Problem(c, c.Rest.Length > 0 ? $"There is no message {number} here" : "There is no message here");
            }

            on = new(c.Conversation, message.Sender, message);
        }

        return action.IsFor?.Invoke(on) != false && runOn(on) ? Yes : Problem(c, "Not available for this one");
    }

    private static Task<bool> Names(CommandCall c)
    {
        var (groups, onlyCounts, others) = (NickGroups.None, false, new List<string>());
        foreach (var word in CommandCall.Words(c.Rest))
        {
            switch (word.ToLowerInvariant())
            {
                case "-ops":
                    groups |= NickGroups.Ops;
                    break;
                case "-halfops":
                    groups |= NickGroups.Halfops;
                    break;
                case "-voices":
                    groups |= NickGroups.Voices;
                    break;
                case "-normal":
                    groups |= NickGroups.Normal;
                    break;
                case "-count":
                    onlyCounts = true;
                    break;
                default:
                    others.Add(word);
                    break;
            }
        }

        var (channel, rest) = c.With(string.Join(' ', others)).TakeChannel();
        return channel is null || rest.Length > 0 ? Usage(c, "names")
            : c.Network.ListPeopleAsync(channel, groups == NickGroups.None ? NickGroups.All : groups, onlyCounts);
    }

    /// <summary>The commands that come with AppleCat, without those that make no sense in this program.</summary>
    public static IEnumerable<Command> Offered(ChatApp app) => All.Where(c => Needs.WhyNot(app, c.Name) is null);

    /// <summary>Everything that can be typed after a slash now, with the user's own commands.</summary>
    public static IEnumerable<string> Names(ChatApp app) => Offered(app).Select(c => c.Name).Concat(app.Settings.Aliases.Keys)
        .Concat(app.Extensions.Commands.Select(c => c.Command.Name))
        .Concat(ActionsOf(app).Select(a => a.Name)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Every command that a shortcut can run, by its name, with what it does and the script or plugin
    /// that it is from. One that needs more ends with a space, for that to be typed. What the interface
    /// has in its menus isn't among them.
    /// </summary>
    public static IReadOnlyList<(string Command, string About, string From)> ForKeys(ChatApp app)
    {
        ArgumentNullException.ThrowIfNull(app);
        var known = ActionsOf(app).Select(a => a.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. Offered(app).Select(c => (Command: c, From: ""))
            .Concat(app.Extensions.Loaded.SelectMany(e => e.Commands.Select(c => (c.Command, From: e.Name))))
            .Where(c => !known.Contains(c.Command.Name))
            .OrderBy(c => c.Command.Name, StringComparer.OrdinalIgnoreCase)
            .Select(c => ($"/{c.Command.Name}{(c.Command.Usage.Length == 0 || c.Command.Usage[0] == '[' ? "" : " ")}", c.Command.About, c.From))];
    }

    /// <summary>What the interface can do, which has those of scripts in it. Without one, only theirs.</summary>
    private static IEnumerable<ClientAction> ActionsOf(ChatApp app) => app.Client?.Actions ?? app.Extensions.Actions;

    private static readonly SearchValues<char> MaskSigns = SearchValues.Create("!@*?$~:");

    private static Task<bool> Yes => Task.FromResult(true);

    /// <summary>
    /// Does what was typed in the message box, and returns false when it couldn't be, so that the
    /// text can stay there.
    /// </summary>
    public static Task<bool> TypedAsync(ChatApp app, Conversation conversation, string text, ChatLine? replyTo = null) =>
        text.Trim().Length == 0 ? Task.FromResult(false) : app.AsUserAsync(() => ReadAsync(app, conversation, text, replyTo));

    private static Task<bool> ReadAsync(ChatApp app, Conversation conversation, string text, ChatLine? replyTo) =>
        (Asks(conversation, text) || HasSecret(app, conversation, text) || IsHiddenFromScripts(conversation, text) ? text : app.Extensions.OnTyped(conversation, text)) is not { } changed ? Yes
        : app.Preferences.ChecksCapsLock && conversation.IsTalk && IsShouted(text) ? ShoutAsync(app, conversation, changed, replyTo)
        : RunAsync(app, conversation, changed, replyTo, []);

    private static async Task<bool> ShoutAsync(ChatApp app, Conversation conversation, string text, ChatLine? replyTo)
    {
        var isDone = await RunAsync(app, conversation, text, replyTo, []);
        if (isDone)
        {
            app.Announcer.Answer("Sent in capitals. Is Caps Lock on?");
        }

        return isDone;
    }

    /// <summary>A message with five letters or more, all of them capitals. Not a command.</summary>
    internal static bool IsShouted(string text) =>
        (!text.TrimStart().StartsWith('/') || text.TrimStart().StartsWith("//", StringComparison.Ordinal))
        && text.Count(char.IsLetter) >= 5 && text.Any(char.IsUpper) && !text.Any(char.IsLower);

    /// <summary>Remembers that the user asked for something, so that the answer comes to where they are. Always false.</summary>
    private static bool Asks(Conversation conversation, string text)
    {
        if (text.TrimStart().StartsWith('/'))
        {
            conversation.Network.WasAsked();
        }

        return false;
    }

    /// <summary>Does something as if it was typed, for a script, a timer or the like.</summary>
    public static Task<bool> DoAsync(ChatApp app, Conversation conversation, string text) =>
        RunAsync(app, conversation, text, null, []);

    /// <summary>
    /// Whether what was typed has a password in it: a login, a server or bouncer command, or a
    /// channel's key. Scripts don't see it then, and it isn't remembered for the Up key.
    /// </summary>
    public static bool HasSecret(ChatApp app, Conversation conversation, string text) => HasSecret(app, conversation, text.Trim(), 0);

    /// <summary>
    /// Fills in the variables of a command that was written down before, such as one for keys. One
    /// with a password stays as it is, which can have a $ in it.
    /// </summary>
    internal static string FillTyped(string text, Conversation where) => HasSecret(text) ? text : Variables.Fill(text, where.Network, where);

    /// <summary>Does what keys were set to do.</summary>
    public static async Task<bool> KeyedAsync(ChatApp app, Conversation where, string command)
    {
        // Several go one after the other. A ; that no command follows belongs to the text.
        var isDone = true;
        foreach (var one in NextCommand().Split(command))
        {
            isDone &= await TypedAsync(app, where, FillTyped(one, where));
        }

        return isDone;
    }

    [GeneratedRegex(@"\s*;\s*(?=/)")]
    private static partial Regex NextCommand();

    /// <summary>A command without the ^ in front that hides what comes of it.</summary>
    internal static string Bare(string text) =>
        text.StartsWith("/^", StringComparison.Ordinal) ? "/" + text[2..].TrimStart('/') : text.StartsWith('^') ? text[1..] : text;

    /// <summary>The same for a command of the user's own.</summary>
    public static bool HasSecret(string body) =>
        SplitCommands(body).Select(Bare).Any(p => IsKeyCommand(p) || (Inner(p) is { } inner && HasSecret(inner)) || LineRedactor.HasSecret(ChatNetwork.ConnectLine(Places().Replace(p, ""))));

    /// <summary>It is said in an encrypted conversation, or to one, as with /msg.</summary>
    private static bool IsHiddenFromScripts(Conversation conversation, string text) =>
        conversation.Network.IsHiddenFromScripts(conversation.Name)
        || (text.StartsWith('/') && conversation.Network.IsHiddenFromScripts(CommandCall.Split(CommandCall.Split(text).After).First));

    private static bool HasSecret(ChatApp app, Conversation conversation, string text, int depth)
    {
        text = text.StartsWith("/^", StringComparison.Ordinal) ? Bare(text) : text;
        if (text.Length == 0 || text[0] != '/' || text.StartsWith("//", StringComparison.Ordinal))
        {
            return conversation.IsTalk && LineRedactor.RedactMessage(conversation.Name, text) != text;
        }

        var (name, rest) = CommandCall.Split(text[1..]);
        if (depth < 5 && app.Settings.Aliases.FirstOrDefault(a => a.Key.Equals(name, StringComparison.OrdinalIgnoreCase)) is { Key: not null } alias)
        {
            return SplitCommands(alias.Value ?? "").Any(p => HasSecret(app, conversation, "/" + Fill(p, rest, conversation).Trim().TrimStart('/'), depth + 1));
        }

        return IsKeyCommand(text) || IsSecretSetting(app, name, rest) || LineRedactor.HasSecret(ChatNetwork.ConnectLine(text))
            || (Inner(text) is { } inner && (HasSecret(inner) || (depth < 5 && HasSecret(app, conversation, "/" + inner.TrimStart('/'), depth + 1))));
    }

    /// <summary>A password or key of an extension, with as much of its name as /set needs.</summary>
    private static bool IsSecretSetting(ChatApp app, string command, string rest)
    {
        if (!command.Equals("set", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var (setting, value) = CommandCall.Split(rest);
        return value.Length > 0 && Options.Find(Options.All(app), setting).Any(o => o.IsSecret);
    }

    /// <summary>What is run by a command that runs others, or null.</summary>
    private static string? Inner(string text)
    {
        var (name, rest) = CommandCall.Split(text.Trim().TrimStart('/'));
        var skipped = name.ToUpperInvariant() switch
        {
            "ALLCHAN" or "ALLSERV" => 0,
            "ALIAS" or "BIND" or "FOREACH" => 1,
            "NETWORK" when CommandCall.Split(rest) is { After: var set } && CommandCall.Split(set).First.Equals("commands", StringComparison.OrdinalIgnoreCase) => 2,
            "TIMER" => 3,
            _ => -1,
        };
        for (var i = 0; i < skipped; i++)
        {
            rest = CommandCall.Split(rest).After;
        }

        return skipped >= 0 && rest.Length > 0 ? rest : null;
    }

    /// <summary>What looks like a secret of an extension, also of one that isn't loaded.</summary>
    [GeneratedRegex(@"^\S+\.\S*(?:key|password|secret|token)\S*\s+\S", RegexOptions.IgnoreCase)]
    private static partial Regex ExtensionSecret();

    /// <summary>A message to someone that asks for a status or an invitation with a password, as the bots of channels want it.</summary>
    private static bool IsForBot(string text) => IrcMessage.TryParse(ChatNetwork.ConnectLine(Places().Replace(text, "x")), out var message)
        && message is { Command: "PRIVMSG" or "NOTICE", Parameters: [[not ('#' or '&'), ..] to, var said, ..] } && !LineRedactor.IsService(to) && BotSecret().IsMatch(said);

    // op PASSWORD, op PASSWORD #channel, op #channel PASSWORD, invite #channel PASSWORD and the like. Only a channel after it is no password.
    [GeneratedRegex(@"^\s*(?:op|halfop|voice|invite|ident|key|unban|go|up|access)\s+(?:[#&]\S+\s+)?[^#&\s]\S*(?:\s+[#&]\S+)?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex BotSecret();

    private static bool IsKeyCommand(string text) => CommandCall.Split(text.Trim().TrimStart('/')) is { After.Length: > 0 } call
        && (call.First.ToUpperInvariant() is "SETKEY" or "KEY"
            || IsForBot(text)
            || (call.First.Equals("set", StringComparison.OrdinalIgnoreCase) && ExtensionSecret().IsMatch(call.After))
            || (!ByName.ContainsKey(call.First) && CommandCall.Split(call.After) is { After.Length: > 0 } key && key.First.Equals("signin", StringComparison.OrdinalIgnoreCase))
            || (call.First.ToUpperInvariant() is "SERVER" or "NETWORK" or "CHANNEL" && HasNetworkSecret(call.First.ToLowerInvariant(), call.After))
            || (call.First.Equals("bouncer", StringComparison.OrdinalIgnoreCase) && CommandCall.Split(call.After).First.ToUpperInvariant() is "LOGIN" or "USER" or "COMMANDS")
            || (call.First.Equals("bouncer", StringComparison.OrdinalIgnoreCase) && Values(call.After).Values.ContainsKey("pass"))
            || (call.First.Equals("bitlbee", StringComparison.OrdinalIgnoreCase) && CommandCall.Split(call.After).First.ToUpperInvariant() is "IDENTIFY" or "REGISTER" or "ACCOUNT")
            || (call.First.Equals("otr", StringComparison.OrdinalIgnoreCase) && call.After.StartsWith("auth", StringComparison.OrdinalIgnoreCase)));

    private static Task<bool> RunAsync(ChatApp app, Conversation conversation, string text, ChatLine? replyTo, ImmutableHashSet<string> within)
    {
        text = text.TrimEnd();
        if (text.Trim().Length == 0)
        {
            return Task.FromResult(false);
        }

        if (text.StartsWith("/^", StringComparison.Ordinal))
        {
            // Nothing of it is shown, unless there is no such command.
            text = Bare(text);
            return Find(app, CommandCall.Split(text[1..]).First) is null && !app.Settings.Aliases.Keys.Any(a => a.Equals(CommandCall.Split(text[1..]).First, StringComparison.OrdinalIgnoreCase))
                ? RunAsync(app, conversation, text, replyTo, within) : app.HushAsync(() => RunAsync(app, conversation, text, replyTo, within));
        }

        if (text[0] != '/' && text.TrimStart() is ['/', ..] command0 && HasSecret(app, conversation, command0))
        {
            // With a space before it, a command is text to say. A password isn't.
            text = command0;
        }

        if (text[0] != '/' || text.StartsWith("//", StringComparison.Ordinal))
        {
            return Say(conversation, text[0] == '/' ? text[1..] : text, replyTo);
        }

        var (name, rest) = CommandCall.Split(text[1..]);

        // One that the user made goes first. Inside itself, the name means AppleCat's own command.
        if (!within.Contains(name.ToUpperInvariant())
            && app.Settings.Aliases.FirstOrDefault(a => a.Key.Equals(name, StringComparison.OrdinalIgnoreCase)) is { Key: not null } alias

            // A script's command goes before a short name that only came with AppleCat.
            && !(DefaultAliases.Has(alias.Key, alias.Value) && app.Extensions.Commands.Any(c => c.Command.Name.Equals(name, StringComparison.OrdinalIgnoreCase))))
        {
            return RunAliasAsync(app, conversation, alias.Value ?? "", rest, within.Add(name.ToUpperInvariant()));
        }

        // A script's command by the name of one of AppleCat's would get to see passwords.
        var isHidden = HasSecret(app, conversation, text) || IsHiddenFromScripts(conversation, text);
        if (((isHidden ? ByName.GetValueOrDefault(name) : null) ?? Find(app, name)) is not { } command)
        {
            app.Reply(conversation, NotHere(app, name) ?? $"There is no command {Wording.Shorten(name, 30)}. To send it as a message, start with //");
            return Task.FromResult(false);
        }

        return app.DoAsync(new CommandCall(app, conversation, rest), command.Run);
    }

    /// <summary>What to say about one of AppleCat's commands that this program doesn't have.</summary>
    private static string? NotHere(ChatApp app, string name) => ByName.GetValueOrDefault(name) is { } command && Needs.WhyNot(app, command.Name) is { } why ? "/" + why : null;

    private static async Task<bool> RunAliasAsync(ChatApp app, Conversation conversation, string body, string rest, ImmutableHashSet<string> within)
    {
        // What was typed after the name is put in last, so that a ; in it is only text.
        foreach (var part in SplitCommands(body))
        {
            var command = "/" + Fill(part, rest, conversation).Trim().TrimStart('/');
            if (!await RunAsync(app, conversation, command, null, within))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The commands of an alias. Two ; together are one that is text.</summary>
    internal static IEnumerable<string> SplitCommands(string body) => body.Replace(";;", "\0", StringComparison.Ordinal)
        .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(p => p.Replace('\0', ';'));

    /// <summary>Puts what was typed into an alias. Without a place for it, it goes at the end.</summary>
    private static string Fill(string part, string rest, Conversation conversation)
    {
        rest = rest.Trim();
        if (!part.Contains('$', StringComparison.Ordinal))
        {
            return rest.Length > 0 ? $"{part} {rest}" : part;
        }

        var words = CommandCall.Words(rest);
        return Filled().Replace(part, m => m.Value switch
        {
            "$$" => "$",
            "$*" or "$0-" => rest,
            var name when char.IsAsciiLetter(name[1]) || name[1] == '{' => Variables.ValueOf(Variables.NameIn(name), conversation.Network, conversation) ?? name,
            var place when place[^1] == '-' => string.Join(' ', words.Skip(int.Parse(place.AsSpan(1..^1), CultureInfo.InvariantCulture))),
            var place => words.ElementAtOrDefault(int.Parse(place.AsSpan(1), CultureInfo.InvariantCulture)) ?? "",
        });
    }

    [GeneratedRegex(@"\$(?:\$|\*|[0-9]-?|\{[A-Za-z]+(?::[^{}]*)?\}|[A-Za-z]+\b)")]
    private static partial Regex Filled();

    /// <summary>Only the places for what is typed after an alias, to see what it says without any.</summary>
    [GeneratedRegex(@"\$(?:\$|\*|[CN]\b|[0-9]-?)")]
    private static partial Regex Places();

    /// <summary>Why an alias can't have this name, or null.</summary>
    public static string? AliasProblem(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name.Length == 0 || name.Any(char.IsWhiteSpace) ? "The name is one word, without spaces"
            : name.Contains('/', StringComparison.Ordinal) || name.StartsWith('-') ? "The name can't have a / in it or start with a -" : null;
    }

    private static Task<bool> Alias(CommandCall c)
    {
        var (name, body) = CommandCall.Split(c.Rest.TrimStart('/'));
        var aliases = c.App.Settings.Aliases;
        if (name.Length == 0)
        {
            foreach (var (known, text) in aliases.OrderBy(a => a.Key, StringComparer.OrdinalIgnoreCase))
            {
                Show(c, $"/{known}: {ShownCommand(text)}{(DefaultAliases.Has(known, text) ? "" : ", yours")}");
            }

            return Answer(c, aliases.Count == 0 ? "No aliases" : Listed(c, Wording.Count(aliases.Count, "alias", "aliases")));
        }

        var old = aliases.Keys.FirstOrDefault(k => k.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (name.Equals("defaults", StringComparison.OrdinalIgnoreCase) && old is null && body.Length == 0)
        {
            return Saved(c, DefaultAliases.Restore(aliases) is > 0 and var count ? $"{Wording.Count(count, "alias", "aliases")} back" : "None of the default aliases is gone");
        }

        if (name.StartsWith('-') || (name.Equals("remove", StringComparison.OrdinalIgnoreCase) && body.Length > 0 && !body.Contains(' ', StringComparison.Ordinal)))
        {
            return RunAsync(c.App, c.Conversation, "/unalias " + (name.StartsWith('-') ? name[1..] : body), null, []);
        }

        if (AliasProblem(name) is { } wrong)
        {
            return Problem(c, wrong);
        }

        if (body.Length == 0)
        {
            return old is null ? Problem(c, $"You have no command {name}") : Answer(c, $"/{old}: {ShownCommand(aliases[old])}");
        }

        if (old is not null)
        {
            aliases.Remove(old);
        }

        aliases[name] = body;
        return Saved(c, $"/{name}: {ShownCommand(body)}");
    }

    /// <summary>What a command is, for the screen and speech, where a password has no place.</summary>
    public static string ShownCommand(string body) => HasSecret(body) ? "has a password in it" : body;

    private static Task<bool> Saved(CommandCall c, string text)
    {
        c.App.SaveSoon();
        return Answer(c, text);
    }

    /// <summary>Asks someone's program something. In a private chat, the other person's if nobody is named.</summary>
    private static Task<bool> Ctcp(CommandCall c, string command)
    {
        var nick = c.Rest.Length > 0 ? CommandCall.Split(c.Rest).First : c.Conversation.IsPrivate ? c.Conversation.Nick : null;
        var text = command == "ping" ? " " + c.App.Clock.GetUtcNow().ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture) : "";
        return nick is null ? Usage(c, command) : c.Network.SendAsync("PRIVMSG", nick, $"\u0001{command.ToUpperInvariant()}{text}\u0001");
    }

    private static async Task<bool> FindBans(CommandCall c)
    {
        var (name, text) = c.TakeChannel();
        if (name is null || c.Network.Find(name) is not { Kind: ConversationKind.Channel } channel)
        {
            return await Usage(c, "bans");
        }

        if (await c.Network.FindBansAsync(channel, text) is not { } found)
        {
            return await Problem(c, $"The bans of {name} didn't come");
        }

        foreach (var (mode, entry) in found)
        {
            Show(c, $"{(mode == 'b' ? "Ban" : "Quiet")} {entry.Mask}" + (entry.SetBy is { } by ? $", by {IrcSource.Parse(by).Name}" : "") + (entry.SetAt is { } at ? $", {at.ToLocalTime():g}" : ""));
        }

        return await Answer(c, found.Count == 0 ? $"No ban in {name} fits {text}" : Listed(c, $"{Wording.Count(found.Count, "ban", "bans")} in {name} for {text}"));
    }

    private static Task<bool> Requests(CommandCall c)
    {
        var (what, nick) = CommandCall.Split(c.Rest);
        var strangers = c.Network.Strangers;
        if (what.Length == 0)
        {
            c.App.ShowList(RequestList.For(c.App));
            return Yes;
        }

        if (nick.Length == 0)
        {
            // The usual case is that one person waits.
            if (strangers.Waiting is not [var only])
            {
                return strangers.Waiting.Count == 0 ? Problem(c, "Nobody is waiting") : Usage(c, "requests");
            }

            nick = only.Nick;
        }

        switch (what.ToUpperInvariant())
        {
            case "ACCEPT":
                return Answer(c, strangers.Accept(nick) ? $"{nick} accepted" : $"{nick} is known from now on");
            case "REFUSE":
                return strangers.Refuse(nick) ? Answer(c, $"{nick} refused") : Problem(c, $"{nick} isn't waiting");
            case "IGNORE":
                strangers.Refuse(nick);
                return RunAsync(c.App, c.Conversation, "/ignore " + nick, null, []);
            default:
                return Usage(c, "requests");
        }
    }

    private static Task<bool> ListOf(CommandCall c, char mode, string command) => c.TakeChannel().Channel is { } channel
        ? c.Network.SendAsync("MODE", channel, "+" + mode) : Usage(c, command);

    private static async Task<bool> Bouncer(CommandCall c)
    {
        var (what, rest) = CommandCall.Split(c.Rest);
        if (_bouncerWork.Contains(what.ToLowerInvariant()))
        {
            return await WorkOnBouncer(c, what.ToLowerInvariant());
        }

        var isZnc = c.Network.Config.Bouncer == BouncerKind.Znc;
        if (c.Network.Config.Bouncer != BouncerKind.None && !await c.Network.ListBouncerNetworksAsync(isAsked: true))
        {
            return false;
        }

        var networks = c.Network.BouncerNetworks.Values;
        if (what.Length == 0 || what.Equals("list", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var network in networks.OrderBy(n => n.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                Show(c, $"{network.Name}: {network.State}{(network.Error is { } error ? ", " + error : "")}");
            }

            return await Answer(c, networks.Count == 0 ? "No networks from a bouncer here" : Listed(c, Wording.Count(networks.Count, "network", "networks")));
        }

        if (what.Equals("add", StringComparison.OrdinalIgnoreCase))
        {
            var (values, left) = Values(rest);
            var isWanted = values.Remove("import", out var import) && import.ToUpperInvariant() is "YES" or "ON" or "1" or "TRUE";
            if (left.Length > 0 || !values.TryGetValue("host", out var host) || (isZnc && !values.ContainsKey("name")))
            {
                return await Usage(c, "bouncer");
            }

            var added = "";
            var called = values.GetValueOrDefault("name", host);
            if (!(isZnc ? await AddToZnc(c, values) : await c.Network.SendAsync(async irc => added = await irc.AddBouncerNetworkAsync(values))))
            {
                return false;
            }

            if (!isWanted)
            {
                return isZnc || await Answer(c, $"Added {called}");
            }

            // What came of it on ZNC shows in its list.
            if (isZnc && (!await c.Network.ListBouncerNetworksAsync(isAsked: true)
                || !c.Network.BouncerNetworks.Values.Any(n => n.Name.Equals(called, StringComparison.OrdinalIgnoreCase))))
            {
                return false;
            }

            var made = c.Network.BouncerNetworks.Values.FirstOrDefault(n => isZnc ? n.Name.Equals(called, StringComparison.OrdinalIgnoreCase) : n.Id == added)
                ?? new BouncerNetwork(added, System.Collections.Immutable.ImmutableSortedDictionary<string, string>.Empty.Add("name", called));
            var here = c.App.AddBouncerNetwork(c.Network, made);
            await here.ConnectAsync();
            return await Answer(c, $"Added {here.Title} to {c.Network.BouncerName} and to AppleCat");
        }

        // The name is what is left when the values are taken out, since it can have spaces.
        var (changes, name) = Values(rest);
        var isRemoval = what.Equals("remove", StringComparison.OrdinalIgnoreCase);
        if ((!isRemoval && !what.Equals("change", StringComparison.OrdinalIgnoreCase)) || name.Length == 0 || isRemoval == changes.Count > 0)
        {
            return await Usage(c, "bouncer");
        }

        if (networks.FirstOrDefault(n => n.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is not { } found)
        {
            return await Problem(c, $"The bouncer has no network {name}");
        }

        if (isZnc)
        {
            // What came of it, ZNC says itself.
            return isRemoval ? await c.Network.SendAsync("ZNC", "*status", $"DelNetwork {found.Name}")
                : await Problem(c, "Change ZNC's networks with /controlpanel, such as /controlpanel SetNetwork Nick $me NETWORK NICK");
        }

        return isRemoval
            ? await c.Network.SendAsync(irc => irc.RemoveBouncerNetworkAsync(found.Id)) && await Answer(c, $"Removed {found.Name}")
            : await c.Network.SendAsync(irc => irc.ChangeBouncerNetworkAsync(found.Id, changes)) && await Answer(c, $"Changed {found.Name}");
    }

    /// <summary>ZNC adds a network by its name, and one of its modules knows the rest.</summary>
    private static async Task<bool> AddToZnc(CommandCall c, Dictionary<string, string> values)
    {
        var name = values["name"];
        if (name.Length == 0 || !name.All(n => char.IsAsciiLetterOrDigit(n) || n is '-' or '_'))
        {
            return await Problem(c, "ZNC's names for networks have only letters, numbers, - and _");
        }

        if (values.Values.Any(v => v.Any(char.IsWhiteSpace)))
        {
            return await Problem(c, "ZNC doesn't take values with spaces here");
        }

        var usesTls = !(values.TryGetValue("tls", out var tls) && tls is "0" or "no" or "off" or "false");
        var port = values.GetValueOrDefault("port", usesTls ? "6697" : "6667");
        var pass = values.TryGetValue("pass", out var password) ? " " + password : "";
        return await Tell("*status", $"AddNetwork {name}")
            && await Tell("*controlpanel", $"AddServer $me {name} {values["host"]} {(usesTls ? "+" : "")}{port.TrimStart('+')}{pass}")
            && (!values.TryGetValue("nickname", out var nick) || await Tell("*controlpanel", $"SetNetwork Nick $me {name} {nick}"));

        Task<bool> Tell(string module, string command) => c.Network.SendAsync("ZNC", module, command);
    }

    /// <summary>Takes words such as host=irc.example.org or name="My net" out of a text.</summary>
    internal static (Dictionary<string, string> Values, string Left) Values(string text)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match match in Value().Matches(text))
        {
            values[match.Groups["name"].Value.ToLowerInvariant()] = match.Groups["quoted"].Success ? match.Groups["quoted"].Value : match.Groups["value"].Value;
        }

        return (values, string.Join(' ', CommandCall.Words(Value().Replace(text, " "))));
    }

    [GeneratedRegex("""(?<!\S)(?<name>[A-Za-z][A-Za-z0-9-]*)=(?:"(?<quoted>[^"]*)"|(?<value>\S*))""")]
    private static partial Regex Value();

    private static async Task<bool> Cycle(CommandCall c)
    {
        var (channel, reason) = c.TakeChannel();
        if (channel is null || c.Network.Find(channel) is not { IsIn: true } where)
        {
            return await Usage(c, "cycle");
        }

        return await c.Network.CycleAsync(where.Name, reason);
    }

    /// <summary>Gets older messages and says how many came. Gives -1 when that failed.</summary>
    public static async Task<int> LoadOlderAsync(ChatApp app, Conversation conversation, bool says = true)
    {
        var count = -1;
        await conversation.Network.TryAsync(async () => count = await conversation.Network.LoadOlderAsync(conversation));
        if (count >= 0 && says)
        {
            if (count == 0)
            {
                app.Announcer.Answer("No older messages");
            }
            else
            {
                app.Announcer.Speak(Wording.Count(count, "older message", "older messages"));
            }
        }

        return count;
    }

    private static Task<bool> Say(Conversation conversation, string text, ChatLine? replyTo)
    {
        if (!conversation.IsTalk)
        {
            conversation.Network.App.Reply(conversation, "Messages go to a channel or a nick. Only commands work here");
            return Task.FromResult(false);
        }

        return text.Length == 0 ? Task.FromResult(false) : SayAsync(conversation, text, replyTo);
    }

    private static async Task<bool> SayAsync(Conversation conversation, string text, ChatLine? replyTo)
    {
        var app = conversation.Network.App;
        var absent = app.Preferences.WarnsOfAbsent ? AbsentIn(conversation, text) : null;
        var isSent = await conversation.Network.SayAsync(conversation, replyTo is null ? text : Replies.Write(conversation, replyTo, text), replyTo: replyTo?.MessageId);
        if (isSent && absent is not null)
        {
            app.Reply(conversation, $"{absent} isn't in {conversation.Title} any more");
        }

        return isSent;
    }

    /// <summary>
    /// Whom a message is for, as in "ann: hello", when they said something in the channel and have
    /// left it. Someone who was never seen there may be no nick at all.
    /// </summary>
    internal static string? AbsentIn(Conversation where, string text)
    {
        var end = text.AsSpan().IndexOfAny(": ,");
        if (where is not { Kind: ConversationKind.Channel, IsIn: true, People.Count: > 0 } || end <= 0 || text[end] == ' ' || where.FindPerson(text[..end]) is not null)
        {
            return null;
        }

        var nick = text[..end];
        return where.Lines.LastOrDefault(l => l is { IsChat: true, IsOwn: false, RelayedBy.Length: 0 } && where.Network.Names.Equals(l.Sender, nick))?.Sender;
    }

    private static Command Service(string name, string service) =>
        new(name, "COMMAND", $"Tells {service} something", c => c.Rest.Length == 0
            ? Usage(c, name) : c.Network.SayToAsync(service, c.Rest, MessageKind.Message, null));

    private static Task<bool> HelpWith(CommandCall c)
    {
        var name = CommandCall.Split(c.Rest).First.TrimStart('/');
        if (name.Length == 0)
        {
            return Ask(c, WindowRequest.Help);
        }

        if (name.Equals("topics", StringComparison.OrdinalIgnoreCase))
        {
            return Answer(c, "Topics: " + string.Join(", ", Help.AllTopics.Select(t => $"{t.Name}")) + ". For one of them, type /help and its name");
        }

        // What an alias stands for, and then the command, if it is only another name for one.
        var stands = c.App.Settings.Aliases.FirstOrDefault(a => a.Key.Equals(name, StringComparison.OrdinalIgnoreCase)) is { Key: { } alias, Value: var text }
            ? HasSecret(text) ? $"/{alias} is an alias with a password in it. " : $"/{alias} stands for {text}. " : "";
        name = DefaultAliases.NamedBy(c.App.Settings, name) ?? name;
        var command = Find(c.App, name);
        var topic = Help.Topic(name);
        if (command is null && topic is null)
        {
            return stands.Length > 0 ? Answer(c, stands.TrimEnd()) : Problem(c, NotHere(c.App, name) ?? $"There is no command or topic {Wording.Shorten(name, 30)}");
        }

        var first = command is null ? topic!.Title
            : $"{stands}/{command.Name} {command.Usage}".TrimEnd() + $". {command.About}" + (command.Aliases.Length > 0 ? $". Also /{string.Join(", /", command.Aliases)}" : "");
        var sections = new[] { command is null ? null : Help.For(command), topic }.OfType<HelpSection>().ToList();
        var others = sections.SelectMany(s => s.SeeAlso).Distinct().Where(o => o != name && o != command?.Name && Needs.WhyNot(c.App, o) is null).ToList();
        List<string> more =
        [
            .. sections.SelectMany(s => s.Paragraphs.Concat(s.Examples.Select((e, i) => $"{(i == 0 ? "For example, " : "")}{e.Text}: {e.About}"))),
            .. others.Count == 0 ? (string[])[] : [$"See also /help {string.Join(", ", others)}"],
        ];
        Show(c, first);
        more.ForEach(m => Show(c, m));
        return Answer(c, Wording.Sentences(c.Listed));
    }

    /// <summary>
    /// What to say about lines that were listed: how many there are, and all of them unless that would
    /// take too long to hear.
    /// </summary>
    private static string Listed(CommandCall c, string count, string where = "") =>
        c.Listed.Count is > 0 and <= MostRead && !c.HasListedSecrets ? Wording.Sentences([count + where, .. c.Listed]) : $"{count} listed{where}";

    /// <summary>More lines than this are listed without being read.</summary>
    private const int MostRead = 20;

    private static Task<bool> Turn(CommandCall c, string what, Func<Preferences, bool> read, Action<Preferences, bool> write)
    {
        var word = c.Rest.ToUpperInvariant();
        if (word is not ("" or "ON" or "OFF"))
        {
            return Usage(c, "typing");
        }

        var isOn = word.Length == 0 ? !read(c.App.Preferences) : word == "ON";
        write(c.App.Preferences, isOn);
        c.App.ApplyPreferences();
        return Answer(c, $"{what} {(isOn ? "on" : "off")}");
    }

    private static async Task<bool> MarkAsBot(CommandCall c)
    {
        var word = c.Rest.ToUpperInvariant();
        if (word is not ("" or "ON" or "OFF"))
        {
            return await Usage(c, "bot");
        }

        if (c.Network.Rules.BotMode is not { } mode)
        {
            return await Problem(c, "This server has no mark for bots");
        }

        var isOn = word.Length == 0 ? !c.Network.OwnModes.Contains(mode, StringComparison.Ordinal) : word == "ON";
        return await c.Network.SendAsync("MODE", c.Network.Nick, (isOn ? "+" : "-") + mode);
    }

    private static async Task<bool> Profile(CommandCall c)
    {
        var profiles = c.Network.Profiles;
        var (first, rest) = CommandCall.Split(c.Rest);
        var isClear = first.Equals("-clear", StringComparison.OrdinalIgnoreCase);
        var name = isClear ? rest : first;
        var detail = ProfileDetail.All.FirstOrDefault(d => d.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (isClear && detail is null)
        {
            return await Usage(c, "profile");
        }

        if (!profiles.IsOffered)
        {
            return await Problem(c, "This server doesn't keep profiles");
        }

        if (detail is not null)
        {
            if (!isClear && rest.Length == 0)
            {
                return await Answer(c, $"{detail.Title}: {(profiles.Own(detail) is { Length: > 0 } own ? own : "nothing")}");
            }

            if (!isClear && detail.WhyNot(rest) is { } wrong)
            {
                return await Problem(c, wrong);
            }

            return await profiles.SetAsync(detail, isClear ? "" : rest)
                && await Answer(c, isClear ? $"{detail.Title} removed" : $"{detail.Title}: {rest.Trim()}");
        }

        if (first.Length > 0)
        {
            var known = profiles.Of(first);
            return await Answer(c, known.Count == 0 ? $"{first} says nothing about themselves" : $"{first}. " + string.Join(". ", known.Select(p => $"{p.Detail.Title}: {p.Value}")));
        }

        var before = ProfileDetail.All.Select(profiles.Own).ToList();
        var answers = c.App.Client is not { } client ? null : await client.AskAsync(new Question("Your profile", $"Others on {c.Network.Title} can read this. Leave out what you don't want to say.",
            [.. ProfileDetail.All.Select((d, i) => new Extensions.ExtensionSetting(d.Name, d.Title) { Usual = before[i], WhyNot = d.WhyNot })])
        { Yes = "Save" });
        if (answers is null)
        {
            return c.App.Client is not null || await Answer(c, string.Join(". ", ProfileDetail.All.Select((d, i) => $"{d.Title}: {(before[i].Length > 0 ? before[i] : "nothing")}")));
        }

        for (var i = 0; i < before.Count; i++)
        {
            if (answers[i].Trim() != before[i] && !await profiles.SetAsync(ProfileDetail.All[i], answers[i]))
            {
                return false;
            }
        }

        return await Answer(c, "Profile saved");
    }

    private static Task<bool> Answer(CommandCall c, string text)
    {
        // What was listed is in the message list already.
        if (c.Listed.Count > 0)
        {
            c.App.Announcer.Speak(text);
        }
        else
        {
            c.App.Reply(c.Conversation, text);
        }

        return Yes;
    }

    private static Task<bool> Problem(CommandCall c, string text)
    {
        c.App.Unhush();
        c.App.Reply(c.Conversation, text);
        return Task.FromResult(false);
    }

    private static Task<bool> Usage(CommandCall c, string name)
    {
        var command = All.First(a => a.Name == name);
        return Problem(c, $"/{command.Name} {command.Usage}");
    }

    private static Task<bool> Ask(CommandCall c, WindowRequest request)
    {
        c.App.AskWindow(request, c.Conversation, c.Rest);
        return Yes;
    }

    /// <summary>A number for a message at the start, as in -3, and what comes after it. 1 is the newest, as with Ctrl+1.</summary>
    private static (int? Number, string After) Numbered(string text)
    {
        var (first, rest) = CommandCall.Split(text);
        return first.StartsWith('-') && int.TryParse(first.AsSpan(1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number)
            && number > 0 ? (number, rest) : (null, text);
    }

    private static ChatLine? Latest(CommandCall c) =>
        c.Conversation.Lines.LastOrDefault(l => l is { IsMention: true, IsChat: true })
        ?? c.Conversation.Lines.LastOrDefault(l => l is { IsChat: true, IsOwn: false });

    private static Task<bool> Invitations(CommandCall c)
    {
        var got = c.Network.Invitations;
        foreach (var (channel, by, at) in got)
        {
            Show(c, $"{channel}: invited by {by}, {Wording.Moment(at)}");
        }

        return Answer(c, got.Count == 0 ? "No invitations. To invite someone, type /invite with a nick" : Listed(c, Wording.Count(got.Count, "invitation", "invitations")));
    }

    private static async Task<bool> Join(CommandCall c)
    {
        // "#a, #b" and "#a #b" are two channels too, and no key.
        var words = CommandCall.Words(c.Rest);
        var many = words.TakeWhile((w, i) => i == 0 || c.Network.Rules.IsChannel(w)).ToList();
        var channels = many.Count > 0 ? string.Join(',', many) : c.Network.LastInvitation;
        if (channels is null)
        {
            return await Usage(c, "join");
        }

        var keys = words.Length > many.Count ? words[many.Count].Split(',') : [];
        foreach (var (index, channel) in channels.Split(',', StringSplitOptions.RemoveEmptyEntries).Index())
        {
            await c.App.JoinAsync(c.Network, channel, index < keys.Length ? keys[index] : null);
        }

        return true;
    }

    private static async Task<bool> Part(CommandCall c)
    {
        var (channel, reason) = c.TakeChannel();
        var names = channel?.Split(',', StringSplitOptions.RemoveEmptyEntries).ToList() ?? [];
        while (names.Count > 0 && CommandCall.Split(reason) is { First.Length: > 0 } next && next.First.Split(',', StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } more
            && Array.TrueForAll(more, m => c.Network.Find(m) is { Kind: ConversationKind.Channel }))
        {
            names.AddRange(more);
            reason = next.After;
        }

        if (names.Count == 0 || names.Find(n => c.Network.Find(n) is null) is { } unknown && names.Count == 1)
        {
            return await Usage(c, "part");
        }

        foreach (var where in names.Distinct(c.Network.Names).Select(c.Network.Find).OfType<Conversation>().ToList())
        {
            await c.Network.LeaveAsync(where, reason);
        }

        return true;
    }

    private static async Task<bool> Query(CommandCall c)
    {
        var (nick, text) = CommandCall.Split(c.Rest);
        if (nick.Length == 0 || c.Network.Rules.IsChannel(nick))
        {
            return await Usage(c, "query");
        }

        var chat = c.Network.OpenChat(nick);
        c.App.Current = chat;
        return text.Length == 0 || await c.Network.SayAsync(chat, text);
    }

    private static Task<bool> TellAway(CommandCall c)
    {
        var word = c.Rest.Trim().ToUpperInvariant();
        if (word == "LIST")
        {
            var told = c.Network.Conversations.Where(w => w.TellsAway).Select(w => w.Title).ToList();
            return Answer(c, told.Count == 0 ? "No channels are told when you go away" : "Told when you go away: " + string.Join(", ", told));
        }

        if (word is not ("" or "ON" or "OFF"))
        {
            return Usage(c, "awaytell");
        }

        if (c.Conversation.Kind != ConversationKind.Channel)
        {
            return Problem(c, "Only channels can be told when you go away");
        }

        c.Conversation.TellsAway = word == "ON" || (word.Length == 0 && !c.Conversation.TellsAway);
        return Answer(c, c.Conversation.TellsAway ? $"{c.Conversation.Title} is told when you go away and when you are back" : $"{c.Conversation.Title} isn't told when you go away");
    }

    private static Task<bool> Said(CommandCall c, int back) => c.App.Announcer.Again(back) ? Yes : Problem(c, back == 1 ? "Nothing was spoken yet" : "So much wasn't spoken yet");

    private static async Task<bool> Capability(CommandCall c)
    {
        var (what, rest) = CommandCall.Split(c.Rest);
        var network = c.Network;
        var names = CommandCall.Words(rest);
        switch (what.ToUpperInvariant())
        {
            case "" or "LS" or "LIST":
                if (!network.IsConnected)
                {
                    return await Problem(c, "Not connected");
                }

                var off = network.Config.UnwantedCapabilities;
                void Tell(string title, IEnumerable<string> some)
                {
                    if (string.Join(", ", some) is { Length: > 0 } text)
                    {
                        Show(c, $"{title}: {text}");
                    }
                }

                Tell("In use", network.Capabilities);
                Tell("Turned off by you", network.OfferedCapabilities.Keys.Where(n => off.Contains(n, StringComparer.OrdinalIgnoreCase)));
                Tell("Refused by the server", network.RefusedCapabilities);
                Tell("Offered, and not used", network.OfferedCapabilities.Keys.Where(n => !network.Capabilities.Contains(n) && !off.Contains(n, StringComparer.OrdinalIgnoreCase) && !network.RefusedCapabilities.Contains(n)));
                return c.Listed.Count == 0 ? await Answer(c, "This server offers nothing besides plain IRC") : await Answer(c, Listed(c, $"{network.Capabilities.Count} in use"));
            case "INFO":
                if (!network.IsConnected)
                {
                    return await Problem(c, "Not connected");
                }

                c.App.ShowPage($"What {network.Title} offers", ServerCapabilities.Page(network));
                return true;
            case "REQUEST" or "REQ" when names.Length > 0:
                return await network.SendAsync(irc => irc.RequestCapabilitiesAsync([.. names.Select(n => n.TrimStart(':'))]));
            case "ON" or "OFF" when names.Length == 1:
                var isOn = what.Equals("on", StringComparison.OrdinalIgnoreCase);
                if (names[0].ToUpperInvariant() is "SASL" or "STS")
                {
                    return await Problem(c, $"{names[0]} is used for logging in and encryption, and can't be turned off here");
                }

                var known = ServerCapabilities.All.FirstOrDefault(k => k.Names.Contains(names[0], StringComparer.OrdinalIgnoreCase)) ?? new ServerCapability(names[0], [names[0]]);
                if (ServerCapabilities.TitleOf(names[0]) is null && !network.OfferedCapabilities.ContainsKey(names[0]))
                {
                    return await Problem(c, $"There is no {names[0]}. /cap lists them");
                }

                ServerCapabilities.Turn(network.Config, known, isOn);
                c.App.SaveSoon();
                string[] now = network.IsConnected ? [.. known.Names.Where(n => isOn ? network.OfferedCapabilities.ContainsKey(n) && !network.Capabilities.Contains(n) : network.Capabilities.Contains(n))] : [];
                return (now.Length == 0 || await network.SendAsync(irc => irc.RequestCapabilitiesAsync([.. now.Take(isOn ? 1 : now.Length).Select(n => isOn ? n : "-" + n)])))
                    && await Answer(c, $"{names[0]} is {(isOn ? "on" : "off")} on {network.Title}");
            default:
                return await Usage(c, "cap");
        }
    }

    private static Task<bool> Send(CommandCall c, MessageKind kind)
    {
        var (name, text) = CommandCall.Split(c.Rest);
        return text.Length == 0 ? Usage(c, kind == MessageKind.Notice ? "notice" : "msg")
            : name.Contains(',', StringComparison.Ordinal) ? SendToAll(c, name.Split(',', StringSplitOptions.RemoveEmptyEntries), text, kind)
            : c.Network.SayToAsync(name, text, kind, null);
    }

    private static async Task<bool> SendToAll(CommandCall c, string[] names, string text, MessageKind kind)
    {
        var isDone = names.Length > 0;
        foreach (var name in names.Distinct(c.Network.Names))
        {
            isDone &= await c.Network.SayToAsync(name, text, kind, null);
        }

        return isDone;
    }

    private static Task<bool> Topic(CommandCall c)
    {
        var (channel, text) = c.TakeChannel();
        if (channel is null)
        {
            return Usage(c, "topic");
        }

        if (text.Length == 0)
        {
            if (c.Network.Find(channel) is not { } where)
            {
                return c.Network.SendAsync("TOPIC", channel);
            }

            return Answer(c, where.Topic.Length == 0 ? "No topic" : where.TopicSetBy.Length == 0 ? where.Topic : $"{where.Topic}. {where.TopicSetBy}");
        }

        return c.Network.SetTopicAsync(channel, text == "-" ? "" : text);
    }

    private static async Task<bool> Kick(CommandCall c)
    {
        var (channel, rest) = c.TakeChannel();
        var (nick, reason) = CommandCall.Split(rest);
        if (channel is null || nick.Length == 0)
        {
            return await Usage(c, "kick");
        }

        reason = reason.Length > 0 ? reason : c.Network.KickMessage;
        return await (reason.Length == 0
            ? c.Network.SendAsync("KICK", channel, nick) : c.Network.SendAsync("KICK", channel, nick, ChatNetwork.OneLine(reason)));
    }

    private static async Task<bool> Status(CommandCall c, char mode, bool isAdded)
    {
        var (channel, rest) = c.TakeChannel();
        var nicks = CommandCall.Words(rest);
        if (channel is null || nicks.Length == 0)
        {
            return await Usage(c, (mode, isAdded) switch
            {
                ('o', true) => "op",
                ('o', false) => "deop",
                ('h', true) => "halfop",
                ('h', false) => "dehalfop",
                (_, true) => "voice",
                _ => "devoice",
            });
        }

        var most = int.TryParse(c.Network.Rules.Tokens.GetValueOrDefault("MODES"), out var limit) && limit > 0 ? limit : 3;
        foreach (var group in nicks.Chunk(most))
        {
            if (!await c.Network.SendAsync("MODE", [channel, (isAdded ? "+" : "-") + new string(mode, group.Length), .. group]))
            {
                return false;
            }
        }

        return true;
    }

    private static Task<bool> Mode(CommandCall c)
    {
        var words = CommandCall.Words(c.Rest);
        if (words.Length == 0 || words[0][0] is '+' or '-')
        {
            var name = c.Conversation.Kind == ConversationKind.Channel ? c.Conversation.Name : c.Network.Nick;
            return c.Network.SendAsync("MODE", [name, .. words]);
        }

        return c.Network.SendAsync("MODE", words);
    }

    private static Task<bool> Bridge(CommandCall c, bool isBridge)
    {
        var who = CommandCall.Split(c.Rest).First;
        if (who.Length == 0)
        {
            return Tell(c, isBridge, "unbridge", "Relay bots", c.Network.Config.Bridges);
        }

        c.Network.SetBridge(who, isBridge);
        return Answer(c, isBridge ? $"{who} is marked as a relay bot. Its messages show who wrote them" : $"{who} is no longer marked as a relay bot");
    }

    private static Task<bool> Friend(CommandCall c, bool isFriend)
    {
        var nicks = c.Rest.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
        if (nicks.Length > 0)
        {
            foreach (var nick in nicks)
            {
                c.Network.SetFriend(nick, isFriend);
            }

            var who = Wording.Names(nicks);
            return Answer(c, nicks.Length == 1 ? isFriend ? $"{who} is a friend" : $"{who} is no longer a friend"
                : isFriend ? $"{who} are friends" : $"{who} are no longer friends");
        }

        return Tell(c, isFriend, "unfriend", "Friends", c.Network.Config.Friends.ConvertAll(
            f => c.Network.OnlineFriends.Contains(f, c.Network.Names) ? f + " (online)" : f));
    }

    private static Task<bool> Tell(CommandCall c, bool canList, string otherwise, string title, List<string> names)
    {
        if (!canList)
        {
            return Usage(c, otherwise);
        }

        return Answer(c, $"{title}: {(names.Count == 0 ? "none" : string.Join(", ", names))}");
    }

    private static Task<bool> Raw(CommandCall c)
    {
        if (!IrcMessage.TryParse(c.Rest, out var message))
        {
            return Usage(c, "raw");
        }

        return c.Network.SendAsync(message);
    }
}
