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

using System.IO.Compression;
using AppleCat.Core.Extensions;
using AppleCat.Irc.Session;

namespace AppleCat.Core.Tests;

/// <summary>What went wrong once, and mustn't again.</summary>
public sealed class AuditTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("applecat-test-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static async Task<(ScriptedServer Server, TestApp App)> In(Action<NetworkConfig>? change = null)
    {
        var server = new ScriptedServer();
        var config = server.Config("#a");
        change?.Invoke(config);
        var t = new TestApp(config) { Server = server };
        await t.App.StartAsync();
        await server.Accept();
        await Join(server, t);
        return (server, t);
    }

    private static async Task Join(ScriptedServer server, TestApp t)
    {
        await server.Send(":me!u@h JOIN #a", ":s 353 me = #a :@me", ":s 366 me #a :End");
        await t.Until(() => t.Network.Find("#a")?.IsIn == true, "in");
        t.App.Current = t.Network.Find("#a");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("backup password")]
    public void Passwords_in_commands_are_never_readable_in_a_backup(string? password) => OneThread.Run(async () =>
    {
        await using var history = new HistoryStore(Path.Combine(_folder, "history.db"));
        await using var t = new TestApp(history: history, folder: _folder);
        t.Network.Config.CommandsOnConnect = ["/msg NickServ IDENTIFY hunter2"];
        t.App.Settings.Aliases["in"] = "/msg NickServ IDENTIFY hunter3";
        await history.ReadyAsync();
        var path = Path.Combine(_folder, "backup.zip");
        await Backup.CreateAsync(t.App, path, hasHistory: false, password);
        using (var zip = await ZipFile.OpenReadAsync(path, TestContext.Current.CancellationToken))
        {
            foreach (var entry in zip.Entries)
            {
                using var reader = new StreamReader(await entry.OpenAsync(TestContext.Current.CancellationToken));
                Assert.DoesNotContain("hunter", await reader.ReadToEndAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
            }
        }

        // They are still there, and in the backup when it has a password.
        Assert.Equal(["/msg NickServ IDENTIFY hunter2"], t.Network.Config.CommandsOnConnect);
        var secrets = new MemorySecretStore();
        Directory.CreateDirectory(Path.Combine(_folder, "two"));
        await Backup.PrepareAsync(path, Path.Combine(_folder, "two"), password, _ => secrets);
        Assert.Equal(password is null ? null : "/msg NickServ IDENTIFY hunter2", secrets.Find(Secrets.Commands(t.Network.Config.Id)));
    });

    [Fact(Skip = "libotr isn't installed", SkipUnless = nameof(OtrTests.CanRun), SkipType = typeof(OtrTests))]
    public void A_new_otr_key_never_lets_the_next_message_out_in_the_open() => OneThread.Run(async () =>
    {
        var (server, t) = await In();
        using (server)
        {
            await using (t)
            {
                Assert.True(await t.Network.Otr.StartAsync("alice"));
                Assert.True(await t.Network.Otr.MakeNewKeyAsync());
                Assert.Equal(OtrState.Ended, t.Network.Otr.StateOf("alice"));
                Assert.Contains(t.Listener.Said, s => s.Contains("because you have a new key", StringComparison.Ordinal));
                Assert.False(await Commands.TypedAsync(t.App, t.Conversation("alice"), "secret"));
                Assert.Contains(t.Listener.Said, s => s.Contains("ended when you made a new key", StringComparison.Ordinal));
                await Commands.TypedAsync(t.App, t.Conversation("alice"), "/otr finish");
                Assert.True(await Commands.TypedAsync(t.App, t.Conversation("alice"), "in the open"));
                await server.Expect("PRIVMSG alice :in the open");
                Assert.DoesNotContain(server.Received, l => l.Contains("secret", StringComparison.Ordinal));
            }
        }
    });

    [Fact]
    public void What_is_said_on_connecting_is_encrypted_after_a_key_was_set_too() => OneThread.Run(async () =>
    {
        var (server, t) = await In(c => c.CommandsOnConnect = ["/msg #a good morning"]);
        using (server)
        {
            await using (t)
            {
                await server.Expect("PRIVMSG #a :good morning");
                Commands.SetKey(t.Network, "#a", "correct-horse");
                server.Hang();
                await server.Accept();
                await Join(server, t);
                Assert.StartsWith("PRIVMSG #a :+OK ", await server.Expect("PRIVMSG #a"), StringComparison.Ordinal);
                Assert.Single(server.Received, l => l.Contains("good morning", StringComparison.Ordinal));
            }
        }
    });

    [Fact]
    public void A_nick_that_changes_back_keeps_its_encrypted_chat() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var chat = t.Network.OpenChat("ann");
        Commands.SetKey(t.Network, "ann", "correct-horse");
        foreach (var (from, to) in new[] { ("ann", "ann_away"), ("ann_away", "ann"), ("ann", "ann_away") })
        {
            t.Network.Handle(new NickChangedEvent(from, to, [], false));
            Assert.Equal(to, chat.Name);
            Assert.True(chat.IsEncrypted);
        }

        Assert.Single(t.Network.Conversations, c => c.Kind == ConversationKind.Chat);

        // Somebody else that we know isn't ann, whatever happens.
        t.Network.OpenChat("bob");
        t.Network.Handle(new NickChangedEvent("ann_away", "bob", [], false));
        Assert.Equal("ann_away", chat.Name);
    });

    [Fact]
    public void A_channel_is_joined_with_the_key_that_is_known() => OneThread.Run(async () =>
    {
        var (server, t) = await In();
        using (server)
        {
            await using (t)
            {
                Assert.True(await t.Network.JoinAsync("#b", "cats"));
                await server.Expect("JOIN #b cats");

                // A key that turns out to be wrong doesn't take the place of one that works.
                await server.Send(":me!u@h JOIN #b");
                await t.Until(() => t.Secrets.Find(Secrets.ChannelKey(t.Network.Config.Id, "#b")) == "cats", "kept");
                await server.Send(":ann!u@h KICK #b me :out");
                await t.Until(() => t.Network.Find("#b") is { IsIn: false }, "out");
                Assert.True(await t.Network.JoinAsync("#b", "dogs"));
                await server.Expect("JOIN #b dogs");
                await server.Send(":s 475 me #b :Cannot join channel (+k)");
                await t.Until(() => t.Listener.Said.Exists(s => s.Contains("Couldn't join #b", StringComparison.Ordinal)), "refused");
                Assert.Equal("cats", t.Secrets.Find(Secrets.ChannelKey(t.Network.Config.Id, "#b")));
                Assert.True(await t.Network.JoinAsync("#b"));
                await server.Expect("JOIN #b cats");
            }
        }
    });

    [Fact]
    public void A_script_that_cannot_be_loaded_at_the_start_is_told() => OneThread.Run(async () =>
    {
        Directory.CreateDirectory(Path.Combine(_folder, "scripts"));
        await File.WriteAllTextAsync(Path.Combine(_folder, "scripts", "broken.js"), "this is wrong(", TestContext.Current.CancellationToken);
        await using var t = new TestApp(folder: _folder);
        t.App.Settings.Extensions["broken"] = new ExtensionConfig { IsOn = true };
        t.App.Settings.Extensions["gone"] = new ExtensionConfig { IsOn = true };
        t.App.Extensions.Start();
        Assert.Contains(t.Listener.Said, s => s.Contains("broken couldn't be loaded. ", StringComparison.Ordinal));
        Assert.Contains(t.Listener.Said, s => s.Contains("gone couldn't be loaded. Its file isn't there any more", StringComparison.Ordinal));
        Assert.True(t.App.Settings.Extensions["broken"].IsOn);
        t.Listener.Said.Clear();
        t.App.Extensions.Start();
        Assert.DoesNotContain(t.Listener.Said, s => s.Contains("gone", StringComparison.Ordinal));
        t.Failures.Clear();
    });

    [Fact]
    public void One_channel_that_fails_does_not_keep_a_message_from_the_others() => OneThread.Run(async () =>
    {
        var (server, t) = await In(c => c.Conversations.Add(new ConversationConfig { Name = "#a", IsEncrypted = true }));
        using (server)
        {
            await using (t)
            {
                await server.Send(":me!u@h JOIN #b", ":s 353 me = #b :@me", ":s 366 me #b :End");
                await t.Until(() => t.Network.Find("#b")?.IsIn == true, "in both");

                // The key of #a is lost, so nothing can go there.
                Assert.False(await Commands.TypedAsync(t.App, t.App.Current!, "/amsg hello"));
                await server.Expect("PRIVMSG #b hello");
                Assert.DoesNotContain(server.Received, l => l.StartsWith("PRIVMSG #a", StringComparison.Ordinal));
            }
        }
    });

    [Fact]
    public void Toggling_a_network_starts_from_the_users_settings() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.App.Preferences.KeepsHistory = false;
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/network set history toggle"));
        Assert.True(t.Network.Config.KeepsHistory);
        t.App.Preferences.JoinsOnInvite = true;
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/network set join_on_invite toggle"));
        Assert.Equal("off", t.Network.Config.Own["join_on_invite"]);
    });

    [Fact]
    public void Clearing_lets_the_server_be_asked_again() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var chat = t.Network.OpenChat("ann");
        chat.HasAllFromServer = true;
        await Commands.TypedAsync(t.App, chat, "/clear");
        Assert.False(chat.HasAllFromServer);
    });
}
