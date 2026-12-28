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

public sealed class AlternateNickTests
{
    [Fact]
    public void Networks_without_their_own_take_those_of_the_program() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/set alternate_nick me, me_, cat"));

        // Its own nick isn't tried twice.
        Assert.Equal(["me_", "cat"], t.Network.BuildSettings(null).OtherNicks);
        t.Network.Config.OtherNicks = ["ann"];
        Assert.Equal(["ann"], t.Network.BuildSettings(null).OtherNicks);
        Assert.Contains("alternate_nick: changed", DebugReport.Of(t.App), StringComparison.Ordinal);
    });

    [Fact]
    public void Disconnecting_from_nothing_says_so() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Assert.False(await Commands.TypedAsync(t.App, t.Network.Server, "/disconnect"));
        Assert.EndsWith("Not connected", t.Listener.Said[^1], StringComparison.Ordinal);
    });
}
