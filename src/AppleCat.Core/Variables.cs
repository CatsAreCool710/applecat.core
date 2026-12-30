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
using System.Text.RegularExpressions;
using AppleCat.Irc.Text;

namespace AppleCat.Core;

/// <summary>One of the variables. Some only mean something where there is a conversation, and not in a CTCP reply.</summary>
public sealed record Variable(string Name, string About, bool NeedsPlace = false);

/// <summary>
/// The variables in CTCP replies, in messages for leaving and the like, in aliases and for scripts,
/// such as $J for AppleCat's version. The program can add more, and so can scripts and plugins, whose
/// names begin with whose they are, such as $np.track.
/// </summary>
public static partial class Variables
{
    /// <summary>Each one and what it stands for.</summary>
    public static IReadOnlyList<Variable> All { get; } =
    [
        new("J", "AppleCat's version"), new("app", "AppleCat and its version"), new("running", "how long AppleCat has been running"),
        new("F", "when AppleCat was started"), new("K", "what commands start with, a slash"),
        new("N", "your nick"), new("Y", "your real name there"), new("account", "the account you are logged in to"),
        new("usermode", "your modes, such as +iw"), new("A", "your away message, while you are away"),
        new("network", "the network"), new("S", "its server"), new("lag", "the lag, as last measured"),
        new("R", "the version of the server's software"), new("connected", "how long you have been connected there"), new("bouncer", "the bouncer you are connected through, such as ZNC"),
        new("awaytime", "how long you have been away"),
        new("Z", "the date and time, in UTC through a proxy"), new("date", "the date"), new("day", "the day of the week"), new("time", "the time"),
        new("timezone", "your time zone"), new("locale", "your language, such as en-US"),

        new("C", "the channel or nick of the buffer", true), new("T", "the same", true), new("Q", "the nick you are in a private chat with", true),
        new("topic", "the channel's topic", true), new("M", "the channel's modes", true), new("users", "how many are in the channel", true),
        new("ops", "how many of them are ops", true), new("voices", "how many have voice", true), new("gone", "how many are known to be away", true),
        new("encryption", "how the buffer is encrypted", true),
        new("P", "your sign in the channel, such as @", true), new("window", "the buffer's number", true), new("L", "what is in the message box", true),
        new("address", "your address there, such as ann@example.org", true), new("idle", "how long you haven't used the computer", true),
        new("B", "the last message you sent", true), new("lasttold", "who you last sent a private message", true),
        new("lastmsg", "who last sent you a private message", true), new("lastspoke", "who last spoke in a channel", true),
        new("lastjoin", "who last joined a channel you are in", true), new("lastfriend", "the friend who last came online", true),
        new("I", "the channel you were last invited to", true), new("host", "your host there, such as example.org", true),
        new("unread", "how many messages you haven't read, everywhere", true), new("mentions", "how many of those mention you", true),
        new("channels", "how many channels you are in, everywhere", true), new("networks", "how many networks you are connected to", true),
        new("friends", "your friends who are online there", true),
    ];

    /// <summary>
    /// Fills them in. A name that isn't one stays as it is, and $$ is a dollar sign. ${name} is for
    /// where a letter follows.
    /// </summary>
    /// <param name="space">Whose text it is, such as np. Its own variables go without that there: $track is $np.track.</param>
    public static string Fill(string text, ChatNetwork network, Conversation? where = null, string? space = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(network);
        return Names().Replace(text, m => m.Value == "$$" ? "$" : Meaning(m.Value, network, where, space));
    }

    /// <summary>The same, with each value in a mark, for a command that may start a program.</summary>
    internal static string FillMarked(string text, ChatNetwork network, Conversation where) =>
        Names().Replace(text, m => m.Value == "$$" ? "$" : ExecValues.Put(m.Value, Meaning(m.Value, network, where)));

    /// <summary>What $name or ${name} in a text stands for, or the same again when it is none.</summary>
    internal static string Meaning(string found, ChatNetwork network, Conversation? where, string? space = null) =>
        ValueOf(NameIn(found), network, where, space) ?? BeforeDot(found, network, where, space) ?? found;

    /// <summary>What it is when the dot isn't part of the name, as in "I'm on $network.Bye".</summary>
    private static string? BeforeDot(string found, ChatNetwork network, Conversation? where, string? space) =>
        !found.StartsWith("${", StringComparison.Ordinal) && found.IndexOf('.', StringComparison.Ordinal) is > 0 and var dot && ValueOf(found[1..dot], network, where, space) is { } value ? value + found[dot..] : null;

    /// <summary>
    /// What would be said for a text such as "/me has $memory[, $battery]": filled in, without what
    /// is in [brackets] when a variable in it is empty.
    /// </summary>
    public static (string Text, bool IsAction) Compose(string text, ChatNetwork network, Conversation? where = null, string? space = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        var isAction = text.StartsWith("/me ", StringComparison.OrdinalIgnoreCase);
        return (Fill(WithoutEmpty(isAction ? text[4..] : text, network, where, space), network, where, space), isAction);
    }

