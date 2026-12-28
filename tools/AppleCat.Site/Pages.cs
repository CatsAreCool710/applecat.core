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
using AppleCat.Core;

namespace AppleCat.Site;

/// <summary>The website. It has no scripts, and works in any browser.</summary>
internal static class Pages
{
    private const string Releases = "https://github.com/CatsAreCool710/applecat.windows/releases";

    public static void WriteSite(List<Guide> guides, string output, bool isDevelopment)
    {
        if (!isDevelopment)
        {
            Save(output, "", 0, "AppleCat", "home", Home());
        }

        var folder = isDevelopment ? "docs/dev" : "docs";
        var depth = isDevelopment ? 2 : 1;
        var intro = new StringBuilder();
        if (isDevelopment)
        {
            intro.Append("<p>These are for development builds. <a href=\"../\">The guides for the stable version</a> are the ones for most people.</p>\n");
        }

        foreach (var (title, isReference) in new[] { ("Guides", false), ("To look things up", true) })
        {
            intro.Append(CultureInfo.InvariantCulture, $"<h2>{title}</h2>\n<ul>\n");
            guides.Where(g => g.IsReference == isReference).ToList()
                .ForEach(g => intro.Append(CultureInfo.InvariantCulture, $"<li><a href=\"{g.Name}/\">{Encode(g.Title)}</a></li>\n"));
            intro.Append("</ul>\n");
        }

        Save(output, folder, depth, isDevelopment ? "Guides for development builds" : "Guides", "docs", intro.ToString());
        foreach (var guide in guides)
        {
            var next = guides.ElementAtOrDefault(guides.IndexOf(guide) + 1);
            Save(output, $"{folder}/{guide.Name}", depth + 1, guide.Title, "docs", guide.Body(name => $"../{name}/")
                + $"<p>{(next is null ? "" : $"Next: <a href=\"../{next.Name}/\">{Encode(next.Title)}</a>. ")}<a href=\"../\">All guides</a>.</p>\n");
        }
    }

    private static string Home() => $"""
        <p>AppleCat is an IRC client for Windows, made to work as well with a screen reader as without one. It is free software.</p>
        <ul>
        <li>Several networks at once, with bouncers such as ZNC and soju</li>
        <li>Speech through your screen reader, with your choice of what is said and how</li>
        <li>Sounds for {Sounds.All.Length} events, and notifications that you can answer</li>
        <li>History that starts where you left off, and text logs</li>
        <li>Scripts and plugins</li>
        </ul>
        <h2>Download</h2>
        <p>AppleCat needs 64-bit Windows 10, version 1809 or later, or Windows 11. <a href="{Releases}">Every version is on GitHub</a>, each as an installer, whose name ends in setup.exe, and as a portable zip file.</p>
        <h2>Read more</h2>
        <ul>
        <li><a href="docs/getting-started/">Getting started</a>, and the <a href="docs/">other guides</a></li>
        <li><a href="scripts/">Scripts</a> and <a href="plugins/">plugins</a></li>
        </ul>

        """;

    /// <summary>Writes a page into a folder of its own.</summary>
    /// <param name="depth">How many folders it is under the front page.</param>
    /// <param name="part">Which part of the site it is in.</param>
    public static void Save(string output, string folder, int depth, string title, string part, string body)
    {
        var up = string.Concat(Enumerable.Repeat("../", depth));
        string Link(string name, string text) =>
            $"<li><a href=\"{up}{(name == "home" ? depth == 0 ? "./" : "" : name + "/")}\"{(name == part ? " aria-current=\"true\"" : "")}>{text}</a></li>";
        var path = Path.Combine(output, folder);
        Directory.CreateDirectory(path);
        Write(Path.Combine(path, "index.html"), $"""
            <!DOCTYPE html>
            <html lang="en">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>{Encode(part == "home" ? title : title + " - AppleCat")}</title>
            <link rel="stylesheet" href="{up}style.css">
            </head>
            <body>
            <a class="skip" href="#content">Skip to content</a>
            <header>
            <nav aria-label="AppleCat">
            <ul>
            {Link("home", "AppleCat")}
            {Link("docs", "Guides")}
            {Link("scripts", "Scripts")}
            {Link("plugins", "Plugins")}
            </ul>
            </nav>
            </header>
            <main id="content" tabindex="-1">
            <h1>{Encode(title)}</h1>
            {body}</main>
            <footer>
            <p>AppleCat is free software under the GPL, version 3 or later. <a href="https://github.com/CatsAreCool710/applecat.windows">Its source is on GitHub</a>.</p>
            </footer>
            </body>
            </html>

            """);

        // Each part of the site is published by itself, so each brings the same style.
        using var style = new StreamReader(typeof(Pages).Assembly.GetManifestResourceStream("style.css")!);
        Write(Path.Combine(output, "style.css"), style.ReadToEnd());
    }

    public static void Write(string path, string text) => File.WriteAllText(path, text.ReplaceLineEndings("\n"));

    public static string Encode(string text) => WebUtility.HtmlEncode(text);
}
