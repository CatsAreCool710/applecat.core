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
using System.Text.Json;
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
    [JsonInclude, JsonExtensionData]
    internal Dictionary<string, JsonElement>? Unknown { get; set; }

    public string Name { get; set; } = "";

    /// <summary>The lines it takes.</summary>
    [JsonConverter(typeof(LevelsConverter))]
    public Levels Levels { get; set; }

    /// <summary>The only network it takes lines from, by identifier. Empty for every one.</summary>
    public string Network { get; set; } = "";

    /// <summary>Levels that aren't shown there.</summary>
    [JsonConverter(typeof(LevelsConverter))]
    public Levels Hidden { get; set; }

    /// <summary>Levels that are shown there although the settings hide them.</summary>
    public Levels Shown { get; set; }

    public bool IsMuted { get; set; }

    /// <summary>When that ends, or null for when it is turned off.</summary>
    public DateTimeOffset? MutedUntil { get; set; }

    public SpeechRules Spoken { get; set; } = new();

    /// <summary>Its sounds are off until then, or null when they aren't.</summary>
    public DateTimeOffset? SoundsMutedUntil { get; set; }

    /// <summary>Its notifications are off until then, or null when they aren't.</summary>
    public DateTimeOffset? NotificationsMutedUntil { get; set; }

    /// <summary>The channels and private chats that are shown in it.</summary>
    public List<HeldPlace> Places { get; set; } = [];

    /// <summary>Its number, or 0 for the next free one.</summary>
    public int Number { get; set; }

    /// <summary>It is the Status window for all networks, which AppleCat made.</summary>
    public bool IsStatus { get; set; }

    /// <summary>That one is closed until the user opens it.</summary>
    public bool IsClosed { get; set; }

    /// <summary>AppleCat made it, as one channel or chat took others into its buffer.</summary>
    public bool IsFromTalk { get; set; }

    /// <summary>The number that the first of them had, or 0 for the next free one.</summary>
    public int NumberBefore { get; set; }

    /// <summary>Closing it by hand does nothing.</summary>
    public bool IsProtected { get; set; }

    /// <summary>Going to the next one to type to stays on the network.</summary>
    public bool KeepsNetwork { get; set; }
}

/// <summary>Someone or something that is ignored, for showing.</summary>
/// <param name="Mask">The nick, mask or channel.</param>
/// <param name="Description">The same in words, with what is hidden and until when.</param>
/// <param name="IsEverywhere">It counts on every network.</param>
public sealed record IgnoredEntry(string Mask, string Description, bool IsEverywhere)
{
    /// <summary>As it is in the settings.</summary>
    public string Text { get; internal init; } = "";
}

/// <summary>One of those who are ignored: "bob", "*!*@host JOINS PARTS" or "#cats PUBLIC -pattern *for my list*".</summary>
internal sealed record IgnoredLines(string Mask, Levels Levels, string Pattern)
{
    private const string PatternWord = "-pattern";

    private const string ExceptWord = "-except";

    private const string UntilWord = "-until";

    /// <summary>What fits this is shown, whatever else says that it is ignored.</summary>
    public bool IsExcept { get; init; }

    /// <summary>When it ends, or null for never.</summary>
    public DateTimeOffset? Until { get; init; }

    /// <summary>The list with an entry added, or with <paramref name="what"/> null, without those for a mask.</summary>
    public static List<string> With(List<string> list, string mask, string? what)
    {
        // Each pattern is an entry of its own.
        var added = Parse($"{mask} {what}");
        List<string> all = [.. list.Where(entry => Parse(entry) is var known && !(known.Mask.Equals(mask, StringComparison.OrdinalIgnoreCase)
            && (what is null || known.Pattern.Equals(added.Pattern, StringComparison.OrdinalIgnoreCase))))];
        if (what is not null)
        {
            all.Add(what.Length > 0 ? $"{mask} {what}" : mask);
        }

        return all;
    }

