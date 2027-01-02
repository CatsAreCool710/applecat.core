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

using System.IO.Compression;
using System.Text;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using AppleCat.Core.Extensions;

namespace AppleCat.Site.Tests;

/// <summary>Write a small site to a folder of its own and read what a browser gets.</summary>
public sealed class SiteTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("applecat-site-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Site => Path.Combine(_folder, "site");

    private IDocument Read(string file) => new HtmlParser().ParseDocument(File.ReadAllText(Path.Combine(Site, file)));

    private void Scripts()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_folder, "scripts")).FullName;
        void Add(string name, string about)
        {
            var file = Path.Combine(folder, name + ".js");
            File.WriteAllText(file, "// A game\n// @version 1.0.0\n" + about);
            ExtensionPackage.OfScript(file).Save(Path.Combine(folder, name + ExtensionPackage.Ending));
        }

        Add("tally", "// @kind library\n// @group For script writers");
        Add("guess", "// @group Channel games\n// @uses Tally 1.0.0");
        CatalogPages.Write("scripts", folder, Path.Combine(Site, "scripts"));
    }

    [Fact]
    public void A_script_tells_which_library_it_needs_and_links_to_it()
    {
        Scripts();
        using var page = Read("scripts/guess/index.html");
        var body = page.QuerySelector("main")!;
        Assert.Contains("Needs the library", body.TextContent, StringComparison.Ordinal);
        Assert.Contains("1.0.0", body.QuerySelectorAll("li").Single(l => l.TextContent.Contains("Needs the library", StringComparison.Ordinal)).TextContent, StringComparison.Ordinal);
        Assert.NotNull(body.QuerySelector("a[href='../tally/']"));
        Assert.DoesNotContain("nothing besides AppleCat", body.TextContent, StringComparison.Ordinal);
        Assert.Contains("installs the library", body.TextContent, StringComparison.Ordinal);
    }

    private void Plugins()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_folder, "plugins")).FullName;
        using (var zip = ZipFile.Open(Path.Combine(folder, "write" + ExtensionPackage.Ending), ZipArchiveMode.Create))
        {
            // The catalog only reads the description.
            using (var stub = zip.CreateEntry("write.dll").Open())
            {
                stub.WriteByte(1);
            }

            using var output = zip.CreateEntry("package.json").Open();
            output.Write(Encoding.UTF8.GetBytes("""{"kind":"plugin","name":"write","version":"1.0","group":"Writing and sending"}"""));
        }

        CatalogPages.Write("plugins", folder, Path.Combine(Site, "plugins"));
    }

    [Fact]
    public void The_category_example_finds_an_item_on_the_page()
    {
        Plugins();
        Scripts();
        using var plugins = Read("plugins/index.html");
        using var scripts = Read("scripts/index.html");
        Assert.Contains("/plugin find -category writing_and_sending", plugins.Body!.TextContent, StringComparison.Ordinal);
        Assert.Contains("/script find -category channel_games", scripts.Body!.TextContent, StringComparison.Ordinal);
    }

    private void Guides(string without = "", bool crossLink = false)
    {
        var chapters = Directory.CreateDirectory(Path.Combine(_folder, "guides")).FullName;
        File.WriteAllText(Path.Combine(chapters, "01-getting-started.md"), "# Getting started\n" + (crossLink ? "[On Mac](../mac/keys/#next)" : ""));
        File.WriteAllText(Path.Combine(chapters, "02-keys.md"), "# Shortcuts\n## Next\n");
        string Page(string name, string text)
        {
            var path = Path.Combine(_folder, name + ".md");
            File.WriteAllText(path, text);
            return path;
        }

        var scripting = Page("scripting", "# Scripting\n[Library](../applecat-scripts/tree/dev)");
        Page("plugins", "# Plugins\n");
        Page("games", "# Games\n");
        var differences = Page("differences", "# Versions\n## Shortcuts\n[On the Mac](../mac/keys/)");
        var folders = new[] { "windows", "mac", "linux", "terminal", "mac-terminal" }.Where(s => s != without && without != "all")
            .ToDictionary(v => v, _ => chapters, StringComparer.Ordinal);
        if (crossLink)
        {
            folders.Add("windows-dev", chapters);
        }

        GuidePages.Write(scripting, differences, Site, folders);
    }

    [Fact]
    public void Linux_and_the_Mac_each_have_their_own_guide_of_the_terminal()
    {
        var chapters = Directory.CreateDirectory(Path.Combine(_folder, "guides")).FullName;
        File.WriteAllText(Path.Combine(chapters, "settings.tsv"), "speech\tfenrir_socket\tA path\t\n");
        File.WriteAllText(Path.Combine(chapters, "settings-mac.tsv"), "speech\tspeech_notified\tThe voice\toff, on\n");
        Guides();
        File.WriteAllText(Path.Combine(chapters, "01-getting-started.md"), "# Getting started\nFor all.\n\n<!-- linux -->\nWith pacman.\n\n<!-- /linux -->\n<!-- mac\nWith Homebrew.\n\n-->\nThe end.\n");
        GuidePages.Write(Path.Combine(_folder, "scripting.md"), Path.Combine(_folder, "differences.md"), Site,
            new[] { "windows", "mac", "linux", "terminal", "mac-terminal" }.ToDictionary(v => v, _ => chapters, StringComparer.Ordinal));
        foreach (var (section, has, hasNot, setting, other) in new[]
        {
            ("terminal", "With pacman.", "With Homebrew.", "fenrir_socket", "speech_notified"),
            ("mac-terminal", "With Homebrew.", "With pacman.", "speech_notified", "fenrir_socket"),
        })
        {
            using var page = Read(section + "/getting-started/index.html");
            var text = page.QuerySelector("main")!.TextContent;
            Assert.Contains(has, text, StringComparison.Ordinal);
            Assert.Contains("The end.", text, StringComparison.Ordinal);
            Assert.DoesNotContain(hasNot, text, StringComparison.Ordinal);
            Assert.DoesNotContain("--", text, StringComparison.Ordinal);
            using var settings = Read(section + "/settings/index.html");
            Assert.Contains(setting, settings.Body!.TextContent, StringComparison.Ordinal);
            Assert.DoesNotContain(other, settings.Body!.TextContent, StringComparison.Ordinal);
        }

        using var commands = Read("mac-terminal/commands/index.html");
        Assert.DoesNotContain("Command+", commands.Body!.TextContent, StringComparison.Ordinal);
        Assert.DoesNotContain("keychain", commands.Body!.TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void A_link_to_another_version_stays_on_the_site()
    {
        Guides();
        using var page = Read("docs/index.html");
        Assert.NotNull(page.QuerySelector("a[href='../mac/keys/']"));
        using var script = Read("mac/scripting/index.html");
        Assert.NotNull(script.QuerySelector("a[href='https://github.com/CatsAreCool710/applecat-scripts/tree/dev']"));
    }

    [Fact]
    public void A_chapter_links_to_another_section_even_in_development_guides()
    {
        Guides(crossLink: true);
        using var released = Read("windows/getting-started/index.html");
        Assert.NotNull(released.QuerySelector("a[href='../../mac/keys/#next']"));
        using var development = Read("windows/dev/getting-started/index.html");
        Assert.NotNull(development.QuerySelector("a[href='../../../mac/keys/#next']"));
    }

    [Fact]
    public void A_made_up_repository_is_caught_in_the_finished_page()
    {
        const string Wrong = "https://github.com/CatsAreCool710/applecat.nothing/";
        Pages.Save(Site, "", 0, "AppleCat", "home", $"<a href=\"{Wrong}\">There</a>");
        Assert.Contains(PageCheck.Problems(Site), p => p.Contains(Wrong, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("windows")]
    [InlineData("mac")]
    [InlineData("linux")]
    [InlineData("terminal")]
    [InlineData("mac-terminal")]
    [InlineData("all")]
    public void A_missing_guide_does_not_hold_up_the_site(string without)
    {
        Guides(without);
        Plugins();
        Scripts();
        Pages.Contents(Site);
        using var home = Read("index.html");
        if (without == "all")
        {
            Assert.Null(home.QuerySelector("a[href$='/scripting/']"));
        }
        else
        {
            using var page = Read(without + "/index.html");
            Assert.Contains("guides aren't on this site yet", page.Body!.TextContent, StringComparison.Ordinal);
            var section = without == "windows" ? "mac" : "windows";
            foreach (var topic in new[] { "scripting", "games", "plugins" })
            {
                Assert.NotNull(home.QuerySelector($"a[href='{section}/{topic}/']"));
            }
        }

        Assert.Empty(PageCheck.Problems(Site));
    }

    [Theory]
    [InlineData("windows", "setup.exe")]
    [InlineData("mac", ".dmg")]
    [InlineData("linux", "applecat")]
    [InlineData("terminal", "applecat-cli")]
    [InlineData("mac-terminal", "macos-arm64.tar.gz")]
    public void The_download_page_names_the_files_and_where_to_find_them(string system, string file)
    {
        Guides();
        using var page = Read(system + "/index.html");
        var getting = page.QuerySelector("main a[href$='/releases']")!.ParentElement!.TextContent;
        Assert.Contains("Assets", getting, StringComparison.Ordinal);
        Assert.Contains(file, getting, StringComparison.Ordinal);
        if (system is "linux" or "terminal")
        {
            Assert.Contains("x86_64.tar.gz", getting, StringComparison.Ordinal);
            Assert.Contains("aarch64.tar.gz", getting, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Every_page_gives_a_way_to_ask_for_help_without_an_account()
    {
        Guides();
        Plugins();
        Scripts();
        Pages.Contents(Site);
        foreach (var path in Directory.GetFiles(Site, "*.html", SearchOption.AllDirectories))
        {
            using var page = Read(Path.GetRelativePath(Site, path));
            var footer = page.QuerySelector("footer")!;
            Assert.Contains("You can also ask in #applecat on irc.stormux.org.", footer.TextContent, StringComparison.Ordinal);
            Assert.Contains("public", footer.TextContent, StringComparison.Ordinal);
            Assert.Contains("passwords", footer.TextContent, StringComparison.Ordinal);
            Assert.Equal("#applecat on irc.stormux.org", footer.QuerySelector("a[href='ircs://irc.stormux.org:6697/applecat']")?.TextContent);
        }
    }

    [Theory]
    [InlineData("ircs://irc.stormux.org:6697/applecat", "https://example.org/")]
    [InlineData("#applecat on irc.stormux.org", "the channel")]
    [InlineData("public", "open")]
    [InlineData("Don't post", "Post")]
    public void The_checker_notices_when_the_way_to_ask_for_help_is_missing(string before, string after)
    {
        Guides();
        var file = Path.Combine(Site, "404.html");
        File.WriteAllText(file, File.ReadAllText(file).Replace(before, after, StringComparison.Ordinal));
        Assert.Contains("404.html: gives no public channel for help", PageCheck.Problems(Site));
    }

    [Fact]
    public void A_missing_address_has_a_way_back_from_any_depth()
    {
        Guides();
        Assert.True(File.Exists(Path.Combine(Site, "404.html")));
        using var page = Read("404.html");
        Assert.Equal("en", page.DocumentElement.GetAttribute("lang"));
        Assert.NotNull(page.QuerySelector("main a[href='/applecat/']"));
        Assert.NotNull(page.QuerySelector("main a[href='/applecat/docs/']"));
        foreach (var node in page.QuerySelectorAll("[href]"))
        {
            var target = node.GetAttribute("href")!;
            if (target == "ircs://irc.stormux.org:6697/applecat")
            {
                Assert.Equal("#applecat on irc.stormux.org", node.TextContent);
                continue;
            }

            Assert.True(target.StartsWith('#') || target.StartsWith("/applecat/", StringComparison.Ordinal) || target.StartsWith("https://", StringComparison.Ordinal), target);
        }
    }

    [Fact]
    public void Every_page_is_in_the_contents_and_leads_back_to_it()
    {
        Guides();
        Plugins();
        Scripts();
        Pages.Contents(Site);
        using var contents = Read("contents/index.html");
        Assert.NotEmpty(contents.QuerySelectorAll("main h2"));
        var links = contents.QuerySelectorAll("main a");
        Assert.All(links, a => Assert.False(string.IsNullOrWhiteSpace(a.TextContent)));
        var targets = links.Select(a => new Uri(new Uri("https://example.org/applecat/contents/"), a.GetAttribute("href")).AbsolutePath).ToList();
        foreach (var path in Directory.GetFiles(Site, "*.html", SearchOption.AllDirectories))
        {
            var name = Path.GetRelativePath(Site, path).Replace('\\', '/');
            var address = "/applecat/" + (name.EndsWith("index.html", StringComparison.Ordinal) ? name[..^10] : name);
            using var page = Read(name);
            var back = page.QuerySelector("footer a[href$='contents/']");
            Assert.NotNull(back);
            Assert.Equal("/applecat/contents/", new Uri(new Uri("https://example.org" + address), back.GetAttribute("href")).AbsolutePath);
            if (name != "contents/index.html")
            {
                Assert.Contains(address, targets);
            }
        }

        Assert.Empty(PageCheck.Problems(Site));
    }

    [Fact]
    public void Long_code_can_wrap_in_windows_help_without_an_extra_line_break()
    {
        var longLine = new string('a', 300);
        HelpProject.Write([new Guide("plugins", "Plugins", true, _ => $"<pre><code>{longLine}</code></pre>")], Site, "0.1.0");
        using var page = Read("plugins.html");
        Assert.Equal(longLine, page.QuerySelector("pre code")!.TextContent);
        Assert.Contains("pre{white-space:pre-wrap;word-wrap:break-word}", page.QuerySelector("style")!.TextContent, StringComparison.Ordinal);
    }
}
