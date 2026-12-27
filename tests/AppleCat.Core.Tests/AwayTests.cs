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

    private static async Task<TestApp> Connect(ScriptedServer server, FakeTimeProvider clock, Action<Settings>? change = null)
    {
        var config = server.Config();
        config.Friends.Add("ann");
        var settings = new Settings { Networks = [config, new NetworkConfig { ConnectAtStart = false, Name = "Other", Host = "irc.test", Nick = "me" }] };
        change?.Invoke(settings);
        var t = new TestApp(clock: clock, settings: settings) { Server = server };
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
        Assert.Contains("! 1 away in #a", t.Listener.Said);
        Assert.Equal("1", Variables.Fill("$gone", t.Network, t.Conversation("#a")));

        await server.Send(":ann!a@h AWAY");
        await t.Until(() => !ann.IsAway, "back");
        Assert.Contains(t.Listener.Said, s => s.EndsWith("ann is back, after 2 hours", StringComparison.Ordinal));

        // One that isn't a friend and has no chat open is only told of where the user wants it.
        await server.Send(At(DateTimeOffset.UtcNow) + " :bob!b@h AWAY :out", ":bob!b@h PRIVMSG #a :marker");
        await t.Until(() => t.Conversation("#a").Lines.Any(l => l.Text.Contains("marker", StringComparison.Ordinal)), "marker");
        Assert.DoesNotContain(t.Conversation("#a").Lines, l => l.Text.Contains("bob is away", StringComparison.Ordinal));
        t.App.Preferences.ShowsAway = true;
        await server.Send(":bob!b@h AWAY");
        await t.Until(() => t.Conversation("#a").Lines.Any(l => l.Text.StartsWith("bob is back", StringComparison.Ordinal)), "told in the channel");
        Assert.Empty(t.Failures);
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
        clock.Advance(TimeSpan.FromHours(3));
        Assert.Equal("3h 0m", Variables.Fill("$awaytime", t.Network));
        await server.Send(":s 305 me :You are back");
        await t.Until(() => !t.Network.IsAway, "back");
        Assert.Contains("! You are back, after 3 hours", t.Listener.Said);
        Assert.Null(t.Network.OwnAway);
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
        Assert.Contains("! You are away for 30 minutes", t.Listener.Said);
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
    public void Channels_are_told_of_being_away_only_when_wanted() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var t = await Connect(server, clock);
        await server.Send(":me!u@h JOIN #b");
        await t.Until(() => t.Network.Find("#b") is not null, "the other channel");
        t.App.Preferences.TellsChannelsAway = true;
        t.App.Preferences.ReturnsOnWriting = true;
        t.App.Preferences.AwayNotToldIn = ["#B"];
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
        Assert.Equal(2, t.Conversation("#a").Lines.Count(l => l.IsOwn));
        Assert.DoesNotContain(t.Conversation("#b").Lines, l => l.IsOwn);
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
