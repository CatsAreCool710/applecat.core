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
using System.Globalization;

namespace AppleCat.Core;

/// <summary>What is looked for in a conversation, to mark it in the messages.</summary>
/// <param name="Search">What was typed.</param>
/// <param name="Names">What makes two nicks the same on the network.</param>
/// <param name="Line">A message that was found by its words in another order, or null.</param>
public sealed record FoundWords(SearchWords Search, IEqualityComparer<string> Names, ChatLine? Line = null)
{
    /// <summary>A message can be long, and a word one letter.</summary>
    private const int Most = 200;

    /// <summary>Whether a message is one of those that are looked for.</summary>
    public bool Fits(ChatLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return line is { IsChat: true, IsDeleted: false } && (Has(line.Sender, line.PlainText, line.Time, line.IsMention) || line == Line);
    }

    /// <summary>The same for the parts of one, as text without formatting.</summary>
    internal bool Has(string sender, string text, DateTimeOffset time, bool isMention) => !Search.IsEmpty && Search.Fits(sender, text, time, isMention, Names);

    /// <summary>
    /// Where the words are in what is shown of a message, without its formatting. Nothing for one
    /// that isn't looked for.
    /// </summary>
    public ImmutableArray<TextPart> In(ChatLine line, string shown)
    {
        ArgumentNullException.ThrowIfNull(shown);
        if ((Search.Text.Length == 0 && Search.Exact.IsEmpty) || !Fits(line))
        {
            return [];
        }

        // None is in another, so that the parts are apart.
        var found = new List<TextPart>();
        void Take(IEnumerable<TextPart> more) => found.AddRange(more.Where(p => !found.Exists(f => f.Start < p.End && p.Start < f.End)).Take(Most - found.Count).ToList());
        foreach (var exact in Search.Exact)
        {
            Take(Places(shown, exact).Where(p => SearchWords.IsApart(shown, p.Start, p.Length)));
        }

        var together = Search.Text.Length == 0 ? [] : Places(shown, Search.Text);
        Take(together);
        if (together.Count == 0 && line == Line)
        {
            foreach (var word in Search.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).OrderByDescending(w => w.Length))
            {
                Take(Places(shown, word));
            }
        }

        return [.. found.OrderBy(f => f.Start)];
    }

    private static List<TextPart> Places(string text, string words)
    {
        var found = new List<TextPart>();
        var compare = CultureInfo.CurrentCulture.CompareInfo;
        for (var at = 0; at < text.Length && found.Count < Most;)
        {
            var index = compare.IndexOf(text.AsSpan(at), words, CompareOptions.IgnoreCase, out var length);
            if (index < 0 || length == 0)
            {
                break;
            }

            found.Add(new(at + index, length));
            at += index + length;
        }

        return found;
    }
}
