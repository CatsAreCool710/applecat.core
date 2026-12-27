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

namespace AppleCat.Core;

/// <summary>Which conversations share a text log.</summary>
public enum LogSplit
{
    /// <summary>Each has a file of its own.</summary>
    Conversation,
    Network,

    /// <summary>Everything goes in one file.</summary>
    None,
}

/// <summary>How often a new file is started.</summary>
public enum LogPeriod
{
    Never,
    Year,
    Month,
    Week,
    Day,
    Hour,
}

/// <summary>Which folders the files go in.</summary>
public enum LogFolders
{
    Network,

    /// <summary>One for the network, and in it one for each conversation.</summary>
    Conversation,
    None,
}

/// <summary>What the text logs are called and look like.</summary>
public sealed partial record LogStyle(string Folder, string Name = LogStyle.UsualName)
{
    public const string UsualName = "{network}/{name}.log";
    public const string UsualTime = "yyyy-MM-dd HH:mm:ss";

    /// <summary>What a name can have in it, and what each stands for.</summary>
    private static readonly (string Word, Func<string, string, DateTimeOffset, string> Value)[] Words =
    [
        ("network", (network, _, _) => network),
        ("name", (_, name, _) => name),
        ("year", (_, _, at) => At(at, "yyyy")),
        ("month", (_, _, at) => At(at, "MM")),
        ("day", (_, _, at) => At(at, "dd")),
        ("hour", (_, _, at) => At(at, "HH")),

        // The first days of January can be in a week of the year before, so it has a year of its own.
        ("week", (_, _, at) => string.Create(CultureInfo.InvariantCulture, $"{ISOWeek.GetYear(at.DateTime)}-W{ISOWeek.GetWeekOfYear(at.DateTime):00}")),
        ("weekday", (_, _, at) => At(at, "dddd")),
    ];

    public static string AllWords { get; } = string.Join(", ", Words.Select(w => $"{{{w.Word}}}"));

    /// <summary>The time before each line, or nothing for none.</summary>
    public string Time { get; init; } = UsualTime;

    /// <summary>Keeps the characters for colors, bold and the like.</summary>
    public bool KeepsFormatting { get; init; }

    /// <summary>Writes a line when a log is opened or closed, and when a new day starts in it.</summary>
    public bool HasMarks { get; init; }

    /// <summary>How big a file gets before the next one is started, or 0 for no limit.</summary>
    public long MostBytes { get; init; }

    public static LogStyle Of(Preferences preferences, string folder, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        return new LogStyle(folder, string.IsNullOrEmpty(name) ? preferences.LogName : name)
        {
            Time = preferences.LogTime,
            KeepsFormatting = preferences.LogsFormatting,
            HasMarks = preferences.LogsMarks,
            MostBytes = preferences.LogMegabytes * 1024L * 1024,
        };
    }

    /// <summary>The name for files that are split up in one of the common ways.</summary>
    public static string NameFor(LogSplit split, LogPeriod period, LogFolders folders)
    {
        var when = period switch
        {
            LogPeriod.Year => "{year}",
            LogPeriod.Month => "{year}-{month}",
            LogPeriod.Week => "{week}",
            LogPeriod.Day => "{year}-{month}-{day}",
            LogPeriod.Hour => "{year}-{month}-{day} {hour}",
            _ => "",
        };
        string Dated(string name) => when.Length == 0 ? name : name + " " + when;
        return (split, folders) switch
        {
            (LogSplit.Conversation, LogFolders.Network) => "{network}/" + Dated("{name}"),
            (LogSplit.Conversation, LogFolders.Conversation) => "{network}/{name}/" + (when.Length == 0 ? "{name}" : when),
            (LogSplit.Conversation, _) => Dated("{network} {name}"),
            (LogSplit.Network, LogFolders.None) => Dated("{network}"),
            (LogSplit.Network, _) => "{network}/" + (when.Length == 0 ? "{network}" : when),
            _ => Dated("AppleCat"),
        } + ".log";
    }

    /// <summary>The common way that a name is, or null for one of the user's own.</summary>
    public static (LogSplit Split, LogPeriod Period, LogFolders Folders)? WayOf(string name)
    {
        foreach (var split in Enum.GetValues<LogSplit>())
        {
            foreach (var period in Enum.GetValues<LogPeriod>())
            {
                foreach (var folders in Enum.GetValues<LogFolders>())
                {
                    if (NameFor(split, period, folders) == name)
                    {
                        return (split, period, folders);
                    }
                }
            }
        }

        return null;
    }

