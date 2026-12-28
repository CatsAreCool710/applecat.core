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
using System.Text;
using AppleCat.Irc.Text;

namespace AppleCat.Core;

/// <summary>
/// Many people type *this* for bold, _this_ for underlined and /this/ for italics. It can be shown
/// that way, with the signs or without them.
/// </summary>
public static class Emphasis
{
    private const char Reset = '\x0F';

    /// <summary>
    /// A text with its formatting characters, and with those for what is between such signs. It comes
    /// back as it is when the user doesn't want that, or when it has none.
    /// </summary>
    /// <param name="isNick">Whether a word is the nick of someone there, as many begin and end with a _.</param>
    public static string Apply(string text, Preferences preferences, Func<string, bool>? isNick = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(preferences);
        if (!preferences.ShowsEmphasis || text.AsSpan().IndexOfAny('*', '_', '/') < 0)
        {
            return text;
        }

        var spans = FormattedText.Parse(text);
        var plain = string.Concat(spans.Select(s => s.Text));
        var found = Find(plain, preferences, isNick);
        if (found.Count == 0 || TextArt.Is(plain))
        {
            return text;
        }

        var all = new StringBuilder();
        var at = 0;
        TextStyle last = default;
        foreach (var span in spans)
        {
            foreach (var letter in span.Text)
            {
                var place = at++;
                var its = found.Find(f => f.Start <= place && place <= f.End);
                if (its.End > 0 && preferences.ReplacesEmphasis && (place == its.Start || place == its.End))
                {
                    continue;
                }

                var style = its.End == 0 ? span.Style : plain[its.Start] switch
                {
                    '*' => span.Style with { Bold = true },
                    '_' => span.Style with { Underline = true },
                    _ => span.Style with { Italic = true },
                };
                if (style != last)
                {
                    Write(all, style, letter);
                    last = style;
                }

                all.Append(letter);
            }
        }

        return all.ToString();
    }

    /// <summary>The words in a text that look underlined, but are the nicks of people there.</summary>
    internal static ImmutableArray<string> NicksIn(string text, Func<string, bool> isNick) =>
        text.Contains('_', StringComparison.Ordinal)
            ? [.. FormattedText.Strip(text).Split([' ', ',', ':', ';', '!', '?', '.', '(', ')', '"'], StringSplitOptions.RemoveEmptyEntries).Where(w => w is ['_', _, .., '_'] && isNick(w)).Distinct()] : [];

    /// <summary>Where such signs begin and end. They are at the ends of words, so that a_name_like_this, 2*3*4 and links stay as they are.</summary>
    private static List<(int Start, int End)> Find(string text, Preferences preferences, Func<string, bool>? isNick)
    {
        List<(int, int)> found = [];
        for (var i = 0; i < text.Length - 2; i++)
        {
            var sign = text[i];
            if (!(sign is '*' or '_' || (sign == '/' && preferences.HasEmphasisItalics))
                || (i > 0 && !char.IsWhiteSpace(text[i - 1]) && text[i - 1] is not ('(' or '[' or '"' or '\''))
                || char.IsWhiteSpace(text[i + 1]) || IsSign(text[i + 1]))
            {
                continue;
            }

            var end = text.IndexOf(sign, i + 1);
            if (end < 0 || char.IsWhiteSpace(text[end - 1]) || IsSign(text[end - 1]) || !EndsWord(text, end))
            {
                continue;
            }

            var inside = text.AsSpan((i + 1)..end);
            if (!inside.ContainsAnyInRange('a', 'z') && !inside.ToString().Any(char.IsLetterOrDigit))
            {
                continue;
            }

            if ((!preferences.HasEmphasisOfWords && inside.ToString().Any(char.IsWhiteSpace)) || (sign == '_' && isNick?.Invoke(text[i..(end + 1)]) == true))
            {
                continue;
            }

            found.Add((i, end));
            i = end;
        }

        return found;
    }

    private static bool IsSign(char c) => c is '*' or '_' or '/';

    /// <summary>A sign has nothing after it but the end of a sentence and the like. /home/.config is no italics.</summary>
    private static bool EndsWord(string text, int at) => at + 1 == text.Length || char.IsWhiteSpace(text[at + 1])
        || (text[at + 1] is '.' or ',' or ';' or ':' or '!' or '?' or ')' or ']' or '"' or '\'' && (at + 2 == text.Length || !char.IsLetterOrDigit(text[at + 2])));

    /// <summary>The characters that make text look like this from here on, whatever it looked like before.</summary>
    private static void Write(StringBuilder to, TextStyle style, char next)
    {
        to.Append(Reset);
        if (style.Foreground is not null || style.Background is not null)
        {
            var isExact = style.Foreground?.IsExact ?? style.Background!.Value.IsExact;
            string Code(TextColor? color) => color is not { } c ? "99" : isExact ? c.Value.ToString("X6", CultureInfo.InvariantCulture) : c.Value.ToString("00", CultureInfo.InvariantCulture);
            to.Append(isExact ? '\x04' : '\x03').Append(Code(style.Foreground));
            if (style.Background is { } back && back.IsExact == isExact)
            {
                to.Append(',').Append(Code(back));
            }
            else if (next == ',')
            {
                // Or what follows would be read as another color.
                to.Append("\x02\x02");
            }
        }

        foreach (var (isOn, code) in new[] { (style.Bold, '\x02'), (style.Italic, '\x1D'), (style.Underline, '\x1F'), (style.Strikethrough, '\x1E'), (style.Monospace, '\x11'), (style.Reversed, '\x16') })
        {
            if (isOn)
            {
                to.Append(code);
            }
        }
    }
}
