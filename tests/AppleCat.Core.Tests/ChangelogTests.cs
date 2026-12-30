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

namespace AppleCat.Core.Tests;

/// <summary>Reading what changed.</summary>
public class ChangelogTests
{
    private const string Text = """
        # Changelog

        What changed.

        ## [0.3.0] Unreleased

        ### Added

        - Three

        ## [0.2.0] 2026-12-20
        ### Fixed
        - Two, with `code`

        ## [0.1.0] 2026-12-01
        ### Added
        - One
        """;

    [Theory]
    [InlineData("## [1.2.0] - 2026-12-31", "2026-12-31")]
    [InlineData("## [1.2.0] 2026-12-31", "2026-12-31")]
    [InlineData("## [1.2.0] Unreleased", "Unreleased")]
    [InlineData("## [1.2.0]", "")]
    public void A_date_can_have_a_dash_before_it(string head, string date) => Assert.Equal(date, Assert.Single(Changelog.Read(head + "\n\n- a")).Date);

    [Fact]
    public void The_page_of_a_release_tells_its_news_without_the_downloads()
    {
        const string Links = "### Downloads\n\n- [App](https://example.org/file)\n\n---\n\n";
        Assert.Equal([new("0.3.0", "", "### Added\n\n- A")], Changelog.OfRelease("0.3.0", (Links + "### Added\n\n- A\n").ReplaceLineEndings("\r\n")));
        Assert.Equal([new("0.3.0", "", "### Downloads\n\n- News")], Changelog.OfRelease("0.3.0", "### Downloads\n\n- News"));
        Assert.Equal([new("0.3.0", "", "")], Changelog.OfRelease("0.3.0", ""));

        // Each development build before it has a section there.
        var builds = Changelog.OfRelease("0.4.0-dev.12", Links + "## [0.4.0-dev.12] - 2026-12-30\n\n### Fixed\n\n- B\n\n## [0.4.0-dev.9] - 2026-12-29\n\n### Added\n\n- A");
        Assert.Equal("## 0.4.0-dev.12, 2026-12-30\n\n### Fixed\n\n- B", Changelog.Since(builds, "0.4.0-dev.9"));
        Assert.Equal(Changelog.Join(builds), Changelog.Since(builds, "0.3.0"));
        Assert.Equal("", Changelog.Since(builds, "0.4.0"));
    }

    [Fact]
    public void Finds_what_is_new_since_a_version()
    {
        var all = Changelog.Read(Text);
        Assert.Equal(["0.3.0 Unreleased", "0.2.0 2026-12-20", "0.1.0 2026-12-01"], all.Select(s => $"{s.Version} {s.Date}"));
        Assert.Equal("## 0.3.0, unreleased\n\n### Added\n\n- Three", Changelog.Since(all, "0.2.0"));
        Assert.Equal("## 0.3.0, unreleased\n\n### Added\n\n- Three\n\n## 0.2.0, 2026-12-20\n\n### Fixed\n- Two, with `code`", Changelog.Since(all, "0.1.0"));

        // A development build leads to the version that isn't released yet.
        Assert.Equal("## 0.3.0, unreleased\n\n### Added\n\n- Three", Changelog.Since(all, "0.3.0-dev.7"));
        Assert.Equal("", Changelog.Since(all, "0.3.0"));
    }

    [Fact]
    public void A_page_of_it_takes_no_html()
    {
        var page = HelpPage.OfMarkdown("### Added\n- <script>alert(1)</script> [x](javascript:alert) `a`");
        Assert.Contains("<h3>Added</h3>", page, StringComparison.Ordinal);
        Assert.Contains("<code>a</code>", page, StringComparison.Ordinal);
        Assert.DoesNotContain("<script", page, StringComparison.Ordinal);
        Assert.DoesNotContain("javascript", page, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("![a cat](https://example.org/cat.png)", "a cat")]
    [InlineData("![a *cat*][1]\n\n[1]: https://example.org/cat.png", "a <em>cat</em>")]
    [InlineData("![](https://example.org/cat.png)", "")]
    [InlineData("[![a cat](https://example.org/cat.png)](https://example.org/)", "<a href=\"https://example.org/\">a cat</a>")]
    [InlineData("![[a cat](https://example.org/)](https://example.org/cat.png)", "<a href=\"https://example.org/\">a cat</a>")]
    [InlineData("<javascript:alert(1)>", "javascript:alert(1)")]
    [InlineData("<file:///c:/x.exe>", "file:///c:/x.exe")]
    [InlineData("<ann@example.org>", "ann@example.org")]
    [InlineData("<https://example.org/>", "<a href=\"https://example.org/\">https://example.org/</a>")]
    [InlineData("[x](FILE:///c:/x.exe) [y](//pc/share) [z](\\\\pc\\share) [w][1]\n\n[1]: javascript:alert(1)", "x y z w")]
    [InlineData("[x](&#106;avascript:alert(1))", "x")]
    [InlineData("<img src=https://example.org/cat.png>", "&lt;img src=https://example.org/cat.png&gt;")]
    public void A_page_of_it_loads_nothing_and_leads_only_to_websites(string text, string shown) =>
        Assert.Equal($"<p>{shown}</p>\n", HelpPage.OfMarkdown(text));
}