    /// <summary>
    /// Leaves out what is in [brackets] when a variable in it is empty, and only the brackets when
    /// none is. The variables stay to be filled in, and so do brackets without any.
    /// </summary>
    internal static string WithoutEmpty(string text, ChatNetwork network, Conversation? where, string? space = null) => Groups().Replace(text, group =>
    {
        var values = Names().Matches(group.Value).Where(m => m.Value != "$$").Select(m => ValueOf(NameIn(m.Value), network, where, space) ?? BeforeDot(m.Value, network, where, space)).OfType<string>().ToList();
        return values.Count == 0 ? group.Value : values.Contains("") ? "" : group.Value[1..^1];
    });

    /// <summary>Try a letter for each variable. As in AwayNick, $N can have a suffix without braces.</summary>
    internal static string? WhyNotAwayNick(string text)
    {
        if (text.Length == 0)
        {
            return null;
        }

        if (text.Any(char.IsWhiteSpace))
        {
            return "A nick has no spaces";
        }

        var nick = Names().Replace(text.Replace("$N", "N", StringComparison.Ordinal),
            m => NameIn(m.Value).Split(':')[0] switch { "" => "$", "K" => "/", _ => "N" });
        return WhyNotNick(nick);
    }

    /// <summary>The values of variables can change between setting an away nick and using it.</summary>
    internal static string? WhyNotNick(string nick) =>
        nick.Length == 0 ? "The nick is empty"
            : char.IsAsciiDigit(nick[0]) || nick[0] == '-' ? "A nick can't start with a number or a dash"
            : nick.Any(c => char.IsControl(c) || (char.IsAscii(c) && !char.IsAsciiLetterOrDigit(c) && !@"-[]\~^_{}|`".Contains(c, StringComparison.Ordinal)))
                ? "Type a nick, such as $N|away" : null;

    /// <summary>The names in a text, without what says how to write them.</summary>
    internal static IEnumerable<string> NamesIn(string text) => Names().Matches(text).Where(m => m.Value != "$$").Select(m => NameIn(m.Value).Split(':')[0]);

    /// <summary>The name in $name or ${name}.</summary>
    internal static string NameIn(string found) => found.Trim('$', '{', '}');

    /// <summary>
    /// What one stands for, or null for a name that isn't one there. Without a conversation any
    /// thread may ask, as those of connections do for CTCP replies.
    /// </summary>
    internal static string? ValueOf(string name, ChatNetwork network, Conversation? where = null, string? space = null) =>
        name.Split(':', 2) is [var plain, var format] ? Formatted(plain, format, network, where, space) : Plain(name, network, where, space);

