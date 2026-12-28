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
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Globalization;
using System.Text;

namespace AppleCat.Core;

/// <summary>A part of a text.</summary>
public readonly record struct TextPart(int Start, int Length)
{
    public int End => Start + Length;
}

/// <summary>Finds the emoji in a text, for programs that draw them in color or larger. The text itself always stays what it is.</summary>
public static class EmojiText
{
    /// <summary>How many emoji a message can be made of, and still be shown larger.</summary>
    public const int MostLarge = 5;

    /// <summary>More than any real one has. Anyone can join emoji without end.</summary>
    private const int Longest = 40;

    private const char Joiner = '\u200D';
    private const char AsText = '\uFE0E';
    private const char AsPicture = '\uFE0F';
    private const char Keycap = '\u20E3';

    /// <summary>One of these is in every text with an emoji.</summary>
    private static readonly SearchValues<char> Signs = SearchValues.Create([AsPicture, Keycap, '\uD83C', '\uD83D', '\uD83E', .. Enumerable.Range(0x231A, 0x2B56 - 0x231A).Select(c => (char)c)]);

    private static readonly Lazy<(FrozenSet<string> Whole, FrozenSet<string> Bare)> Known =
        new(() => (Emoji.All.Select(e => e.Text).ToFrozenSet(StringComparer.Ordinal), Emoji.All.Select(e => Bare(e.Text)).Where(t => t.Length > 0).ToFrozenSet(StringComparer.Ordinal)));

    /// <summary>Where the emoji are, each with its skin tone and all that is joined to it.</summary>
    public static ImmutableArray<TextPart> Find(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var first = text.AsSpan().IndexOfAny(Signs);
        if (first < 0)
        {
            return [];
        }

        var found = ImmutableArray.CreateBuilder<TextPart>();

        // The sign can be the second part of one, as in a keycap.
        for (var at = Math.Max(0, first - 1); at < text.Length;)
        {
            var length = StringInfo.GetNextTextElementLength(text.AsSpan(at));
            if (Is(text.AsSpan(at, length)))
            {
                found.Add(new(at, length));
            }

            at += length;
        }

        return found.ToImmutable();
    }

    /// <summary>Whether a text is nothing but emoji, with or without spaces, and not more than so many.</summary>
    public static bool IsOnly(string text, int most = MostLarge)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > most * (Longest + 2) || text.AsSpan().IndexOfAny(Signs) < 0)
        {
            return false;
        }

        var count = 0;
        for (var at = 0; at < text.Length;)
        {
            var length = StringInfo.GetNextTextElementLength(text.AsSpan(at));
            var one = text.AsSpan(at, length);
            if (Is(one))
            {
                count++;
            }
            else if (!one.IsWhiteSpace())
            {
                return false;
            }

            at += length;
        }

        return count > 0 && count <= most;
    }

    /// <summary>Whether what a reader takes for one character is an emoji, and not a sign that is usually text, such as a check mark.</summary>
    private static bool Is(ReadOnlySpan<char> one)
    {
        if (one.Length > Longest || one.IndexOfAny(Signs) < 0 || one.Contains(AsText))
        {
            return false;
        }

        var text = one.ToString();
        if (one.Length == 1)
        {
            return Known.Value.Whole.Contains(text);
        }

        var bare = Bare(text);
        return Known.Value.Bare.Contains(bare) || IsNewer(bare);
    }

    /// <summary>It may be one from after this list was made: pictures alone, or joined.</summary>
    private static bool IsNewer(string bare)
    {
        var isPicture = false;
        foreach (var rune in bare.EnumerateRunes())
        {
            isPicture |= rune.Value is >= 0x1F300 and <= 0x1FAFF;
            if (rune.Value is not (>= 0x1F300 and <= 0x1FAFF or >= 0x2600 and <= 0x27BF or >= 0x2B00 and <= 0x2BFF or Joiner))
            {
                return false;
            }
        }

        return isPicture;
    }

    /// <summary>Without skin tones, and without the signs that some programs leave out.</summary>
    private static string Bare(string emoji)
    {
        var bare = new StringBuilder(emoji.Length);
        foreach (var rune in emoji.EnumerateRunes())
        {
            if (rune.Value is not (AsPicture or >= 0x1F3FB and <= 0x1F3FF))
            {
                bare.Append(rune);
            }
        }

        return bare.ToString();
    }
}
