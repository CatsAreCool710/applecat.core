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

using AppleCat.Core.Extensions;
using AppleCat.Irc.Net;
using AppleCat.Irc.Session;

namespace AppleCat.Core.Tests;

/// <summary>Scripts and plugins that add what AppleCat doesn't know about a server.</summary>
public sealed class ServerExtraTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "applecat-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private static void Load(TestApp t, string script)
    {
        Directory.CreateDirectory(t.App.Extensions.ScriptFolder);
        File.WriteAllText(Path.Combine(t.App.Extensions.ScriptFolder, "extra.js"), script);
        Assert.Null(t.App.Extensions.Load("extra", isPlugin: false));
    }

    [Fact]
    public void A_message_follows_forty_channels_in_four_lines_and_the_last_channel_opens() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");
        t.App.Current = t.Network.Server;
        t.App.Preferences.GoesToJoined = true;
        var names = Enumerable.Range(1, 40).Select(i => "#cats" + i).ToArray();
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/join " + string.Join(',', names)));
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/msg bot after"));
        await server.Expect("PRIVMSG bot after");
        var lines = (await server.Rest(t)).Where(l => l.StartsWith("JOIN ", StringComparison.Ordinal)).ToArray();
        Assert.Equal(4, lines.Length);
        Assert.Equal(names, lines.SelectMany(l => l[5..].Split(',')));
        Assert.True(server.Received.IndexOf(lines[^1]) < server.Received.IndexOf("PRIVMSG bot after"));
        await server.Send(":me!u@h JOIN #cats1", ":me!u@h JOIN #cats40");
        await t.Until(() => t.App.Current?.Name == "#cats40", "the last channel opens");
    });

    [Fact]
    public void The_limit_on_friends_is_said_once_when_the_list_grows_past_it() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        const int limit = Irc.IrcNetwork.MostWatched;
        string[] Warnings() => [.. t.Listener.Take().Where(l => l.Contains($"first {limit} friends", StringComparison.Ordinal))];
        var n = t.Network;
        n.SetFriends([.. Enumerable.Range(1, limit).Select(i => "friend" + i)], true);
        Assert.Empty(Warnings());
        n.SetFriend("extra", true);
        Assert.Single(Warnings());
        n.SetFriend("another", true);
        Assert.Empty(Warnings());
        n.SetFriends(["extra", "another"], false);
        n.SetFriend("new", true);
        Assert.Single(Warnings());
    });

    [Fact]
    public void A_saved_friend_list_uses_the_same_limit_on_the_next_connection() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config();
        config.Friends.AddRange(Enumerable.Range(1, Irc.IrcNetwork.MostWatched + 1).Select(i => "friend" + i));
        await using var t = new TestApp(config) { Server = server };
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => t.Network.ConnectedFor is not null, "connected");
        Assert.Single(t.Listener.Take(), l => l.Contains($"first {Irc.IrcNetwork.MostWatched} friends", StringComparison.Ordinal));
    });

    [Fact]
    public void News_of_what_the_server_offers_cannot_be_turned_off() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config();
        await using var t = new TestApp(config) { Server = server };
        await t.App.StartAsync();
        await server.Accept("batch cap-notify");
        await t.Until(() => t.Network.Can("cap-notify"), "capabilities");
        var here = t.Network.Server;
        Assert.False(await Commands.TypedAsync(t.App, here, "/cap off CAP-NOTIFY"));
        Assert.Empty(config.UnwantedCapabilities);
        Assert.DoesNotContain(ServerCapabilities.All, c => c.Names.Contains("cap-notify"));
        Assert.NotNull(ServerCapabilities.TitleOf("cap-notify"));

        config.UnwantedCapabilities.Add("cap-notify");
        Assert.DoesNotContain("cap-notify", t.Network.BuildSettings(null).UnwantedCapabilities);
        Assert.DoesNotContain("Turned off by you", ServerCapabilities.Page(t.Network), StringComparison.Ordinal);
        Assert.True(await Commands.TypedAsync(t.App, here, "/cap"));
        Assert.DoesNotContain(here.Lines, l => l.Text.StartsWith("Turned off by you", StringComparison.Ordinal));
        await server.Send("PING :done");
        await server.Expect("PONG");
        Assert.DoesNotContain(server.Received, l => l.StartsWith("CAP REQ -", StringComparison.Ordinal));
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_capability_request_can_be_refused(bool showsChanges) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config();
        config.UnwantedCapabilities = ["away-notify"];
        await using var t = new TestApp(config) { Server = server };
        t.App.Preferences.ShowsCapabilities = showsChanges;
        await t.App.StartAsync();
        await server.Accept("batch");
        await server.Send(":s CAP me NEW :away-notify");
        await t.Until(() => t.Network.OfferedCapabilities.ContainsKey("away-notify"), "offered");
        var here = t.Network.Server;
        Assert.True(await Commands.TypedAsync(t.App, here, "/cap off batch"));
        await server.Expect("CAP REQ -batch");
        const string warning = "Without it, AppleCat can't ask for missed messages";
        Assert.Contains(warning, ServerCapabilities.TitleOf("batch"), StringComparison.Ordinal);
        Assert.Contains(here.Lines, l => l.Text.StartsWith("Asked the server to turn off batch", StringComparison.Ordinal) && l.Text.Contains(warning, StringComparison.Ordinal));
        await server.Send(":s CAP me NAK :-batch");
        await t.Until(() => here.Lines.Any(l => l.Text.Contains("refused to turn off batch", StringComparison.Ordinal)), "refused");
        Assert.True(t.Network.Can("batch"));
        Assert.True(await Commands.TypedAsync(t.App, here, "/cap on away-notify"));
        await server.Expect("CAP REQ away-notify");
        Assert.Contains(here.Lines, l => l.Text.StartsWith("Asked the server to turn on away-notify", StringComparison.Ordinal));
        await server.Send(":s CAP me NAK :away-notify", ":s NOTICE me :after");
        await t.Until(() => here.Lines.Any(l => l.Text.Contains("after", StringComparison.Ordinal)), "after both refusals");
        Assert.False(t.Network.Can("away-notify"));
        Assert.Equal(2, here.Lines.Count(l => l.Text.Contains("refused", StringComparison.OrdinalIgnoreCase)));
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_user_is_told_of_each_refusal_even_with_capability_news_off(bool showsChanges) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config();
        config.UnwantedCapabilities = ["away-notify"];
        await using var t = new TestApp(config) { Server = server };
        t.App.Preferences.ShowsCapabilities = showsChanges;
        await t.App.StartAsync();
        await server.Accept("batch");
        await server.Send(":s CAP me NEW :away-notify");
        await t.Until(() => t.Network.OfferedCapabilities.ContainsKey("away-notify"), "offered");
        var here = t.Network.Server;
        for (var i = 0; i < 2; i++)
        {
            Assert.True(await Commands.TypedAsync(t.App, here, "/cap on away-notify"));
            await server.Expect("CAP REQ away-notify");
        }

        await server.Send(":s CAP me NAK :away-notify", ":s CAP me NAK :away-notify", ":s NOTICE me :both answers");
        await t.Until(() => here.Lines.Any(l => l.Text.Contains("both answers", StringComparison.Ordinal)), "after the refusals");
        Assert.Equal(2, here.Lines.Count(l => l.Text.Contains("refused", StringComparison.OrdinalIgnoreCase)));
    });

    [Fact]
    public void A_reaction_needs_a_way_to_say_which_message_it_is_for() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        await t.App.StartAsync();
        await server.Accept("message-tags", "CLIENTTAGDENY=*,-draft/react ");
        await t.Until(() => t.Network.Can("message-tags") && t.Network.Rules.Tokens.ContainsKey("CLIENTTAGDENY"), "the tag rules");
        Assert.False(t.Network.CanReact);
        await server.Send(":s 005 me CLIENTTAGDENY=*,-draft/react,-draft/reply :ok");
        await t.Until(() => t.Network.CanReact, "both tags are allowed");
    });

    [Fact]
    public void A_script_says_more_about_a_message() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config(), folder: _folder) { Server = server };
        Load(t, """
            applecat.wantCapability("example.org/badges");
            applecat.on("message", e => {
              if (e.tags.badges?.includes("subscriber")) e.senderRoles = ["subscriber"];
              if (e.tags["first-message"] === "1") e.note = "first message";
            });
            applecat.on("serverReply", e => {
              if (e.code !== "RAID") return;
              e.network.server.print(`${e.tags.from} came to ${e.parameters[0]}`);
              return false;
            });
            """);
        await t.App.StartAsync();
        await server.Accept("example.org/badges");
        await t.Until(() => t.Network.IsConnected, "connected");
        Assert.Contains(server.Received, l => l.StartsWith("CAP REQ", StringComparison.Ordinal) && l.Contains("example.org/badges", StringComparison.Ordinal));
        await server.Send("@badges=subscriber/6;first-message=1 :ann!a@h PRIVMSG me :hi", "@from=bob :s RAID #a");
        await t.Until(() => t.Network.Find("ann")?.Lines.Any(l => l.PlainText == "hi") == true, "the message");
        var line = t.Conversation("ann").Lines.Single(l => l.PlainText == "hi");
        Assert.Equal(("subscriber", "first message"), (line.Role, line.Note));
        Assert.Equal((Role.Other, "subscriber"), (line.Roles.Single().Role, line.Roles.Single().Name));
        Assert.Contains("ann, first message", line.Listed, StringComparison.Ordinal);
        await t.Until(() => t.Network.Server.Lines.Any(l => l.PlainText == "bob came to #a"), "the raid");
        Assert.DoesNotContain(t.Network.Server.Lines, l => l.PlainText.Contains("RAID", StringComparison.Ordinal));
    });

    [Fact]
    public void A_script_gives_a_password_for_a_connection() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config(), folder: _folder) { Server = server };
        Load(t, """
            applecat.password(async network => {
              await new Promise(done => setTimeout(done, 1));
              network.server.print("asked");
              return network.host ? { server: "made for " + network.name } : null;
            });
            """);
        await t.App.StartAsync();
        await t.Until(() =>
        {
            // Timers of scripts run with the program's own clock.
            t.App.Tick();
            return t.Network.Server.Lines.Any(l => l.PlainText == "asked");
        }, "the password");
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");
        Assert.Contains($"PASS :made for {t.Network.Title}", server.Received);
        Assert.Null(t.Secrets.Find(Secrets.Server(t.Network.Config.Id)));
        Assert.DoesNotContain(t.App.Conversations.SelectMany(c => c.Lines), l => l.Text.Contains("made for", StringComparison.Ordinal));
    });

    [Fact]
    public void Signing_in_first_is_said_and_not_tried_again() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config(), folder: _folder) { Server = server };
        Load(t, "applecat.password(() => ({ signIn: 'Type /example signin' }));");
        await t.App.StartAsync();
        await t.Until(() => t.Network.Server.Lines.Any(l => l.Text.Contains("Type /example signin", StringComparison.Ordinal)), "why");

        // It is told while the connection still ends. One that is tried again never gets there.
        await t.Until(() => t.Network.State == ConnectionState.Disconnected, "the end");
    });

    [Fact]
    public void A_plugin_is_asked_only_while_it_is_loaded() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: _folder);
        Load(t, "");
        var extension = t.App.Extensions.Find("extra")!;
        extension.OnConnecting((network, _) => Task.FromResult(network.Config.Name == "Net" ? new FreshSecrets { AccountPassword = "new" } : null));
        extension.WantCapability("example.org/one");
        Assert.Throws<ArgumentException>(() => extension.WantCapability("two words"));
        var settings = t.Network.BuildSettings(null);
        Assert.Equal("new", (await settings.FreshSecrets!(CancellationToken.None))?.AccountPassword);
        Assert.True(settings.WantsCapability!("example.org/one"));

        t.App.Extensions.Unload(extension);
        Assert.Null(await settings.FreshSecrets!(CancellationToken.None));
        Assert.False(settings.WantsCapability!("example.org/one"));
    });
}
