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

public sealed class LocalNetworkTests
{
    [Theory]
    [InlineData("No route to host", "192.168.1.5", true)]
    [InlineData("No route to host", "172.20.0.1", true)]
    [InlineData("No route to host", "10.0.0.1", true)]
    [InlineData("No route to host", "fd00::1", true)]
    [InlineData("No route to host", "::ffff:192.168.1.5", true)]
    [InlineData("No route to host", "bouncer", true)]
    [InlineData("No route to host", "bouncer.local", true)]
    [InlineData("No route to host 192.168.1.5:6697", "irc.example.org", true)]
    [InlineData("No route to host", "irc.example.org", false)]
    [InlineData("No route to host", "172.32.0.1", false)]
    [InlineData("No route to host 203.0.113.5:6697", "irc.example.org", false)]
    [InlineData("Connection refused", "192.168.1.5", false)]
    public void What_macOS_blocks_is_told_from_other_problems(string detail, string host, bool isLikely) => Assert.Equal(isLikely, LocalNetwork.IsLikely(detail, host));
}
