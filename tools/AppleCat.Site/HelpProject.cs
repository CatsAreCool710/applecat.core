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

using System.Text;
using System.Text.RegularExpressions;
using static AppleCat.Site.Pages;

namespace AppleCat.Site;

/// <summary>What Microsoft's help compiler makes AppleCat.chm of: the same guides, with contents and an index.</summary>
internal static partial class HelpProject
{
    // Its viewer is an old browser, so this is plain. It follows Windows' own colors and text size.
    private const string Style = "body{font:100%/1.5 'Segoe UI',sans-serif;margin:1em 1.5em}code,pre{font-family:Consolas,monospace}pre{white-space:pre-wrap;word-wrap:break-word}h2{margin-top:1.6em}h3{margin-bottom:.2em}p{margin:.4em 0}";

    public static void Write(List<Guide> guides, string output, string version)
    {
        Directory.CreateDirectory(output);
        var contents = new StringBuilder();
        var index = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var guide in guides)
        {
            var (file, body) = (guide.Name + ".html", guide.Body(name => name.StartsWith("../", StringComparison.Ordinal) ? new Uri(Core.Extensions.Catalog.Site, name[3..]).AbsoluteUri : name + ".html"));
            Pages.Write(Path.Combine(output, file), Core.HelpPage.Document(guide.Title, body, Style));
            Entry(contents, guide.Title, file);
            index[guide.Title] = file;
            var headings = Headings().Matches(body).Where(m => m.Groups["id"].Success || m.Groups["level"].Value == "2").ToList();
            if (headings.Any(h => h.Groups["id"].Success))
            {
                // Each heading in the contents too. A command is in the index by its name.
                contents.Append("<UL>\n");
                foreach (var heading in headings.Where(h => h.Groups["id"].Success))
                {
                    var name = System.Net.WebUtility.HtmlDecode(Tags().Replace(heading.Groups["text"].Value, ""));
                    var place = $"{file}#{heading.Groups["id"].Value}";
                    Entry(contents, name, place);
                    index.TryAdd(name.StartsWith('/') ? name.Split(' ')[0] : name, place);
                }

                contents.Append("</UL>\n");
            }
        }

        const string Before = "<!DOCTYPE HTML PUBLIC \"-//IETF//DTD HTML//EN\">\n<HTML><BODY>\n<UL>\n";
        const string After = "</UL>\n</BODY></HTML>\n";
        var entries = new StringBuilder();
        index.ToList().ForEach(i => Entry(entries, i.Key, i.Value));
        Old(output, "AppleCat.hhc", Before + contents + After);
        Old(output, "AppleCat.hhk", Before + entries + After);
        Old(output, "AppleCat.hhp", $"""
            [OPTIONS]
            Compatibility=1.1 or later
            Compiled file=AppleCat.chm
            Contents file=AppleCat.hhc
            Index file=AppleCat.hhk
            Default topic={guides[0].Name}.html
            Default Window=main
            Full-text search=Yes
            Language=0x409 English (United States)
            Title=AppleCat {version}

            [WINDOWS]
            main="AppleCat help","AppleCat.hhc","AppleCat.hhk","{guides[0].Name}.html","{guides[0].Name}.html",,,,,0x63520,,0x387e,,,,,,,,0

            [FILES]
            {string.Join('\n', guides.Select(g => g.Name + ".html"))}
            """);
    }

    private static void Entry(StringBuilder to, string name, string place) =>
        to.Append("<LI><OBJECT type=\"text/sitemap\"><param name=\"Name\" value=\"").Append(Encode(name)).Append("\"><param name=\"Local\" value=\"").Append(place).Append("\"></OBJECT>\n");

    /// <summary>The compiler knows no Unicode, and wants the line ends of Windows.</summary>
    private static void Old(string folder, string name, string text)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        File.WriteAllText(Path.Combine(folder, name), text.ReplaceLineEndings("\r\n"), Encoding.GetEncoding(1252));
    }

    [GeneratedRegex("<h(?<level>[23])(?: id=\"(?<id>[^\"]+)\")?>(?<text>.*?)</h[23]>", RegexOptions.Singleline)]
    private static partial Regex Headings();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex Tags();
}
