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
using AppleCat.Core.Extensions;
using AppleCat.Irc.Net;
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

    internal AskedFrom Asked { get; init; } = app.Ask();

    public Conversation Conversation => conversation;

    /// <summary>The network that it is about. That is the conversation's, unless it goes to a bouncer from elsewhere.</summary>
    public ChatNetwork Network => _through ?? conversation.Network;

    private ChatNetwork? _through;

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

    /// <summary>Takes what /help says, which is written nowhere then.</summary>
    internal Action<HelpText>? FindsHelp { get; init; }

    /// <summary>How many there were, when the answer reads all of them.</summary>
    internal string? Count { get; set; }

    /// <summary>The same place, with other words.</summary>
    internal CommandCall With(string text) => new(app, conversation, text) { Asked = Asked, Space = Space, Listed = Listed, _through = _through };

    /// <summary>The same through another network, such as that of a bouncer. What it answers comes here.</summary>
    internal CommandCall Through(ChatNetwork network)
    {
        network.AskedIn(conversation);
        return network == Network ? this : new(app, conversation, Rest) { Asked = Asked, Space = Space, Listed = Listed, _through = network };
    }

    /// <summary>Where the variables of the script or plugin are whose command it is.</summary>
    internal string? Space { get; init; }

    /// <summary>
    /// Fills in the variables of a text and says it here, as an action when it starts with /me. What
    /// is in [brackets] is left out when a variable in it is empty. Only the user gets it with -me
    /// somewhere after the command, and where there is nobody to say it to. It is a line in the message list either way.
    /// </summary>
    public Task<bool> TellAsync(string text) => app.TellAsync(conversation, text, Words(Rest).Contains("-me", StringComparer.OrdinalIgnoreCase), Space);

    /// <summary>Adds a line here that only the user sees, without speaking it. An answer after that sums up.</summary>
    public void Show(string text)
    {
        conversation.Network.Tell(conversation, LineKind.Info, Levels.ClientCrap, text, isSaid: false);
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
public sealed record Command(string Name, string Usage, string About, Func<CommandCall, Task<bool>> Run, params string[] Aliases)
{
    /// <summary>It does what is in a menu, for whatever is open there.</summary>
    internal bool IsForShown { get; init; }
}

/// <summary>Everything that can be typed after a slash.</summary>
public static partial class Commands
{
    public static ImmutableArray<Command> All { get; } =
    [
        new("help", "[COMMAND, SETTING or SUBJECT, topics, plugin NAME, or script NAME]", "Lists the commands by category, or tells about a command, a setting, a subject such as timestamps, or a plugin or script", HelpWith, "commands"),

        new("join", "[-window] CHANNEL [KEY]", "Joins a channel, or the one you were last invited to", Join),
        new("part", "[-keep] [CHANNEL] [REASON]", "Parts a channel and closes it, or with -keep leaves its messages open", Part),
        new("close", "[NAME]", "Closes this buffer, or another one, and parts the channel", async c =>
        {
            if ((c.Rest.Length == 0 ? c.Conversation : c.Network.Find(c.Rest)) is not { } closed)
            {
                return await Problem(c, $"{c.Rest} isn't open here");
            }

            if (closed.IsProtected)
            {
                return await Problem(c, Wording.Protected(closed));
            }

            await c.Network.CloseAsync(closed);
            return true;
        }),
        new("reopen", "", "Opens the last buffer you closed again, and joins the channel", async c => await c.App.ReopenBufferAsync() || await Problem(c, "There is no closed buffer to open again. /history list -closed has those with history")),
        new("query", "[-window] NICK [MESSAGE]", "Opens a private chat", Query),
        new("goto", "NAME", "Goes to a buffer", c =>
        {
            if (c.Rest.Length == 0)
            {
                return Usage(c, "goto");
            }

            if (c.App.Search(c.Rest) is not [{ } found, ..])
            {
                return Problem(c, $"There is no buffer {Wording.Shorten(c.Rest, 40)}");
            }

            c.App.Current = found;
            return Yes;
        }),
        new("buffer", "[NUMBER or COMMAND]", "Goes to a buffer by number, or: new NAME [LEVELS, CHANNELS or NICKS], close [REASON], add [-network NAME] CHANNELS or NICKS, remove [CHANNEL or NICK], talk CHANNEL or NICK [on NETWORK], next_channel, previous_channel, name NAME, level [LEVELS], "
            + "hidelevel [LEVELS], server [NETWORK or all], number N, move [up, down, first, last or N], order [up, down, first, last, N or name], beside [NAME], below [NAME], next_split, previous_split, close_split, others that /help splits has, goto NAME, last, next, prev, active, list", Window),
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

            var line = number > 0 ? RecentMessages.At(c.Conversation, number) : c.Conversation.Buffer.Lines.LastOrDefault(l => LinkPreviews.LinkIn(l) is not null);
            return line is null ? await Problem(c, number > 0 ? $"There is no message {number}" : "There is no link here")
                : await Answer(c, await c.App.LinkPreviews.AskAsync(ChatApp.HomeOf(c.Conversation, line), line));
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
                : (number is { } back ? RecentMessages.At(c.Conversation, back) : c.Conversation.Buffer.Lines.LastOrDefault(l => l is { IsChat: true, IsOwn: false, MessageId: not null }))
                    is { IsChat: true, IsDeleted: false } line ? c.Network.ReactAsync(c.Conversation, line, CommandCall.Split(text).First)
                    : Problem(c, number is null ? "There is nothing here to react to" : $"Message {number} can't be reacted to");
        }),
        new("view", "[NUMBER]", "Shows the last message, or the one that many back, to read by letter, word and line", c =>
        {
            var back = 1;
            return c.Rest.Length > 0 && !(int.TryParse(c.Rest, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out back) && back > 0) ? Usage(c, "view")
                : RecentMessages.At(c.Conversation, back) is null ? Problem(c, "No message")
                : Ask(c.With(back.ToString(System.Globalization.CultureInfo.InvariantCulture)), WindowRequest.View);
        }),
        Alone("cancel", "Cancels queued messages", c => c.Network.CancelSendingAsync()),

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
        new("invite", "NICKS [CHANNEL]", "Invites one or more people to a channel", Invite),
        new("kick", "[-yes] [CHANNEL] NICK[,NICK…] [REASON]", "Kicks someone from the channel, or several at once", Kick),
        new("bans", "[CHANNEL] [NICK or TEXT]", "Lists the bans of a channel, or only those that fit someone or have a text in them",
            c => c.TakeChannel().Text.Length > 0 ? FindBans(c) : ListOf(c, 'b', "bans"), "banlist"),
        new("quiets", "[CHANNEL]", "Lists the mutes of a channel (+q)", Quiets, "quietlist"),
        new("exceptions", ExceptionUsage, "Lists the ban exceptions of a channel (+e), or adds or removes some", c => Exceptions(c, 'e', "exceptions"), "exceptlist"),
        new("op", "[-yes] [CHANNEL] NICK…", "Gives op (+o)", c => Status(c, 'o', true)),
        new("deop", "[-yes] [CHANNEL] NICK…", "Removes op (-o)", c => Status(c, 'o', false), "dop"),
        new("halfop", "[-yes] [CHANNEL] NICK…", "Gives halfop (+h)", c => Status(c, 'h', true)),
        new("dehalfop", "[-yes] [CHANNEL] NICK…", "Removes halfop (-h)", c => Status(c, 'h', false)),
        new("voice", "[-yes] [CHANNEL] NICK…", "Gives voice (+v)", c => Status(c, 'v', true)),
        new("devoice", "[-yes] [CHANNEL] NICK…", "Removes voice (-v)", c => Status(c, 'v', false)),
        new("mode", "[NAME] [MODES]", "Shows or changes channel or user modes", Mode),
        new("list", "[TEXT]", "Lists the network's channels, or those with a text in their name or topic", c => Ask(c, WindowRequest.ChannelList)),

        new("whois", "[SERVER OR NICK] NICK", "Looks up a user", c => (c.Rest.Length > 0 ? CommandCall.Words(c.Rest)
            : c.Conversation.IsPrivate ? [c.Conversation.Nick] : null) is { } nicks
                ? c.Network.AskWhoisAsync([.. nicks.Take(2)]) : Usage(c, "whois")),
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

        new("nick", "NICK", "Changes your nick", c => CommandCall.Words(c.Rest) is [var nick]
            ? c.Network.SendAsync(irc => irc.ChangeNickAsync(nick)) : Usage(c, "nick")),
        new("away", "[-time 30m] [REASON]", "Sets you away, for as long as you like or for a time. Without anything, sets you back when you are away", c =>
            ReadAway(c) is not { } away ? NoTime(c) : c.Rest.Length == 0 && c.Network.IsAway ? c.Network.ComeBackAsync() : c.Network.GoAwayAsync(away.Reason, away.Time)),
        new("awaylist", "[CHANNEL]", "Lists who is away in a channel, for how long and why", c =>
        {
            if ((c.Rest.Length == 0 ? c.Conversation : c.Network.Find(c.Rest)) is not { Kind: ConversationKind.Channel, IsIn: true } where)
            {
                return Usage(c, "awaylist");
            }

            var count = c.Network.ListAway(where, t => Show(c, t));
            return Answer(c, count == 0 ? $"Nobody is known to be away in {where.Title}" : Listed(c, $"{count} away", $" in {where.Title}"));
        }),
        new("back", "", "Sets you back from away", c => c.Network.ComeBackAsync()),
        new("awaytell", "[on, off or list]", "Tells this channel when you go away with /away and when you are back, or stops that. With list, says which channels are told", TellAway),

        new("connect", "[NETWORK or ADDRESS] [PORT] [PASSWORD]", "Connects to this network, another of yours, or any server by its address", async c =>
        {
            if (c.Rest.Length > 0)
            {
                var byName = c.Rest.StartsWith("-network ", StringComparison.OrdinalIgnoreCase) || !TypedServer.LooksLikeOne(c.Rest);
                return await (byName && IsNetwork(c.App, NetworkName(c.Rest)) ? Network(c.With("connect " + c.Rest)) : GoTo(c, c.Rest));
            }

            await c.Network.ConnectAsync();
            return true;
        }),
        new("disconnect", "[REASON]", "Disconnects from this network", async c =>
        {
            // It doesn't have to be connected: it can also be trying to, or waiting to try again.
            if (c.Network.State == ConnectionState.Disconnected)
            {
                return await Problem(c, "Not connected");
            }

            await c.Network.DisconnectAsync(c.Rest.Length > 0 ? c.Rest : null);
            return true;
        }, "quit"),
        new("reconnect", "[NETWORK]", "Disconnects and connects again, here or on the network you name", async c =>
        {
            var network = c.Rest.Length == 0 ? c.Network : NamedNetwork(c.App, NetworkName(c.Rest));
            if (network is null)
            {
                return await Problem(c, $"There is no network {c.Rest}");
            }

            await network.DisconnectAsync();
            await network.ConnectAsync();
            return true;
        }),
        new("lag", "[-all]", "Measures the lag to the server, or to every connected network", LagAsync, "lagcheck"),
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
            if (name.Length == 0)
            {
                return Usage(c, "unalias");
            }

            return c.App.Settings.Aliases.Keys.FirstOrDefault(k => k.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } known
                && c.App.Settings.Aliases.Remove(known) ? Saved(c, $"/{known} is gone") : Problem(c, $"You have no command {name}");
        }),
        new("raw", "LINE", "Sends a raw IRC line", Raw, "quote"),

        new("debugreport", "", "Shows a report about AppleCat to send to whoever looks into a fault. It has no messages, names or passwords", c => Ask(c, WindowRequest.DebugReport)),
        new("search", "[WORDS]", "Searches the history on this computer. \"exact words\", from:NICK, in:BUFFER, on:NETWORK, before:DAY, after:DAY, during:DAY, has:link and mentions:me narrow it down", c => c.App.Finding.Read(c.Rest).Problem is { } wrong ? Problem(c, wrong) : Ask(c, WindowRequest.Search)),
        new("clear", "[NAME or -all]", "Clears what is on screen here, in a named buffer or in every buffer. The history stays", c =>
        {
            var all = IsAll(c.Rest);
            var here = c.Conversation.Buffer;
            if (!all && c.Rest.Length > 0)
            {
                var wanted = c.Network.Find(c.Rest) ?? (c.App.Conversations.Where(w => w.Title.Equals(c.Rest, StringComparison.OrdinalIgnoreCase)).ToList() is [var found] ? found : null);
                if (wanted is null)
                {
                    return Problem(c, $"There is no single buffer named {c.Rest}");
                }

                here = wanted.Buffer;
            }

            foreach (var one in (all ? c.App.Conversations : [here]).SelectMany(b => b.Parts.Append(b)).ToList())
            {
                one.Clear();
            }

            c.App.Announcer.Speak(all ? "All cleared" : c.Rest.Length > 0 ? $"{here.Title} cleared" : "Cleared");
            return Yes;
        }),
        new("ftts", "[on, off, here or background]", "Turns all speech on or off. With here, only for this buffer, and with background, only while AppleCat is in the background", c =>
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
        new("speech", "[CHANNEL] [on or off]", "Turns speech on or off for this buffer or another. Mentions are still spoken", c =>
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
        new("bouncer", "[list, add [-name NAME] [-import] [OPTIONS] ADDRESS [PORT] [PASSWORD], modify [OPTIONS] NAME, remove [-yes] NAME, use, on, off, import or logout NAME, login NAME ACCOUNT PASSWORD, "
            + "trust NAME FINGERPRINT or none, commands NAME COMMAND; COMMAND, away NAME on or off, channel [list, or modify [-relay, -reattach or -detach WHAT] [-after TIME] [-buffer LINES] [CHANNEL]], "
            + "certificate [add, list or remove FINGERPRINT], user [list, add [-admin] NAME PASSWORD, remove [-yes] NAME, or on or off NAME], notice TEXT, or status]",
            "Lists, adds, changes or removes the networks of soju or ZNC, and looks after its channels and users", Bouncer),
        new("soundprofile", "[NAME, save NAME, rename OLD NEW or remove NAME]", "Lists the sound profiles, chooses which sounds are on, or saves the ones that are as your own profile", SoundProfileOf),
        new("soundtheme", "[NAME, default, add FILE or FOLDER, remove NAME, new FOLDER, check [FOLDER], pack FOLDER [FILE], save [-author NAME] NAME [FILE], or play [-theme NAME] [SOUND]]", "Lists your sound themes, chooses one or adds one, and helps to make one. save makes one of the sounds that you have now", SoundThemeOf),
        new("colortheme", "[NAME, default, show NAME, day NAME, night NAME, save NAME, add FILE, export NAME [FILE] or remove NAME]", "Lists the color themes, shows or chooses one, or keeps your colors as one", ColorThemeOf),
        new("colors", "[-all, or -reset [-yes]]", "Shows the colors for messages with their numbers, or puts the colors that you chose for AppleCat back", ColorsOf),
        new("certificate", "[make, add, or trust [FINGERPRINT or none]]", "Shows your certificate for this network, makes one, has your account take it as a login, or trusts the server's", Certificate, "cert"),
        new("bouncerserv", "COMMAND", "Sends a command to soju", c => c.Rest.Length == 0 ? Usage(c, "bouncerserv")
            : ToBouncer(c, BouncerKind.Soju, SojuCommands.Service), "soju"),
        new("znc", "COMMAND", "Sends a command to ZNC", c => c.Rest.Length == 0 ? Usage(c, "znc")
            : ToBouncer(c, BouncerKind.Znc, "*status")),
        .. PeopleCommands(),
        .. MessageCommands(),
        .. ShortCommands(),
        .. ScrollbackCommands(),
        .. KeptCommands(),
        .. LogImportCommands(),
        .. ToolCommands(),
        .. PresetCommands(),
        .. ProgramCommands(),
        .. DebugCommands(),
        .. AlertCommands(),
    ];

    private static readonly ImmutableDictionary<string, Command> ByName = All
        .SelectMany(c => c.Aliases.Prepend(c.Name).Select(n => (Name: n, Command: c)))
        .ToImmutableDictionary(c => c.Name, c => c.Command, StringComparer.OrdinalIgnoreCase);

    /// <summary>A command by its name or another name for it. What the interface can do comes last, and of that first what scripts and plugins put there, which can be told what it is for.</summary>
    public static Command? Find(ChatApp app, string name) => app.Extensions.FindCommand(name) ?? OwnCommand(app, name)
        ?? (app.Extensions.Actions.Concat(ActionsOf(app)).FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } action
            ? new Command(action.Name, action.RunOn is null ? "" : action.Place switch { ActionPlace.Message => "[NUMBER]", ActionPlace.Nick => "[NICK]", _ => "" }, action.About, c => Act(c, action)) { IsForShown = action.RunOn is null } : null);

    /// <summary>
    /// Does what is in a menu. What is in that of messages or nicks can be told which one: the last message
    /// or any by its number, as with /view, or a nick. That is how a terminal has it, without menus.
    /// </summary>
    private static Task<bool> Act(CommandCall c, ClientAction action)
    {
        // Their menus have nothing of scripts there either.
        if (action is { RunOn: not null, Place: ActionPlace.Message or ActionPlace.Nick or ActionPlace.Conversation } && c.Network.IsHiddenFromScripts(c.Conversation.Name))
        {
            return Problem(c, "Scripts can't see this buffer");
        }

        if (action.RunOn is null && action.RunForCommandAsync is { } run)
        {
            return RunForCommandAsync(c, run);
        }

        if (action.RunOn is not { } runOn || action.Place is not (ActionPlace.Message or ActionPlace.Nick))
        {
            return action.Run() ? Yes : Problem(c, "Not available now");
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
            if ((c.Rest.Length > 0 ? RecentMessages.At(c.Conversation, number) : c.Conversation.Buffer.Lines.LastOrDefault(l => l is { IsChat: true, IsDeleted: false })) is not { } message)
            {
                return Problem(c, c.Rest.Length > 0 ? $"There is no message {number} here" : "There is no message here");
            }

            on = new(c.Conversation, message.Sender, message);
        }

        return action.IsFor?.Invoke(on) != false && runOn(on) ? Yes : Problem(c, "Not available for this one");
    }

    private static async Task<bool> RunForCommandAsync(CommandCall c, Func<bool, Task<bool>> run) =>
        await run(c.App.IsHushed) || await Problem(c, "Not available now");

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
        .Concat(ActionsOf(app).Select(a => a.Name)).Distinct(StringComparer.OrdinalIgnoreCase).Order(NameOrder.Usual);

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
        text.Trim().Length == 0 ? Task.FromResult(false) : app.AsUserAsync(async () =>
        {
            var isDone = await ReadAsync(app, conversation, Meant(text, app.Preferences), replyTo);
            if (!isDone && IsCommand(text, app.Preferences))
            {
                app.CommandFailed();
            }

            return isDone;
        });

    /// <summary>
    /// What was typed, with a / where the user's own sign for commands is, as in .help. A sign that no
    /// letter follows, as in ..., is part of a message.
    /// </summary>
    public static string Meant(string text, Preferences preferences)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(preferences);
        return text.Length > 1 && text[0] != '/' && preferences.CommandMarks.Contains(text[0], StringComparison.Ordinal) && (char.IsLetter(text[1]) || (text[1] == '^' && text.Length > 2)) ? "/" + text[1..] : text;
    }

    /// <summary>Whether what was typed is a command, and not a message.</summary>
    public static bool IsCommand(string text, Preferences preferences) => Meant(text, preferences) is ['/', ..] meant && !meant.StartsWith("//", StringComparison.Ordinal);

    private static Task<bool> ReadAsync(ChatApp app, Conversation conversation, string text, ChatLine? replyTo) =>
        (Asks(conversation, text) || HasSecret(app, conversation, text) || IsHiddenFromScripts(conversation, text) ? text : app.Extensions.OnTyped(conversation, text)) is not { } changed ? Yes
        // What a script made of it is the script's, unless the user typed that setting themselves.
        : changed != text && !Options.Program.Any(o => o.IsForUser && text.Contains(o.Name, StringComparison.OrdinalIgnoreCase)) ? app.AsScriptAsync(() => DoTypedAsync(app, conversation, text, changed, replyTo))
        : DoTypedAsync(app, conversation, text, changed, replyTo);

    private static Task<bool> DoTypedAsync(ChatApp app, Conversation conversation, string text, string changed, ChatLine? replyTo) =>
        app.Preferences.ChecksCapsLock && conversation.IsTalk && IsShouted(text) ? ShoutAsync(app, conversation, changed, replyTo)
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

    private static Command? OwnCommand(ChatApp app, string name) =>
        ByName.GetValueOrDefault(name) is { } own && Needs.WhyNot(app, own.Name) is null ? own : null;

    /// <summary>Runs a command of AppleCat itself, even when the user has another command by that name.</summary>
    public static Task<bool> RunOwnAsync(ChatApp app, Conversation conversation, string name, string rest) =>
        RunOwnAsync(app, conversation, name, rest, null);

    internal static Task<bool> RunOwnAsync(ChatApp app, Conversation conversation, string name, string rest, Extension? owner)
    {
        var text = $"/{name} {rest}";
        var own = owner is not null && !HasSecret(app, conversation, text) && !IsHiddenFromScripts(conversation, text)
            ? app.Extensions.FindCommand(name, owner) : null;
        return RunCommandAsync(app, conversation, name, rest, own ?? OwnCommand(app, name));
    }

    /// <summary>
    /// Whether what was typed has a password in it: a login, a server or bouncer command, or a
    /// channel's key. Scripts don't see it then, and it isn't remembered for the Up key.
    /// </summary>
    public static bool HasSecret(ChatApp app, Conversation conversation, string text) => HasSecret(app, conversation, Meant(text.Trim(), app.Preferences), 0);

    /// <summary>
    /// Fills in the variables of a command that was written down before, such as one for keys. One
    /// with a password stays as it is, which can have a $ in it.
    /// </summary>
    internal static string FillTyped(string text, Conversation where) => HasSecret(text) ? text : Ready(where, Variables.FillMarked(text, where.Network, where));

    /// <summary>The same for a command that asks the bot of a channel for something, with $0 for its nick.</summary>
    internal static string FillNick(string text, string nick, Conversation where) => Ready(where, text.Replace("$0", ExecValues.Put("$0", nick), StringComparison.Ordinal));

    private static string Ready(Conversation where, string filled) => Ready(where, filled, ExecValues.Settle(filled), []);

    /// <summary>
    /// A command that was filled in, ready to be run. Where it starts a program, what the variables stand for stays
    /// marked, so that /exec knows it from what the user wrote. Everywhere else it is only text.
    /// </summary>
    private static string Ready(Conversation where, string marked, string settled, ImmutableHashSet<string> within)
    {
        if (!ExecValues.HasAny(marked))
        {
            return settled;
        }

        if (!StartsProgram(where, marked, within))
        {
            // The command itself can't come from a variable when it starts a program. Marked, it is no command.
            return StartsProgram(where, settled, within) ? marked : settled;
        }

        var name = CommandCall.Split(Bare(Meant(marked.Trim(), where.Network.App.Preferences))[1..]).First.ToUpperInvariant();
        if (name is "ALIAS" or "BIND" or "NETWORK" or "SERVER" or "CHANNEL")
        {
            // It is kept, and filled in when it runs.
            return ExecValues.Unfill(marked);
        }

        // What comes before the command in it, such as the seconds of a timer, is for AppleCat.
        return Inner(marked) is { } inner && marked.LastIndexOf(inner, StringComparison.Ordinal) is > 0 and var at ? ExecValues.SettleWords(marked[..at]) + marked[at..] : marked;
    }

    /// <summary>Whether a command comes to /exec in the end, also through aliases and through commands that run others.</summary>
    private static bool StartsProgram(Conversation where, string text, ImmutableHashSet<string> within)
    {
        var app = where.Network.App;
        text = Bare(Meant(text.Trim(), app.Preferences));
        if (text is not ['/', not '/', ..])
        {
            return false;
        }

        var (name, rest) = CommandCall.Split(text[1..]);
        if (!within.Contains(name.ToUpperInvariant()) && app.Settings.Aliases.FirstOrDefault(a => a.Key.Equals(name, StringComparison.OrdinalIgnoreCase)) is { Key: not null } alias)
        {
            return SplitCommands(alias.Value ?? "").Any(p => StartsProgram(where, "/" + Fill(p, rest, where).Trim().TrimStart('/'), within.Add(name.ToUpperInvariant())));
        }

        if (name.Equals("exec", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Those of scripts and the like can have a command anywhere.
        var isOther = name.Equals("channel", StringComparison.OrdinalIgnoreCase) || app.Extensions.FindCommand(name) is not null;
        var inner = isOther ? InnerCommand().Matches(rest).Select(m => rest[m.Index..].TrimStart()) : Inner(text) is { } one ? SplitCommands(one) : [];
        return inner.Any(i => StartsProgram(where, "/" + i.TrimStart('/'), within));
    }

    [GeneratedRegex(@"(?:^|[\s;])/(?=\S)")]
    private static partial Regex InnerCommand();

    /// <summary>Does what keys were set to do.</summary>
    public static Task<bool> KeyedAsync(ChatApp app, Conversation where, string command)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(command);
        return app.DoKeptAsync(command, () => DoKeyedAsync(app, where, command));
    }

    private static async Task<bool> DoKeyedAsync(ChatApp app, Conversation where, string command)
    {
        // Several go one after the other. A ; that no command follows belongs to the text.
        var isDone = true;
        foreach (var one in NextCommand().Split(command))
        {
            await app.Extensions.PrepareAsync(one);
            isDone &= await TypedAsync(app, where, FillTyped(one, where));
        }

        return isDone;
    }

    [GeneratedRegex(@"\s*;\s*(?=/)")]
    private static partial Regex NextCommand();

    /// <summary>A command without the ^ in front that hides what comes of it.</summary>
    internal static string Bare(string text) =>
        text.StartsWith("/^", StringComparison.Ordinal) ? "/" + text[2..].TrimStart('/') : text.StartsWith('^') ? text[1..] : text;

    /// <summary>The same for a command of the user's own, for whatever network. It may be BitlBee, where passwords are told to root.</summary>
    public static bool HasSecret(string body) => HasSecret(body, null);

    /// <param name="body">The command, or several with ; between them.</param>
    /// <param name="service">What the service for logging in is called on the network, if it has a name of its own.</param>
    internal static bool HasSecret(string body, string? service) =>
        SplitCommands(body).Select(Bare).Any(p => IsKeyCommand(p) || (Inner(p) is { } inner && HasSecret(inner, service)) || LineRedactor.HasSecret(ChatNetwork.ConnectLine(Places().Replace(p, "")), service, isBitlBee: true));

    /// <summary>It is said in an encrypted conversation, or to one, as with /msg.</summary>
    private static bool IsHiddenFromScripts(Conversation conversation, string text) =>
        conversation.Network.IsHiddenFromScripts(conversation.Name)
        || (text.StartsWith('/') && conversation.Network.IsHiddenFromScripts(CommandCall.Split(CommandCall.Split(text).After).First));

    private static bool HasSecret(ChatApp app, Conversation conversation, string text, int depth)
    {
        text = text.StartsWith("/^", StringComparison.Ordinal) ? Bare(text) : text;
        if (text.Length == 0 || text[0] != '/' || text.StartsWith("//", StringComparison.Ordinal))
        {
            return conversation.IsTalk && conversation.Network.WithoutPassword(conversation.Name, text) != text;
        }

        var (name, rest) = CommandCall.Split(text[1..]);
        if (depth < 5 && app.Settings.Aliases.FirstOrDefault(a => a.Key.Equals(name, StringComparison.OrdinalIgnoreCase)) is { Key: not null } alias)
        {
            return SplitCommands(alias.Value ?? "").Any(p => HasSecret(app, conversation, "/" + ExecValues.Settle(Fill(p, rest, conversation)).Trim().TrimStart('/'), depth + 1));
        }

        return IsKeyCommand(text) || IsSecretSetting(app, name, rest) || LineRedactor.HasSecret(ChatNetwork.ConnectLine(text), conversation.Network.NickServTarget, conversation.Network.IsBitlBee)
            || (Inner(text) is { } inner && (HasSecret(inner) || (depth < 5 && HasSecret(app, conversation, "/" + inner.TrimStart('/'), depth + 1))));
    }

    /// <summary>A password or key of an extension, with as much of its name as /set needs.</summary>
    private static bool IsSecretSetting(ChatApp app, string command, string rest)
    {
        if (!command.Equals("set", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var (setting, value) = CommandCall.Split(WithoutEntryOption(rest));
        return value.Length > 0 && Options.Find(Options.All(app), setting).Any(o => o.IsSecret);
    }

    /// <summary>The same for a password or key of the program's own, for which nothing has to be loaded.</summary>
    private static bool IsOwnSecret(string set)
    {
        var (setting, value) = CommandCall.Split(set);
        return value.Length > 0 && setting.Length > 0 && Options.Find(Options.WithSecrets, setting).Any(o => o.IsSecret);
    }

    /// <summary>What is run by a command that runs others, or null.</summary>
    internal static string? Inner(string text)
    {
        var (name, rest) = CommandCall.Split(text.Trim().TrimStart('/'));
        if (name.ToUpperInvariant() is "NETWORK" or "SERVER")
        {
            return CommandsSet(rest) is { Length: > 0 } commands ? commands : null;
        }

        var skipped = name.ToUpperInvariant() switch
        {
            "ALLCHAN" or "ALLSERV" => 0,
            "ALIAS" or "BIND" or "FOREACH" => 1,
            "TIMER" => 3,
            "DEBUG" when CommandCall.Split(rest).First.Equals("time", StringComparison.OrdinalIgnoreCase) => 1,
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
    // Those that are ordinary words too, as in "go home", need a channel with them.
    [GeneratedRegex(@"^\s*(?:(?:op|halfop|voice|ident)\s+(?:[#&]\S+\s+)?[^#&\s]\S*(?:\s+[#&]\S+)?|(?:invite|key|unban|go|up|access)\s+(?:[#&]\S+\s+[^#&\s]\S*|[^#&\s]\S*\s+[#&]\S+))\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex BotSecret();

    private static bool IsKeyCommand(string text) => CommandCall.Split(text.Trim().TrimStart('/')) is { After.Length: > 0 } call
        && (call.First.ToUpperInvariant() is "SETKEY" or "KEY" or "DIE" or "RESTART"
            || IsForBot(text)
            || (call.First.Equals("set", StringComparison.OrdinalIgnoreCase) && WithoutEntryOption(call.After) is var set && (ExtensionSecret().IsMatch(set) || IsOwnSecret(set)))
            || (!ByName.ContainsKey(call.First) && CommandCall.Split(call.After) is { After.Length: > 0 } key && key.First.Equals("signin", StringComparison.OrdinalIgnoreCase))
            || (call.First.ToUpperInvariant() is "SERVER" or "NETWORK" or "CHANNEL" && HasNetworkSecret(call.First.ToLowerInvariant(), call.After))
            || (call.First.Equals("connect", StringComparison.OrdinalIgnoreCase) && HasConnectSecret(call.After))
            || (call.First.Equals("bouncer", StringComparison.OrdinalIgnoreCase) && HasBouncerSecret(call.After))
            || (call.First.Equals("backup", StringComparison.OrdinalIgnoreCase) && HasBackupPassword(call.After))
            || (call.First.Equals("export", StringComparison.OrdinalIgnoreCase) && HasExportPassword(call.After))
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
            return Say(conversation, ExecValues.Settle(text[0] == '/' ? text[1..] : text), replyTo);
        }

        var (name, rest) = CommandCall.Split(text[1..]);

        // One that the user made goes first. Inside itself, the name means AppleCat's own command.
        if (AliasBody(app, name, within) is { } body)
        {
            return app.DoKeptAsync(body, () => RunAliasAsync(app, conversation, body, rest, within.Add(name.ToUpperInvariant())));
        }

        // A script's command by the name of one of AppleCat's would get to see passwords.
        var isHidden = HasSecret(app, conversation, text) || IsHiddenFromScripts(conversation, text);
        var command = (isHidden ? ByName.GetValueOrDefault(name) : null) ?? Find(app, name);
        if (command is null && app.Preferences.HasNumberCommands && rest.Length == 0 && name.Length is > 0 and < 4 && name.All(char.IsAsciiDigit))
        {
            return RunAsync(app, conversation, "/buffer " + name, null, within);
        }

        return RunCommandAsync(app, conversation, name, rest, command);
    }

    private static async Task<bool> RunCommandAsync(ChatApp app, Conversation conversation, string name, string rest, Command? command)
    {
        if (command is null)
        {
            app.Reply(conversation, NotHere(app, name) ?? $"There is no command {Wording.Shorten(ExecValues.Settle(name), 30)}. To send it as a message, start with //");
            return false;
        }

        if (app.IsTrial && !IsForTrial(command.Name) && !app.Extensions.Commands.Any(c => c.Command == command))
        {
            app.Reply(conversation, $"/{command.Name} isn't there in a trial");
            return false;
        }

        if (app.IsScriptActing && command.Name == "backup" && CommandCall.Split(rest).First.Equals("restore", StringComparison.OrdinalIgnoreCase))
        {
            // It has all settings in it, also those that no script may change.
            app.Reply(conversation, "Only the user can bring a backup back: /backup restore, with the name of the file");
            return false;
        }

        var call = new CommandCall(app, conversation, rest);
        Task<bool> Do() => app.DoAsync(call, command.Run);
        try
        {
            return await (ChatApp.KeepsCommands(command.Name) ? app.KeepingAsync(rest, Do) : Do());
        }
        catch (HistoryException e)
        {
            return await Problem(call, "The history can't be read: " + e.Message);
        }
    }

    /// <summary>What to say about one of AppleCat's commands that this program doesn't have.</summary>
    private static string? NotHere(ChatApp app, string name) => ByName.GetValueOrDefault(name) is { } command && Needs.WhyNot(app, command.Name) is { } why ? "/" + why : null;

    private static string? AliasBody(ChatApp app, string name, ImmutableHashSet<string> within)
    {
        if (within.Contains(name.ToUpperInvariant())
            || app.Settings.Aliases.FirstOrDefault(a => a.Key.Equals(name, StringComparison.OrdinalIgnoreCase)) is not { Key: not null } alias)
        {
            return null;
        }

        // A script's command goes before a short name that only came with AppleCat.
        return DefaultAliases.Has(alias.Key, alias.Value) && app.Extensions.Commands.Any(c => c.Command.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            ? null : alias.Value ?? "";
    }

    private static string AliasPart(string part, string rest, Conversation conversation, ImmutableHashSet<string> within)
    {
        // A command that begins with a variable can have a / of its own.
        var filled = Fill(part, rest, conversation);
        return Ready(conversation, "/" + filled.Trim().TrimStart('/'), "/" + ExecValues.Settle(filled).Trim().TrimStart('/'), within);
    }

    private static async Task<bool> RunAliasAsync(ChatApp app, Conversation conversation, string body, string rest, ImmutableHashSet<string> within)
    {
        // What was typed after the name is put in last, so that a ; in it is only text.
        foreach (var part in SplitCommands(body))
        {
            await app.Extensions.PrepareAsync(part);
            var command = AliasPart(part, rest, conversation, within);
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

    /// <summary>Puts what was typed into an alias, and the variables in marks. Without a place for it, it goes at the end.</summary>
    private static string Fill(string part, string rest, Conversation conversation)
    {
        rest = rest.Trim();
        if (!part.Contains('$', StringComparison.Ordinal))
        {
            return rest.Length > 0 ? $"{part} {rest}" : part;
        }

        var words = CommandCall.Words(ExecValues.InWords(rest));
        return Filled().Replace(part, m => m.Value switch
        {
            "$$" => "$",
            "$*" or "$0-" => rest,
            var name when char.IsAsciiLetter(name[1]) || name[1] == '{' => ExecValues.Put(name, Variables.Meaning(name, conversation.Network, conversation)),
            var place when place[^1] == '-' => string.Join(' ', words.Skip(int.Parse(place.AsSpan(1..^1), CultureInfo.InvariantCulture))),
            var place => words.ElementAtOrDefault(int.Parse(place.AsSpan(1), CultureInfo.InvariantCulture)) ?? "",
        });
    }

    [GeneratedRegex(@"\$(?:\*|[0-9]-?)|" + Variables.NamePattern)]
    private static partial Regex Filled();

    /// <summary>Only the places for what is typed after an alias, to see what it says without any.</summary>
    [GeneratedRegex(@"\$(?:\$|\*|[CN]\b|[0-9]-?)")]
    private static partial Regex Places();

    /// <summary>What /wall sends, with $0 for the channel and $1- for the message.</summary>
    private static string WallText(string format, string channel, string text) => (format.Length == 0 ? "$1-" : format)
        .Replace("$1-", "\0", StringComparison.Ordinal).Replace("$0", channel, StringComparison.Ordinal).Replace("\0", text, StringComparison.Ordinal);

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

    /// <summary>Where a quiet is a kind of ban, those are picked out of the bans, with the numbers that /unmute takes.</summary>
    private static async Task<bool> Quiets(CommandCall c)
    {
        if (c.Network.Rules.QuietFor("a!*@*") is not { Mode: 'b' })
        {
            return await ListOf(c, 'q', "quiets");
        }

        if (c.TakeChannel().Channel is not { } name || c.Network.Find(name) is not { Kind: ConversationKind.Channel } channel)
        {
            return await Usage(c, "quiets");
        }

        if (await c.Network.FetchListAsync(channel, 'b') is not { } all)
        {
            return await Problem(c, $"The quiets of {name} didn't come");
        }

        channel.Numbered['b'] = all;
        var quiets = all.Where(e => BanMasks.IsQuiet(e.Mask)).ToList();
        foreach (var (index, entry) in quiets.Index())
        {
            Show(c, $"{index + 1}. {entry.Mask}" + (entry.SetBy is { } by ? $", by {IrcSource.Parse(by).Name}" : "") + (entry.SetAt is { } at ? $", {at.ToLocalTime():g}" : ""));
        }

        return await Answer(c, quiets.Count == 0 ? $"{name}: no quiets" : Listed(c, $"{name}: {Wording.Count(quiets.Count, "quiet", "quiets")}"));
    }

    private static Task<bool> ListOf(CommandCall c, char mode, string command) => c.TakeChannel().Channel is { } channel
        ? c.Network.SendAsync("MODE", channel, "+" + mode) : Usage(c, command);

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
        var answered = await conversation.Network.TryAsync(async () => count = await conversation.Network.LoadOlderAsync(conversation));
        if (answered && count < 0 && says)
        {
            app.Reply(conversation, "Older messages can't be read");
        }

        if (count >= 0 && says)
        {
            if (count == 0)
            {
                app.OwnSound(SoundEvent.Edge);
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
        var (word, second) = CommandCall.Split(c.Rest);
        var name = word.TrimStart('/');
        if (name.Length == 0)
        {
            return Ask(c, WindowRequest.Help);
        }

        if (second.Length > 0 && name.ToUpperInvariant() is "PLUGIN" or "SCRIPT")
        {
            return HelpOf(c, second, isPlugin: name.Equals("plugin", StringComparison.OrdinalIgnoreCase));
        }

        if (second.Length > 0 && name.ToUpperInvariant() is "SET" or "TOGGLE" or "NETWORK" or "CHANSET" && SettingHelp.For(c.App, second, c.Conversation, name) is { } asked)
        {
            return Tell(c, asked);
        }

        // Such as /help do not disturb.
        if (second.Length > 0 && SettingHelp.SubjectOf(c.App, c.Rest) is { } spaced)
        {
            name = spaced;
        }
        else if (second.Length > 0 && Help.Topic(c.Rest.Replace(' ', '_'), c.App) is { } topicOfWords)
        {
            name = topicOfWords.Name;
        }

        if (name.Equals("topics", StringComparison.OrdinalIgnoreCase))
        {
            var topics = Help.TopicsOf(c.App).Select(t => t.Name).ToList();
            var subjects = SettingSections.In(c.App).Where(s => c.App.Extensions.Find(s) is null).Except(topics, StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase);
            return Tell(c, ["Topics: " + string.Join(", ", topics), "Settings by subject: " + string.Join(", ", subjects), "For one of them, type /help and its name"]);
        }

        // What an alias stands for, and then the command, if it is only another name for one.
        var stands = c.App.Settings.Aliases.FirstOrDefault(a => a.Key.Equals(name, StringComparison.OrdinalIgnoreCase)) is { Key: { } alias, Value: var text }
            ? HasSecret(text) ? $"/{alias} is an alias with a password in it. " : $"/{alias} stands for {text}. " : "";
        name = DefaultAliases.NamedBy(c.App.Settings, name) ?? name;
        var command = Find(c.App, name);
        var topic = Help.Topic(name, c.App);
        var extension = c.App.Extensions.Find(name);
        if (extension is not null && command is null && topic is null)
        {
            return Tell(c, ExtensionHelp.Of(extension, c.Conversation));
        }

        var owner = command is null ? null : ExtensionHelp.OwnerOf(c.App, command);
        var subject = SettingHelp.SubjectOf(c.App, name) is { } about ? SettingHelp.Subject(c.App, about) : null;
        var setting = SettingHelp.For(c.App, name, c.Conversation);
        var isSubject = subject is not null && (setting is null || subject.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

        if (command is null && topic is null)
        {
            // In full, a name is the setting's, and "time" is only another word for timestamps.
            return isSubject ? TellSubject(c, subject!, setting is not null)
                : setting is not null ? Tell(c, setting)
                : stands.Length > 0 ? Answer(c, stands.TrimEnd())
                : Problem(c, NotHere(c.App, name) ?? NoHelp(c.App, name));
        }

        var first = command is null ? topic!.Title
            : $"{stands}/{command.Name} {command.Usage}".TrimEnd() + $". {command.About}" + (command.Aliases.Length > 0 ? $". Also /{string.Join(", /", command.Aliases)}" : "");
        var sections = new[] { command is null ? null : owner is null ? Help.For(command, c.App) : ExtensionHelp.OfCommand(owner, command), topic }.OfType<HelpSection>().ToList();
        var others = sections.SelectMany(s => s.SeeAlso).Distinct().Where(o => o != name && o != command?.Name && Needs.WhyNot(c.App, o) is null).ToList();
        List<string> more =
        [
            .. sections.SelectMany(s => s.Paragraphs.Select(Help.Plain).Concat(s.Examples.Select((e, i) => $"{(i == 0 ? "For example, " : "")}{e.Text}: {Help.Plain(e.About)}"))),
            .. subject is null ? (string[])[] : [$"In the settings, {subject.Title}", .. subject.Paragraphs.Select(Help.Plain), $"Settings for this: {string.Join(", ", subject.Examples.Select(e => e.Text))}. /help and the name of one tells about it"],
            .. setting is null ? (string[])[] : [$"There is a setting {name} too. /help set {name} tells about it"],
            .. others.Count == 0 ? (string[])[] : [$"See also /help {string.Join(", ", others.Select(o => ExtensionHelp.Asked(c.App, o)))}"],
            .. owner is null ? extension is null ? (string[])[] : [$"There is a {KindOf(extension)} {extension.Name} too. /help {KindOf(extension)} {extension.Name} tells about it"]
                : [$"It is from the {KindOf(owner)} {owner.Name}. /help {KindOf(owner)} {owner.Name} tells about its settings and all else"],
        ];
        return Tell(c, [first, .. more]);

        static string KindOf(Extension e) => e.IsPlugin ? "plugin" : "script";
    }

    /// <summary>All about a plugin or script, for /help plugin NAME and /plugin help NAME. Its commands come first when only a name is asked for.</summary>
    private static Task<bool> HelpOf(CommandCall c, string name, bool isPlugin)
    {
        var all = c.App.Extensions;
        if (all.Loaded.FirstOrDefault(e => e.IsPlugin == isPlugin && e.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } loaded)
        {
            return Tell(c, ExtensionHelp.Of(loaded, c.Conversation), $"{(isPlugin ? "plugin" : "script")} {loaded.Name}");
        }

        var kind = isPlugin ? "plugin" : "script";
        return Problem(c, all.Available(isPlugin).FirstOrDefault(n => n.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } known
            ? $"{known} isn't loaded, and only tells how it is used when it is. /{kind} load {known} loads it" : $"There is no {kind} {name}. /{kind} list has yours");
    }

    /// <summary>What /help says about something, or null when it knows nothing of that name.</summary>
    /// <param name="asked">What comes after /help.</param>
    internal static HelpText? HelpAbout(ChatApp app, Conversation where, string asked)
    {
        HelpText? found = null;
        _ = asked.Length == 0 ? Yes : HelpWith(new CommandCall(app, where, asked) { FindsHelp = text => found = text });
        return found;
    }

    /// <summary>Help is always read in full.</summary>
    /// <param name="asked">What it is about, when that isn't what was typed.</param>
    /// <param name="linked">Names at the start of a line that have help of their own.</param>
    private static Task<bool> Tell(CommandCall c, IEnumerable<string> lines, string? asked = null, IEnumerable<string>? linked = null)
    {
        var client = c.App.Client is { OpensHelp: true } own && !c.App.IsHushed ? own : null;
        if (c.FindsHelp is not null || client is not null)
        {
            var text = new HelpText($"Help for {asked ?? c.Rest.TrimStart('/')}", [.. lines], name => HelpAbout(c.App, c.Conversation, name)) { Linked = (linked ?? []).ToHashSet() };
            c.FindsHelp?.Invoke(text);
            if (c.FindsHelp is not null || client!.ShowHelp(text))
            {
                return Yes;
            }

            lines = text.Lines;
        }

        foreach (var line in lines)
        {
            Show(c, line);
        }

        c.App.Announcer.Speak(Wording.Sentences(c.Listed));
        return Yes;
    }

    private static Task<bool> TellSubject(CommandCall c, HelpSection subject, bool isSetting) => Tell(c,
    [
        subject.Title,
        .. subject.Paragraphs.Select(Help.Plain),
        "/help and the name of one of these settings tells more, and /set NAME VALUE changes it",
        .. subject.Examples.Select(e => $"{e.Text}: {Help.Plain(e.About)}"),
        .. isSetting ? (string[])[$"/help set {subject.Name} is only about the setting {subject.Name}"] : [],
        .. subject.SeeAlso.IsEmpty ? (string[])[] : [$"See also /help {string.Join(", ", subject.SeeAlso)}"],
    ], linked: subject.Examples.Select(e => e.Text).Where(n => !n.EndsWith(".NAME", StringComparison.Ordinal)));

    /// <summary>What to say when nothing has that name: what has it somewhere in it.</summary>
    private static string NoHelp(ChatApp app, string word)
    {
        const int Most = 10;
        foreach (var isPlugin in (bool[])[true, false])
        {
            if (app.Extensions.Available(isPlugin).FirstOrDefault(n => n.Equals(word, StringComparison.OrdinalIgnoreCase)) is { } off)
            {
                var kind = isPlugin ? "plugin" : "script";
                var does = app.Extensions.InfoOf(off, isPlugin).About.TrimEnd('.');
                return $"The {kind} {off} isn't loaded. /{kind} load {off} loads it, and then it has help{(does.Length > 0 ? $". {does}" : "")}";
            }
        }

        var found = word.Length < 3 ? [] : SettingHelp.Find(app, word);
        return $"There is no command, setting or subject {Wording.Shorten(word, 30)}"
            + (found.Count == 0 ? "" : $". It is in these: {string.Join(", ", found.Take(Most))}{(found.Count > Most ? $", and {found.Count - Most} more" : "")}. Type /help and one of them");
    }

    /// <summary>
    /// What to say about lines that were listed: how many there are, and all of them unless that would
    /// take too long to hear, or what the user chose of that.
    /// </summary>
    private static string Listed(CommandCall c, string count, string where = "")
    {
        c.Count = count + where;

        // Where the user can't change it, one that was made in the other version doesn't count either.
        var preferences = Needs.WhyNot(c.App, "speech_list") is null ? c.App.Preferences : new();
        var spoken = preferences.SpokenList;
        return spoken == SpokenList.Off ? ""
            : spoken == SpokenList.Count || c.Listed.Count == 0 || c.Listed.Count > preferences.SpokenListLines || c.HasListedSecrets ? $"{count} listed{where}"
            : Wording.Sentences(spoken == SpokenList.Lines ? c.Listed : [c.Count, .. c.Listed]);
    }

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

        return await Answer(c, "Profile sent");
    }

    private static Task<bool> Answer(CommandCall c, string text)
    {
        if (c.FindsHelp is not null)
        {
            return Yes;
        }

        // What was listed is in the message list already, so only how many there are comes after it.
        c.App.Reply(c.Conversation, c.Count ?? text, c.Count is null ? null : text);
        c.Count = null;
        return Yes;
    }

    private static Task<bool> Problem(CommandCall c, string text)
    {
        if (c.FindsHelp is not null)
        {
            return Task.FromResult(false);
        }

        c.App.Unhush();
        c.App.Reply(c.Conversation, text);
        return Task.FromResult(false);
    }

    /// <summary>A command that takes no words after its name.</summary>
    private static Command Alone(string name, string about, Func<CommandCall, Task<bool>> run) =>
        new(name, "", about, c => c.Rest.Length == 0 ? run(c) : Problem(c, $"/{name} takes nothing after it"));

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
        c.Conversation.Buffer.Lines.LastOrDefault(l => l is { IsMention: true, IsChat: true })
        ?? c.Conversation.Buffer.Lines.LastOrDefault(l => l is { IsChat: true, IsOwn: false });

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
        var (isShared, rest) = TakeWindow(c.Rest);
        var words = CommandCall.Words(rest);
        var many = words.TakeWhile((w, i) => i == 0 || c.Network.Rules.IsChannel(w)).ToList();
        var channels = many.Count > 0 ? string.Join(',', many) : c.Network.LastInvitation;
        if (channels is null)
        {
            return await Usage(c, "join");
        }

        var keys = words.Length > many.Count ? words[many.Count].Split(',') : [];
        var group = channels.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select((n, i) => new ChannelToJoin(c.Network.Rules.IsChannel(n) ? n : "#" + n, i < keys.Length && keys[i].Length > 0 ? keys[i] : null))
            .DistinctBy(n => n.Name, c.Network.Names).ToList();

        if (isShared)
        {
            if (ChatApp.WhyNotShared(c.Conversation) is { } whyNot)
            {
                return await Problem(c, whyNot);
            }

            c.App.JoinsInto(c.Network, group.Select(g => g.Name), c.Conversation);
        }

        // Those that we are in only open, and the last of the others opens once we are in it.
        var others = group.FindAll(n => c.Network.Find(n.Name) is not { IsIn: true });
        if (others.Count < 2)
        {
            foreach (var channel in group)
            {
                await c.App.JoinAsync(c.Network, channel.Name, channel.Key);
            }

            return true;
        }

        if (group.FindLast(n => c.Network.Find(n.Name) is { IsIn: true }) is { } known)
        {
            await c.App.JoinAsync(c.Network, known.Name);
        }

        await c.App.JoinTogetherAsync(c.Network, [.. others]);
        return true;
    }

    private static async Task<bool> Part(CommandCall c)
    {
        var isKept = CommandCall.Split(c.Rest) is var (first, after) && first.Equals("-keep", StringComparison.OrdinalIgnoreCase);
        var (channel, reason) = isKept ? c.With(after).TakeChannel() : c.TakeChannel();
        var names = channel?.Split(',', StringSplitOptions.RemoveEmptyEntries).ToList() ?? [];
        while (names.Count > 0 && CommandCall.Split(reason) is { First.Length: > 0 } next && next.First.Split(',', StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } more
            && Array.TrueForAll(more, m => c.Network.Find(m) is { Kind: ConversationKind.Channel }))
        {
            names.AddRange(more);
            reason = next.After;
        }

        if (names.Count == 0)
        {
            return await Usage(c, "part");
        }

        if (names is [var only] && c.Network.Find(only) is null)
        {
            return await Problem(c, $"You aren't in {only}");
        }

        // Only channels: a list can have a nick in it too, and that would close a private chat for good.
        var wrong = names.Distinct(c.Network.Names).Where(n => c.Network.Find(n) is not { Kind: ConversationKind.Channel }).ToList();
        foreach (var where in names.Distinct(c.Network.Names).Select(c.Network.Find).OfType<Conversation>().Where(w => w.Kind == ConversationKind.Channel).ToList())
        {
            if (!await c.Network.LeaveAsync(where, reason, isKept ? true : null))
            {
                return false;
            }
        }

        return wrong.Count == 0 || await Problem(c, $"{Wording.Names(wrong)} {(wrong.Count == 1 ? "isn't a channel" : "aren't channels")} that you have here");
    }

    /// <summary>"-window" before a channel or nick opens it in this buffer, together with what is there.</summary>
    private static (bool IsShared, string After) TakeWindow(string text) =>
        CommandCall.Split(text) is var (first, after) && first.Equals("-window", StringComparison.OrdinalIgnoreCase) ? (true, after) : (false, text);

    private static async Task<bool> Query(CommandCall c)
    {
        var (isShared, rest) = TakeWindow(c.Rest);
        var (nick, text) = CommandCall.Split(rest);
        var nicks = nick.Split(',', StringSplitOptions.RemoveEmptyEntries);
        if (nicks.Length == 0 || Array.Exists(nicks, c.Network.Rules.IsChannel))
        {
            return await Usage(c, "query");
        }

        if (isShared && ChatApp.WhyNotShared(c.Conversation) is { } whyNot)
        {
            return await Problem(c, whyNot);
        }

        var sent = true;
        foreach (var name in nicks.Distinct(c.Network.Names))
        {
            var chat = c.Network.OpenChat(name);
            if (isShared)
            {
                c.App.Share(c.Conversation, chat);
            }

            c.App.Current = chat;
            sent &= text.Length == 0 || await c.Network.SayAsync(chat, text);
        }

        return sent;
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

                var off = ServerCapabilities.TurnedOff(network.Config);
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
                return await network.AskForCapabilitiesAsync([.. names.Select(n => n.TrimStart(':'))]);
            case "ON" or "OFF" when names.Length == 1:
                var isOn = what.Equals("on", StringComparison.OrdinalIgnoreCase);
                if (names[0].Equals("cap-notify", StringComparison.OrdinalIgnoreCase))
                {
                    return await Problem(c, "News of what the server offers is part of this connection. You can't turn off cap-notify");
                }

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

                // Also without anything to switch now, or it would come back with the next connection.
                network.RefreshSettings();
                string[] now = network.IsConnected ? [.. known.Names.Where(n => isOn ? network.OfferedCapabilities.ContainsKey(n) && !network.Capabilities.Contains(n) : network.Capabilities.Contains(n))] : [];
                var warning = !isOn && names[0].Equals("batch", StringComparison.OrdinalIgnoreCase) ? ". " + ServerCapabilities.WithoutBatch : "";
                if (now.Length == 0)
                {
                    return await Answer(c, $"AppleCat will {(isOn ? "ask for" : "leave out")} {names[0]} when connecting to {network.Title}{warning}");
                }

                return await network.AskForCapabilitiesAsync([.. now.Take(isOn ? 1 : now.Length).Select(n => isOn ? n : "-" + n)])
                    && await Answer(c, $"Asked the server to turn {(isOn ? "on" : "off")} {names[0]}{warning}");
            default:
                return await Usage(c, "cap");
        }
    }

    private static async Task<bool> Send(CommandCall c, MessageKind kind)
    {
        var (name, text) = CommandCall.Split(c.Rest);
        if (text.Length == 0)
        {
            return await Usage(c, kind == MessageKind.Notice ? "notice" : "msg");
        }

        if (name.Contains(',', StringComparison.Ordinal))
        {
            return await SendToAll(c, name.Split(',', StringSplitOptions.RemoveEmptyEntries), text, kind);
        }

        // What a script sends doesn't take the user anywhere.
        var isNew = c.App.IsUserActing && c.Network.Find(name) is null;
        c.Network.Wants(isNew ? name : null);
        var isDone = await c.Network.SayToAsync(name, text, kind, null);
        if (isNew && c.Network.Find(name) is { Kind: ConversationKind.Chat } chat)
        {
            c.Network.Wants(null);
            c.App.ChatOpened(chat);
        }

        return isDone;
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

    private static async Task<bool> Invite(CommandCall c)
    {
        var words = CommandCall.Words(c.Rest);
        if (words.Length == 0)
        {
            return await Invitations(c);
        }

        string? channel = c.Conversation.Kind == ConversationKind.Channel ? c.Conversation.Name : null;
        if (c.Network.Rules.IsChannel(words[^1]))
        {
            channel = words[^1];
            words = words[..^1];
        }

        var nicks = words.SelectMany(w => w.Split(',', StringSplitOptions.RemoveEmptyEntries)).Distinct(c.Network.Names).ToList();
        if (channel is null || nicks.Count == 0 || nicks.Exists(c.Network.Rules.IsChannel))
        {
            return await Usage(c, "invite");
        }

        foreach (var nick in nicks)
        {
            if (!await c.Network.SendAsync("INVITE", nick, channel))
            {
                return false;
            }
        }

        return true;
    }

    private static async Task<bool> Kick(CommandCall c)
    {
        var request = BanRequest.Read(c, hasReason: true, onlyYes: true);
        if (request.Wrong is { } wrong)
        {
            return await Problem(c, wrong);
        }

        var channel = request.Channel;
        var (nicks, reason) = TakeNicks(request.Rest);
        if (channel is null || nicks.Count == 0)
        {
            return await Usage(c, "kick");
        }

        if (await FittingAsync(c, channel, nicks, request.IsSure, "kick") is not { } fitting)
        {
            return false;
        }

        nicks = fitting;

        // One by one, since few servers take several at once.
        if (reason.Length == 0)
        {
            var where = c.Network.Find(channel);
            var people = nicks.Select(n => (Nick: n, Person: where?.FindPerson(n))).ToList();
            if (await c.Network.KickMessageAsync(where) is not { } usual)
            {
                return false;
            }

            if (where != c.Network.Find(channel) || people.Exists(p => p.Person != where?.FindPerson(p.Nick)))
            {
                return await Problem(c, "Nobody was kicked. The people in the channel changed while the message was being filled in");
            }

            reason = usual;
        }

        var isDone = true;
        foreach (var nick in nicks.Distinct(c.Network.Names))
        {
            isDone &= await (reason.Length == 0
                ? c.Network.SendAsync("KICK", channel, nick) : c.Network.SendAsync("KICK", channel, nick, ChatNetwork.OneLine(reason)));
        }

        return isDone;
    }

    /// <summary>
    /// The nicks, with those that a wildcard such as ann* stands for, but never the user's own. Null when
    /// nobody fits, or more than the user wants at once.
    /// </summary>
    private static async Task<List<string>?> FittingAsync(CommandCall c, string channel, IEnumerable<string> nicks, bool isSure, string command)
    {
        List<string> all = [];
        foreach (var nick in nicks)
        {
            if (!nick.AsSpan().ContainsAny('*', '?'))
            {
                all.Add(nick);
                continue;
            }

            var fitting = c.Network.Find(channel)?.People.Select(p => p.Nick)
                .Where(n => !c.Network.Names.Equals(n, c.Network.Nick) && BanMasks.Fits(nick + "!*@*", new UserInfo(n) { User = "x", Host = "x" }, c.Network.Rules.CaseMapping)).ToList() ?? [];
            if (fitting.Count == 0)
            {
                await Problem(c, $"Nobody in {channel} fits {nick}");
                return null;
            }

            var most = c.Network.Preferences.MostByWildcard;
            if (!isSure && most > 0 && fitting.Count > most)
            {
                await Problem(c, $"{nick} stands for {fitting.Count} people. /{command} -yes {c.Rest} does it anyway");
                return null;
            }

            all.AddRange(fitting);
        }

        return [.. all.Distinct(c.Network.Names)];
    }

    private static async Task<bool> Status(CommandCall c, char mode, bool isAdded)
    {
        var request = BanRequest.Read(c, onlyYes: true);
        if (request.Wrong is { } wrong)
        {
            return await Problem(c, wrong);
        }

        var channel = request.Channel;
        var nicks = CommandCall.Words(request.Rest);
        var command = (mode, isAdded) switch
        {
            ('o', true) => "op",
            ('o', false) => "deop",
            ('h', true) => "halfop",
            ('h', false) => "dehalfop",
            (_, true) => "voice",
            _ => "devoice",
        };
        if (channel is null || nicks.Length == 0)
        {
            return await Usage(c, command);
        }

        if (await FittingAsync(c, channel, nicks, request.IsSure, command) is not { } fitting)
        {
            return false;
        }

        var most = int.TryParse(c.Network.Rules.Tokens.GetValueOrDefault("MODES"), out var limit) && limit > 0 ? limit : 3;
        foreach (var group in fitting.Chunk(most))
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

        if (!isBridge && !c.Network.IsBridge(who))
        {
            return Problem(c, $"{who} isn't marked as a relay bot");
        }

        c.Network.SetBridge(who, isBridge);
        return Answer(c, isBridge ? $"{who} is marked as a relay bot. Its messages show who wrote them" : $"{who} is no longer marked as a relay bot");
    }

    private static Task<bool> Friend(CommandCall c, bool isFriend)
    {
        var nicks = c.Rest.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
        if (nicks.Length > 0)
        {
            if (!isFriend && Array.Find(nicks, n => !c.Network.Config.Friends.Contains(n, c.Network.Names)) is { } unknown)
            {
                return Problem(c, $"{unknown} isn't a friend");
            }

            c.Network.SetFriends(nicks, isFriend);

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
