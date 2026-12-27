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

using AppleCat.Core;

namespace AppleCat.Core.Tests;

public sealed class SpeechSwitchTests
{
    [Fact]
    public void Is_on_or_off_and_goes_on_following_the_network() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var here = t.Network.Open("#a", ConversationKind.Channel);
        async Task<string> Type(string text)
        {
            t.Listener.Take();
            await Commands.TypedAsync(t.App, here, text);
            return Assert.Single(t.Listener.Take())[2..];
        }

        Assert.Equal("#a: speech off", await Type("/ftts here"));
        Assert.False(here.Speaks);
        Assert.Equal("#a: speech on", await Type("/speech"));
        Assert.Equal("#a: speech off", await Type("/speech off"));
        Assert.Equal("Speech off", await Type("/ftts"));
        Assert.False(t.App.Preferences.Speaks);
        Assert.Equal("Speech on", await Type("/ftts on"));
        Assert.Equal("Speech in the background off", await Type("/ftts background"));
        Assert.StartsWith("/ftts", await Type("/ftts loudly"), StringComparison.Ordinal);

        // What is the same as in the network isn't kept as a choice of its own.
        here.Speaks = true;
        t.Network.Config.Spoken.IsOn = false;
        Assert.False(here.Speaks);
        here.Speaks = true;
        Assert.True(here.Speaks);
        here.IsLogged = true;
        Assert.True(here.IsLogged);
        here.IsLogged = false;
        t.App.Preferences.WritesLogs = true;
        Assert.True(here.IsLogged);
    });
}
