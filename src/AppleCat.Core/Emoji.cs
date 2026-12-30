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
using System.Text;

namespace AppleCat.Core;

/// <summary>An emoji and what it is called.</summary>
public sealed record Emoji(string Text, string Name, ImmutableArray<string> Keywords)
{
    private static readonly Lazy<ImmutableArray<Emoji>> List = new(Load);

    /// <summary>Names that chat programs share, where the words of the emoji's own name would give another.</summary>
    private static readonly Dictionary<string, string> Shared = new(StringComparer.OrdinalIgnoreCase)
    {
        ["100"] = "hundred points",
        ["smile"] = "grinning face with smiling eyes",
        ["grin"] = "beaming face with smiling eyes",
        ["laughing"] = "grinning squinting face",
        ["joy"] = "face with tears of joy",
        ["rofl"] = "rolling on the floor laughing",
        ["sob"] = "loudly crying face",
        ["cry"] = "crying face",
        ["wink"] = "winking face",
        ["blush"] = "smiling face with smiling eyes",
        ["heart"] = "red heart",
        ["heart_eyes"] = "smiling face with heart-eyes",
        ["sunglasses"] = "smiling face with sunglasses",
        ["thinking"] = "thinking face",
        ["smirk"] = "smirking face",
        ["rage"] = "enraged face",
        ["angry"] = "angry face",
        ["weary"] = "weary face",
        ["scream"] = "face screaming in fear",
        ["rolling_eyes"] = "face with rolling eyes",
        ["tada"] = "party popper",
        ["pray"] = "folded hands",
        ["wave"] = "waving hand",
        ["thumbsup"] = "thumbs up",
        ["thumbsdown"] = "thumbs down",
        ["ok_hand"] = "OK hand",
        ["muscle"] = "flexed biceps",
        ["poop"] = "pile of poo",
        ["shrug"] = "person shrugging",
        ["facepalm"] = "person facepalming",
    };

    /// <summary>The words of the name, and the name as one word: "red heart" and "redheart".</summary>
    private readonly string[] _words = Words(Name);

    private readonly string _whole = string.Concat(Words(Name));

    public static ImmutableArray<Emoji> All => List.Value;

    /// <summary>
    /// The emoji that a name can mean, best first: those with just that name, those with it as a
    /// word of their name, then as a keyword, and then those that only start like it. When there
    /// are none, those with its letters in order, as "jacol" has for the jack-o-lantern.
    /// </summary>
    public static ImmutableArray<Emoji> Find(string name) => Find(name, finishes: false);

    private static ImmutableArray<Emoji> Find(string name, bool finishes)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name is ['+' or '-', ..])
        {
            // Thumbs up and down. The number alone is something else.
            return [.. All.Where(e => e.Keywords.Contains(name))];
        }

        var typed = Words(name);
        var whole = string.Concat(typed);
        if (whole.Length == 0 && !All.Any(e => e.Keywords.Contains(name)))
        {
            return [];
        }

        var shared = Shared.GetValueOrDefault(name);
        var found = All.Select(e => (Emoji: e, Rank: e.Name == shared ? 1 : e.Rank(name, whole, typed) is 1 && shared is not null ? 2 : e.Rank(name, whole, typed))).Where(e => e.Rank > 0).ToList();
        if (finishes)
        {
            // Guesses and shared keywords such as "lol" are for the list, not for sending.
            if (found.Count == 0)
            {
                return [];
            }

            var best = found.MinBy(e => e.Rank);
            return best.Rank is >= 1 and <= 3 && found.Count(e => e.Rank == best.Rank) == 1 ? [best.Emoji] : [];
        }

        return found.Count > 0 ? [.. found.OrderBy(e => e.Rank).ThenBy(e => e.Rank < 5 ? e.Emoji._whole.Length : 0).Select(e => e.Emoji)]
            : whole.Length < 2 ? [] : [.. All.Where(e => e._whole[0] == whole[0] && IsInOrder(whole, e._whole)).OrderBy(e => e._whole.Length)];
    }

    /// <summary>Puts in the emoji for a name between two colons that ends at the caret, as ":heart:". Null when there is none.</summary>
    public static (string Text, int Caret, Emoji Emoji)? Finish(string text, int caret, SkinTone tone = SkinTone.None)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (caret < 3 || text[caret - 1] != ':')
        {
            return null;
        }

        var start = text.LastIndexOf(':', caret - 2);
        return start >= 0 && NameAt(text, start, caret - 1) is { } name && Find(name, finishes: true) is [var best] && SkinTones.Apply(best.Text, tone) is var emoji
            ? (text[..start] + emoji + text[caret..], start + emoji.Length, best) : null;
    }

    /// <summary>The name after a colon, or null when that colon is for something else, such as a time or an address.</summary>
    internal static string? NameAt(string text, int colon, int end)
    {
        var name = text[(colon + 1)..end];
        return (colon == 0 || char.IsWhiteSpace(text[colon - 1]) || text[colon - 1] is '(' or '"')
            && name.Length >= 2 && name.All(c => char.IsLetterOrDigit(c) || c is '_' or '-' or '+') && (char.IsLetter(name[0]) || name is "+1" or "-1" or "100")
            ? name : null;
    }

    private int Rank(string name, string whole, string[] typed) =>
        _whole == whole && whole.Length > 0 ? 1
        : typed.Length > 0 && typed.All(t => _words.Contains(t)) ? 2
        : typed.Length > 0 && typed.All(t => _words.Any(w => w.StartsWith(t, StringComparison.Ordinal))) ? 4
        : Keywords.Contains(name, StringComparer.OrdinalIgnoreCase) ? 3
        : _whole.StartsWith(whole, StringComparison.Ordinal) && whole.Length > 0 ? 4
        : typed.Length > 0 && typed.All(t => Keywords.Any(k => k.StartsWith(t, StringComparison.OrdinalIgnoreCase))) ? 5 : 0;

    private static bool IsInOrder(string letters, string name)
    {
        var at = 0;
        foreach (var c in name)
        {
            at += at < letters.Length && letters[at] == c ? 1 : 0;
        }

        return at == letters.Length;
    }

    /// <summary>The letters with their accents apart. A text with half a character or something that is none stays as it is.</summary>
    private static string Apart(string text)
    {
        try
        {
            return text.Normalize(NormalizationForm.FormD);
        }
        catch (ArgumentException)
        {
            return text;
        }
    }

    /// <summary>The words in lower case, without accents and signs.</summary>
    private static string[] Words(string text)
    {
        var plain = new StringBuilder();
        foreach (var c in Apart(text))
        {
            if (char.IsLetterOrDigit(c))
            {
                plain.Append(char.ToLowerInvariant(c));
            }
            else if (char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark && c is not ('\'' or '’'))
            {
                plain.Append(' ');
            }
        }

        return plain.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    private static ImmutableArray<Emoji> Load()
    {
        using var reader = new StreamReader(typeof(Emoji).Assembly.GetManifestResourceStream("emoji.tsv")!);
        var all = ImmutableArray.CreateBuilder<Emoji>();
        while (reader.ReadLine() is { } line)
        {
            // Some have no keywords, and end after the name.
            if (line.Split('\t') is [var text, var name, .. var keywords])
            {
                all.Add(new Emoji(text, name, [.. keywords.SelectMany(k => k.Split('|'))]));
            }
        }

        return all.ToImmutable();
    }
}
