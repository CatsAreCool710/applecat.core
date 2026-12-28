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

public sealed class FirstLettersTests
{
    [Fact]
    public void Letters_go_to_the_next_that_begins_so()
    {
        string[] names = ["Net", "#cats", "#Cars", "ann", "élan"];
        var letters = new FirstLetters();
        Assert.Equal(1, letters.Find("c", names, 0, 0));

        // The same letter again goes on, and round to the first.
        Assert.Equal(2, letters.Find("c", names, 1, 100));
        Assert.Equal(1, letters.Find("c", names, 2, 200));

        // Several letters are one name, until a pause.
        Assert.Equal(1, letters.Find("c", names, 0, 5000));
        Assert.Equal(1, letters.Find("a", names, 1, 5100));
        Assert.Equal(2, letters.Find("r", names, 1, 5200));
        Assert.Equal(3, letters.Find("a", names, 2, 9000));
        Assert.Equal(4, letters.Find("e", names, 3, 20000));
        Assert.Equal(-1, letters.Find("x", names, 3, 30000));
        Assert.Equal(-1, letters.Find("x", [], -1, 40000));
    }
}
