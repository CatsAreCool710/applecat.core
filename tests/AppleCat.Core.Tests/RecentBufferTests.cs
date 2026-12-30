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

public sealed class RecentBufferTests
{
    [Fact]
    public void The_recent_list_gives_the_buffer_holding_a_channel_once() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var a = t.Network.Open("#a", ConversationKind.Channel);
        var b = t.Network.Open("#b", ConversationKind.Channel);
        t.App.Current = a;
        t.App.Current = b;
        t.App.Current = t.Network.Server;
        var both = t.App.AddWindow("both", Levels.None)!;
        Assert.True(t.App.Hold(both, a));
        Assert.True(t.App.Hold(both, b));
        Assert.Same(both, Assert.Single(t.App.RecentBuffers(10)));
    });

    [Fact]
    public void Recent_buffers_are_those_used_last() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var (a, b, c, d) = (Open("#a"), Open("#b"), Open("#c"), Open("#d"));
        t.App.Current = t.Network.Server;
        string Recent(int most = 10) => string.Join(' ', t.App.RecentBuffers(most).Select(r => r.Name));

        // Nothing was used yet, so what is unread comes first.
        c.CountUnread(t.Network.NewLine(LineKind.Message, Levels.Public, "hi", DateTimeOffset.UtcNow));
        Assert.Equal("#c #a #b #d", Recent());

        t.App.Current = d;
        t.App.Current = b;
        t.App.Current = a;
        Assert.Equal("#b #d #c", Recent());
        Assert.Equal("#b #d", Recent(2));

        // Closed, it isn't there any more. The server that was open isn't either.
        await t.Network.CloseAsync(b);
        Assert.Equal("#d #c", Recent());

        Conversation Open(string name) => t.Network.Open(name, ConversationKind.Channel);
    });
}
