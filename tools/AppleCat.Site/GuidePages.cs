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
using System.Text.RegularExpressions;
using AppleCat.Core;
using static AppleCat.Site.Pages;

namespace AppleCat.Site;

/// <summary>The front page, a section for each version of AppleCat with its own guides, and where the versions differ.</summary>
internal static partial class GuidePages
{
    /// <param name="Name">What it is called in links, and the name of its folder on the site.</param>
    /// <param name="Of">What it is called in a sentence.</param>
    private sealed record Section(string Name, string Title, string Of, ClientVersion Version, string About, string Getting);

    private static readonly Section[] _sections =
    [
        new("windows", "AppleCat for Windows", "Windows", ClientVersion.Windows,
            "For 64-bit Windows 10, version 1809 or later, and Windows 11. It works with NVDA, JAWS, Narrator and other screen readers.",
            $"<a href=\"{GitHub}applecat.windows/releases\">Download it from GitHub</a>. Under Assets, choose the file ending in setup.exe to install AppleCat or portable.zip to run it without installing."),
        new("mac", "AppleCat for the Mac", "the Mac", ClientVersion.Mac,
            "For macOS 14 and later. It works with VoiceOver.",
            $"<a href=\"{GitHub}applecat.mac/releases\">Download it from GitHub</a>. Under Assets, choose AppleCat for the Mac (disk image). Its file name ends in .dmg."),
        new("linux", "AppleCat for the Linux desktop", "the Linux desktop", ClientVersion.Linux,
            "For 64-bit Linux with GTK 4.14 or later. It works with Orca and Cthulhu.",
            $"<a href=\"{GitHub}applecat-pkgbuilds\">Packages for Arch Linux</a>, or <a href=\"{GitHub}applecat.linux/releases\">download applecat from GitHub</a>. Under Assets, choose applecat for your processor. The name ends in x86_64.tar.gz for x86-64 or aarch64.tar.gz for Arm64."),
        new("terminal", "AppleCat in the Linux terminal", "the Linux terminal", ClientVersion.Terminal,
            "For 64-bit Linux, on a text console, in a terminal window or over SSH, also in GNU Screen and tmux. It works with Fenrir, Orca and Cthulhu. The program is called applecat-cli.",
            $"<a href=\"{GitHub}applecat-pkgbuilds\">Packages for Arch Linux</a>, or <a href=\"{GitHub}applecat.linux/releases\">download applecat-cli from GitHub</a>. Under Assets, choose applecat-cli for your processor. The name ends in x86_64.tar.gz for x86-64 or aarch64.tar.gz for Arm64."),
        new("mac-terminal", "AppleCat in the Mac terminal", "the Mac terminal", ClientVersion.MacTerminal,
            "For macOS 14 and later on a Mac with Apple silicon, in Terminal or another terminal window or over SSH, also in GNU Screen and tmux. It works with VoiceOver. The program is called applecat-cli, and is apart from AppleCat for the Mac.",
            $"Install it with <a href=\"https://brew.sh\">Homebrew</a>: type <code>brew install catsarecool710/applecat/applecat-cli</code> in Terminal. You can also <a href=\"{GitHub}applecat.linux/releases\">download applecat-cli from GitHub</a>. Under Assets, its name ends in macos-arm64.tar.gz."),
    ];