    /// <summary>
    /// One with how to write it, as in ${time:h:mm tt}, ${users:N0} or ${topic:40}: a format of .NET
    /// for a time or number, upper or lower, or how long it can be. One that doesn't fit changes nothing.
    /// </summary>
    private static string? Formatted(string name, string format, ChatNetwork network, Conversation? where, string? space)
    {
        if (Plain(name, network, where, space) is not { } value || value.Length == 0 || format.Length == 0)
        {
            return Plain(name, network, where, space);
        }

        if (format.All(char.IsAsciiDigit))
        {
            return int.TryParse(format, NumberStyles.None, CultureInfo.InvariantCulture, out var most) && most > 0 ? Wording.Shorten(value, most) : value;
        }

        DateTimeOffset? moment = name switch
        {
            "time" or "date" or "day" or "Z" => Now(network),
            "F" => Started(network),
            _ => null,
        };
        try
        {
            return moment is { } time ? time.ToString(format, Wording.PlainDates)
                : format.Equals("upper", StringComparison.OrdinalIgnoreCase) ? value.ToUpper(CultureInfo.CurrentCulture)
                : format.Equals("lower", StringComparison.OrdinalIgnoreCase) ? value.ToLower(CultureInfo.CurrentCulture)
                : decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var number) ? number.ToString(format, CultureInfo.CurrentCulture) : value;
        }
        catch (FormatException)
        {
            return value;
        }
    }

    /// <summary>The own ones of whoever wrote the text come first, so that a later version of AppleCat takes none away.</summary>
    private static string? Plain(string name, ChatNetwork network, Conversation? where, string? space) =>
        (space is null || name.Contains('.', StringComparison.Ordinal) ? null : network.App.AddedVariable($"{space}.{name}")) ?? Plain(name, network, where);

    private static string? Plain(string name, ChatNetwork network, Conversation? where) => name switch
    {
        "J" => ChatApp.Version,
        "app" => "AppleCat " + ChatApp.Version,
        "running" => Length(network.App.Clock.GetElapsedTime(network.App.StartedAt)),
        "F" => Started(network).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
        "K" => "/",
        "R" => network.ServerSoftware,
        "connected" => network.ConnectedFor is { } time ? Length(time) : "",
        "bouncer" => network.BouncerName,
        "awaytime" => network.OwnAway is { } away ? Length(network.App.Clock.GetUtcNow() - away.Since) : "",
        "day" => Now(network).ToString("dddd", CultureInfo.InvariantCulture),
        "N" => network.Nick,
        "Y" => network.Config.RealName is { Length: > 0 } name1 ? name1 : network.Nick,
        "account" => network.Account ?? "",
        "usermode" => network.OwnModes,
        "A" => network.IsAway ? network.AwayText : "",
        "network" => network.Title,
        "S" => network.Config.Host,
        "lag" => network.Lag is { } lag ? Wording.Lag(lag) : "",
        "Z" => Now(network).ToString(network.UsesProxy ? "ddd MMM dd HH:mm:ss yyyy 'UTC'" : "ddd MMM dd HH:mm:ss yyyy zzz", CultureInfo.InvariantCulture),
        "date" => Now(network).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        "time" => Now(network).ToString("HH:mm", CultureInfo.InvariantCulture),
        "timezone" => network.UsesProxy ? "UTC" : TimeZoneInfo.Local.Id,
        "locale" => CultureInfo.InstalledUICulture.Name,
        _ => (where is null ? null : ValueThere(name, network, where)) ?? network.App.AddedVariable(name),
    };

    private static string? ValueThere(string name, ChatNetwork network, Conversation where)
    {
        var isChannel = where.Kind == ConversationKind.Channel;
        return name switch
        {
            "C" or "T" => where.Kind == ConversationKind.Server ? "" : where.Name,
            "Q" => where.Nick,
            "topic" => isChannel ? FormattedText.Strip(where.Topic) : "",
            "M" => isChannel ? where.ModeText : "",
            "users" => isChannel ? where.People.Count.ToString(CultureInfo.InvariantCulture) : "",
            "ops" => isChannel ? Count(where.People.Count(p => p.Status.Length > 0 && !p.Status.StartsWith('+'))) : "",
            "voices" => isChannel ? Count(where.People.Count(p => p.Status.StartsWith('+'))) : "",
            "gone" => isChannel ? Count(where.People.Count(p => p.IsAway)) : "",
            "encryption" => where.Encryption ?? "",
            "host" => network.Conversations.Select(c => c.FindPerson(network.Nick)?.Member.User.Host).FirstOrDefault(h => h is not null) ?? "",
            "unread" => Count(network.App.Conversations.Sum(c => c.Unread)),
            "mentions" => Count(network.App.Conversations.Sum(c => c.Mentions)),
            "channels" => Count(network.App.AllConversations.Count(c => c.Kind == ConversationKind.Channel && c.IsIn)),
            "networks" => Count(network.App.Networks.Count(n => n.IsConnected)),
            "friends" => string.Join(", ", network.OnlineFriends),
            "P" => where.FindPerson(network.Nick)?.Status ?? "",
            "window" => where.Number > 0 ? where.Number.ToString(CultureInfo.InvariantCulture) : "",
            "L" => network.App.HidesInput ? "" : network.App.Client?.Input ?? "",
            "address" => network.Conversations.Select(c => c.FindPerson(network.Nick)?.Member.User).FirstOrDefault(u => u?.Host is not null) is { } user
                ? $"{user.User}@{user.Host}" : "",
            "idle" => network.App.Client?.IdleTime is { } idle ? Length(idle) : "",
            "B" => network.LastSaid,
            "lasttold" => network.LastTold,
            "lastmsg" => network.LastTeller,
            "lastspoke" => network.LastSpeaker,
            "lastjoin" => network.LastJoined,
            "lastfriend" => network.LastFriend,
            "I" => network.LastInvitation ?? "",
            _ => null,
        };
    }

    private static string Count(int count) => count.ToString(CultureInfo.InvariantCulture);

    /// <summary>The time here. A proxy is there to hide where we are, so then it is UTC.</summary>
    private static DateTimeOffset Now(ChatNetwork network) =>
        network.App.Clock.GetUtcNow() is var now && network.UsesProxy ? now : now.ToLocalTime();

    private static DateTimeOffset Started(ChatNetwork network) =>
        network.UsesProxy ? network.App.StartedOn : network.App.StartedOn.ToLocalTime();

    private static string Length(TimeSpan time) => time.Days > 0 ? $"{time.Days}d {time.Hours}h" : time.Hours > 0 ? $"{time.Hours}h {time.Minutes}m" : $"{time.Minutes}m";

    internal const string NamePattern = @"\$(?:\$|\{[A-Za-z][A-Za-z0-9]*(?:\.[A-Za-z][A-Za-z0-9]*)?(?::[^{}]*)?\}|[A-Za-z][A-Za-z0-9]*(?:\.[A-Za-z][A-Za-z0-9]*)?\b)";

    [GeneratedRegex(NamePattern)]
    private static partial Regex Names();

    [GeneratedRegex(@"\[[^\[\]]*\]")]
    private static partial Regex Groups();
}
