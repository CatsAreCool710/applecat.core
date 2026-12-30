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

/// <summary>What runs after joining a channel often has a password for its bot, so it goes with the channel and to nobody else.</summary>
public class ChannelSecretTests
{
    private const string Mask = "@*!*@bots.test";

    private static async Task<TestApp> Connect(ScriptedServer server, string bots, string command, params string[] channels)
    {
        var config = server.Config(channels);
        config.Channels.ForEach(c => c.Bots = bots);
        var t = new TestApp(config) { Server = server };
        foreach (var channel in channels)
        {
            t.Secrets.Keep(Secrets.ChannelCommand(config.Id, channel), command);
        }

        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");
        return t;
    }

    private static Task<bool> Type(TestApp t, string text) => Commands.TypedAsync(t.App, t.App.Current ?? t.Network.Server, text);

    private static async Task Enter(TestApp t, ScriptedServer server, string channel, string people = "me")
    {
        await server.Expect("JOIN");
        await server.Send($":me!u@h JOIN {channel}", $":s 353 me = {channel} :{people}", $":s 366 me {channel} :End");
        await t.Until(() => t.Network.Find(channel) is { IsIn: true, KnowsPeople: true }, "in " + channel);
    }

    /// <summary>Everything that went out up to now, and nothing about the password among it.</summary>
    private static async Task NothingWent(TestApp t, ScriptedServer server)
    {
        var end = Guid.NewGuid().ToString("N");
        await t.Network.SendAsync("PING", end);
        await server.Expect("PING " + end);
        Assert.DoesNotContain(server.Received, l => l.Contains("sekret", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("#a", "#a")]
    [InlineData("#A[b]", "#a{B}")]
    public void A_channel_that_was_closed_has_no_command_when_it_is_joined_again(string first, string again) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server, Mask, "/msg $0 op sekret; /msg ChanBot sekret", first);
        t.Secrets.Keep(Secrets.ChannelKey(t.Network.Config.Id, first), "old");
        await Enter(t, server, first);
        await NothingWent(t, server);
        await t.Network.CloseAsync(t.Conversation(first));
        await server.Expect("PART");
        await server.Send($":me!u@h PART {first}");
        await t.Until(() => t.Network.Find(first) is null, "closed");
        Assert.Empty(t.Secrets.Names);
        Assert.True(await Type(t, "/join " + again));
        await Enter(t, server, again, "me op ChanBot");
        await NothingWent(t, server);
    });

    [Fact]
    public void What_is_for_a_bot_never_runs_without_one() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server, "", "/msg $0 op sekret; /msg $0op sekret; /msg helper hello", "#a");
        await Enter(t, server, "#a", "me op");
        Assert.Equal("PRIVMSG helper hello", await server.Expect("PRIVMSG"));
        await NothingWent(t, server);
        Assert.Single(t.Network.Server.Lines, l => l.Text.StartsWith("The command of #a is for a bot, and none is set", StringComparison.Ordinal));
    });

    [Theory]
    [InlineData("@")]
    [InlineData(", ,")]
    public void A_mask_of_signs_only_is_no_bot(string bots) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server, bots, "/msg $0 op sekret", "#a");
        await Enter(t, server, "#a", "me @op");
        await NothingWent(t, server);
    });

    [Fact]
    public void A_channel_that_is_renamed_keeps_its_bots_key_and_command() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server, Mask, "/msg $0 op sekret", "#a", "#b");
        var config = t.Network.Config;
        t.Secrets.Keep(Secrets.ChannelCommand(config.Id, "#b"), "/msg $0 other");
        t.Secrets.Keep(Secrets.ChannelKey(config.Id, "#a"), "key");
        await Enter(t, server, "#a");
        await server.Send(":s RENAME #a #b :Moved");
        await t.Until(() => t.Network.Find("#b") is not null && t.Network.Find("#a") is null, "renamed");
        var channel = Assert.Single(config.Channels);
        Assert.Equal(("#b", Mask, true), (channel.Name, channel.Bots, channel.HasKey));
        Assert.Equal(["key", "/msg $0 op sekret"], [t.Secrets.Find(Secrets.ChannelKey(config.Id, "#b")), t.Secrets.Find(Secrets.ChannelCommand(config.Id, "#b"))]);
        Assert.Equal(2, t.Secrets.Names.Count);

        // Whoever makes the old one gets nothing.
        Assert.True(await Type(t, "/join #a"));
        await Enter(t, server, "#a", "me op");
        await NothingWent(t, server);

        // And in the new one it goes to the bot.
        await server.Send(":me!u@h PART #b");
        await t.Until(() => t.Network.Find("#b") is not { IsIn: true }, "left");
        t.Network.KeepChannel("#b", null, null, Mask, "/msg $0 op sekret");
        Assert.True(await Type(t, "/join #b"));
        await server.Expect("JOIN");
        await server.Send(":me!u@h JOIN #b", ":s 353 me = #b :me @helper!h@bots.test", ":s 366 me #b :End");
        Assert.Equal("PRIVMSG helper :op sekret", await server.Expect("PRIVMSG"));
    });

    [Fact]
    public void A_channel_can_be_renamed_to_other_capitals() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server, Mask, "/msg $0 op sekret", "#a");
        t.Secrets.Keep(Secrets.ChannelKey(t.Network.Config.Id, "#a"), "key");
        await Enter(t, server, "#a");
        await server.Send(":s RENAME #a #A :Louder");
        await t.Until(() => t.Conversation("#a").Name == "#A", "renamed");
        Assert.Equal(("#A", Mask, true), (t.Network.Config.Channels.Single().Name, t.Network.Config.Channels[0].Bots, t.Network.Config.Channels[0].HasKey));
        Assert.Equal(2, t.Secrets.Names.Count);
    });

    [Fact]
    public void What_a_closed_channel_left_behind_is_gone_after_a_start_and_that_is_told() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(new NetworkConfig { Name = "Net", Host = "irc.test", Nick = "me", ConnectAtStart = false, Channels = [new ChannelConfig { Name = "#Kept" }] });
        var id = t.Network.Config.Id;
        t.Secrets.Keep(Secrets.ChannelCommand(id, "#gone"), "/msg $0 op sekret");
        t.Secrets.Keep(Secrets.ChannelKey(id, "#other"), "sekret");
        t.Secrets.Keep(Secrets.ChannelCommand(id, "#kept"), "/msg $0 op stays");
        t.Secrets.Keep(Secrets.Account(id), "stays");
        t.Secrets.Keep(Secrets.ChannelCommand("elsewhere", "#gone"), "stays");
        await t.App.StartAsync();
        Assert.Equal(new[] { Secrets.Account(id), Secrets.ChannelCommand("elsewhere", "#gone"), Secrets.ChannelCommand(id, "#kept") }.Order(), t.Secrets.Names.Order());
        var told = Assert.Single(t.Listener.Said, s => s.Contains("the command of #gone", StringComparison.Ordinal));
        Assert.Contains("the key of #other", told, StringComparison.Ordinal);
        Assert.DoesNotContain("sekret", told, StringComparison.Ordinal);
    });

    [Fact]
    public void A_channel_taken_out_of_the_settings_takes_its_command_along() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(new NetworkConfig { Name = "Net", Host = "irc.test", Nick = "me", Channels = [new ChannelConfig { Name = "#a" }, new ChannelConfig { Name = "#b" }] });
        var id = t.Network.Config.Id;
        t.Secrets.Keep(Secrets.ChannelCommand(id, "#a"), "/msg $0 op sekret");
        t.Secrets.Keep(Secrets.ChannelCommand(id, "#b"), "/say hi");
        var changed = t.Network.Config.Copy();
        changed.Channels.RemoveAt(0);
        NetworkEdits.Change(t.Network, changed, new Dictionary<string, string>());
        Assert.Equal([Secrets.ChannelCommand(id, "#b")], t.Secrets.Names);
    });

    [Fact]
    public void The_command_says_when_the_bot_is_missing() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        await Type(t, "/channel add -noauto -botcmd 'msg $0 op sekret' #a Net");
        Assert.Contains(t.Listener.Take(), s => s.Contains("is for a bot, and none is set", StringComparison.Ordinal));
        await Type(t, "/channel modify -bots *!*@bots.test #a");
        Assert.DoesNotContain(t.Listener.Take(), s => s.Contains("none is set", StringComparison.Ordinal));
    });

    [Fact]
    public void An_import_leaves_out_what_is_for_a_bot_without_a_name() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        const string File = """
            servers = ( { address = "irc.example.org"; chatnet = "Example"; port = "6697"; use_tls = "yes"; } );
            chatnets = { Example = { type = "IRC"; nick = "ann"; }; };
            channels = (
              { name = "#a"; chatnet = "Example"; autosendcmd = "/msg $0 op sekret; /msg helper hello"; },
              { name = "#b"; chatnet = "Example"; botmasks = "*!*@bots.test"; autosendcmd = "/msg $0 op sekret"; }
            );
            """;
        var result = Importing.AddAll(t.App, Importing.Read(File));
        var id = Assert.Single(result.Networks).Config.Id;
        Assert.Equal("/msg helper hello", t.Secrets.Find(Secrets.ChannelCommand(id, "#a")));
        Assert.Equal("/msg $0 op sekret", t.Secrets.Find(Secrets.ChannelCommand(id, "#b")));
        Assert.Contains("The command of #a on Example is for a bot", result.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("The command of #b", result.Text, StringComparison.Ordinal);
    });
}
