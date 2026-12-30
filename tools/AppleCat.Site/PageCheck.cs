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

using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace AppleCat.Site;

/// <summary>Looks through finished pages for what makes them hard to use or doesn't work on the server.</summary>
internal static class PageCheck
{
    /// <summary>Every problem, with its page. The server refuses styles, scripts and pictures that aren't files of its own.</summary>
    public static List<string> Problems(string folder)
    {
        var parser = new HtmlParser();
        var pages = Directory.EnumerateFiles(folder, "*.html", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .ToDictionary(Path.GetFullPath, file => parser.ParseDocument(File.ReadAllText(file)), StringComparer.Ordinal);
        if (pages.Count == 0)
        {
            return [$"{folder} has no pages"];
        }

        return [.. pages.SelectMany(page => Problems(folder, page.Key, page.Value, pages).Select(problem => $"{Path.GetRelativePath(folder, page.Key)}: {problem}"))];
    }

    private static IEnumerable<string> Problems(string folder, string file, IDocument page, Dictionary<string, AngleSharp.Html.Dom.IHtmlDocument> pages)
    {
        if (string.IsNullOrEmpty(page.DocumentElement.GetAttribute("lang")))
        {
            yield return "says no language";
        }

        if (string.IsNullOrWhiteSpace(page.Title))
        {
            yield return "has no title";
        }

        if (page.QuerySelectorAll("main").Length != 1 || page.QuerySelectorAll("h1").Length != 1)
        {
            yield return "needs one main part and one h1";
        }

        if (page.QuerySelector("a")?.GetAttribute("href") is not ['#', .. var start] || page.GetElementById(start)?.LocalName != "main")
        {
            yield return "doesn't start with a link that skips to the main part";
        }

        if (page.QuerySelector("nav:not([aria-label])") is not null)
        {
            yield return "has navigation without a name";
        }

        var help = page.QuerySelector("footer a[href='ircs://irc.stormux.org:6697/applecat']");
        if (help?.TextContent != "#applecat on irc.stormux.org" || help.ParentElement is not { } note
            || !note.TextContent.Contains("You can also ask in #applecat on irc.stormux.org.", StringComparison.Ordinal)
            || !note.TextContent.Contains("The channel is public. Don't post passwords there.", StringComparison.Ordinal))
        {
            yield return "gives no public channel for help";
        }

        var level = 0;
        foreach (var heading in page.QuerySelectorAll("h1, h2, h3, h4, h5, h6"))
        {
            var next = heading.LocalName[1] - '0';
            if (next > level + 1)
            {
                yield return $"skips a heading level at \"{heading.TextContent.Trim()}\"";
            }

            level = next;
        }

        if (page.QuerySelector("[style], style, script, img[src^='data:']") is { } refused)
        {
            yield return $"has a {refused.LocalName} that the server doesn't allow";
        }

        if (page.QuerySelector("img:not([alt])") is not null)
        {
            yield return "has a picture without a text";
        }

        foreach (var twice in page.QuerySelectorAll("[id]").GroupBy(e => e.Id, StringComparer.Ordinal).Where(g => g.Count() > 1))
        {
            yield return $"uses the id {twice.Key} twice";
        }

        foreach (var element in page.QuerySelectorAll("a, link, img"))
        {
            var link = element.GetAttribute(element.LocalName == "img" ? "src" : "href") ?? "";
            if (element.LocalName == "a" && element.TextContent.Trim().Length == 0)
            {
                yield return $"has a link without a text, to {link}";
            }

            if (Uri.TryCreate(link, UriKind.Absolute, out var elsewhere) && !elsewhere.IsFile)
            {
                if (elsewhere.GetLeftPart(UriPartial.Path).StartsWith(Pages.GitHub, StringComparison.OrdinalIgnoreCase)
                    && elsewhere.Segments.Length > 2 && !Pages.IsRepository(elsewhere.Segments[2].TrimEnd('/')))
                {
                    yield return $"links to an unknown repository, {link}";
                }

                if (element.LocalName != "a")
                {
                    yield return $"takes {link} from another server";
                }

                continue;
            }

            var parts = link.Split('#', 2);
            var local = Uri.UnescapeDataString(parts[0]);
            var target = local.Length == 0 ? file : local.StartsWith(Pages.Root, StringComparison.Ordinal)
                ? Path.GetFullPath(Path.Combine(folder, local[Pages.Root.Length..]))
                : Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, local));
            if (Directory.Exists(target))
            {
                target = Path.Combine(target, "index.html");
            }

            if (link.Length == 0 || !File.Exists(target)
                || (parts is [_, var id] && pages.TryGetValue(target, out var other) && other.GetElementById(Uri.UnescapeDataString(id)) is null))
            {
                yield return $"has a link that leads nowhere, {(link.Length == 0 ? element.TextContent.Trim() : link)}";
            }
        }
    }
}
