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

using System.Text;
using AppleCat.Core;
using AppleCat.Irc.Session;

namespace AppleCat.Core.Tests;

/// <summary>Passwords, certificates and memory: what stays private, and what a server can't do.</summary>
public sealed class CarefulTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "applecat-tests-" + Guid.NewGuid().ToString("N"));

    public CarefulTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static Task<bool> Type(TestApp t, string text) => Commands.TypedAsync(t.App, t.App.Current ?? t.Network.Server, text);

    // ---- BitlBee.

    [Fact]
    public void What_BitlBee_is_told_is_kept_without_its_password() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using (var history = new HistoryStore(Path.Combine(_folder, "history.db")))
        {
            await using var t = new TestApp(server.Config("&bitlbee"), history) { Server = server };
            (t.App.Preferences.WritesLogs, t.App.Preferences.LogFolder) = (true, Path.Combine(_folder, "logs"));
            var raw = new StringBuilder();
            t.App.RawLine += (_, line) => raw.AppendLine(line.Line);
            t.App.ShowRawLines(true);
            await t.App.StartAsync();
            await server.Accept("echo-message", "NETWORK=BitlBee ");
            await server.Expect("JOIN");
            await server.Send(":s 005 me CHANTYPES=#& :ok", ":me!u@h JOIN &bitlbee", ":s 353 me = &bitlbee :me @root", ":s 366 me &bitlbee :End");
            await t.Until(() => t.Network.Find("&bitlbee")?.IsIn == true, "in the channel");
            foreach (var text in new[]
                {
                    "/msg root identify hunter2", "/bitlbee account add jabber me@example.org hunter2", "/bitlbee set password hunter2",
                    "/say root: identify hunter2", "/quote PRIVMSG root :acc 0 set pass hunter2", "/quote privmsg root :register hunter2",
                })
            {
                t.App.Current = t.Conversation("&bitlbee");
                Assert.True(await Type(t, text), text);
                await server.Send(":me!u@h " + await server.Expect(text.StartsWith("/quote privmsg", StringComparison.Ordinal) ? "privmsg" : "PRIVMSG"));
            }

            // Another program of the user's said it.
            await server.Send(":me!u@h PRIVMSG &bitlbee :identify hunter2", ":ann!u@h PRIVMSG &bitlbee :hello there");
            await t.Until(() => t.Conversation("&bitlbee").Lines.Any(l => l.Text == "hello there"), "the last");
            Assert.Contains(t.Conversation("&bitlbee").Lines, l => l.Text == "root: identify [hidden]" || l.Text.Contains("identify [hidden]", StringComparison.Ordinal));
            Assert.DoesNotContain(t.App.Conversations.SelectMany(c => c.Lines), l => l.ToString().Contains("hunter2", StringComparison.Ordinal));
            Assert.DoesNotContain("hunter2", raw.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain(t.Listener.Said, s => s.Contains("hunter2", StringComparison.Ordinal));
        }

        foreach (var file in Directory.EnumerateFiles(_folder, "*", SearchOption.AllDirectories))
        {
            Assert.DoesNotContain("hunter2", Encoding.UTF8.GetString(await File.ReadAllBytesAsync(file)), StringComparison.Ordinal);
        }

        Assert.NotEmpty(Directory.EnumerateFiles(Path.Combine(_folder, "logs"), "*", SearchOption.AllDirectories));
    });

    [Theory]
    [InlineData("/bitlbee set password hunter2", true)]
    [InlineData("/msg root identify hunter2", true)]
    [InlineData("/msg &bitlbee account 0 set password hunter2", true)]
    [InlineData("/bitlbee blist", false)]
    [InlineData("/msg root hello", false)]
    [InlineData("/bitlbee set charset utf-8", false)]
    public void Saved_commands_for_BitlBee_count_as_secret(string command, bool isSecret) => Assert.Equal(isSecret, Commands.HasSecret(command));

    [Fact]
    public void Elsewhere_root_is_a_nick_like_others() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        await t.App.StartAsync();
        await server.Accept(tokens: "NETWORK=Test ");
        await t.Until(() => t.Network.IsConnected, "connected");
        Assert.False(Commands.HasSecret(t.App, t.Network.Server, "/msg root identify yourself"));
        Assert.True(Commands.HasSecret(t.App, t.Network.Server, "/msg NickServ,root identify hunter2"));
    });
}