    /// <param name="folders">The guides of each version by its name, and those for its development builds by its name and -dev.</param>
    public static void Write(string scripting, string differences, string output, IReadOnlyDictionary<string, string> folders)
    {
        if (folders.Keys.FirstOrDefault(f => !_sections.Any(s => f == s.Name || f == s.Name + "-dev")) is { } unknown)
        {
            throw new InvalidDataException($"There is no version called {unknown}.");
        }

        // Each version is in a repository of its own, so one can be without guides for a while. That holds up none of the others.
        var all = _sections.Select(s => (Section: s, Stable: Read(s, ""), Dev: Read(s, "-dev"))).ToList();
        var isWhole = all.TrueForAll(s => (s.Stable ?? s.Dev) is not null);
        foreach (var (without, _, _) in all.Where(s => (s.Stable ?? s.Dev) is null))
        {
            Console.Error.WriteLine($"There are no guides for {without.Of} yet, so its page is without them.");
        }

        List<Guide>? Read(Section section, string ending) => folders.TryGetValue(section.Name + ending, out var folder) && Directory.Exists(folder)
            ? Guide.ReadAll(folder, scripting, section.Version) : null;

        // Each heading there is the title of a guide, so that the guide can lead to it.
        var different = Guide.ReadOne(differences);
        string? GuideOf(string name) => all.FirstOrDefault(s => (s.Stable ?? s.Dev)?.Any(g => g.Name == name) == true).Section?.Name;
        string BetweenSections(string name)
        {
            var section = name.Split('/')[1];
            return all.Any(s => s.Section.Name == section && (s.Stable ?? s.Dev) is null) ? $"../{section}/" : name;
        }

        var text = different.Body(name => name.StartsWith("../", StringComparison.Ordinal) ? BetweenSections(name)
            : GuideOf(name) is { } place ? $"../{place}/{name}/" : "../");
        var places = Headings().Matches(text).ToDictionary(m => WebUtility.HtmlDecode(m.Groups["text"].Value), m => m.Groups["id"].Value, StringComparer.Ordinal);
        if (isWhole && places.Keys.FirstOrDefault(p => !all.Any(s => (s.Stable ?? s.Dev)!.Any(g => g.Title == p))) is { } wrong)
        {
            throw new InvalidDataException($"{differences} has the heading {wrong}, which isn't the title of a guide.");
        }

        Missing(output);
        Save(output, "", 0, "AppleCat", "home", Home(GuideOf));
        Save(output, "docs", 1, different.Title, "docs", $"<p>Each version has guides of its own:</p>\n{Versions("../")}{text}");
        foreach (var (section, stable, dev) in all)
        {
            // Until there is a release, those for development builds are the only ones.
            Write(section, stable ?? dev ?? [], section.Name, stable is null, stable is not null && dev is not null);
            if (stable is not null && dev is not null)
            {
                Write(section, dev, section.Name + "/dev", isDevelopment: true, hasOther: false);
            }
        }

        void Write(Section section, List<Guide> guides, string folder, bool isDevelopment, bool hasOther)
        {
            var depth = folder.Count(c => c == '/') + 1;
            var up = string.Concat(Enumerable.Repeat("../", depth));
            var page = new StringBuilder($"<p>{Encode(section.About)}</p>\n<h2>Download</h2>\n<p>{section.Getting}{(guides.Count > 0 ? " <a href=\"getting-started/\">Getting started</a> says how to install it, and how to check first that the download is ours." : "")}</p>\n");
            page.Append(depth > 1 ? "<p>These guides are for development builds. <a href=\"../\">Those for the stable version</a> are the ones for most people.</p>\n"
                : guides.Count == 0 ? "<p>Its guides aren't on this site yet. In AppleCat, <code>/help</code> tells about every command.</p>\n"
                : isDevelopment ? "<p>There is no finished release yet, only development builds, which have the newest changes and may have bugs. These guides are for them.</p>\n"
                : hasOther ? "<p>There are <a href=\"dev/\">guides for development builds</a> too.</p>\n" : "");
            foreach (var (title, isReference) in new[] { ("Guides", false), ("To look things up", true) }.Where(_ => guides.Count > 0))
            {
                page.Append(CultureInfo.InvariantCulture, $"<h2>{title}</h2>\n<ul>\n");
                guides.Where(g => g.IsReference == isReference).ToList()
                    .ForEach(g => page.Append(CultureInfo.InvariantCulture, $"<li><a href=\"{g.Name}/\">{Encode(g.Title)}</a></li>\n"));
                page.Append("</ul>\n");
            }

            page.Append(CultureInfo.InvariantCulture, $"<h2>Other versions</h2>\n<p><a href=\"{up}docs/\">Where the versions differ</a> compares them.</p>\n");
            Save(output, folder, depth, section.Title + (depth > 1 ? ", development builds" : ""), section.Name, page.ToString());
            foreach (var guide in guides)
            {
                var next = guides.ElementAtOrDefault(guides.IndexOf(guide) + 1);
                var others = string.Join(", ", all.Where(o => o.Section != section && (o.Stable ?? o.Dev)?.Any(g => g.Name == guide.Name) == true)
                    .Select(o => $"<a href=\"{up}../{o.Section.Name}/{guide.Name}/\">{Encode(o.Section.Of)}</a>"));
                Save(output, $"{folder}/{guide.Name}", depth + 1, guide.Title, section.Name, guide.Body(name => name.StartsWith("../", StringComparison.Ordinal) ? up + BetweenSections(name) : $"../{name}/")
                    + $"<p>{(next is null ? "" : $"Next: <a href=\"../{next.Name}/\">{Encode(next.Title)}</a>. ")}<a href=\"../\">All guides for {Encode(section.Of)}</a>.</p>\n"
                    + (others.Length > 0 ? $"<p>This page for other versions: {others}.{(places.TryGetValue(guide.Title, out var place) ? $" <a href=\"{up}../docs/#{place}\">Where they differ</a>." : "")}</p>\n" : ""),
                    $"{guide.Title}, {section.Title}");
            }
        }
    }

    private static string Versions(string up) =>
        "<ul>\n" + string.Concat(_sections.Select(s => $"<li><a href=\"{up}{s.Name}/\">{Encode(s.Title)}</a></li>\n")) + "</ul>\n";

    private static string Home(Func<string, string?> guideOf)
    {
        var references = new StringBuilder();
        foreach (var (name, title) in new[] { ("scripting", "Writing scripts"), ("games", "Writing games"), ("plugins", "Writing plugins") })
        {
            if (guideOf(name) is { } section)
            {
                references.Append(CultureInfo.InvariantCulture, $"<li><a href=\"{section}/{name}/\">{title}</a></li>\n");
            }
        }

        return $"""
        <p>AppleCat is an IRC client for Windows, the Mac and Linux, made to work as well with a screen reader as without one. It is free software.</p>
        <ul>
        <li>Several networks at once, with bouncers such as ZNC and soju</li>
        <li>Speech through your screen reader, with your choice of what is said and how</li>
        <li>Sounds for {Sounds.All.Length} events, and notifications that you can answer</li>
        <li>History that starts where you left off, and text logs</li>
        <li>Scripts and plugins</li>
        </ul>
        <h2>Get AppleCat</h2>
        <p>Each version has a page with its download and guides. <a href="docs/">Where the versions differ</a> compares them.</p>
        {string.Concat(_sections.Select(s => $"<h3><a href=\"{s.Name}/\">{Encode(s.Title)}</a></h3>\n<p>{Encode(s.About)}</p>\n"))}
        <h2>Add to it</h2>
        <ul>
        <li><a href="scripts/">Scripts</a> add commands, games and more, and work in every version unless they say otherwise.</li>
        <li><a href="plugins/">Plugins</a> are programs, and some are only for some systems.</li>
        {references}</ul>

        """;
    }

    [GeneratedRegex("<h2 id=\"(?<id>[^\"]+)\">(?<text>[^<]*)</h2>")]
    private static partial Regex Headings();
}
