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

using AppleCat.Irc.Net;
using AppleCat.Irc.Session;

namespace AppleCat.Core.Tests;

/// <summary>Which channels are joined on connecting: those that the user chose, and not every one that was ever joined.</summary>
public sealed class KeptChannelTests
{
    private static ChannelConfig? Kept(TestApp t, string name) => t.Network.Config.Channels.Find(c => c.Name == name);

    /// <summary>What the next start finds there.</summary>
    private static async Task<List<string>> AfterStart(Settings settings, ISecretStore? secrets = null)
    {
        await using var next = new TestApp(settings: settings.Copy(), secrets: secrets);
        Assert.Equal(next.Network.Config.Channels.Select(c => c.Name), next.Network.Conversations.Where(c => c.Kind == ConversationKind.Channel).Select(c => c.Name));
        Assert.False(next.App.Settings.GoesOn);
        return [.. next.Network.Config.Channels.Select(c => c.Name)];
    }

    [Theory]
    [InlineData("/join #b")]
    [InlineData("/join #b key")]
    public void A_joined_channel_is_joined_for_now(string join) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config("#a")) { Server = server };
        await t.App.StartAsync();
        await server.Accept();
        await server.Expect("JOIN #a");
        await server.Send(":me!u@h JOIN #a", ":s 366 me #a :End");
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, join));
        await server.Expect("JOIN #b");
        await server.Send(":me!u@h JOIN #b", ":s 366 me #b :End");
        await t.Until(() => t.Network.Find("#b") is { IsIn: true }, "#b");
        Assert.Equal((ChannelKeeping.UntilLeft, ChannelKeeping.ForNow), (Kept(t, "#a")!.Keeping, Kept(t, "#b")!.Keeping));
        Assert.Equal((true, false), (t.Conversation("#a").JoinsOnConnect, t.Conversation("#b").JoinsOnConnect));

        // It isn't in the list, and nobody finds it there at the next start, unless AppleCat goes on right away.
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/channel list"));
        Assert.DoesNotContain(t.Network.Server.Lines, l => l.Text.StartsWith("#b,", StringComparison.Ordinal));
        Assert.False(await Commands.TypedAsync(t.App, t.Network.Server, "/channel remove #b"));
        Assert.Equal(["#a"], await AfterStart(t.App.Settings));
        t.App.WillGoOn();
        Assert.Equal(["#a", "#b"], await AfterStart(t.App.Settings));

        // A lost connection isn't the end of it.
        server.Hang();
        await t.Until(() => t.Network.State == ConnectionState.WaitingToReconnect, "notices the loss");
        t.Network.CheckNow();
        await server.Accept();
        Assert.Contains("#b", await server.Expect("JOIN"), StringComparison.Ordinal);
    });

    [Fact]
    public void With_the_setting_every_joined_channel_stays_until_it_is_left() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/set autojoin_joined on"));
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/join #b"));
        await server.Expect("JOIN #b");
        await server.Send(":me!u@h JOIN #b", ":s 366 me #b :End");
        await t.Until(() => t.Network.Find("#b") is { IsIn: true }, "#b");
        Assert.True(t.Conversation("#b").JoinsOnConnect);
        Assert.Equal(["#b"], await AfterStart(t.App.Settings));
        Assert.True(await Commands.TypedAsync(t.App, t.Conversation("#b"), "/part"));
        await server.Expect("PART #b");
        await server.Send(":me!u@h PART #b");
        await t.Until(() => t.Network.Find("#b") is null, "left");
        Assert.Empty(t.Network.Config.Channels);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_channel_that_was_chosen_stays_chosen_when_it_is_left(bool staysOpen) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/join #b"));
        await server.Expect("JOIN #b");
        await server.Send(":me!u@h JOIN #b", ":s 366 me #b :End");
        await t.Until(() => t.Network.Find("#b") is { IsIn: true }, "#b");

        // Adding one that is open for now makes it stay, and so does the box in its settings.
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/channel add #b"));
        Assert.True(t.Conversation("#b").JoinsOnConnect);
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/channel remove #b"));
        Assert.False(t.Conversation("#b").JoinsOnConnect);
        t.Conversation("#b").JoinsOnConnect = true;
        Assert.Equal(ChannelKeeping.Chosen, Kept(t, "#b")!.Keeping);

        Assert.True(await Commands.TypedAsync(t.App, t.Conversation("#b"), staysOpen ? "/part -keep" : "/part"));
        await server.Expect("PART #b");
        await server.Send(":me!u@h PART #b");
        await t.Until(() => t.Network.Find("#b") is null or { IsIn: false }, "left");
        Assert.Equal(["#b"], await AfterStart(t.App.Settings));
        var next = t.App.Settings.Copy();
        await using var after = new TestApp(settings: next);
        Assert.True(after.Conversation("#b").JoinsOnConnect);
    });

    [Fact]
    public void A_link_joins_a_channel_for_now() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        _ = t.App.ConnectToJoinAsync(t.Network, "#b");
        await server.Accept();
        await server.Expect("JOIN #b");
        Assert.Equal(ChannelKeeping.ForNow, Kept(t, "#b")!.Keeping);
        Assert.Empty(await AfterStart(t.App.Settings));
    });

    [Fact]
    public void The_list_in_the_settings_of_a_network_leaves_the_others_alone()
    {
        var config = new NetworkConfig
        {
            Channels =
            [
                new() { Name = "#old" }, new() { Name = "#changed" }, new() { Name = "#gone" }, new() { Name = "#left", IsLeft = true },
                new() { Name = "#now", Keeping = ChannelKeeping.ForNow }, new() { Name = "#added", Keeping = ChannelKeeping.ForNow },
            ],
        };
        Assert.Equal(["#old", "#changed", "#gone"], config.Channels.Where(NetworkEdits.IsInList).Select(c => c.Name));
        var after = NetworkEdits.ChannelsAfter(config, [("#old", false, "", true), ("#changed", false, "", false), ("#added", true, "bot", true)], StringComparer.OrdinalIgnoreCase);
        Assert.Equal(
            [("#old", ChannelKeeping.UntilLeft), ("#changed", ChannelKeeping.Chosen), ("#added", ChannelKeeping.Chosen), ("#left", ChannelKeeping.UntilLeft), ("#now", ChannelKeeping.ForNow)],
            after.Select(c => (c.Name, c.Keeping)));
        Assert.True(after[2].HasKey);
    }
}
