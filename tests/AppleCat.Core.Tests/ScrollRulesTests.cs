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

public sealed class ScrollRulesTests
{
    [Fact]
    public void Nearly_at_the_bottom_is_at_the_bottom() =>
        Assert.Equal((true, true, false), (ScrollRules.IsAtEnd(0), ScrollRules.IsAtEnd(1.5), ScrollRules.IsAtEnd(3)));

    [Fact]
    public void Reading_a_few_lines_back_goes_on_following() =>
        Assert.Equal((true, true, false, true), (ScrollRules.StillFollows(0, 0), ScrollRules.StillFollows(5, 20), ScrollRules.StillFollows(18, 20), ScrollRules.StillFollows(17, 20)));

    [Fact]
    public void A_row_with_focus_stays_on_screen() =>
        Assert.Equal((true, true, false), (ScrollRules.MayMove(false, 100, 20), ScrollRules.MayMove(true, 5, 20), ScrollRules.MayMove(true, 17, 20)));

    [Theory]
    [InlineData(50, 49, 20, false)]
    [InlineData(50, 50, 20, true)]
    [InlineData(50, 60, 80, false)]
    [InlineData(0, 5000, 20, false)]
    [InlineData(5, 10, 20, false)]
    public void Jump_to_latest_shows_when_there_is_far_to_go(int after, double below, double visible, bool shows) =>
        Assert.Equal(shows, ScrollRules.ShowsLatest(new() { JumpsToLatestAfter = after }, below, visible));
}
