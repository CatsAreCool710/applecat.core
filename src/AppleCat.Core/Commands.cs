// AppleCat, an accessible IRC client for Windows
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

    /// <summary>The same place, with other words.</summary>
    internal CommandCall With(string text) => new(app, conversation, text);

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
        new("help", "[COMMAND]", "Lists the commands, or says how to use one", c =>
        {
            var name = CommandCall.Split(c.Rest).First.TrimStart('/');
            return name.Length == 0 ? Ask(c, WindowRequest.Help)
                : Find(c.App, name) is { } command ? Answer(c, $"/{command.Name} {command.Usage}".TrimEnd() + $". {command.About}"
                    + (command.Aliases.Length > 0 ? $". Also /{string.Join(", /", command.Aliases)}" : ""))
                : Problem(c, $"There is no command {Wording.Shorten(name, 30)}");
        }, "commands"),

        new("join", "CHANNEL [KEY]", "Joins a channel, or the one you were last invited to", Join, "j"),
        new("part", "[CHANNEL] [REASON]", "Leaves a channel and closes it", Part, "leave", "p"),
        new("close", "", "Closes this conversation. A channel is left", async c =>
        {
            await c.Network.CloseAsync(c.Conversation);
            return true;
        }),
        new("query", "NICK [MESSAGE]", "Opens a private chat", Query, "q", "chat"),
        new("goto", "NAME", "Goes to a conversation", c =>
        {
            if (c.Rest.Length == 0 || c.App.Search(c.Rest) is not [{ } found, ..])
            {
                return Problem(c, "No conversation by that name");
            }

            c.App.Current = found;
            return Yes;
        }, "g", "switch"),
        new("window", "[NUMBER, OR WHAT TO DO]", "Goes to a window by number, or: new NAME [LEVELS], close, name NAME, level [LEVELS], "
            + "hidelevel [LEVELS], server [NETWORK or all], number N, goto NAME, last, next, prev, active, list", Window, "win"),
        .. SettingCommands(),
        .. EncryptionCommands(),
        .. ReplyCommands(),
        .. ExtensionCommands(),

        new("msg", "NAME MESSAGE", "Sends a message to a nick or channel", c => Send(c, MessageKind.Message), "m", "tell"),
        new("me", "ACTION", "Says what you do", c => !c.Conversation.IsTalk || c.Rest.Length == 0
            ? Usage(c, "me") : c.Network.SayAsync(c.Conversation, c.Rest, MessageKind.Action)),
        new("notice", "NAME MESSAGE", "Sends a notice", c => Send(c, MessageKind.Notice)),
        new("say", "MESSAGE", "Sends a message as it is, even with a slash in front", c => c.Rest.Length == 0 && c.Conversation.IsTalk ? Usage(c, "say") : Say(c.Conversation, c.Rest, null)),
        new("reply", "MESSAGE", "Replies to the last message that mentions you, or the last one", c => Latest(c) is { MessageId: { } id } line && ChatApp.ReplyPlace(c.Conversation, line) is { } where
            ? c.Rest.Length > 0 ? Say(where, c.Rest, id) : Usage(c, "reply")
            : Problem(c, "There is nothing here to reply to"), "r"),
        new("react", "EMOJI", "Reacts to the last message", c => c.Rest.Length == 0 ? Usage(c, "react")
            : c.Conversation.Lines.LastOrDefault(l => l is { IsChat: true, IsOwn: false, MessageId: not null }) is { } line
                ? c.Network.ReactAsync(c.Conversation, line, CommandCall.Split(c.Rest).First)
                : Problem(c, "There is nothing here to react to")),
        new("cancel", "", "Takes back messages that are still waiting to be sent", c => c.Network.CancelSendingAsync()),

        new("topic", "[CHANNEL] [TOPIC]", "Says or changes the topic. A - alone removes it", Topic, "t"),
        new("names", "[CHANNEL]", "Lists who is in the channel", c => c.TakeChannel().Channel is { } channel
            ? c.Network.ListPeopleAsync(channel) : Usage(c, "names"), "n"),
        new("cycle", "[CHANNEL] [REASON]", "Leaves a channel and joins it again", Cycle, "rejoin", "hop"),
        new("detach", "[CHANNEL]", "Leaves a channel here while your bouncer stays in it. Joining it again shows what you missed", c =>
            c.TakeChannel().Channel is { } channel ? c.Network.SendAsync(irc => irc.DetachAsync(channel)) : Usage(c, "detach")),
        new("knock", "CHANNEL [MESSAGE]", "Asks to be let into a channel", c =>
        {
            var (channel, text) = CommandCall.Split(c.Rest);
            return channel.Length == 0 ? Usage(c, "knock")
                : text.Length == 0 ? c.Network.SendAsync("KNOCK", channel) : c.Network.SendAsync("KNOCK", channel, ChatNetwork.OneLine(text));
        }),
        new("invite", "NICK [CHANNEL]", "Invites someone to a channel", c => CommandCall.Words(c.Rest) switch
        {
            [var nick, var channel, ..] => c.Network.SendAsync("INVITE", nick, channel),
            [var nick] when c.Conversation.Kind == ConversationKind.Channel => c.Network.SendAsync("INVITE", nick, c.Conversation.Name),
            _ => Usage(c, "invite"),
        }),
        new("kick", "[CHANNEL] NICK [REASON]", "Removes someone from the channel", c => Kick(c, bans: false), "k"),
        new("ban", "[CHANNEL] NICK OR MASK", "Bans someone from the channel", c => Ban(c, isAdded: true), "b"),
        new("bans", "[CHANNEL]", "Lists the bans of a channel", c => ListOf(c, 'b', "bans"), "banlist"),
        new("quiets", "[CHANNEL]", "Lists those who can't talk in a channel, on servers with quiets", c => ListOf(c, 'q', "quiets")),
        new("exceptions", "[CHANNEL]", "Lists who can come in despite a ban", c => ListOf(c, 'e', "exceptions")),
        new("unban", "[CHANNEL] NICK OR MASK", "Lifts a ban", c => Ban(c, isAdded: false)),
        new("kickban", "[CHANNEL] NICK [REASON]", "Bans someone and removes them", c => Kick(c, bans: true), "kb"),
        new("op", "[CHANNEL] NICK…", "Gives op (+o)", c => Status(c, 'o', true)),
        new("deop", "[CHANNEL] NICK…", "Takes operator away", c => Status(c, 'o', false), "dop"),
        new("halfop", "[CHANNEL] NICK…", "Gives halfop (+h)", c => Status(c, 'h', true)),
        new("dehalfop", "[CHANNEL] NICK…", "Takes half operator away", c => Status(c, 'h', false)),
        new("voice", "[CHANNEL] NICK…", "Gives voice (+v)", c => Status(c, 'v', true)),
        new("devoice", "[CHANNEL] NICK…", "Takes voice away", c => Status(c, 'v', false)),
        new("mode", "[NAME] [MODES]", "Says or changes modes", Mode),
        new("list", "", "Lists the network's channels", c => Ask(c, WindowRequest.ChannelList)),

        new("whois", "NICK", "Says what is known about someone", c => (c.Rest.Length > 0 ? CommandCall.Split(c.Rest).First
            : c.Conversation.Kind == ConversationKind.Chat ? c.Conversation.Name : null) is { } nick
                ? c.Network.WhoisAsync(nick) : Usage(c, "whois"), "w"),
        new("whowas", "NICK", "Says what is known about someone who left", c => c.Rest.Length > 0
            ? c.Network.SendAsync("WHOWAS", CommandCall.Split(c.Rest).First) : Usage(c, "whowas")),
        new("ctcp", "NICK COMMAND [TEXT]", "Asks someone's program something, such as VERSION or TIME", c =>
        {
            var (nick, rest) = CommandCall.Split(c.Rest);
            var (command, text) = CommandCall.Split(rest);
            return command.Length == 0 ? Usage(c, "ctcp")
                : c.Network.SendAsync("PRIVMSG", nick, $"\u0001{(command.ToUpperInvariant() + " " + ChatNetwork.OneLine(text)).TrimEnd()}\u0001");
        }),
        new("ping", "[NICK]", "Says how long someone's program takes to answer", c => Ctcp(c, "ping")),
        new("version", "[NICK]", "Asks which program someone uses", c => Ctcp(c, "version"), "ver"),
        new("time", "[NICK]", "Asks someone's program for the time there. Alone, asks the server", c =>
            c.Rest.Length == 0 && c.Conversation.Kind != ConversationKind.Chat ? c.Network.SendAsync("TIME") : Ctcp(c, "time")),
        new("who", "[MASK]", "Lists users, those here or by a mask", c => c.Rest.Length > 0
            ? c.Network.SendAsync("WHO", CommandCall.Words(c.Rest))
            : c.Conversation.IsTalk ? c.Network.SendAsync("WHO", c.Conversation.Name) : Usage(c, "who")),
        new("slap", "NICK", "Slaps someone around a bit with a large trout", c => !c.Conversation.IsTalk || c.Rest.Length == 0
            ? Usage(c, "slap") : c.Network.SayAsync(c.Conversation, $"slaps {c.Rest} around a bit with a large trout", MessageKind.Action)),
        new("ignore", "[NICK, MASK OR CHANNEL] [LEVELS] [-pattern TEXT]", "Hides someone's lines, or lists who is ignored", c => Ignore(c, true)),
        new("unignore", "NICK OR MASK", "Shows their messages again", c => Ignore(c, false)),
        new("bridge", "[NICK]", "Says that a bot passes on messages from another chat, so they show who said them, or lists such bots", c => Bridge(c, true)),
        new("unbridge", "NICK", "Says that it doesn't", c => Bridge(c, false)),
        new("friend", "[NICK]", "Tells you when someone comes and goes, or lists friends", c => Friend(c, true)),
        new("unfriend", "NICK", "Stops telling you", c => Friend(c, false)),

        new("nick", "NICK", "Changes your nick", c => c.Rest.Length == 0 ? Usage(c, "nick")
            : c.Network.SendAsync(irc => irc.ChangeNickAsync(CommandCall.Split(c.Rest).First))),
        new("away", "[REASON]", "Says you are away, or that you are back", c => c.Rest.Length == 0
            ? c.Network.IsAway ? c.Network.SendAsync("AWAY") : c.Network.SendAsync("AWAY", c.Network.AwayMessage)
            : c.Network.SendAsync("AWAY", ChatNetwork.OneLine(c.Rest))),
        new("back", "", "Says you are back", c => c.Network.SendAsync("AWAY")),

        new("connect", "[NETWORK]", "Connects to this network, or another of yours", async c =>
        {
            if (c.Rest.Length > 0)
            {
                return await Network(c.With("connect " + c.Rest));
            }

            await c.Network.ConnectAsync();
            return true;
        }),
        new("disconnect", "[REASON]", "Leaves this network", async c =>
        {
            await c.Network.DisconnectAsync(c.Rest.Length > 0 ? c.Rest : null);
            return true;
        }, "quit"),
        new("reconnect", "", "Leaves this network and comes back", async c =>
        {
            await c.Network.DisconnectAsync();
            await c.Network.ConnectAsync();
            return true;
        }),
        new("lag", "", "Says how fast the server answers", c =>
        {
            c.App.Announcer.Answer(c.Network.Lag is { } lag
                ? string.Create(CultureInfo.CurrentCulture, $"{lag.TotalMilliseconds:N0} milliseconds") : "Not known yet");
            return Yes;
        }),
        new("setname", "NAME", "Changes your real name, on servers that allow it", c => c.Rest.Length == 0
            ? Usage(c, "setname") : c.Network.SendAsync("SETNAME", ChatNetwork.OneLine(c.Rest))),
        new("lusers", "", "Asks how many users are on the network", c => c.Network.SendAsync("LUSERS")),
        new("motd", "", "Asks for the server's message of the day", c => c.Network.SendAsync("MOTD")),
        new("alias", "[NAME] [TEXT]", "Makes a command. $0 is the first word after it, $1- the second and all after, $* all, "
            + "$C the channel and $N your nick; a ; goes between commands. Alone, it lists them", Alias),
        new("unalias", "NAME", "Removes a command that you made", c =>
        {
            var name = c.Rest.TrimStart('/');
            return c.App.Settings.Aliases.Keys.FirstOrDefault(k => k.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } known
                && c.App.Settings.Aliases.Remove(known) ? Saved(c, $"/{known} is gone") : Problem(c, $"You have no command {name}");
        }),
        new("raw", "LINE", "Sends a line of IRC as it is", Raw, "quote"),

        new("search", "[WORDS]", "Searches the history on this computer", c => Ask(c, WindowRequest.Search)),
        new("history", "", "Gets older messages", async c =>
        {
            var count = await LoadOlderAsync(c.App, c.Conversation);
            return count >= 0;
        }),
        new("clear", "", "Clears what is on screen. The history stays", c =>
        {
            c.Conversation.Clear();
            c.App.Announcer.Answer("Cleared");
            return Yes;
        }),
        new("ftts", "[on, off, here or background]", "Turns all speech on or off. With here, only for this conversation, and with background, only while AppleCat is in the background", c =>
        {
            var p = c.App.Preferences;
            var word = c.Rest.ToUpperInvariant();
            if (word == "HERE")
            {
                c.Conversation.Speaks = !c.Conversation.Speaks;
                c.App.Announcer.Answer(c.Conversation.SpeechText);
                return Yes;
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
            c.App.Announcer.Answer(word == "BACKGROUND" ? $"Speech in the background {(p.SpeaksInBackground ? "on" : "off")}" : $"Speech {(p.Speaks ? "on" : "off")}");
            return Yes;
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

            c.App.Announcer.Answer(where.SpeechText);
            return Yes;
        }),
        new("login", "[ACCOUNT PASSWORD]", "Logs in to your account now, without connecting again. Alone, it uses the login that is set for the network", c =>
        {
            var (account, password) = CommandCall.Split(c.Rest);
            return account.Length == 0 ? c.Network.LogInAsync()
                : password.Length == 0 ? Usage(c, "login") : c.Network.LogInAsync(account, password);
        }),
        Service("ns", "NickServ"),
        Service("cs", "ChanServ"),
        Service("ms", "MemoServ"),
        Service("hs", "HostServ"),
        Service("bs", "BotServ"),
        new("bouncer", "[add host=ADDRESS name=NAME…, change NAME WHAT=VALUE… or remove NAME]",
            "Lists or changes the networks of soju or ZNC. Put quotes around a value with spaces", Bouncer),
        new("bouncerserv", "COMMAND", "Tells soju something", c => c.Rest.Length == 0 ? Usage(c, "bouncerserv")
            : c.Network.SayToAsync("BouncerServ", c.Rest, MessageKind.Message, null), "soju"),
        new("znc", "COMMAND", "Tells ZNC something", c => c.Rest.Length == 0 ? Usage(c, "znc")
            : c.Network.SayToAsync("*status", c.Rest, MessageKind.Message, null)),
        .. PeopleCommands(),
        .. ScrollbackCommands(),
        .. AlertCommands(),
    ];

    private static readonly ImmutableDictionary<string, Command> ByName = All
        .SelectMany(c => c.Aliases.Prepend(c.Name).Select(n => (Name: n, Command: c)))
        .ToImmutableDictionary(c => c.Name, c => c.Command, StringComparer.OrdinalIgnoreCase);

    /// <summary>A command by its name or another name for it. What the interface can do comes last.</summary>
    public static Command? Find(ChatApp app, string name) => app.Extensions.FindCommand(name) ?? ByName.GetValueOrDefault(name)
        ?? (ActionsOf(app).FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } action
            ? new Command(action.Name, "", action.About, c => action.Run() ? Yes : Problem(c, "That can't be done now")) : null);

    /// <summary>Everything that can be typed after a slash now, with the user's own commands.</summary>
    public static IEnumerable<string> Names(ChatApp app) => All.Select(c => c.Name).Concat(app.Settings.Aliases.Keys)
        .Concat(app.Extensions.Commands.Select(c => c.Command.Name))
        .Concat(ActionsOf(app).Select(a => a.Name)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase);

    /// <summary>What the interface can do, which has those of scripts in it. Without one, only theirs.</summary>
    private static IEnumerable<ClientAction> ActionsOf(ChatApp app) => app.Client?.Actions ?? app.Extensions.Actions;

    private static readonly SearchValues<char> MaskSigns = SearchValues.Create("!@*?$~:");

    private static Task<bool> Yes => Task.FromResult(true);

    /// <summary>
    /// Does what was typed in the message box, and returns false when it couldn't be, so that the
    /// text can stay there.
    /// </summary>
    public static Task<bool> TypedAsync(ChatApp app, Conversation conversation, string text, string? replyTo = null) =>
        text.Trim().Length == 0 ? Task.FromResult(false)
        : (Asks(conversation, text) || HasSecret(app, conversation, text) || IsHiddenFromScripts(conversation, text) ? text : app.Extensions.OnTyped(conversation, text)) is not { } changed ? Yes
        : RunAsync(app, conversation, changed, replyTo, []);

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

    /// <summary>The same for a command of the user's own.</summary>
    internal static bool HasSecret(string body) =>
        SplitCommands(body).Any(p => IsKeyCommand(p) || (Inner(p) is { } inner && HasSecret(inner)) || ChatNetwork.HasSecret(ChatNetwork.ConnectLine(Places().Replace(p, ""))));

    /// <summary>It is said in an encrypted conversation, or to one, as with /msg.</summary>
    private static bool IsHiddenFromScripts(Conversation conversation, string text) =>
        conversation.Network.IsHiddenFromScripts(conversation.Name)
        || (text.StartsWith('/') && conversation.Network.IsHiddenFromScripts(CommandCall.Split(CommandCall.Split(text).After).First));

    private static bool HasSecret(ChatApp app, Conversation conversation, string text, int depth)
    {
        if (text.Length == 0 || text[0] != '/' || text.StartsWith("//", StringComparison.Ordinal))
        {
            return conversation.IsTalk && ChatNetwork.HideSecret(conversation.Name, text) != text;
        }

        var (name, rest) = CommandCall.Split(text[1..]);
        if (depth < 5 && app.Settings.Aliases.FirstOrDefault(a => a.Key.Equals(name, StringComparison.OrdinalIgnoreCase)) is { Key: not null } alias)
        {
            return SplitCommands(alias.Value ?? "").Any(p => HasSecret(app, conversation, "/" + Fill(p, rest, conversation).Trim().TrimStart('/'), depth + 1));
        }

        return IsKeyCommand(text) || ChatNetwork.HasSecret(ChatNetwork.ConnectLine(text))
            || (Inner(text) is { } inner && (HasSecret(inner) || (depth < 5 && HasSecret(app, conversation, "/" + inner.TrimStart('/'), depth + 1))));
    }

    /// <summary>What is run by a command that runs others, or null.</summary>
    private static string? Inner(string text)
    {
        var (name, rest) = CommandCall.Split(text.Trim().TrimStart('/'));
        var skipped = name.ToUpperInvariant() switch
        {
            "ALLCHAN" or "ALLSERV" => 0,
            "ALIAS" => 1,
            "TIMER" => 3,
            _ => -1,
        };
        for (var i = 0; i < skipped; i++)
        {
            rest = CommandCall.Split(rest).After;
        }

        return skipped >= 0 && rest.Length > 0 ? rest : null;
    }

    private static bool IsKeyCommand(string text) => CommandCall.Split(text.Trim().TrimStart('/')) is { After.Length: > 0 } call
        && (call.First.ToUpperInvariant() is "SETKEY" or "KEY"
            || (call.First.Equals("bouncer", StringComparison.OrdinalIgnoreCase) && Values(call.After).Values.ContainsKey("pass"))
            || (call.First.Equals("otr", StringComparison.OrdinalIgnoreCase) && call.After.StartsWith("auth", StringComparison.OrdinalIgnoreCase)));

    private static Task<bool> RunAsync(ChatApp app, Conversation conversation, string text, string? replyTo, ImmutableHashSet<string> within)
    {
        text = text.TrimEnd();
        if (text.Trim().Length == 0)
        {
            return Task.FromResult(false);
        }

        if (text[0] != '/' || text.StartsWith("//", StringComparison.Ordinal))
        {
            return Say(conversation, text[0] == '/' ? text[1..] : text, replyTo);
        }

        var (name, rest) = CommandCall.Split(text[1..]);

        // One that the user made goes first. Inside itself, the name means AppleCat's own command.
        if (!within.Contains(name.ToUpperInvariant())
            && app.Settings.Aliases.FirstOrDefault(a => a.Key.Equals(name, StringComparison.OrdinalIgnoreCase)) is { Key: not null } alias)
        {
            return RunAliasAsync(app, conversation, alias.Value ?? "", rest, within.Add(name.ToUpperInvariant()));
        }

        // A script's command by the name of one of AppleCat's would get to see passwords.
        var isHidden = app.HidesFromScripts && (HasSecret(app, conversation, text) || IsHiddenFromScripts(conversation, text));
        if (((isHidden ? ByName.GetValueOrDefault(name) : null) ?? Find(app, name)) is not { } command)
        {
            app.Announcer.Answer($"There is no command {Wording.Shorten(name, 30)}");
            return Task.FromResult(false);
        }

        return command.Run(new CommandCall(app, conversation, rest));
    }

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
    private static IEnumerable<string> SplitCommands(string body) => body.Replace(";;", "\0", StringComparison.Ordinal)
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
            "$C" => conversation.Name,
            var name when char.IsAsciiLetter(name[1]) => Variables.ValueOf(name[1..], conversation.Network) ?? name,
            var place when place[^1] == '-' => string.Join(' ', words.Skip(int.Parse(place.AsSpan(1..^1), CultureInfo.InvariantCulture))),
            var place => words.ElementAtOrDefault(int.Parse(place.AsSpan(1), CultureInfo.InvariantCulture)) ?? "",
        });
    }

    [GeneratedRegex(@"\$(?:\$|\*|[0-9]-?|[A-Za-z]+\b)")]
    private static partial Regex Filled();

    /// <summary>Only the places for what is typed after an alias, to see what it says without any.</summary>
    [GeneratedRegex(@"\$(?:\$|\*|[CN]\b|[0-9]-?)")]
    private static partial Regex Places();

    private static Task<bool> Alias(CommandCall c)
    {
        var (name, body) = CommandCall.Split(c.Rest.TrimStart('/'));
        var aliases = c.App.Settings.Aliases;
        if (name.Length == 0)
        {
            foreach (var (known, text) in aliases.OrderBy(a => a.Key, StringComparer.OrdinalIgnoreCase))
            {
                Show(c, $"/{known}: {Shown(text)}");
            }

            return Answer(c, aliases.Count == 0 ? "No commands of your own" : $"{Wording.Count(aliases.Count, "command", "commands")} listed");
        }

        var old = aliases.Keys.FirstOrDefault(k => k.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (body.Length == 0)
        {
            return old is null ? Problem(c, $"You have no command {name}") : Answer(c, $"/{old}: {Shown(aliases[old])}");
        }

        if (old is not null)
        {
            aliases.Remove(old);
        }

        aliases[name] = body;
        return Saved(c, $"/{name}: {Shown(body)}");

        static string Shown(string body) => HasSecret(body) ? "has a password in it" : body;
    }

    private static Task<bool> Saved(CommandCall c, string text)
    {
        c.App.SaveSoon();
        return Answer(c, text);
    }

    /// <summary>Asks someone's program something. In a private chat, the other person's if nobody is named.</summary>
    private static Task<bool> Ctcp(CommandCall c, string command)
    {
        var nick = c.Rest.Length > 0 ? CommandCall.Split(c.Rest).First : c.Conversation.Kind == ConversationKind.Chat ? c.Conversation.Name : null;
        var text = command == "ping" ? " " + c.App.Clock.GetUtcNow().ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture) : "";
        return nick is null ? Usage(c, command) : c.Network.SendAsync("PRIVMSG", nick, $"\u0001{command.ToUpperInvariant()}{text}\u0001");
    }

    private static Task<bool> ListOf(CommandCall c, char mode, string command) => c.TakeChannel().Channel is { } channel
        ? c.Network.SendAsync("MODE", channel, "+" + mode) : Usage(c, command);

    private static async Task<bool> Bouncer(CommandCall c)
    {
        var (what, rest) = CommandCall.Split(c.Rest);
        var isZnc = c.Network.Config.Bouncer == BouncerKind.Znc;
        if (isZnc && !await c.Network.ListZncNetworksAsync(isAsked: true))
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

            return await Answer(c, networks.Count == 0 ? "No networks from a bouncer here" : $"{Wording.Count(networks.Count, "network", "networks")} listed");
        }

        if (what.Equals("add", StringComparison.OrdinalIgnoreCase))
        {
            var (values, left) = Values(rest);
            if (isZnc)
            {
                return left.Length == 0 && values.ContainsKey("name") && values.ContainsKey("host") ? await AddToZnc(c, values) : await Usage(c, "bouncer");
            }

            return left.Length == 0 && values.TryGetValue("host", out var host)
                ? await c.Network.SendAsync(irc => irc.AddBouncerNetworkAsync(values)) && await Answer(c, $"Added {values.GetValueOrDefault("name", host)}")
                : await Usage(c, "bouncer");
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
            app.Announcer.Answer(count == 0 ? "No older messages" : Wording.Count(count, "older message", "older messages"));
        }

        return count;
    }

    private static Task<bool> Say(Conversation conversation, string text, string? replyTo)
    {
        if (!conversation.IsTalk)
        {
            conversation.Network.App.Announcer.Answer("Messages go to a channel or a nick. Only commands work here");
            return Task.FromResult(false);
        }

        return text.Length == 0 ? Task.FromResult(false) : conversation.Network.SayAsync(conversation, text, replyTo: replyTo);
    }

    private static Command Service(string name, string service) =>
        new(name, "COMMAND", $"Tells {service} something", c => c.Rest.Length == 0
            ? Usage(c, name) : c.Network.SayToAsync(service, c.Rest, MessageKind.Message, null));

    private static Task<bool> Answer(CommandCall c, string text)
    {
        c.App.Announcer.Answer(text);
        return Yes;
    }

    private static Task<bool> Problem(CommandCall c, string text)
    {
        c.App.Announcer.Answer(text);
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

    private static ChatLine? Latest(CommandCall c) =>
        c.Conversation.Lines.LastOrDefault(l => l is { IsMention: true, MessageId: not null })
        ?? c.Conversation.Lines.LastOrDefault(l => l is { IsChat: true, IsOwn: false, MessageId: not null });

    private static async Task<bool> Join(CommandCall c)
    {
        var words = CommandCall.Words(c.Rest);
        var channels = words.Length > 0 ? words[0] : c.Network.LastInvitation;
        if (channels is null)
        {
            return await Usage(c, "join");
        }

        var keys = words.Length > 1 ? words[1].Split(',') : [];
        foreach (var (index, channel) in channels.Split(',', StringSplitOptions.RemoveEmptyEntries).Index())
        {
            await c.App.JoinAsync(c.Network, channel, index < keys.Length ? keys[index] : null);
        }

        return true;
    }

    private static async Task<bool> Part(CommandCall c)
    {
        var (channel, reason) = c.TakeChannel();
        if (channel is null || c.Network.Find(channel) is not { } where)
        {
            return await Usage(c, "part");
        }

        await c.Network.CloseAsync(where, reason);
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

    private static Task<bool> Send(CommandCall c, MessageKind kind)
    {
        var (name, text) = CommandCall.Split(c.Rest);
        return text.Length == 0 ? Usage(c, kind == MessageKind.Notice ? "notice" : "msg") : c.Network.SayToAsync(name, text, kind, null);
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

            c.App.Announcer.Answer(where.Topic.Length > 0 ? where.Topic : "No topic");
            return Yes;
        }

        return c.Network.SetTopicAsync(channel, text == "-" ? "" : text);
    }

    private static async Task<bool> Kick(CommandCall c, bool bans)
    {
        var (channel, rest) = c.TakeChannel();
        var (nick, reason) = CommandCall.Split(rest);
        if (channel is null || nick.Length == 0)
        {
            return await Usage(c, bans ? "kickban" : "kick");
        }

        if (bans && !await c.Network.SendAsync("MODE", channel, "+b", Mask(c.Network, channel, nick)))
        {
            return false;
        }

        reason = reason.Length > 0 ? reason : c.Network.KickMessage;
        return await (reason.Length == 0
            ? c.Network.SendAsync("KICK", channel, nick) : c.Network.SendAsync("KICK", channel, nick, ChatNetwork.OneLine(reason)));
    }

    private static Task<bool> Ban(CommandCall c, bool isAdded)
    {
        var (channel, rest) = c.TakeChannel();
        var who = CommandCall.Split(rest).First;
        return channel is null || who.Length == 0
            ? Usage(c, isAdded ? "ban" : "unban")
            : c.Network.SendAsync("MODE", channel, isAdded ? "+b" : "-b", Mask(c.Network, channel, who));
    }

    /// <summary>The address of someone in the channel, so that another nick doesn't let them back in.</summary>
    internal static string Mask(ChatNetwork network, string channel, string who)
    {
        // A mask already, or one of the server's own kinds, such as $a:account.
        if (who.AsSpan().ContainsAny(MaskSigns))
        {
            return who;
        }

        return network.Find(channel)?.FindPerson(who)?.Member.User.Host is { Length: > 0 } host ? $"*!*@{host}" : $"{who}!*@*";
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

    private static Task<bool> Ignore(CommandCall c, bool isIgnored)
    {
        var (who, what) = CommandCall.Split(c.Rest);
        if (who.Length == 0)
        {
            return Tell(c, isIgnored, "unignore", "Ignored", c.Network.Config.Ignored);
        }

        if (!isIgnored)
        {
            var wasThere = c.Network.HasIgnored(who);
            c.Network.SetIgnored(who, false);
            return Answer(c, wasThere ? $"No longer ignoring {who}" : $"{who} wasn't ignored");
        }

        var ignored = IgnoredLines.Read(c.Rest, out var wrong);
        if (wrong is not null)
        {
            return Problem(c, $"There is no level {wrong}");
        }

        if (ignored.Levels == Levels.None)
        {
            return Problem(c, "That leaves nothing to ignore");
        }

        c.Network.SetIgnored(who, true, what);
        return Answer(c, $"Ignoring {who}{((ignored.Levels & Levels.All) == Levels.All ? "" : ", " + LevelText.Write(ignored.Levels))}"
            + (ignored.Pattern.Length > 0 ? $", lines with {ignored.Pattern}" : ""));
    }

    private static Task<bool> Bridge(CommandCall c, bool isBridge)
    {
        var who = CommandCall.Split(c.Rest).First;
        if (who.Length == 0)
        {
            return Tell(c, isBridge, "unbridge", "Bridges", c.Network.Config.Bridges);
        }

        c.Network.SetBridge(who, isBridge);
        return Answer(c, isBridge ? $"{who} is a bridge" : $"{who} is no longer a bridge");
    }

    private static Task<bool> Friend(CommandCall c, bool isFriend)
    {
        var who = CommandCall.Split(c.Rest).First;
        if (who.Length > 0)
        {
            c.Network.SetFriend(who, isFriend);
            c.App.Announcer.Answer(isFriend ? $"{who} is a friend" : $"{who} is no longer a friend");
            return Yes;
        }

        return Tell(c, isFriend, "unfriend", "Friends", c.Network.Config.Friends);
    }

    private static Task<bool> Tell(CommandCall c, bool canList, string otherwise, string title, List<string> names)
    {
        if (!canList)
        {
            return Usage(c, otherwise);
        }

        c.App.Announcer.Answer($"{title}: {(names.Count == 0 ? "nobody" : string.Join(", ", names))}");
        return Yes;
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
