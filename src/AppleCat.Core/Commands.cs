using System.Buffers;
using System.Collections.Immutable;
using System.Globalization;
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
public static class Commands
{
    public static ImmutableArray<Command> All { get; } =
    [
        new("help", "", "Lists the commands", c => Ask(c, WindowRequest.Help), "commands"),

        new("join", "CHANNEL [KEY]", "Joins a channel, or the one you were last invited to", Join, "j"),
        new("part", "[CHANNEL] [REASON]", "Leaves a channel and closes it", Part, "leave"),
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

        new("msg", "NAME MESSAGE", "Sends a message to a person or channel", c => Send(c, MessageKind.Message), "m", "tell"),
        new("me", "ACTION", "Says what you do", c => c.Conversation.Kind == ConversationKind.Server || c.Rest.Length == 0
            ? Usage(c, "me") : c.Network.SayAsync(c.Conversation, c.Rest, MessageKind.Action)),
        new("notice", "NAME MESSAGE", "Sends a notice", c => Send(c, MessageKind.Notice)),
        new("say", "MESSAGE", "Sends a message as it is, even with a slash in front", c => Say(c.Conversation, c.Rest, null)),
        new("reply", "MESSAGE", "Replies to the last message that mentions you, or the last one", c => Latest(c) is { MessageId: { } id }
            ? c.Rest.Length > 0 ? Say(c.Conversation, c.Rest, id) : Usage(c, "reply")
            : Problem(c, "There is nothing here to reply to"), "r"),
        new("react", "EMOJI", "Reacts to the last message", c => c.Rest.Length == 0 ? Usage(c, "react")
            : c.Conversation.Lines.LastOrDefault(l => l is { IsChat: true, IsOwn: false, MessageId: not null }) is { } line
                ? c.Network.ReactAsync(c.Conversation, line, CommandCall.Split(c.Rest).First)
                : Problem(c, "There is nothing here to react to")),
        new("cancel", "", "Takes back messages that are still waiting to be sent", c => c.Network.CancelSendingAsync()),

        new("topic", "[CHANNEL] [TOPIC]", "Says or changes the topic. A - alone removes it", Topic, "t"),
        new("names", "[CHANNEL]", "Asks again who is in the channel", c => c.TakeChannel().Channel is { } channel
            ? c.Network.SendAsync("NAMES", channel) : Usage(c, "names")),
        new("invite", "NICK [CHANNEL]", "Invites someone to a channel", c => CommandCall.Words(c.Rest) switch
        {
            [var nick, var channel, ..] => c.Network.SendAsync("INVITE", nick, channel),
            [var nick] when c.Conversation.Kind == ConversationKind.Channel => c.Network.SendAsync("INVITE", nick, c.Conversation.Name),
            _ => Usage(c, "invite"),
        }),
        new("kick", "[CHANNEL] NICK [REASON]", "Removes someone from the channel", c => Kick(c, bans: false), "k"),
        new("ban", "[CHANNEL] NICK OR MASK", "Bans someone from the channel", c => Ban(c, isAdded: true), "b"),
        new("unban", "[CHANNEL] NICK OR MASK", "Lifts a ban", c => Ban(c, isAdded: false)),
        new("kickban", "[CHANNEL] NICK [REASON]", "Bans someone and removes them", c => Kick(c, bans: true), "kb"),
        new("op", "[CHANNEL] NICK…", "Makes people operators", c => Status(c, 'o', true)),
        new("deop", "[CHANNEL] NICK…", "Takes operator away", c => Status(c, 'o', false)),
        new("halfop", "[CHANNEL] NICK…", "Makes people half operators", c => Status(c, 'h', true)),
        new("dehalfop", "[CHANNEL] NICK…", "Takes half operator away", c => Status(c, 'h', false)),
        new("voice", "[CHANNEL] NICK…", "Gives people voice", c => Status(c, 'v', true)),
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
        new("ignore", "[NICK OR MASK]", "Hides someone's messages, or lists who is ignored", c => Ignore(c, true)),
        new("unignore", "NICK OR MASK", "Shows their messages again", c => Ignore(c, false)),
        new("friend", "[NICK]", "Tells you when someone comes and goes, or lists friends", c => Friend(c, true)),
        new("unfriend", "NICK", "Stops telling you", c => Friend(c, false)),

        new("nick", "NICK", "Changes your nick", c => c.Rest.Length == 0 ? Usage(c, "nick")
            : c.Network.SendAsync(irc => irc.ChangeNickAsync(CommandCall.Split(c.Rest).First))),
        new("away", "[REASON]", "Says you are away, or that you are back", c => c.Rest.Length == 0
            ? c.Network.IsAway ? c.Network.SendAsync("AWAY") : c.Network.SendAsync("AWAY", "Away")
            : c.Network.SendAsync("AWAY", ChatNetwork.OneLine(c.Rest))),
        new("back", "", "Says you are back", c => c.Network.SendAsync("AWAY")),

        new("connect", "", "Connects to this network", async c =>
        {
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
        new("motd", "", "Asks for the server's message of the day", c => c.Network.SendAsync("MOTD")),
        new("raw", "LINE", "Sends a line of IRC as it is", Raw, "quote"),

        new("search", "[WORDS]", "Searches the history on this computer", c => Ask(c, WindowRequest.Search), "find"),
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
        new("notify", "everything, mentions, nothing or usual", "Chooses what you hear from this conversation", c =>
        {
            if (!Enum.TryParse<NoticeLevel>(c.Rest, ignoreCase: true, out var level) || int.TryParse(c.Rest, out _))
            {
                return Usage(c, "notify");
            }

            c.Conversation.Notices = level;
            c.App.Announcer.Answer($"{c.Conversation.Name}: {c.Rest.ToLowerInvariant()}");
            return Yes;
        }),

        Service("ns", "NickServ"),
        Service("cs", "ChanServ"),
        Service("ms", "MemoServ"),
        Service("hs", "HostServ"),
        Service("bs", "BotServ"),
        new("znc", "COMMAND", "Tells ZNC something", c => c.Rest.Length == 0 ? Usage(c, "znc")
            : c.Network.SendAsync(irc => irc.SayAsync("*status", c.Rest))),
    ];

    private static readonly ImmutableDictionary<string, Command> ByName = All
        .SelectMany(c => c.Aliases.Prepend(c.Name).Select(n => (Name: n, Command: c)))
        .ToImmutableDictionary(c => c.Name, c => c.Command, StringComparer.OrdinalIgnoreCase);

    private static readonly SearchValues<char> MaskSigns = SearchValues.Create("!@*?$~:");

    private static Task<bool> Yes => Task.FromResult(true);

    /// <summary>
    /// Does what was typed in the message box, and returns false when it couldn't be, so that the
    /// text can stay there.
    /// </summary>
    public static Task<bool> TypedAsync(ChatApp app, Conversation conversation, string text, string? replyTo = null)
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
        if (!ByName.TryGetValue(name, out var command))
        {
            app.Announcer.Answer($"There is no command {Wording.Shorten(name, 30)}");
            return Task.FromResult(false);
        }

        return command.Run(new CommandCall(app, conversation, rest));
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
        if (conversation.Kind == ConversationKind.Server)
        {
            conversation.Network.App.Announcer.Answer("Messages go to a channel or a person. Only commands work here");
            return Task.FromResult(false);
        }

        return text.Length == 0 ? Task.FromResult(false) : conversation.Network.SayAsync(conversation, text, replyTo: replyTo);
    }

    private static Command Service(string name, string service) =>
        new(name, "COMMAND", $"Tells {service} something", c => c.Rest.Length == 0
            ? Usage(c, name) : c.Network.SendAsync(irc => irc.SayAsync(service, c.Rest)));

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
        return text.Length == 0 ? Usage(c, kind == MessageKind.Notice ? "notice" : "msg") : c.Network.SendAsync(irc => irc.SayAsync(name, text, kind));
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

        return c.Network.SendAsync("TOPIC", channel, text == "-" ? "" : ChatNetwork.OneLine(text));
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
        var who = CommandCall.Split(c.Rest).First;
        if (who.Length > 0)
        {
            c.Network.SetIgnored(who, isIgnored);
            c.App.Announcer.Answer(isIgnored ? $"Ignoring {who}" : $"No longer ignoring {who}");
            return Yes;
        }

        return Tell(c, isIgnored, "unignore", "Ignored", c.Network.Config.Ignored);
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

        return c.Network.SendAsync(irc => irc.SendAsync(message));
    }
}
