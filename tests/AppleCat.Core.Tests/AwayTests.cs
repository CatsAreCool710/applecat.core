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

using AppleCat.Irc.Protocol;
using AppleCat.Irc.Session;
using Microsoft.Extensions.Time.Testing;

namespace AppleCat.Core.Tests;

/// <summary>Who is away and since when, and going from server to server.</summary>
public class AwayTests
{
    private const string Caps = "server-time away-notify multi-prefix userhost-in-names extended-join";

    private static async Task<TestApp> Connect(ScriptedServer server, FakeTimeProvider clock, Action<Settings>? change = null, string? folder = null)
    {
        var config = server.Config();
        config.Friends.Add("ann");
        var settings = new Settings { Networks = [config, new NetworkConfig { ConnectAtStart = false, Name = "Other", Host = "irc.test", Nick = "me" }] };
        settings.Preferences.ShowsAway = true;
        change?.Invoke(settings);
        var t = new TestApp(clock: clock, settings: settings, folder: folder) { Server = server };
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => t.Listener.Said.Contains("Net: Connected"), "connected");
        await server.Send($":s CAP me NEW :{Caps}");
        await server.Expect("CAP REQ");
        await server.Send($":s CAP me ACK :{Caps}");
        await Commands.TypedAsync(t.App, t.Network.Server, "/join #a");
        await server.Expect("JOIN #a");
        var before = At(clock.GetUtcNow().AddMinutes(-10));
        await server.Send($"{before} :me!u@h JOIN #a", $"{before} :s 353 me = #a :me!u@h @ann!a@h +bob!b@h", $"{before} :s 366 me #a :End");
        await t.Until(() => t.Network.Find("#a")?.People.Count == 3, "who is there");
        return t;
    }

    private sealed class Song : IDisposable
    {
        public string Folder { get; } = Directory.CreateTempSubdirectory("applecat-song").FullName;
        public TaskCompletionSource Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Asked { get; private set; }
        public bool Read { get; private set; }

        public string Load(ChatApp app)
        {
            Directory.CreateDirectory(app.Extensions.ScriptFolder);
            File.WriteAllText(Path.Combine(app.Extensions.ScriptFolder, "music.js"), "// For tests");
            Assert.Null(app.Extensions.Load("music", isPlugin: false));
            var music = Assert.Single(app.Extensions.Loaded);
            var track = "before";
            music.AddVariable("track", "What is playing", () =>
            {
                Read = true;
                return track;
            });
            music.OnVariablesWanted(async _ =>
            {
                Asked = true;
                await Ready.Task.WaitAsync(TimeSpan.FromSeconds(30));
                track = "cats";
            });

            return $"${music.VariableSpace}.track";
        }

        public void Dispose()
        {
            Ready.TrySetResult();
            Directory.Delete(Folder, recursive: true);
        }
    }

    [Theory]
    [InlineData("away", "AWAY cats")]
    [InlineData("automatic", "AWAY cats")]
    [InlineData("nick", "NICK me|cats")]
    [InlineData("part", "PART #a cats")]
    [InlineData("kick", "KICK #a ann cats")]
    [InlineData("quit", "QUIT cats")]
    public void The_usual_message_waits_for_what_is_playing(string action, string expected) => OneThread.Run(async () =>
    {
        using var song = new Song();
        using var server = new ScriptedServer();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var t = await Connect(server, clock, folder: song.Folder);
        var network = t.Network;
        var channel = t.Conversation("#a");
        var variable = song.Load(t.App);
        var sent = Task.CompletedTask;
        try
        {
            switch (action)
            {
                case "away":
                    network.Config.AwayMessage = variable;
                    sent = network.GoAwayAsync();
                    break;
                case "automatic":
                    t.App.Preferences.IsAwayWhenLocked = true;
                    t.App.Preferences.AutoAwayMessage = variable;
                    t.App.AutoAway.Locked(true);
                    break;
                case "nick":
                    network.Config.AwayNick = "$N|" + variable;
                    await server.Send(":s 306 me :Away");
                    await t.Until(() => network.IsAway, "away");
                    break;
                case "part":
                    t.App.Preferences.PartMessage = variable;
                    sent = network.CloseAsync(channel);
                    break;
                case "kick":
                    t.App.Preferences.KickMessage = variable;
                    sent = Commands.TypedAsync(t.App, channel, "/kick ann");
                    break;
                case "quit":
                    network.Config.QuitMessage = variable;
                    sent = network.DisconnectAsync();
                    break;
            }

            Assert.True(song.Asked, action);
            Assert.False(song.Read, action);
        }
        finally
        {
            song.Ready.SetResult();
        }

        Assert.Equal(expected, await server.Expect(expected.Split(' ')[0]));
        if (action == "quit")
        {
            server.Hang();
        }

        await sent.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    });

    [Fact]
    public void A_kick_waiting_for_a_reason_does_not_take_a_reused_nick() => OneThread.Run(async () =>
    {
        using var song = new Song();
        using var server = new ScriptedServer();
        await using var t = await Connect(server, new FakeTimeProvider(DateTimeOffset.UtcNow), folder: song.Folder);
        t.App.Preferences.KickMessage = song.Load(t.App);
        var channel = t.Conversation("#a");
        var sent = Commands.TypedAsync(t.App, channel, "/kick ann");
        try
        {
            Assert.True(song.Asked);
            await server.Send(":ann!a@h NICK carol", ":ann!b@h JOIN #a");
            await t.Until(() => channel.FindPerson("carol") is not null && channel.FindPerson("ann") is not null, "the new ann");
        }
        finally
        {
            song.Ready.SetResult();
        }

        Assert.False(await sent.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.DoesNotContain(await server.Rest(t), s => s.StartsWith("KICK", StringComparison.Ordinal));
    });

    [Fact]
    public void The_usual_nick_does_not_look_up_an_away_nick_for_each_line() => OneThread.Run(async () =>
    {
        using var song = new Song();
        using var server = new ScriptedServer();
        await using var t = await Connect(server, new FakeTimeProvider(DateTimeOffset.UtcNow), folder: song.Folder);
        t.Network.Config.Nick = "another";
        t.Network.Config.AwayNick = "$N|" + song.Load(t.App);
        Assert.Null(t.Network.AwayNick.Usual);
        Assert.False(song.Read);
        Assert.False(song.Asked);
        song.Ready.SetResult();
    });

    [Fact]
    public void The_automatic_message_is_filled_in_but_a_reason_given_by_the_user_stays_as_it_is() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server, new FakeTimeProvider(DateTimeOffset.UtcNow));
        t.App.AddVariable("song", "What is playing", () => "cats");
        t.App.Preferences.AutoAwayMessage = "$song";
        t.App.Preferences.IsAwayWhenLocked = true;
        t.App.AutoAway.Locked(true);
        Assert.Equal("AWAY cats", await server.Expect("AWAY"));
        Assert.True(await t.Network.GoAwayAsync("$song"));
        Assert.Equal("AWAY $song", await server.Expect("AWAY"));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void All_networks_share_one_second_for_the_quit_message(bool isStuck) => OneThread.Run(async () =>
    {
        using var song = new Song();
        using var a = new ScriptedServer();
        using var b = new ScriptedServer();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var settings = new Settings { Networks = [a.Config(), b.Config()] };
        settings.Networks[1].Name = "Other";
        settings.Preferences.UserModes = "+i";
        var app = new ChatApp(settings, null, new MemorySecretStore(), new Irc.Net.MemorySecurePromiseStore(), new HistoryStore(null), new Listener(), clock)
        {
            DataFolder = song.Folder,
            UsualLogFolder = song.Folder,
            MayCheckForUpdates = false,
            Pace = Irc.Net.SendPace.None,
            ConnectionClock = new SameTime(clock),
        };
        var stop = TestContext.Current.CancellationToken;
        var limit = TimeSpan.FromSeconds(15);
        Task? closing = null;
        try
        {
            await app.StartAsync();
            await Task.WhenAll(a.Accept(), b.Accept()).WaitAsync(limit, stop);
            await Task.WhenAll(a.Expect("MODE me +i"), b.Expect("MODE me +i")).WaitAsync(limit, stop);
            app.Preferences.QuitMessage = song.Load(app);
            closing = app.DisposeAsync().AsTask();
            Assert.True(song.Asked);
            Assert.False(song.Read);
            if (isStuck)
            {
                clock.Advance(TimeSpan.FromSeconds(1));
            }
            else
            {
                song.Ready.SetResult();
            }

            var quits = await Task.WhenAll(a.Expect("QUIT"), b.Expect("QUIT")).WaitAsync(limit, stop);
            if (isStuck)
            {
                Assert.False(song.Read);
            }
            else
            {
                Assert.Equal(["QUIT cats", "QUIT cats"], quits);
            }
        }
        finally
        {
            song.Ready.TrySetResult();
            a.Hang();
            b.Hang();
            await (closing ?? app.DisposeAsync().AsTask()).WaitAsync(limit, stop);
        }
    });

    private static string At(DateTimeOffset time) => $"@time={time:yyyy-MM-dd'T'HH:mm:ss.fff'Z'}";

    [Fact]
    public void Tells_how_long_someone_is_away() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var t = await Connect(server, clock);
        var ann = t.Conversation("#a").FindPerson("ann")!;
        t.Listener.Take();
        await server.Send(At(clock.GetUtcNow()) + " :ann!a@h AWAY :lunch");
        await t.Until(() => ann.IsAway, "away");
        Assert.Contains(t.Listener.Said, s => s.EndsWith("ann is away: lunch", StringComparison.Ordinal));

        clock.Advance(TimeSpan.FromMinutes(125));
        Assert.EndsWith("away for 2 hours", ann.Spoken, StringComparison.Ordinal);
        t.Listener.Take();
        Assert.True(await Commands.TypedAsync(t.App, t.Conversation("#a"), "/awaylist"));
        Assert.Contains(t.Conversation("#a").Lines, l => l.Text == "ann, away for 2 hours: lunch");
        Assert.Contains(t.Listener.Said, s => s.StartsWith("! 1 away in #a. ", StringComparison.Ordinal));
        Assert.Equal("1", Variables.Fill("$gone", t.Network, t.Conversation("#a")));

        await server.Send(At(clock.GetUtcNow()) + " :ann!a@h AWAY");
        await t.Until(() => !ann.IsAway, "back");
        Assert.Contains(t.Listener.Said, s => s.EndsWith("ann is back, after 2 hours", StringComparison.Ordinal));

        // One that isn't a friend and has no chat open is only told of where the user wants it.
        t.App.Preferences.ShowsAway = false;
        await server.Send(At(DateTimeOffset.UtcNow) + " :bob!b@h AWAY :out", ":bob!b@h PRIVMSG #a :marker");
        await t.Until(() => t.Conversation("#a").Lines.Any(l => l.Text.Contains("marker", StringComparison.Ordinal)), "marker");
        Assert.DoesNotContain(t.Conversation("#a").Lines, l => l.Text.Contains("bob is away", StringComparison.Ordinal));
        t.App.Preferences.ShowsAway = true;
        await server.Send(":bob!b@h AWAY");
        await t.Until(() => t.Conversation("#a").Lines.Any(l => l.Text.StartsWith("bob is back", StringComparison.Ordinal)), "told in the channel");
        Assert.Empty(t.Failures);
    });

    [Fact]
    public void A_channel_can_tell_who_goes_away_on_its_own() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server, new FakeTimeProvider(DateTimeOffset.UtcNow), s => s.Preferences.ShowsAway = false);
        var a = t.Conversation("#a");
        async Task<(bool IsShown, bool IsSaid)> Goes(string why)
        {
            await server.Send($":bob!b@h AWAY :{why}", ":bob!b@h AWAY", $":s NOTICE me :after {why}");
            await t.Until(() => t.Network.Server.Lines.Any(l => l.Text.Contains("after " + why, StringComparison.Ordinal)), why);
            return (a.Lines.Any(l => l.Text.Contains("away: " + why, StringComparison.Ordinal)), t.Listener.Said.Any(s => s.Contains("away: " + why, StringComparison.Ordinal)));
        }

        t.App.IsActive = true;
        t.App.Current = a;
        Assert.Equal((false, false), await Goes("one"));
        Assert.True(await Commands.TypedAsync(t.App, a, "/chanset show_away on"));
        Assert.Equal((true, true), await Goes("two"));
        Assert.True(await Commands.TypedAsync(t.App, a, "/chanset speech_away off"));
        Assert.Equal((true, false), await Goes("three"));

        // The background has a choice of its own.
        t.App.IsActive = false;
        Assert.Equal((true, true), await Goes("four"));
        Assert.True(await Commands.TypedAsync(t.App, a, "/set speech_away_background off"));
        Assert.Equal((true, false), await Goes("five"));

        // Chosen for this channel, it is there also when another buffer is open.
        t.App.Current = t.Network.Server;
        Assert.Equal((true, false), await Goes("six"));
        Assert.True(await Commands.TypedAsync(t.App, a, "/chanset show_away off"));
        Assert.Equal((false, false), await Goes("seven"));
    });

    [Fact]
    public void Tells_how_long_we_were_away() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var t = await Connect(server, clock);
        await Commands.TypedAsync(t.App, t.Network.Server, "/away lunch");
        await server.Expect("AWAY lunch");
        await server.Send(":s 306 me :You are away");
        await t.Until(() => t.Network.IsAway, "away");
        Assert.Contains("! You are away: lunch", t.Listener.Said);
        clock.Advance(TimeSpan.FromHours(3));

        // Another message doesn't begin the time again.
        await Commands.TypedAsync(t.App, t.Network.Server, "/away dinner");
        await server.Expect("AWAY dinner");
        await server.Send(":s 306 me :You are away");
        await t.Until(() => t.Listener.Said.Contains("! You are away: dinner"), "the new message");
        Assert.Equal("dinner", t.Network.OwnAway!.Reason);
        Assert.Equal("3h 0m", Variables.Fill("$awaytime", t.Network));
        await server.Send(":s 305 me :You are back");
        await t.Until(() => !t.Network.IsAway, "back");
        Assert.Contains(t.Listener.Said, s => s.EndsWith("You are back, after 3 hours", StringComparison.Ordinal));
        Assert.Null(t.Network.OwnAway);
    });

    [Fact]
    public void Going_away_on_several_networks_is_told_once() => OneThread.Run(async () =>
    {
        using var one = new ScriptedServer();
        using var two = new ScriptedServer();
        using var three = new ScriptedServer();
        ScriptedServer[] servers = [one, two, three];
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var settings = new Settings { Networks = [one.Config(), two.Config(), three.Config()] };
        settings.Networks[1].Name = "Two";
        settings.Networks[2].Name = "Three";
        await using var t = new TestApp(clock: clock, settings: settings) { Server = one };
        await t.App.StartAsync();
        await Task.WhenAll(servers.Select(s => s.Accept()));
        await t.Until(() => t.App.Networks.All(n => n.IsConnected && n.Server.Lines.Any(l => l.Text == "Connected")), "all connected");
        t.App.IsActive = true;
        t.App.Current = t.Network.Server;
        t.App.Preferences.PlaysSounds = true;
        t.App.Preferences.LimitsSounds = false;
        t.App.Preferences.SoundSwitches[SoundEvent.OwnAway] = t.App.Preferences.SoundSwitches[SoundEvent.OwnBack] = true;
        string[] Away() => [.. t.Listener.Take().Where(s => s.Contains("You are ", StringComparison.Ordinal)).Select(s => s.TrimStart('!', ' '))];
        async Task Answer(string code, bool isAway, params ScriptedServer[] from)
        {
            foreach (var server in from)
            {
                await server.Send($":s {code} me :Answer");
                var network = t.App.Networks[Array.IndexOf(servers, server)];
                await t.Until(() => network.IsAway == isAway, "the answer of " + network.Config.Name);
            }
        }

        // Each network by itself, with its name, unless the user wants it once.
        t.Listener.Take();
        t.Sounds.Clear();
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/aaway tea"));
        await Task.WhenAll(servers.Select(s => s.Expect("AWAY tea")));
        await Answer("306", true, one, two, three);
        Assert.Equal(t.App.Networks.Select(n => $"You are away on {n.Title}: tea"), Away());
        Assert.Equal(3, t.Sounds.Count(s => s == SoundEvent.OwnAway));
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/aaway"));
        await Task.WhenAll(servers.Select(s => s.Expect("AWAY")));
        await Answer("305", false, one, two, three);
        Assert.Equal(t.App.Networks.Select(n => $"You are back on {n.Title}"), Away());
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/set show_own_away_once on"));

        // By itself, as when the computer is locked.
        t.Listener.Take();
        t.Sounds.Clear();
        t.App.Preferences.AutoAwayMessage = "asleep";
        t.App.Preferences.IsAwayWhenLocked = true;
        t.App.ComputerLocked(true);
        await Task.WhenAll(servers.Select(s => s.Expect("AWAY asleep")));
        await Answer("306", true, one, two);
        Assert.Empty(Away());
        Assert.Empty(t.Sounds);
        await Answer("306", true, three);
        Assert.Equal(["You are away on 3 networks: asleep"], Away());
        Assert.Equal([SoundEvent.OwnAway], t.Sounds);
        Assert.Equal("You are away on 3 networks: asleep", t.Network.Server.Lines[^1].Text);
        Assert.DoesNotContain(t.Network.Server.Lines, l => l.Text == "You are away: asleep");
        Assert.All(t.App.Networks.Skip(1), n => Assert.Equal("You are away: asleep", n.Server.Lines[^1].Text));

        clock.Advance(TimeSpan.FromHours(3));
        t.Sounds.Clear();
        t.App.ComputerLocked(false);
        await Task.WhenAll(servers.Select(s => s.Expect("AWAY")));
        await Answer("305", false, three, one, two);
        Assert.Equal(["You are back on 3 networks, after 3 hours"], Away());
        Assert.Equal([SoundEvent.OwnBack], t.Sounds);

        // A server that takes long doesn't hold up the others, and is told of when it answers.
        t.Sounds.Clear();
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/aaway lunch"));
        await Task.WhenAll(servers.Select(s => s.Expect("AWAY lunch")));
        await Answer("306", true, two, three);
        Assert.Empty(Away());
        clock.Advance(TimeSpan.FromSeconds(3));
        await t.Until(() => t.Sounds.Count > 0, "what came in time");
        Assert.Equal(["You are away on 2 networks: lunch"], Away());
        await Answer("306", true, one);
        Assert.Equal([$"You are away on {t.Network.Title}: lunch"], Away());

        // One alone is told right away.
        t.App.Current = t.App.Networks[1].Server;
        Assert.True(await Commands.TypedAsync(t.App, t.App.Networks[1].Server, "/back"));
        await two.Expect("AWAY");
        await Answer("305", false, two);
        Assert.Equal([$"You are back on {t.App.Networks[1].Title}"], Away());

        // The other of two is gone before it answers.
        Assert.True(await Commands.TypedAsync(t.App, t.App.Networks[1].Server, "/aaway"));
        await Task.WhenAll(servers.Select(s => s.Expect("AWAY")));
        await Answer("305", false, one);
        Assert.Empty(Away());
        three.Hang();
        await t.Until(() => !t.App.Networks[2].IsConnected, "gone");
        await two.Send(":s 305 me :Answer");
        await t.Until(() => t.Listener.Said.Any(s => s.Contains("You are ", StringComparison.Ordinal)), "the two that are left");
        Assert.Equal(["You are back on 2 networks"], Away());
        Assert.Empty(t.Failures);
    });

    [Fact]
    public void Who_goes_away_in_the_open_channel_is_told_with_the_message() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server, new FakeTimeProvider(DateTimeOffset.UtcNow));
        var channel = t.Conversation("#a");
        t.App.IsActive = true;
        t.App.Current = channel;
        async Task Says(string expected, params string[] lines)
        {
            t.Listener.Take();
            await server.Send([.. lines, ":ann!a@h PRIVMSG #a :marker"]);
            await t.Until(() => t.Listener.Said.Any(s => s.Contains("marker", StringComparison.Ordinal)), "marker");
            Assert.Equal(expected, string.Join('|', t.Listener.Take().Where(s => s.Contains("bob", StringComparison.Ordinal)).Select(s => s[s.IndexOf("bob", StringComparison.Ordinal)..])));
        }

        await Says("bob is away: lunch|bob is back", ":bob!b@h AWAY :lunch", ":bob!b@h AWAY");
        Assert.True(await Commands.TypedAsync(t.App, channel, "/set show_away_message off"));
        await Says("bob is away|bob is back", ":bob!b@h AWAY :lunch", ":bob!b@h AWAY");

        // With the smart filter only those who said something lately.
        Assert.True(await Commands.TypedAsync(t.App, channel, "/set smart_filter on"));
        await Says("", ":bob!b@h AWAY :lunch", ":bob!b@h AWAY");
        await Says("bob: hi|bob is away", ":bob!b@h PRIVMSG #a :hi", ":bob!b@h AWAY :lunch");
        Assert.True(await Commands.TypedAsync(t.App, channel, "/set show_away off"));
        await Says("", ":bob!b@h AWAY");
        Assert.Empty(t.Failures);
    });

    [Fact]
    public void Going_away_and_coming_back_have_sounds() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var t = await Connect(server, clock);
        var channel = t.Conversation("#a");
        t.App.IsActive = true;
        t.App.Current = channel;
        t.App.Preferences.PlaysSounds = true;
        t.App.Preferences.LimitsSounds = false;
        SoundEvent[] wanted = [SoundEvent.GoneAway, SoundEvent.Back, SoundEvent.OwnAway, SoundEvent.OwnBack];
        Assert.All(wanted, s => Assert.False(Sounds.Of(s).IsUsuallyOn));
        Array.ForEach(wanted, s => t.App.Preferences.SoundSwitches[s] = true);

        t.Sounds.Clear();
        await server.Send(":bob!b@h AWAY :out", ":bob!b@h AWAY", ":s 306 me :Away", ":s 306 me :Away", ":s 305 me :Back");
        await t.Until(() => t.Sounds.Contains(SoundEvent.OwnBack), "all sounds");
        Assert.Equal(wanted, t.Sounds);

        // Never a sound with nothing told, unless it is a friend.
        t.App.Preferences.ShowsAway = false;
        t.Sounds.Clear();
        await server.Send(":bob!b@h AWAY :out", ":bob!b@h AWAY", ":s 306 me :Away", ":s 305 me :Back");
        await t.Until(() => t.Sounds.Contains(SoundEvent.OwnBack), "the user's own sounds");
        Assert.Equal([SoundEvent.OwnAway, SoundEvent.OwnBack], t.Sounds);
        t.App.Preferences.ShowsAway = true;

        // Only a friend's is heard when their channel isn't.
        clock.Advance(TimeSpan.FromSeconds(1));
        t.Sounds.Clear();
        t.App.Current = t.Network.Server;
        t.App.Preferences.SoundPlace = SoundPlace.Current;
        t.Network.Config.Friends.Add("ann");
        await server.Send(":bob!b@h AWAY :out", ":ann!a@h AWAY :out");
        await t.Until(() => t.Sounds.Count > 0, "the friend's sound");
        Assert.Equal([SoundEvent.GoneAway], t.Sounds);
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void The_end_of_an_away_time_is_remembered_through_a_break(bool early, bool isBack) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var t = new TestApp(server.Config(), clock: clock) { Server = server };
        var n = t.Network;
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => n.ConnectedFor is not null, "connected");
        Assert.True(await Commands.TypedAsync(t.App, n.Server, "/away -time 10m lunch"));
        await server.Expect("AWAY lunch");
        await server.Send(":s 306 me :Away");
        await t.Until(() => n.IsAway, "away");
        server.Hang();
        await t.Until(() => n.State == Irc.Net.ConnectionState.WaitingToReconnect, "lost");
        var since = server.Received.Count;
        if (isBack)
        {
            Assert.True(await Commands.TypedAsync(t.App, n.Server, "/back"));
            Assert.Contains("You are back once this connects", t.App.Announcer.Last, StringComparison.Ordinal);
        }
        else
        {
            clock.Advance(TimeSpan.FromMinutes(10));
            t.App.AutoAway.Tick();
        }

        n.CheckNow();
        await server.Accept(early ? "draft/pre-away" : "");
        await t.Until(() => n.ConnectedFor is not null, "connected again");
        t.App.AutoAway.Tick();
        Assert.DoesNotContain(await server.Rest(t, since), l => l.StartsWith("AWAY", StringComparison.Ordinal));
        Assert.False(n.IsAway);
        Assert.Null(t.App.AutoAway.LeftOf(n));
        Assert.Empty(n.AwayText);
    });

    [Fact]
    public void Failing_to_go_away_does_not_replace_the_old_message_or_its_time() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var t = new TestApp(server.Config(), clock: clock) { Server = server };
        var n = t.Network;
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => n.ConnectedFor is not null, "connected");
        Assert.True(await Commands.TypedAsync(t.App, n.Server, "/away -time 10m lunch"));
        await server.Expect("AWAY lunch");
        await server.Send(":s 306 me :Away");
        await t.Until(() => n.IsAway, "away");
        server.Hang();
        await t.Until(() => n.State == Irc.Net.ConnectionState.WaitingToReconnect, "lost");
        Assert.False(await Commands.TypedAsync(t.App, n.Server, "/away dinner"));
        Assert.Equal("lunch", n.AwayText);
        Assert.Equal(TimeSpan.FromMinutes(10), t.App.AutoAway.LeftOf(n));
        n.CheckNow();
        await server.Accept();
        await server.Expect("AWAY lunch");
        await t.Until(() => n.IsConnected, "connected again");
        clock.Advance(TimeSpan.FromMinutes(10));
        t.App.AutoAway.Tick();
        await server.Send(":s 306 me :Away");

        // The app looks every second.
        var back = server.Expect("AWAY");
        await t.Until(() =>
        {
            t.App.AutoAway.Tick();
            return back.IsCompleted;
        }, "it asked to be back");
        Assert.Equal("AWAY", await back);
        await server.Send(":s 305 me :Back");
        await t.Until(() => !n.IsAway, "back");
        Assert.Null(t.App.AutoAway.LeftOf(n));
    });

    [Fact]
    public void Coming_back_during_do_not_disturb_lasts_across_a_reconnect() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        var n = t.Network;
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => n.ConnectedFor is not null, "connected");
        t.App.Quiet.Set(DoNotDisturb.Always, isAway: true);
        await server.Expect("AWAY :Do not disturb");
        await server.Send(":s 306 me :Away");
        await t.Until(() => n.IsAway, "away");
        Assert.True(await Commands.TypedAsync(t.App, n.Server, "/back"));
        Assert.Equal("AWAY", await server.Expect("AWAY"));
        await server.Send(":s 305 me :Back");
        await t.Until(() => !n.IsAway, "back");
        server.Hang();
        await t.Until(() => n.State == Irc.Net.ConnectionState.WaitingToReconnect, "lost");
        var since = server.Received.Count;
        n.CheckNow();
        await server.Accept();
        await t.Until(() => n.ConnectedFor is not null, "connected again");
        Assert.DoesNotContain(await server.Rest(t, since), l => l.StartsWith("AWAY", StringComparison.Ordinal));
        Assert.False(t.App.Quiet.IsAway(n));
        t.App.Quiet.Set(null);
        t.App.Quiet.Set(DoNotDisturb.Always, isAway: true);
        await server.Expect("AWAY :Do not disturb");
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Removing_a_network_forgets_its_away_settings(bool quiet) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        var n = t.Network;
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => n.ConnectedFor is not null, "connected");
        if (quiet)
        {
            t.App.Quiet.Set(DoNotDisturb.Always, isAway: true);
            Assert.True(t.App.Quiet.IsAway(n));
        }
        else
        {
            Assert.True(await Commands.TypedAsync(t.App, n.Server, "/away -time 10m lunch"));
            Assert.NotNull(t.App.AutoAway.LeftOf(n));
        }

        await server.Expect("AWAY");
        var removing = t.App.RemoveNetworkAsync(n, forgetsHistory: false);
        await server.Expect("QUIT");
        server.Hang();
        Assert.Null(await removing.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.False(t.App.Quiet.IsAway(n));
        Assert.Null(t.App.AutoAway.LeftOf(n));
    });

    [Fact]
    public void Away_for_a_time_ends_by_itself() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var t = await Connect(server, clock);
        Assert.False(await Commands.TypedAsync(t.App, t.Network.Server, "/away -time soon lunch"));
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/awayfor 30m lunch"));
        await server.Expect("AWAY lunch");
        await server.Send(":s 306 me :Away");
        await t.Until(() => t.Network.IsAway, "away");
        Assert.Contains("! You are away for 30 minutes: lunch", t.Listener.Said);
        clock.Advance(TimeSpan.FromMinutes(29));
        t.App.AutoAway.Tick();
        Assert.True(t.Network.IsAway);
        clock.Advance(TimeSpan.FromMinutes(1));
        t.App.AutoAway.Tick();
        Assert.Equal("AWAY", await server.Expect("AWAY"));
        await server.Send(":s 305 me :Back");
        await t.Until(() => !t.Network.IsAway, "back");
    });

    [Fact]
    public void Only_the_chosen_channels_are_told_of_being_away() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var t = await Connect(server, clock);
        await server.Send(":me!u@h JOIN #b");
        await t.Until(() => t.Network.Find("#b") is not null, "the other channel");
        t.App.Preferences.ReturnsOnWriting = true;
        Assert.True(await Commands.TypedAsync(t.App, t.Conversation("#a"), "/awaytell"));
        Assert.Contains("! #a is told when you go away and when you are back", t.Listener.Said);
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/awaytell list"));
        Assert.Contains("! Told when you go away: #a", t.Listener.Said);
        Assert.False(await Commands.TypedAsync(t.App, t.Network.Server, "/awaytell on"));
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/away lunch"));
        await server.Expect("AWAY lunch");
        await server.Send(":s 306 me :Away");
        Assert.EndsWith("PRIVMSG #a :\u0001ACTION is away: lunch\u0001", await server.Expect("PRIVMSG"), StringComparison.Ordinal);
        clock.Advance(TimeSpan.FromHours(3));
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/back"));

        // Telling the channel wasn't taken for being back, which would have sent this before.
        await server.Expect("AWAY");
        await server.Send(":s 305 me :Back");
        Assert.EndsWith("PRIVMSG #a :\u0001ACTION is back after 3h 0m\u0001", await server.Expect("PRIVMSG"), StringComparison.Ordinal);

        // Three hours later it is told again, but not once more right after that, nor is coming back from it.
        await GoAway(t, server, "coffee");
        Assert.EndsWith("ACTION is away: coffee\u0001", await Next(server), StringComparison.Ordinal);
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/back"));
        Assert.Equal("AWAY", await Next(server));
        await server.Send(":s 305 me :Back");
        Assert.Contains("ACTION is back", await Next(server), StringComparison.Ordinal);
        await t.Until(() => !t.Network.IsAway, "back from coffee");
        await GoAway(t, server, "tea");
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/back"));
        Assert.Equal("AWAY", await Next(server));
        await server.Send(":s 305 me :Back");
        await t.Until(() => !t.Network.IsAway, "back from tea");

        // Unless it is wanted every time.
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/set away_announce_gap 0"));
        await GoAway(t, server, "cake");
        Assert.EndsWith("ACTION is away: cake\u0001", await Next(server), StringComparison.Ordinal);
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/back"));
        Assert.Equal("AWAY", await Next(server));
        await server.Send(":s 305 me :Back");
        Assert.Contains("ACTION is back", await Next(server), StringComparison.Ordinal);
        await t.Until(() => !t.Network.IsAway, "back from cake");

        // Being marked away by the computer isn't told.
        t.App.Preferences.IsAwayWhenLocked = true;
        t.App.ComputerLocked(true);
        await server.Expect("AWAY");
        await server.Send(":s 306 me :Away");
        await t.Until(() => t.Network.IsAway, "away while locked");
        t.App.ComputerLocked(false);
        Assert.Equal("AWAY", await server.Expect("AWAY"));
        await server.Send(":s 305 me :Back", ":ann!a@h PRIVMSG #a :marker");
        await t.Until(() => !t.Network.IsAway && t.Conversation("#a").Lines.Any(l => l.Text == "marker"), "back");
        Assert.Equal(6, t.Conversation("#a").Lines.Count(l => l.IsOwn));
        Assert.DoesNotContain(t.Conversation("#b").Lines, l => l.IsOwn);
        Assert.Empty(t.Failures);
    });

    /// <summary>The next thing that was said, or about being away, without what else goes to a server.</summary>
    private static async Task<string> Next(ScriptedServer server)
    {
        while (true)
        {
            var line = await server.Expect("");
            if (line.StartsWith("PRIVMSG", StringComparison.Ordinal) || line.StartsWith("NOTICE", StringComparison.Ordinal) || line.StartsWith("AWAY", StringComparison.Ordinal))
            {
                return line;
            }
        }
    }

    private static async Task GoAway(TestApp t, ScriptedServer server, string reason = "lunch")
    {
        await Commands.TypedAsync(t.App, t.Network.Server, "/away " + reason);
        await server.Expect("AWAY " + reason);
        await server.Send(":s 306 me :Away");
        await t.Until(() => t.Network.IsAway, "away");
    }

    [Fact]
    public void Only_what_the_user_says_marks_them_back() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server, new FakeTimeProvider(DateTimeOffset.UtcNow));
        var channel = t.Conversation("#a");
        await GoAway(t, server);
        Assert.True(await Commands.TypedAsync(t.App, channel, "off by default"));
        Assert.StartsWith("PRIVMSG", await Next(server), StringComparison.Ordinal);

        t.App.Preferences.ReturnsOnWriting = true;
        Assert.True(await Commands.DoAsync(t.App, channel, "from a script"));
        Assert.StartsWith("PRIVMSG", await Next(server), StringComparison.Ordinal);
        Assert.True(await t.App.TellAsync(channel, "now playing"));
        Assert.StartsWith("PRIVMSG", await Next(server), StringComparison.Ordinal);
        Assert.True(await Commands.TypedAsync(t.App, channel, "/notice bob hi"));
        Assert.StartsWith("NOTICE", await Next(server), StringComparison.Ordinal);
        Assert.True(await Commands.TypedAsync(t.App, channel, "/msg ChanServ help"));
        Assert.StartsWith("PRIVMSG", await Next(server), StringComparison.Ordinal);

        // Two messages before the server answers ask it only once.
        Assert.True(await Commands.TypedAsync(t.App, channel, "/me returns"));
        Assert.True(await Commands.TypedAsync(t.App, channel, "/msg bob hi"));
        Assert.Equal("AWAY", await Next(server));
        Assert.StartsWith("PRIVMSG #a", await Next(server), StringComparison.Ordinal);
        Assert.StartsWith("PRIVMSG bob", await Next(server), StringComparison.Ordinal);
        await server.Send(":s 305 me :Back");
        await t.Until(() => !t.Network.IsAway, "back");

        // Being away for Do not disturb lasts as long as that.
        t.App.Quiet.Set(DoNotDisturb.Always, isAway: true);
        await server.Expect("AWAY");
        await server.Send(":s 306 me :Away");
        await t.Until(() => t.Network.IsAway, "away for Do not disturb");
        Assert.True(await Commands.TypedAsync(t.App, channel, "still away"));
        Assert.StartsWith("PRIVMSG", await Next(server), StringComparison.Ordinal);
        Assert.Empty(t.Failures);
    });

    [Fact]
    public void Each_person_is_answered_once_while_away() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var t = await Connect(server, clock);
        t.App.Preferences.ReturnsOnWriting = true;
        await server.Send(":ann!a@h PRIVMSG me :not away");
        await GoAway(t, server);
        await server.Send(":ann!a@h PRIVMSG me :off by default", ":ann!a@h PRIVMSG #a :marker");
        await t.Until(() => t.Conversation("#a").Lines.Any(l => l.Text == "marker"), "marker");

        t.App.Preferences.AnswersWhenAway = true;
        var old = At(clock.GetUtcNow().AddHours(-1));
        await server.Send(
            ":ann!a@h NOTICE me :I'm away", ":ann!a@h PRIVMSG me :\u0001VERSION\u0001", ":ann!a@h PRIVMSG #a :me: hello", old + " :ann!a@h PRIVMSG me :old",
            ":NickServ!s@services PRIVMSG me :hello", ":irc.test PRIVMSG me :hello", ":*status!z@znc PRIVMSG me :hello", ":me!u@h PRIVMSG carl :from another device",
            ":carl!c@h PRIVMSG me :knows that somebody is there", ":bob!b@h PRIVMSG me :hi", ":bob!b@h PRIVMSG me :are you there?", ":bob!b@h NOTICE me :I'm away too",
            ":bob!b@h NICK rob", ":rob!b@h PRIVMSG me :hello?", ":ann!a@h PRIVMSG me :hi");
        List<string> sent = [];
        while (sent.Count(l => l.Contains("away", StringComparison.Ordinal)) < 2)
        {
            sent.Add(await Next(server));
        }

        Assert.Equal(["NOTICE bob :I'm away: lunch", "NOTICE ann :I'm away: lunch"], sent.Where(l => l.Contains("away", StringComparison.Ordinal)));
        Assert.True(t.Network.IsAway);
        await t.Until(() => t.Conversation("ann").Lines.Any(l => l is { IsOwn: true, Text: "I'm away: lunch" }), "the answer in the chat");

        // Everyone is told anew after coming back.
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/back"));
        Assert.Equal("AWAY", await Next(server));
        await server.Send(":s 305 me :Back");
        await t.Until(() => !t.Network.IsAway, "back");
        await GoAway(t, server, "sleep");
        await server.Send(":ann!a@h PRIVMSG me :hi");
        Assert.Equal("NOTICE ann :I'm away: sleep", await Next(server));
        Assert.Empty(t.Failures);
    });

    [Fact]
    public void Many_at_once_do_not_make_it_flood() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var t = await Connect(server, clock);
        t.App.Preferences.AnswersWhenAway = true;
        await GoAway(t, server);
        await server.Send([.. Enumerable.Range(1, 9).Select(n => $":p{n}!p{n}@h PRIVMSG me :hi")]);
        await t.Until(() => t.Network.Find("p9") is not null, "all nine");
        clock.Advance(TimeSpan.FromSeconds(11));
        await server.Send(":p1!p1@h PRIVMSG me :again", ":p9!p9@h PRIVMSG me :again");
        for (var n = 1; n <= 4; n++)
        {
            Assert.Equal($"NOTICE p{n} :I'm away: lunch", await Next(server));
        }

        Assert.Equal("NOTICE p9 :I'm away: lunch", await Next(server));

        // All of it can be set: one at a time here, and the same person again after a while.
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/set away_answer_most 1"));
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/set away_answer_seconds 30"));
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/set away_answer_again 20"));
        Assert.False(await Commands.TypedAsync(t.App, t.Network.Server, "/set away_answer_most 0"));
        clock.Advance(TimeSpan.FromMinutes(19));
        await server.Send(At(clock.GetUtcNow()) + " :p1!p1@h PRIVMSG me :too soon");
        await t.Until(() => t.Conversation("p1").Lines.Any(l => l.Text == "too soon"), "too soon");
        clock.Advance(TimeSpan.FromMinutes(2));
        await server.Send(At(clock.GetUtcNow()) + " :p1!p1@h PRIVMSG me :later", At(clock.GetUtcNow()) + " :p2!p2@h PRIVMSG me :one too many");
        Assert.Equal("NOTICE p1 :I'm away: lunch", await Next(server));
        await t.Until(() => t.Conversation("p2").Lines.Any(l => l.Text == "one too many"), "one too many");
        clock.Advance(TimeSpan.FromSeconds(31));
        await server.Send(At(clock.GetUtcNow()) + " :p3!p3@h PRIVMSG me :in turn");
        Assert.Equal("NOTICE p3 :I'm away: lunch", await Next(server));
        Assert.Empty(t.Failures);
    });

    [Fact]
    public void Goes_to_the_next_server_and_back_to_where_we_were() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server, new FakeTimeProvider(DateTimeOffset.UtcNow));
        var channel = t.Conversation("#a");
        t.App.Current = channel;
        Assert.False(await Commands.TypedAsync(t.App, channel, "/network next"));
        t.App.Networks[1].IsShown = true;
        Assert.True(await Commands.TypedAsync(t.App, channel, "/network next"));
        Assert.Equal("Other", t.App.Current?.Network.Title);
        Assert.True(await Commands.TypedAsync(t.App, t.App.Current!, "/network prev"));
        Assert.Same(channel, t.App.Current);
        Assert.Same(t.App.Networks[1].Server, t.App.NeighborNetwork(-1));
    });

    [Fact]
    public void Variables_are_listed_and_completed() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await Connect(server, new FakeTimeProvider(DateTimeOffset.UtcNow));
        t.App.AddVariable("song", "what plays", () => "x");
        var channel = t.Conversation("#a");
        Assert.All(Variables.All, v => Assert.NotNull(Variables.ValueOf(v.Name, t.Network, channel)));
        Assert.All(Variables.All.Where(v => !v.NeedsPlace), v => Assert.NotNull(Variables.ValueOf(v.Name, t.Network)));
        Assert.Equal(Variables.All.Count, Variables.All.DistinctBy(v => v.Name).Count());
        Assert.Equal("1 1 1 /", Variables.Fill("$ops $voices $channels $K", t.Network, channel));
        var offered = Completion.Start(channel, "/alias x say $so", 16)!;
        Assert.Equal("$song", Assert.Single(offered.Choices));
        Assert.Equal("what plays", offered.About(0));
        Assert.Null(Completion.Start(channel, "/alias x say $zzz", 17));
        Assert.True(await Commands.TypedAsync(t.App, channel, "/variables song"));
        Assert.StartsWith("! 1 variable. $song: what plays", t.Listener.Said[^1], StringComparison.Ordinal);
        Assert.Equal(("me has x", false), Variables.Compose("me has $song[, $encryption]", t.Network, channel));
        Assert.Equal(("has x", true), Variables.Compose("/me has $song", t.Network, channel));
    });
}
