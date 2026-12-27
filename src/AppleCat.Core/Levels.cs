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
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AppleCat.Core;

/// <summary>What a line is about. A line has one or more of these.</summary>
[Flags]
public enum Levels
{
    None = 0,
    Crap = 1,
    Msgs = 1 << 1,
    Public = 1 << 2,
    Notices = 1 << 3,
    PubNotices = 1 << 4,
    SNotes = 1 << 5,
    Ctcps = 1 << 6,
    Actions = 1 << 7,
    Joins = 1 << 8,
    Parts = 1 << 9,
    Quits = 1 << 10,
    Kicks = 1 << 11,
    Modes = 1 << 12,
    Topics = 1 << 13,
    Wallops = 1 << 14,
    Invites = 1 << 15,
    Nicks = 1 << 16,
    Dcc = 1 << 17,
    DccMsgs = 1 << 18,

    /// <summary>What AppleCat itself tells.</summary>
    ClientNotice = 1 << 19,
    ClientCrap = 1 << 20,
    ClientError = 1 << 21,

    /// <summary>A mention.</summary>
    Hilight = 1 << 22,

    All = (1 << 23) - 1,

    /// <summary>Not a kind of line: says that lines of the other levels don't count as unread.</summary>
    NoAct = 1 << 23,

    /// <summary>Not a kind of line: says that lines of the other levels are never mentions.</summary>
    NoHilight = 1 << 24,

    /// <summary>Not a kind of line: says that lines of the other levels aren't spoken.</summary>
    NoSpeech = 1 << 25,

    /// <summary>Those that say what isn't done with a line, instead of what it is.</summary>
    Marks = NoAct | NoHilight | NoSpeech,
}

/// <summary>Reads and writes levels: "ALL -JOINS -PARTS".</summary>
public static class LevelText
{
    /// <summary>What comes and goes in a channel, and changes there.</summary>
    public const Levels Events = Levels.Joins | Levels.Parts | Levels.Quits | Levels.Nicks | Levels.Kicks | Levels.Modes | Levels.Topics;

    private static readonly ImmutableArray<(string Name, Levels Level)> Names =
        [.. Enum.GetValues<Levels>().Where(l => l is not (Levels.None or Levels.All or Levels.Marks)).Select(l => (Name(l), l))];

    /// <summary>Every level a line can have.</summary>
    public static ImmutableArray<Levels> Each { get; } =
        [.. Names.Select(n => n.Level).Where(l => (l & Levels.All) != 0)];

    public static string Write(Levels levels)
    {
        if ((levels & Levels.All) == Levels.None && (levels & ~Levels.All) == Levels.None)
        {
            return "NONE";
        }

        var kinds = levels & Levels.All;
        var given = Names.Where(n => (kinds & n.Level) != 0).Select(n => n.Name).ToList();
        var missing = Names.Where(n => (n.Level & Levels.All) != 0 && (kinds & n.Level) == 0).Select(n => "-" + n.Name).ToList();
        IEnumerable<string> words = missing.Count < given.Count ? missing.Prepend("ALL") : given;
        return string.Join(' ', words.Concat(Names.Where(n => (levels & ~Levels.All & n.Level) != 0).Select(n => n.Name)));
    }

    /// <summary>
    /// Changes levels by what was typed. "+X" and "X" add, "-X" takes away, "^X" turns over. With
    /// <paramref name="replaces"/>, words without a sign start from nothing. Gives the word that
    /// isn't a level, or null when all are.
    /// </summary>
    public static string? Change(string text, ref Levels levels, bool replaces = false, Levels usual = Levels.None)
    {
        var words = text.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
        var now = replaces && words.Length > 0 && words[0][0] is not ('+' or '-' or '^') ? Levels.None : levels;
        foreach (var word in words)
        {
            var sign = word[0] is '+' or '-' or '^' ? word[0] : ' ';
            var name = sign == ' ' ? word : word[1..];
            if (sign == ' ' && name.Equals("NONE", StringComparison.OrdinalIgnoreCase))
            {
                now = Levels.None;
                continue;
            }

            if (sign == ' ' && name.Equals("DEFAULT", StringComparison.OrdinalIgnoreCase))
            {
                now = usual;
                continue;
            }

            if (Find(name) is not { } level)
            {
                return name.Length > 0 ? name : word;
            }

            now = sign switch
            {
                '-' => now & ~level,
                '^' => now ^ level,
                _ => now | level,
            };
        }

        levels = now;
        return null;
    }

    /// <summary>A level by its name, or by the start of it when only one starts so.</summary>
    public static Levels? Find(string name)
    {
        name = name.ToUpperInvariant();
        switch (name)
        {
            case "*" or "ALL":
                return Levels.All;
            case "EVENTS":
                return Events;
            case "":
                return null;
        }

        // The last S can be left out or put in: PUBLIC and PUBLICS, NOTICE and NOTICES.
        foreach (var (known, level) in Names)
        {
            if (known.TrimEnd('S') == name.TrimEnd('S'))
            {
                return level;
            }
        }

        var found = Names.Where(n => n.Name.StartsWith(name, StringComparison.Ordinal)).ToList();
        return found.Count == 1 ? found[0].Level : null;
    }

    /// <summary>The level's name.</summary>
    public static string Name(Levels level) => level switch
    {
        Levels.NoAct => "NO_ACT",
        Levels.NoSpeech => "NO_SPEECH",
        _ => level.ToString().ToUpperInvariant(),
    };

    /// <summary>What the level is, in words.</summary>
    public static string About(Levels level) => level switch
    {
        Levels.Crap => "Other lines from the server",
        Levels.Msgs => "Private messages",
        Levels.Public => "Channel messages",
        Levels.Notices => "Private notices",
        Levels.PubNotices => "Channel notices",
        Levels.SNotes => "Server notices",
        Levels.Ctcps => "CTCP requests and replies",
        Levels.Actions => "Actions",
        Levels.Joins => "Joins",
        Levels.Parts => "Parts",
        Levels.Quits => "Quits",
        Levels.Kicks => "Kicks",
        Levels.Modes => "Mode changes",
        Levels.Topics => "Topic changes",
        Levels.Wallops => "Wallops",
        Levels.Invites => "Invitations",
        Levels.Nicks => "Nick changes",
        Levels.Dcc => "File transfers",
        Levels.DccMsgs => "Direct chat messages",
        Levels.ClientNotice => "Notices from AppleCat",
        Levels.ClientCrap => "Other lines from AppleCat",
        Levels.ClientError => "Errors",
        Levels.Hilight => "Mentions",
        Levels.NoAct => "Lines of the levels beside it don't count as unread",
        Levels.NoHilight => "Lines of the levels beside it are never mentions",
        Levels.NoSpeech => "Lines of the levels beside it aren't spoken",
        _ => Name(level),
    };
}

/// <summary>Keeps levels in the settings the way they are typed.</summary>
internal sealed class LevelsConverter : JsonConverter<Levels>
{
    public override Levels Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        // One wrong word, from an edit by hand, costs these levels but not the whole file.
        var levels = Levels.None;
        LevelText.Change(reader.GetString() ?? "", ref levels);
        return levels;
    }

    public override void Write(Utf8JsonWriter writer, Levels value, JsonSerializerOptions options) => writer.WriteStringValue(LevelText.Write(value));
}
