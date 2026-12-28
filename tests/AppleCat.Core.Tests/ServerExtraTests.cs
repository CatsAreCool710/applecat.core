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
        Assert.Equal(ConnectionState.Disconnected, t.Network.State);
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
