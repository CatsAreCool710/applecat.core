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
/// <param name="Sender">Only messages of this one count. Empty for those of everyone.</param>
/// <param name="Words">What is in the messages. Empty when only the sender counts.</param>
/// <param name="Names">What makes two nicks the same on the network.</param>
/// <param name="Line">A message that was found by its words in another order, or null.</param>
public sealed record FoundWords(string Sender, string Words, IEqualityComparer<string> Names, ChatLine? Line = null)
{
    /// <summary>A message can be long, and a word one letter.</summary>
    private const int Most = 200;

    /// <summary>Whether a message is one of those that are looked for.</summary>
    public bool Fits(ChatLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return line is { IsChat: true, IsDeleted: false } && (Has(line.Sender, line.PlainText) || line == Line);
    }

    /// <summary>The same for the parts of one, as text without formatting.</summary>
    internal bool Has(string sender, string text) =>
        (Sender.Length > 0 || Words.Length > 0) && (Sender.Length == 0 || Names.Equals(sender, Sender)) && text.Contains(Words, StringComparison.CurrentCultureIgnoreCase);

    /// <summary>
    /// Where the words are in what is shown of a message, without its formatting. Nothing for one
    /// that isn't looked for.
    /// </summary>
    public ImmutableArray<TextPart> In(ChatLine line, string shown)
    {
        ArgumentNullException.ThrowIfNull(shown);
        if (Words.Length == 0 || !Fits(line))
        {
            return [];
        }

        var found = Places(shown, Words);
        if (found.Count == 0 && line == Line)
        {
            // Each by itself, and none in another, so that the parts are in order and apart.
            foreach (var word in Words.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).OrderByDescending(w => w.Length))
            {
                found.AddRange(Places(shown, word).Where(p => !found.Exists(f => f.Start < p.End && p.Start < f.End)).ToList());
            }

            found.Sort((a, b) => a.Start.CompareTo(b.Start));
        }

        return [.. found];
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
