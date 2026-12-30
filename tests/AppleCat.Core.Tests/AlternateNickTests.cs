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
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Changing_the_usual_nick_keeps_a_networks_own(bool explicitNick) => OneThread.Run(async () =>
    {
        await using var t = new TestApp(new NetworkConfig { Name = "A", Host = "a.test", Nick = "" });
        var app = t.App;
        app.AddNetwork(new NetworkConfig { Name = "B", Host = "b.test", Nick = "" });
        app.AddNetwork(new NetworkConfig { Name = "C", Host = "c.test", Nick = "other" });
        app.UseNick("an");
        if (explicitNick)
        {
            app.Preferences.UsualNick = "an";
        }

        Assert.Equal(2, app.ChangeUsualNick(app.UsualNick, "ann"));
        Assert.Equal(["ann", "ann", "other"], app.Settings.Networks.Select(n => n.Nick));
        Assert.Equal(["ann", "ann", "other"], app.Networks.Select(n => n.Nick));
        Assert.Equal(explicitNick ? "ann" : "", app.Preferences.UsualNick);
        Assert.Equal("ann", app.UsualNick);
        Assert.Equal(0, app.ChangeUsualNick(app.UsualNick, "ann"));
    });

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
