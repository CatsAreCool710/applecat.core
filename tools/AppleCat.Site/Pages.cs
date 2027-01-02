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
using System.Net;
using System.Text;
using AngleSharp.Html.Parser;
using AppleCat.Core;

namespace AppleCat.Site;

/// <summary>The website. It has no scripts, and works in any browser.</summary>
internal static class Pages
{
    public const string GitHub = "https://github.com/CatsAreCool710/";

    public static bool IsRepository(string name) => Repositories.Contains(name);

    private static readonly HashSet<string> Repositories = new(StringComparer.OrdinalIgnoreCase)
    {
        "applecat.irc", "applecat.core", "applecat.windows", "applecat.linux", "applecat.mac", "applecat-site",
        "applecat-plugins", "applecat-scripts", "applecat-pkgbuilds", "applecat-plugin-template", "applecat-script-template",
    };

    public static string Root => Core.Extensions.Catalog.Site.AbsolutePath;

    /// <summary>The address can be missing at any depth, so every link starts at the site.</summary>
    public static void Missing(string output) =>
        Save(output, "", 0, "Page not found", "", $"<p>There is no page at this address. Go to <a href=\"{Root}\">AppleCat</a> or <a href=\"{Root}docs/\">the guides for each version</a>.</p>\n", isMissing: true);

    /// <summary>Writes a page into a folder of its own.</summary>
    /// <param name="depth">How many folders it is under the front page.</param>
    /// <param name="part">Which part of the site it is in.</param>
    /// <param name="pageTitle">What the browser calls it, when that isn't the title and AppleCat.</param>
    public static void Save(string output, string folder, int depth, string title, string part, string body, string? pageTitle = null, bool isMissing = false)
    {
        var up = isMissing ? Root : string.Concat(Enumerable.Repeat("../", depth));
        string Link(string name, string text) =>
            $"<li><a href=\"{up}{(name == "home" ? up.Length == 0 ? "./" : "" : name + "/")}\"{(name == part ? " aria-current=\"true\"" : "")}>{text}</a></li>";
        var path = Path.Combine(output, folder);
        Directory.CreateDirectory(path);
        Write(Path.Combine(path, isMissing ? "404.html" : "index.html"), $"""
            <!DOCTYPE html>
            <html lang="en">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>{Encode(pageTitle ?? (title.StartsWith("AppleCat", StringComparison.Ordinal) ? title : title + " - AppleCat"))}</title>
            <link rel="stylesheet" href="{up}style.css">
            </head>
            <body>
            <a class="skip" href="#content">Skip to content</a>
            <header>
            <nav aria-label="AppleCat">
            <ul>
            {Link("home", "AppleCat")}
            {Link("windows", "Windows")}
            {Link("mac", "Mac")}
            {Link("linux", "Linux")}
            {Link("terminal", "Linux terminal")}
            {Link("mac-terminal", "Mac terminal")}
            {Link("scripts", "Scripts")}
            {Link("plugins", "Plugins")}
            </ul>
            </nav>
            </header>
            <main id="content" tabindex="-1">
            <h1>{Encode(title)}</h1>
            {body}</main>
            <footer>
            <p><a href="{up}contents/">All pages</a></p>
            <p>AppleCat is free software under the GPL, version 3 or later. <a href="https://github.com/CatsAreCool710?tab=repositories&amp;q=applecat">Its source is on GitHub</a>.</p>
            <p>You can also ask in <a href="ircs://irc.stormux.org:6697/applecat">#applecat on irc.stormux.org</a>. The channel is public. Don't post passwords there.</p>
            </footer>
            </body>
            </html>

            """);

        // Each part of the site is published by itself, so each brings the same style.
        using var style = new StreamReader(typeof(Pages).Assembly.GetManifestResourceStream("style.css")!);
        Write(Path.Combine(output, "style.css"), style.ReadToEnd());
    }

    /// <summary>All the guides and both catalogs are in place by now.</summary>
    public static void Contents(string output)
    {
        var parser = new HtmlParser();
        var pages = Directory.GetFiles(output, "*.html", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(output, path).Replace('\\', '/'))
            .Where(path => path != "contents/index.html")
            .Order(StringComparer.Ordinal)
            .GroupBy(path => path.Contains('/', StringComparison.Ordinal) && path != "docs/index.html" ? path.Split('/')[0] : "");
        var list = new StringBuilder();
        foreach (var group in pages)
        {
            var heading = group.Key switch
            {
                "" => "AppleCat",
                "terminal" => "Linux terminal",
                "mac-terminal" => "Mac terminal",
                _ => char.ToUpperInvariant(group.Key[0]) + group.Key[1..],
            };
            list.Append(CultureInfo.InvariantCulture, $"<h2>{Encode(heading)}</h2>\n<ul>\n");
            foreach (var file in group)
            {
                using var page = parser.ParseDocument(File.ReadAllText(Path.Combine(output, file)));
                var name = page.QuerySelector("h1")?.TextContent ?? page.Title ?? file;
                if (file.Contains("/dev/", StringComparison.Ordinal) && !file.EndsWith("/dev/index.html", StringComparison.Ordinal))
                {
                    name += ", development builds";
                }

                var link = file.EndsWith("index.html", StringComparison.Ordinal) ? file[..^"index.html".Length] : file;
                list.Append(CultureInfo.InvariantCulture, $"<li><a href=\"../{Encode(link)}\">{Encode(name)}</a></li>\n");
            }

            list.Append("</ul>\n");
        }

        Save(output, "contents", 1, "All pages", "contents", list.ToString());
    }

    public static void Write(string path, string text) => File.WriteAllText(path, text.ReplaceLineEndings("\n"));

    public static string Encode(string text) => WebUtility.HtmlEncode(text);
}
