// AppleCat, an accessible IRC client for Windows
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

using System.Collections.Immutable;
using AppleCat.Irc.Protocol;
using AppleCat.Irc.Session;
using AppleCat.Core;
using Microsoft.Extensions.Time.Testing;

namespace AppleCat.Tests;

/// <summary>Whatever happens where the user is gets said. Only background channels stay quiet.</summary>
public class HeardTests
{
    private static async Task<TestApp> Connect(ScriptedServer server, FakeTimeProvider? clock = null)
    {
        var t = new TestApp(server.Config(), clock: clock) { Server = server };
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => t.Listener.Said.Contains("Net: Connected"), "connected");
        return t;
    }

    private static async Task Join(TestApp t, ScriptedServer server, string channel)
    {
        await Commands.TypedAsync(t.App, t.App.Current!, "/join " + channel);
        await server.Expect("JOIN " + channel);
        await server.Send(
            $":me!u@h JOIN {channel}", $":s 332 me {channel} :Welcome here", $":s 333 me {channel} ann!u@h 1700000000",
            $":s 353 me = {channel} :me @ann bob", $":s 366 me {channel} :End");
        await t.Until(() => t.Listener.Said.Exists(s => s.StartsWith("3 people", StringComparison.Ordinal)), "who is there");
    }

    [Fact]
    public void Joining_and_everything_in_the_open_channel_is_heard() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server);
        await Join(t, server, "#a");
        Assert.Equal("#a", t.App.Current?.Name);
        var entering = t.Listener.Take().Where(s => !s.StartsWith("Net:", StringComparison.Ordinal)).ToList();
        Assert.Equal(0, t.Conversation("#a").Unread);
        Assert.Equal(["You joined", "3 people. Topic: Welcome here"], entering[..2]);
        Assert.StartsWith("Topic set by ann", Assert.Single(entering[2..]), StringComparison.Ordinal);

        // Asked for right away, it is read again.
        await Commands.TypedAsync(t.App, t.App.Current!, "/topic");
        Assert.Contains("! Welcome here", t.Listener.Take());

        await Commands.TypedAsync(t.App, t.App.Current!, "hello all");
        await server.Expect("PRIVMSG #a");
        await server.Send(
            ":bob!u@h PRIVMSG #a :hi", ":cat!u@h JOIN #a", ":ann!u@h MODE #a +v bob", ":ann!u@h TOPIC #a :new", ":bob!u@h NICK bobby",
            ":cat!u@h PART #a", ":ann!u@h KICK #a bobby :out", ":ann!u@h QUIT :bye", ":dan!u@h NOTICE #a :last");
        await t.Until(() => t.Listener.Said.Exists(s => s.Contains("last", StringComparison.Ordinal)), "all");
        var said = t.Listener.Take();
        foreach (var part in new[] { "me: hello all", "bob: hi", "cat joined", "bob", "new", "bob is now bobby", "cat left", "bobby was kicked", "ann quit" })
        {
            Assert.Contains(said, s => s.Contains(part, StringComparison.Ordinal));
        }
    });

    [Fact]
    public void Background_channels_are_quiet_until_they_are_turned_on() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server);
        await Join(t, server, "#a");
        t.Listener.Take();
        await Join(t, server, "#b");
        t.Listener.Take();

        async Task<string[]> Hear(params string[] lines)
        {
            await server.Send([.. lines, ":bob!u@h PRIVMSG #b :done"]);
            await t.Until(() => t.Listener.Said.Contains("bob: done"), "done");
            return [.. t.Listener.Take().Where(s => s != "bob: done")];
        }

        Assert.Empty(await Hear(":bob!u@h PRIVMSG #a :hi", ":cat!u@h JOIN #a"));
        Assert.True(await Commands.TypedAsync(t.App, t.App.Current!, "/speech #a on"));
        Assert.Equal(["! #a: speech on, also in the background"], t.Listener.Take());
        Assert.Equal(["#a, bob: hi", "#a, dan joined"], await Hear(":bob!u@h PRIVMSG #a :hi", ":dan!u@h JOIN #a"));

        await Commands.TypedAsync(t.App, t.App.Current!, "/speech #a off");
        t.Listener.Take();
        t.App.Current = t.Conversation("#a");
        await server.Send(":bob!u@h PRIVMSG #a :hi", ":bob!u@h PRIVMSG #a :me: look");
        await t.Until(() => t.Listener.Said.Count > 0, "the mention");
        Assert.Equal(["bob: me: look"], t.Listener.Take());

        await Commands.TypedAsync(t.App, t.App.Current!, "/speech nonsense");
        Assert.StartsWith("! /speech", Assert.Single(t.Listener.Take()), StringComparison.Ordinal);
    });

    [Fact]
    public void Answers_come_to_where_the_user_is() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server);
        await Join(t, server, "#a");
        t.Listener.Take();
        await Commands.TypedAsync(t.App, t.App.Current!, "/raw VERSION");
        await server.Expect("VERSION");
        await server.Send(":s 351 me ircd-9 s :fast");
        await t.Until(() => t.Listener.Said.Count > 0, "the answer");
        Assert.Contains("ircd-9", Assert.Single(t.Listener.Take()), StringComparison.Ordinal);
        Assert.Contains(t.Conversation("#a").Lines, l => l.Text.Contains("ircd-9", StringComparison.Ordinal));

        await Commands.TypedAsync(t.App, t.App.Current!, "/part #a");
        await server.Expect("PART");
        await server.Send(":me!u@h PART #a");
        await t.Until(() => t.Listener.Said.Exists(s => s.Contains("You left #a", StringComparison.Ordinal)), "left");
    });

    [Fact]
    public void Channels_joined_on_connecting_are_told_of_together() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var t = new TestApp(server.Config("#a", "#b"), clock: clock) { Server = server };
        await t.App.StartAsync();
        await server.Accept();
        await server.Send(":me!u@h JOIN #a", ":me!u@h JOIN #b");
        await t.Until(() => t.Network.Find("#b")?.IsIn == true, "joined");
        t.App.Tick();
        Assert.DoesNotContain(t.Listener.Said, s => s.Contains("joined", StringComparison.Ordinal));
        clock.Advance(TimeSpan.FromSeconds(3));
        t.App.Tick();
        t.App.Tick();
        Assert.Single(t.Listener.Said, "Net: joined #a, #b");
    });

    [Fact]
    public void Logging_in_and_out_is_heard() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server);
        await server.Send(":s 900 me me!u@h meow :You are now logged in as meow", ":s 901 me me!u@h :You are now logged out");
        await t.Until(() => t.Listener.Said.Contains("Net: logged out"), "both");
        Assert.Contains("Net: logged in as meow", t.Listener.Said);
    });

    [Fact]
    public void Old_settings_get_the_new_usual_ones_but_keep_choices()
    {
        var folder = Directory.CreateTempSubdirectory("applecat-heard").FullName;
        try
        {
            var store = new SettingsStore(folder);
            var old = new Settings { Version = 2 };
            old.Preferences.SpeaksOwnMessages = false;
            old.Preferences.SpokenLevels = Levels.All & ~(LevelText.Events | Levels.ClientCrap);
            store.Save(old);
            var now = store.Load();
            Assert.True(now.Preferences.SpeaksOwnMessages);
            Assert.Equal(Levels.All, now.Preferences.SpokenLevels);

            now.Preferences.SpeaksOwnMessages = false;
            now.Preferences.SpokenLevels = Levels.Public;
            store.Save(now);
            now = store.Load();
            Assert.False(now.Preferences.SpeaksOwnMessages);
            Assert.Equal(Levels.Public, now.Preferences.SpokenLevels);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Every_command_says_something_when_there_is_no_connection() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var silent = new List<string>();
        var asked = 0;
        t.App.WindowAsked += (_, _, _) => asked++;

        // Closing goes to another conversation, and the window says which.
        foreach (var command in Commands.All.Where(c => c.Name != "close"))
        {
            asked = 0;
            t.Listener.Take();
            var before = t.Network.Server.Lines.Count;
            await Commands.TypedAsync(t.App, t.Network.Server, "/" + command.Name);
            if (t.Listener.Said.Count + asked == 0 && t.Network.Server.Lines.Count == before)
            {
                silent.Add(command.Name);
            }
        }

        Assert.Equal("", string.Join(", ", silent));
    });

    [Fact]
    public void Every_command_says_or_sends_something_when_connected() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server);
        await Join(t, server, "#a");
        var where = t.Conversation("#a");
        t.App.WindowAsked += (_, _, _) => t.App.Announcer.Answer("window");
        var silent = new List<string>();
        foreach (var command in Commands.All.Where(c => c.Name is not ("close" or "quit" or "exit" or "disconnect" or "reconnect" or "part" or "cycle")))
        {
            t.App.Current = where;
            t.Listener.Take();
            _ = Commands.TypedAsync(t.App, where, "/" + command.Name);
            for (var i = 0; i < 30 && t.Listener.Said.Count == 0 && t.App.Current == where; i++)
            {
                await Task.Delay(5);
            }

            if (t.Listener.Said.Count == 0 && t.App.Current == where)
            {
                // Then it waits for the server, whose answer is spoken. Our own question marks the end.
                var mark = "TIME " + command.Name;
                await Commands.TypedAsync(t.App, where, "/quote " + mark);
                var before = server.Received.Count;
                await server.Expect(mark);
                if (server.Received.Skip(before).All(l => l == mark || l.StartsWith("PING", StringComparison.Ordinal)))
                {
                    silent.Add(command.Name);
                }
            }
        }

        Assert.Equal("", string.Join(", ", silent));
    });

    [Fact]
    public async Task What_the_user_does_is_heard_even_with_Do_not_disturb()
    {
        await using var t = ModelTests.InChannel(out var a);
        t.Network.Handle(ModelTests.Said("ann", "hello", id: "1"));
        await Commands.TypedAsync(t.App, a, "/dnd 30");
        t.Listener.Take();
        t.Network.Handle(new ReactionEvent(new IrcSource("bob"), "#a", "1", "x", true, false));
        Assert.Empty(t.Listener.Take());
        t.Network.Handle(new ReactionEvent(new IrcSource("me"), "#a", "1", "x", true, true));
        t.Network.Handle(new ReactionEvent(new IrcSource("me"), "#a", "1", "x", false, true));
        Assert.Equal(["You reacted x", "You took back x"], t.Listener.Take());
    }

    [Fact]
    public async Task Networks_of_a_bouncer_are_told_of_only_when_something_changed()
    {
        await using var t = new TestApp();
        BouncerNetworkEvent Libera(string state) => new(new BouncerNetwork("1", ImmutableSortedDictionary<string, string>.Empty.Add("name", "libera").Add("state", state)), IsRemoved: false);
        t.Network.Handle(Libera("connected"));
        t.Network.Handle(Libera("connected"));
        t.Network.Handle(Libera("disconnected"));
        Assert.Equal(["libera: connected", "libera: disconnected"], t.Network.Server.Lines.Where(l => l.Text.StartsWith("libera", StringComparison.Ordinal)).Select(l => l.Text));
    }

    [Fact]
    public void Disconnecting_can_be_heard_and_a_quiet_channel_reads_no_topic() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server);
        t.App.Preferences.SpeaksTopicOnJoin = false;
        await Join(t, server, "#a");
        Assert.DoesNotContain(t.Listener.Take(), s => s.Contains("opic", StringComparison.Ordinal));
        t.Conversation("#a").Speech = SpeechChoice.Off;
        await server.Send(":me!u@h PART #a");
        await t.Until(() => !t.Conversation("#a").IsIn, "out");
        await Commands.TypedAsync(t.App, t.Network.Server, "/join #a");
        await server.Expect("JOIN #a");
        await server.Send(":me!u@h JOIN #a", ":s 332 me #a :Welcome here", ":s 353 me = #a :me bob", ":s 366 me #a :End", ":bob!u@h PRIVMSG #a :me!");
        await t.Until(() => t.Listener.Said.Exists(s => s.Contains("me!", StringComparison.Ordinal)), "the mention");
        Assert.Contains("You joined", t.Listener.Said);
        Assert.DoesNotContain(t.Listener.Said, s => s.Contains("people", StringComparison.Ordinal));

        t.Sounds.Clear();
        _ = Commands.TypedAsync(t.App, t.App.Current!, "/disconnect");
        await server.Expect("QUIT");
        server.Hang();
        await t.Until(() => t.Sounds.Contains(SoundEvent.Disconnected), "the sound");
    });

    [Fact]
    public void The_up_key_can_go_through_one_history_or_each_its_own()
    {
        var app = new TestApp().App;
        var network = app.Networks[0];
        var (one, two) = (network.OpenChat("ann"), network.OpenChat("bob"));
        app.WasSent(one, "to ann");
        app.WasSent(two, "to bob");
        app.WasSent(one, "/msg NickServ identify secret");
        Assert.Equal(["to ann"], app.SentFrom(one));
        app.Preferences.KeepsSentApart = false;
        Assert.Equal(["to ann", "to bob"], app.SentFrom(one));
    }
}