    /// <summary>Why files can't be named that, or null when they can.</summary>
    public static string? WhyNotName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var parts = name.Split('{', '}');
        for (var i = 1; i < parts.Length; i += 2)
        {
            if (!Words.Any(w => w.Word.Equals(parts[i], StringComparison.OrdinalIgnoreCase)))
            {
                return $"There is no {{{parts[i]}}}. There are {AllWords}";
            }
        }

        return name.Length == 0 ? "Type a name for the files"
            : parts.Length % 2 == 0 ? "A { in the file name has no }"
            : Path.IsPathRooted(name) && !Path.IsPathFullyQualified(name) ? "Type the whole path, or one that starts in the log folder"
            : name[^1] is '/' or '\\' ? "The file name can't end with a slash" : null;
    }

    /// <summary>Why something can't be the time in a log, or null when it can.</summary>
    public static string? WhyNotTime(string pattern)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        try
        {
            _ = pattern.Length == 0 ? "" : DateTime.UnixEpoch.ToString(pattern, CultureInfo.InvariantCulture);
            return null;
        }
        catch (FormatException)
        {
            return $"{pattern} isn't a pattern for a time";
        }
    }

    public string PathOf(string network, string conversation, DateTimeOffset time)
    {
        // Cut into folders first, so that a slash in a name of someone's choosing makes none.
        var root = Path.IsPathFullyQualified(Name) ? Path.GetPathRoot(Name)! : "";
        var path = root.Length > 0 ? root : Folder;
        foreach (var part in Name[root.Length..].Split('/', '\\').Where(p => p.Length > 0))
        {
            path = Path.Combine(path, TextLog.FileName(Braces().Replace(part, m =>
                Array.Find(Words, w => w.Word.Equals(m.Groups[1].Value, StringComparison.OrdinalIgnoreCase)) is { Value: { } value }
                    ? value(network, conversation, time.ToLocalTime()) : m.Value)));
        }

        return path;
    }

    /// <summary>What each line starts with when the file is shared, to say where it is from.</summary>
    internal string PlaceOf(string network, string conversation)
    {
        var hasNetwork = Name.Contains("{network}", StringComparison.OrdinalIgnoreCase);
        return Name.Contains("{name}", StringComparison.OrdinalIgnoreCase) ? hasNetwork ? "" : network : hasNetwork ? conversation : $"{network}/{conversation}";
    }

    private static string At(DateTimeOffset time, string format) => time.ToString(format, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"\{(\w+)\}", RegexOptions.CultureInvariant)]
    private static partial Regex Braces();
}

/// <summary>
/// A log beside the others, for lines of some levels or places, such as one with every mention.
/// It is written as <c>[-network NAME] [-targets #a,#b] FILE [LEVELS]</c>.
/// </summary>
public sealed record ExtraLog(string Name, Levels Levels, string Network, IReadOnlyList<string> Targets)
{
    /// <summary>Reads one, or says in <paramref name="problem"/> what is wrong with it.</summary>
    public static ExtraLog? Read(string text, out string? problem)
    {
        ArgumentNullException.ThrowIfNull(text);
        var (network, targets) = ("", Array.Empty<string>());
        var rest = text.Trim();
        while (rest.StartsWith('-'))
        {
            string word, value;
            (word, rest) = CommandCall.Split(rest);
            (value, rest) = Quoted(rest);
            switch (word.ToUpperInvariant())
            {
                case "-NETWORK":
                    network = value;
                    break;
                case "-TARGETS":
                    targets = value.Split(',', StringSplitOptions.RemoveEmptyEntries);
                    break;
                default:
                    problem = $"There is no option {word}. There are -network and -targets";
                    return null;
            }
        }

        (var name, rest) = Quoted(rest);
        problem = LogStyle.WhyNotName(name);
        var levels = Levels.All;
        if (problem is null && rest.Length > 0)
        {
            levels = Levels.None;
            if (LevelText.Change(rest, ref levels) is { } wrong)
            {
                problem = $"There is no level {wrong}. A file name with spaces goes in quotes";
            }
        }

        return problem is null ? new ExtraLog(name, levels, network, targets) : null;
    }

    internal bool Takes(ChatNetwork network, string conversation, Levels level) =>
        (Levels & level) != Levels.None
        && (Network.Length == 0 || Network.Equals(network.Title, StringComparison.OrdinalIgnoreCase))
        && (Targets.Count == 0 || Targets.Any(t => Irc.Protocol.IrcMask.IsMatch(t, conversation, network.Rules.CaseMapping)));

    private static (string First, string After) Quoted(string text) =>
        text.StartsWith('"') && text.IndexOf('"', 1) is > 0 and var end ? (text[1..end], text[(end + 1)..].TrimStart()) : CommandCall.Split(text);
}
