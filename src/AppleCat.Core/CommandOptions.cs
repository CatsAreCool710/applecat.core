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

namespace AppleCat.Core;

/// <summary>
/// The options of a command, such as -nick ann, and the words besides them. A value with spaces
/// goes in quotes. The start of an option's name is enough where no other starts the same.
/// </summary>
internal sealed class CommandOptions
{
    private readonly Dictionary<string, string> _given = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The words that belong to no option.</summary>
    public List<string> Words { get; } = [];

    /// <summary>What is wrong with them, or null.</summary>
    public string? Problem { get; private set; }

    public IReadOnlyCollection<string> Given => _given.Keys;

    public bool Has(string option) => _given.ContainsKey(option);

    /// <summary>What was typed after an option, or nothing.</summary>
    public string this[string option] => _given.GetValueOrDefault(option, "");

    /// <param name="known">The options there are, without the dash, and whether each takes a value.</param>
    /// <param name="conflicts">Pairs of options of which only one makes sense.</param>
    public static CommandOptions Read(string text, ImmutableDictionary<string, bool> known, params (string First, string Second)[] conflicts)
    {
        var read = new CommandOptions();
        var words = SplitWords(text);
        var areOver = false;
        for (var i = 0; i < words.Count; i++)
        {
            var (word, isQuoted) = words[i];
            if (areOver || isQuoted || word.Length < 2 || word[0] != '-')
            {
                read.Words.Add(word);
                continue;
            }

            if (word == "--")
            {
                areOver = true;
                continue;
            }

            var name = word[1..].ToLowerInvariant();
            var fitting = known.ContainsKey(name) ? [name] : known.Keys.Where(k => k.StartsWith(name, StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToList();
            if (fitting.Count != 1)
            {
                if (fitting.Count == 0 && read.Words.Count > 1)
                {
                    read.Problem ??= $"There is no option {word}. To use that word itself, put -- before it";
                    read.Words.Add(word);
                    continue;
                }

                read.Problem ??= fitting.Count == 0 ? $"There is no option {word}" : $"{word} can be {string.Join(" or ", fitting.Select(f => "-" + f))}";
                continue;
            }

            if (!known[fitting[0]])
            {
                read._given[fitting[0]] = "";
            }
            else if (i + 1 < words.Count)
            {
                read._given[fitting[0]] = words[++i].Text;
            }
            else
            {
                read.Problem ??= $"-{fitting[0]} needs something after it";
            }
        }

        foreach (var (first, second) in conflicts)
        {
            if (read.Has(first) && read.Has(second))
            {
                read.Problem ??= $"-{first} and -{second} can't go together";
                break;
            }
        }

        return read;
    }

    /// <summary>Words, where one in quotes can have spaces.</summary>
    internal static List<(string Text, bool IsQuoted)> SplitWords(string text)
    {
        List<(string, bool)> words = [];
        for (var i = 0; i < text.Length;)
        {
            if (char.IsWhiteSpace(text[i]))
            {
                i++;
                continue;
            }

            // The quote that ends it has a space or nothing after it, so that others can be within.
            if (text[i] is '"' or '\'')
            {
                var end = i;
                do
                {
                    end = text.IndexOf(text[i], end + 1);
                }
                while (end > 0 && end + 1 < text.Length && !char.IsWhiteSpace(text[end + 1]));

                if (end > 0)
                {
                    words.Add((text[(i + 1)..end], true));
                    i = end + 1;
                    continue;
                }
            }

            var start = i;
            while (i < text.Length && !char.IsWhiteSpace(text[i]))
            {
                i++;
            }

            words.Add((text[start..i], false));
        }

        return words;
    }

    /// <summary>A name as it can be typed again.</summary>
    internal static string Quoted(string name) => name.Any(char.IsWhiteSpace) ? $"\"{name}\"" : name;
}