    /// <summary>Floods and spam can renew a temporary entry but must leave the user's other choices alone.</summary>
    public static List<string> WithForAWhile(List<string> list, string mask, string what)
    {
        var added = Parse($"{mask} {what}");
        List<string> all = [];
        foreach (var entry in list)
        {
            var known = Parse(entry);
            if (!known.IsExcept && known.Pattern.Length == 0 && known.Mask.Equals(mask, StringComparison.OrdinalIgnoreCase))
            {
                if (known.Until is null && (known.Levels & Levels.Marks) == Levels.None && (known.Levels & added.Levels) == added.Levels)
                {
                    return list;
                }

                if (known.Until is not null && known.Levels == added.Levels)
                {
                    continue;
                }
            }

            all.Add(entry);
        }

        all.Add($"{mask} {what}");
        return all;
    }

    /// <summary>Those that aren't over.</summary>
    public static List<string> Current(List<string> list, DateTimeOffset now) => [.. list.Where(i => Parse(i).Until is not { } until || until > now)];

    /// <summary>What it says, for reading.</summary>
    public string Describe(DateTimeOffset now)
    {
        var levels = (Levels & Levels.All) == Levels.All ? Levels & Levels.Marks : Levels;
        return Mask + (levels == Levels.None ? "" : ", " + LevelText.Write(levels)) + (IsExcept ? ", never ignored" : "")
            + (Pattern.Length > 0 ? $", lines with {Pattern}" : "") + (Until is { } until ? $", until {Wording.Until(until, now)}" : "");
    }

    /// <summary>The words after the mask that say until when it is.</summary>
    public static string WriteUntil(DateTimeOffset until) =>
        string.Create(CultureInfo.InvariantCulture, $"{UntilWord} {until.ToUniversalTime():yyyy-MM-dd'T'HH:mm:ss'Z'}");

    /// <summary>Older versions wrote the year and the time separators of the user's language.</summary>
    internal static string? Repair(string entry, int year, out bool unreadable)
    {
        unreadable = false;
        var (mask, rest) = CommandCall.Split(entry.Trim());
        var at = rest.IndexOf(PatternWord, StringComparison.OrdinalIgnoreCase);
        var words = CommandCall.Words(at < 0 ? rest : rest[..at]);
        var place = Array.FindIndex(words, w => w.Equals(UntilWord, StringComparison.OrdinalIgnoreCase));
        if (place < 0)
        {
            return entry;
        }

        var written = words.ElementAtOrDefault(place + 1) ?? "";
        var date = written;
        if (date.Length == 20 && date[10] == 'T' && date[19] == 'Z')
        {
            if (int.TryParse(date.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var saved))
            {
                if (saved < 2000)
                {
                    return null;
                }

                // Change the year before reading the day, since February can have 29 days.
                if (saved > year + 400)
                {
                    date = (saved - 543).ToString("D4", CultureInfo.InvariantCulture) + date[4..];
                }
            }

            if (date[13] == '.' && date[16] == '.')
            {
                date = date.Replace('.', ':');
            }
        }

        if (!DateTimeOffset.TryParse(date, CultureInfo.InvariantCulture, out var end))
        {
            unreadable = true;
            return null;
        }

        if (end.Year < 2000)
        {
            return null;
        }

        if (date == written)
        {
            return entry;
        }

        words[place + 1] = date;
        return mask + " " + string.Join(' ', words) + (at < 0 ? "" : " " + rest[at..]);
    }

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

        var words = CommandCall.Words(rest).ToList();
        var isExcept = words.RemoveAll(w => w.Equals(ExceptWord, StringComparison.OrdinalIgnoreCase)) > 0;
        DateTimeOffset? until = null;
        if (words.FindIndex(w => w.Equals(UntilWord, StringComparison.OrdinalIgnoreCase)) is >= 0 and var place)
        {
            until = DateTimeOffset.TryParse(words.ElementAtOrDefault(place + 1), CultureInfo.InvariantCulture, out var time) ? time : DateTimeOffset.MinValue;
            words.RemoveRange(place, Math.Min(2, words.Count - place));
        }

        rest = string.Join(' ', words);
        var levels = Levels.None;
        wrong = LevelText.Change(rest, ref levels);

        // Without a kind of line, it is about all of them. What was typed can also leave none, such as "-JOINS".
        var isAll = wrong is null && (levels & Levels.All) == Levels.None && (levels != Levels.None || string.IsNullOrWhiteSpace(rest));
        return new(mask, isAll ? levels | Levels.All : levels, pattern) { IsExcept = isExcept, Until = until };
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
