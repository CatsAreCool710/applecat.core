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
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using AppleCat.Irc.Text;

namespace AppleCat.Core;

/// <summary>One of the variables. Some only mean something where there is a conversation, and not in a CTCP reply.</summary>
public sealed record Variable(string Name, string About, bool NeedsPlace = false);

/// <summary>
/// The variables in CTCP replies, in messages for leaving and the like, in aliases and for scripts,
/// such as $J for AppleCat's version. The program and scripts can add more.
/// </summary>
public static partial class Variables
{
    /// <summary>Each one and what it stands for.</summary>
    public static IReadOnlyList<Variable> All { get; } =
    [
        new("J", "AppleCat's version"), new("app", "AppleCat and its version"), new("running", "how long AppleCat has been running"),
        new("N", "your nick"), new("Y", "your real name there"), new("account", "the account you are logged in to"),
        new("usermode", "your modes, such as +iw"), new("A", "your away message, while you are away"),
        new("network", "the network"), new("S", "its server"), new("lag", "the lag, as last measured"),
        new("Z", "the date and time, in UTC through a proxy"), new("date", "the date"), new("time", "the time"),
        new("timezone", "your time zone"), new("locale", "your language, such as en-US"),
        new("sysname", "the system, such as Windows"), new("sysrelease", "its version, such as 11"), new("sysbuild", "its build, such as 26100"),
        new("sysarch", "the kind of processor, such as x64"), new("cores", "how many processors it has"), new("memory", "how much memory it has"),
        new("storage", "free and total space on the system drive"), new("uptime", "how long the computer has been on"),

        new("C", "the channel or nick of the conversation", true), new("T", "the same", true), new("Q", "the nick you are in a private chat with", true),
        new("topic", "the channel's topic", true), new("M", "the channel's modes", true), new("users", "how many are in the channel", true),
        new("P", "your sign in the channel, such as @", true), new("window", "the window's number", true), new("L", "what is in the message box", true),
        new("address", "your address there, such as ann@example.org", true), new("idle", "how long you haven't used the computer", true),
        new("B", "the last message you sent", true), new("lasttold", "who you last sent a private message", true),
        new("lastmsg", "who last sent you a private message", true), new("lastspoke", "who last spoke in a channel", true),
        new("lastjoin", "who last joined a channel you are in", true), new("lastfriend", "the friend who last came online", true),
        new("I", "the channel you were last invited to", true),
    ];

    /// <summary>
    /// Fills them in. A name that isn't one stays as it is, and $$ is a dollar sign. ${name} is for
    /// where a letter follows.
    /// </summary>
    public static string Fill(string text, ChatNetwork network, Conversation? where = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(network);
        return Names().Replace(text, m => m.Value == "$$" ? "$" : ValueOf(NameIn(m.Value), network, where) ?? m.Value);
    }

    /// <summary>The name in $name or ${name}.</summary>
    internal static string NameIn(string found) => found.Trim('$', '{', '}');

    /// <summary>
    /// What one stands for, or null for a name that isn't one there. Without a conversation any
    /// thread may ask, as those of connections do for CTCP replies.
    /// </summary>
    internal static string? ValueOf(string name, ChatNetwork network, Conversation? where = null) => name switch
    {
        "J" => ChatApp.Version,
        "app" => "AppleCat " + ChatApp.Version,
        "running" => Length(network.App.Clock.GetElapsedTime(network.App.StartedAt)),
        "N" => network.Nick,
        "Y" => network.Config.RealName is { Length: > 0 } name1 ? name1 : network.Nick,
        "account" => network.Account ?? "",
        "usermode" => network.OwnModes,
        "A" => network.IsAway ? network.AwayText : "",
        "network" => network.Title,
        "S" => network.Config.Host,
        "lag" => network.Lag is { } lag ? Wording.Lag(lag) : "",
        "Z" => Now(network).ToString(network.Config.UseProxy ? "ddd MMM dd HH:mm:ss yyyy 'UTC'" : "ddd MMM dd HH:mm:ss yyyy zzz", CultureInfo.InvariantCulture),
        "date" => Now(network).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        "time" => Now(network).ToString("HH:mm", CultureInfo.InvariantCulture),
        "timezone" => network.Config.UseProxy ? "UTC" : TimeZoneInfo.Local.Id,
        "locale" => CultureInfo.InstalledUICulture.Name,
        "sysname" => OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "macOS" : OperatingSystem.IsLinux() ? "Linux" : RuntimeInformation.OSDescription,
        "sysrelease" => Release(),
        "sysbuild" => Environment.OSVersion.Version.Build.ToString(CultureInfo.InvariantCulture),
        "sysarch" => Lower(RuntimeInformation.OSArchitecture.ToString()),
        "cores" => Environment.ProcessorCount.ToString(CultureInfo.InvariantCulture),
        "memory" => Gigabytes(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes),
        "storage" => Storage(),
        "uptime" => Length(TimeSpan.FromMilliseconds(Environment.TickCount64)),
        _ => (where is null ? null : ValueThere(name, network, where)) ?? network.App.AddedVariable(name),
    };

    private static string? ValueThere(string name, ChatNetwork network, Conversation where)
    {
        var isChannel = where.Kind == ConversationKind.Channel;
        return name switch
        {
            "C" or "T" => where.Kind == ConversationKind.Server ? "" : where.Name,
            "Q" => where.Kind == ConversationKind.Chat ? where.Name : "",
            "topic" => isChannel ? FormattedText.Strip(where.Topic) : "",
            "M" => isChannel ? where.ModeText : "",
            "users" => isChannel ? where.People.Count.ToString(CultureInfo.InvariantCulture) : "",
            "P" => where.FindPerson(network.Nick)?.Status ?? "",
            "window" => where.Number > 0 ? where.Number.ToString(CultureInfo.InvariantCulture) : "",
            "L" => network.App.Client?.Input ?? "",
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

    private static string Lower(string text) => text.ToLowerInvariant();

    /// <summary>The time here. A proxy is there to hide where we are, so then it is UTC.</summary>
    private static DateTimeOffset Now(ChatNetwork network) =>
        network.App.Clock.GetUtcNow() is var now && network.Config.UseProxy ? now : now.ToLocalTime();

    /// <summary>Windows still counts 11 as 10, with a higher last number.</summary>
    private static string Release()
    {
        var version = Environment.OSVersion.Version;
        return OperatingSystem.IsWindows() ? version.Build >= 22000 ? "11" : version.Major.ToString(CultureInfo.InvariantCulture) : version.ToString();
    }

    private static string Storage()
    {
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory) is { Length: > 0 } root ? root : "/");
            return $"{Gigabytes(drive.AvailableFreeSpace)} free of {Gigabytes(drive.TotalSize)}";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return "";
        }
    }

    private static string Gigabytes(long bytes) => string.Create(CultureInfo.InvariantCulture, $"{bytes / (double)(1 << 30):0} GB");

    private static string Length(TimeSpan time) => time.Days > 0 ? $"{time.Days}d {time.Hours}h" : time.Hours > 0 ? $"{time.Hours}h {time.Minutes}m" : $"{time.Minutes}m";

    [GeneratedRegex(@"\$(?:\$|\{[A-Za-z]+\}|[A-Za-z]+\b)")]
    private static partial Regex Names();
}
