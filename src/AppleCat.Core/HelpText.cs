// AppleCat, an accessible IRC client for Linux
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
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace AppleCat.Core;

/// <summary>What /help says about one thing, to be read in a window or a pager.</summary>
/// <param name="Title">What the window is called, such as "Help for join".</param>
/// <param name="Lines">The same as /help would write in the message list.</param>
/// <param name="Find">What /help says about something else that is named in it, or null when that is nothing.</param>
public sealed partial record HelpText(string Title, ImmutableArray<string> Lines, Func<string, HelpText?> Find)
{
    /// <summary>What the address of a link to other help begins with. The rest is what comes after /help.</summary>
    private const string Start = "#help-";

    /// <summary>What there is more to read about: the settings of a subject, each at the start of its line.</summary>
    internal IReadOnlySet<string> Linked { get; init; } = ImmutableHashSet<string>.Empty;

    /// <summary>All of it as HTML for below the title. Each name that has help of its own is a link.</summary>
    public string Body
    {
        get
        {
            var page = new StringBuilder();
            foreach (var line in Lines)
            {
                page.Append("<p>").Append(WithLinks(line)).Append("</p>\n");
            }

            return page.ToString();
        }
    }

    /// <summary>What a link asks for, or null when it isn't one to other help.</summary>
    /// <param name="address">Its target, which can have an address of the page before it.</param>
    public static string? AskedBy(string? address) =>
        address?.IndexOf(Start, StringComparison.Ordinal) is >= 0 and var at ? Uri.UnescapeDataString(address[(at + Start.Length)..]) : null;

    private string WithLinks(string line)
    {
        // Lists of names, which can end with a sentence.
        foreach (var start in (string[])["See also /help ", "Settings for this: ", "Topics: ", "Settings by subject: "])
        {
            if (line.StartsWith(start, StringComparison.Ordinal))
            {
                var end = line.IndexOf(". /help", StringComparison.Ordinal) is > 0 and var at ? at : line.Length;
                return Encode(start.Replace(" /help", "", StringComparison.Ordinal))
                    + string.Join(", ", line[start.Length..end].Split(", ").Select(n => Name().IsMatch(n) && !n.EndsWith(".NAME", StringComparison.Ordinal) ? Link(n, n) : Encode(n)))
                    + Encode(line[end..]);
            }
        }

        if (line.IndexOf(": ", StringComparison.Ordinal) is > 0 and var colon && Linked.Contains(line[..colon]))
        {
            return Link(line[..colon], line[..colon]) + Encode(line[colon..]);
        }

        var text = new StringBuilder();
        var from = 0;
        foreach (Match told in Told().Matches(line))
        {
            var asked = told.Groups[1].Value.TrimEnd('.');
            if (Find(asked) is not null)
            {
                text.Append(Encode(line[from..told.Index])).Append(Link(asked, "/help " + asked));
                from = told.Groups[1].Index + asked.Length;
            }
        }

        return text.Append(Encode(line[from..])).ToString();
    }

    private static string Link(string asked, string text) => $"<a href=\"{Start}{Uri.EscapeDataString(asked)}\">{Encode(text)}</a>";

    private static string Encode(string text) => WebUtility.HtmlEncode(text);

    [GeneratedRegex(@"^[\w.\-]+(?: [\w.\-]+)?$")]
    private static partial Regex Name();

    [GeneratedRegex(@"(?<!\S)/help ((?:(?:set|toggle|network|chanset|plugin|script) (?!tells\b|and\b))?[\w.\-]+)")]
    private static partial Regex Told();
}
