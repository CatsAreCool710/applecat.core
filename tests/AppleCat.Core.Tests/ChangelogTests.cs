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
    public void Finds_what_is_new_since_a_version()
    {
        var all = Changelog.Read(Text);
        Assert.Equal(["0.3.0 Unreleased", "0.2.0 2026-12-20", "0.1.0 2026-12-01"], all.Select(s => $"{s.Version} {s.Date}"));
        Assert.Equal("### Added\n\n- Three", Changelog.Since(all, "0.2.0"));
        Assert.Equal("## 0.3.0, unreleased\n\n### Added\n\n- Three\n\n## 0.2.0, 2026-12-20\n\n### Fixed\n- Two, with `code`", Changelog.Since(all, "0.1.0"));

        // A development build leads to the version that isn't released yet.
        Assert.Equal("### Added\n\n- Three", Changelog.Since(all, "0.3.0-dev.7"));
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
}
