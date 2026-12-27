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

using System.Text.Json.Serialization;

namespace AppleCat.Core;

/// <summary>Where a sort of line goes.</summary>
public enum RoutePlace
{
    /// <summary>The network, or a window that has the level.</summary>
    Server,

    /// <summary>That, and the conversation that is open.</summary>
    ServerAndCurrent,

    /// <summary>Every conversation of the network.</summary>
    Everywhere,
}

/// <summary>A window made by the user, which takes the lines of its levels.</summary>
public sealed class WindowConfig
{
    public string Name { get; set; } = "";

    /// <summary>The lines it takes.</summary>
    [JsonConverter(typeof(LevelsConverter))]
    public Levels Levels { get; set; }

    /// <summary>The only network it takes lines from, by identifier. Empty for every one.</summary>
    public string Network { get; set; } = "";

    /// <summary>Levels that aren't shown there.</summary>
    [JsonConverter(typeof(LevelsConverter))]
    public Levels Hidden { get; set; }

    public bool IsMuted { get; set; }

    public SpeechRules Spoken { get; set; } = new();

    /// <summary>Its sounds are off until then, or null when they aren't.</summary>
    public DateTimeOffset? SoundsMutedUntil { get; set; }

    /// <summary>Its notifications are off until then, or null when they aren't.</summary>
    public DateTimeOffset? NotificationsMutedUntil { get; set; }

    /// <summary>Its number, or 0 for the next free one.</summary>
    public int Number { get; set; }
}

/// <summary>One of those who are ignored: "bob", "*!*@host JOINS PARTS" or "#cats PUBLIC -pattern *for my list*".</summary>
internal sealed record IgnoredLines(string Mask, Levels Levels, string Pattern)
{
    private const string PatternWord = "-pattern";

    public static IgnoredLines Parse(string entry) => Read(entry, out _);

    /// <summary>Reads what was typed. <paramref name="wrong"/> is a word that isn't a level, if there is one.</summary>
    public static IgnoredLines Read(string entry, out string? wrong)
    {
        var (mask, rest) = CommandCall.Split(entry.Trim());
        var pattern = "";
        if (rest.IndexOf(PatternWord, StringComparison.OrdinalIgnoreCase) is >= 0 and var at)
        {
            pattern = rest[(at + PatternWord.Length)..].Trim();
            rest = rest[..at];
        }

        var levels = Levels.None;
        wrong = LevelText.Change(rest, ref levels);

        // Without a kind of line, it is about all of them. What was typed can also leave none, such as "-JOINS".
        var isAll = wrong is null && (levels & Levels.All) == Levels.None && (levels != Levels.None || string.IsNullOrWhiteSpace(rest));
        return new(mask, isAll ? levels | Levels.All : levels, pattern);
    }

    /// <summary>The pattern is anywhere in the text. A * in it stands for anything.</summary>
    public bool Fits(string text)
    {
        var at = 0;
        foreach (var part in Pattern.Split('*', StringSplitOptions.RemoveEmptyEntries))
        {
            at = text.IndexOf(part, at, StringComparison.OrdinalIgnoreCase);
            if (at < 0)
            {
                return false;
            }

            at += part.Length;
        }

        return true;
    }
}
