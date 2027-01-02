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
using AppleCat.Irc.Protocol;
using AppleCat.Irc.Session;
using Xunit;

namespace AppleCat.Core.Tests;

public sealed class OperatorTests
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);

    /// <summary>Connected to a server, in #a as an operator with ann, whose address is known.</summary>
    private static async Task<(ScriptedServer Server, TestApp App)> In(Action<NetworkConfig>? change = null, Action<Preferences>? prefer = null)
    {
        var server = new ScriptedServer();
        var config = server.Config("#a");
        change?.Invoke(config);
        var t = new TestApp(config) { Server = server };
        prefer?.Invoke(t.App.Preferences);
        await t.App.StartAsync();
        await server.Accept();
        await server.Send(":me!u@h JOIN #a", ":s 353 me = #a :@me", ":s 366 me #a :End", ":ann!a@home.example.org JOIN #a", ":ann!a@home.example.org PRIVMSG #a :hello");
        await t.Until(() => t.Network.Find("#a")?.Lines.Any(l => l.Text == "hello") == true, "in");
        t.App.Current = t.Network.Find("#a");
        return (server, t);
    }

    private static Task<bool> Type(TestApp t, string text) => Commands.TypedAsync(t.App, t.App.Current!, text);

    [Fact]
    public void Accept_asks_for_the_list_when_there_is_no_name() => OneThread.Run(async () =>
    {
        var (server, t) = await In();
        using (server)
        {
            await using (t)
            {
                var asked = Type(t, "/accept");
                Assert.Equal("ACCEPT *", await server.Expect("ACCEPT"));
                await server.Send(":s 281 me :ann bob", ":s 282 me :End");
                Assert.True(await asked);
                await t.Until(() => t.App.Conversations.SelectMany(c => c.Lines).Any(l =>
                    l.Text.Contains("ann", StringComparison.Ordinal) && l.Text.Contains("bob", StringComparison.Ordinal)), "the list");
            }
        }
    });

    [Theory]
    [InlineData("/monitor + ann bob", "MONITOR + ann,bob")]
    [InlineData("/monitor - ann,bob carol", "MONITOR - ann,bob,carol")]
    [InlineData("/invite ann bob #cats", "INVITE ann #cats", "INVITE bob #cats")]
    [InlineData("/invite ann,bob", "INVITE ann #a", "INVITE bob #a")]
    public void All_the_names_reach_the_server(string text, params string[] expected) => OneThread.Run(async () =>
    {
        var (server, t) = await In();
        using (server)
        {
            await using (t)
            {
                var start = server.Received.Count;
                Assert.True(await Type(t, text));
                Assert.Equal(expected, (await server.Rest(t, start)).Where(l => l.StartsWith("MONITOR ", StringComparison.Ordinal) || l.StartsWith("INVITE ", StringComparison.Ordinal)));
            }
        }
    });

    [Fact]
    public void A_window_can_show_and_change_modes_and_bans() => OneThread.Run(async () =>
    {
        var (server, t) = await In();
        using (server)
        {
            await using (t)
            {
                var a = t.App.Current!;
                Assert.True(a.IsOperator);
                await t.Network.AskModesAsync(a);
                await server.Expect("MODE #a");
                await server.Send(":s 324 me #a +ntk old");
                await t.Until(() => a.HasMode('n'), "modes");
                Assert.Equal((true, false, "old"), (a.HasMode('t'), a.HasMode('i'), a.ModeValue('k')));
                Assert.DoesNotContain(a.Lines, l => l.Text.StartsWith("Modes", StringComparison.Ordinal));

                await t.Network.SetModesAsync(a, new Dictionary<char, bool> { ['n'] = true, ['t'] = false, ['i'] = true }, "new", "50");
                await server.Expect("MODE #a -k old");
                await server.Expect("MODE #a +ilk-t 50 new");
                await server.Expect("MODE #a");

                await t.Network.ChangeListAsync(a, 'b', "bad!*@*", isAdded: true);
                await server.Expect("MODE #a +b bad!*@*");
                await server.Expect("MODE #a +b");
                var changes = 0;
                a.RulesChanged += () => changes++;
                await server.Send(":s 367 me #a bad!*@* me 1", ":s 368 me #a :End");
                await t.Until(() => changes > 0, "bans");
                Assert.Equal(["bad!*@*"], a.ListOf('b'));
                Assert.DoesNotContain(a.Lines, l => l.Text.Contains("bad!", StringComparison.Ordinal));

                // Typed, they are lines as before.
                await Type(t, "/bans");
                await server.Expect("MODE #a +b");
                await server.Send(":s 367 me #a bad!*@* me 1", ":s 368 me #a :End");
                await t.Until(() => a.Lines.Any(l => l.Text.Contains("bad!", StringComparison.Ordinal)), "lines");
            }
        }
    });

    [Fact]
    public void Short_commands_send_what_they_stand_for() => OneThread.Run(async () =>
    {
        var (server, t) = await In(prefer: p => p.ShowsHosts = true);
        using (server)
        {
            await using (t)
            {
                Assert.Contains(t.App.Current!.Lines, l => l.Text == "ann (a@home.example.org) joined");
                await Type(t, "/wii ann");
                await server.Expect("WHOIS ann ann");
                await Type(t, "/wi ann");
                await server.Expect("WHOIS ann");
                await Type(t, "/onotice psst");
                await server.Expect("NOTICE @#a");
                await Type(t, "/describe ann waves");
                await server.Expect("PRIVMSG ann :\u0001ACTION waves\u0001");
                await Type(t, "/aaway lunch");
                await server.Expect("AWAY lunch");
                await Type(t, "/anick you");
                await server.Expect("NICK you");

                var asked = new List<(WindowRequest, string)>();
                t.App.WindowAsked += (request, _, text) => asked.Add((request, text));
                await server.Send(":ann!a@home.example.org PRIVMSG #a :see https://a.example/1 and https://a.example/2");
                await t.Until(() => t.App.Current!.Lines.Any(l => l.Text.StartsWith("see", StringComparison.Ordinal)), "links");
                await Type(t, "/url");
                await Type(t, "/url copy 2");
                await Type(t, "/list cats");
                Assert.Equal([(WindowRequest.Browse, "https://a.example/2"), (WindowRequest.Copy, "https://a.example/1"), (WindowRequest.ChannelList, "cats")], asked);
                await Type(t, "/url 3");
                Assert.Equal("There are only 2 links here", t.App.Announcer.Last);
            }
        }
    });

    [Fact]
    public void Unban_leaves_and_names_bans_it_cannot_judge() => OneThread.Run(async () =>
    {
        var (server, t) = await In();
        using (server)
        {
            await using (t)
            {
                await server.Send(":s 367 me #a ann!*@* me 1", ":s 367 me #a $~j:#members me 1", ":s 367 me #a $~z me 1", ":s 367 me #a U:* me 1", ":s 368 me #a :End");
                await t.Until(() => t.Conversation("#a").Listings.ContainsKey('b'), "listed");
                var unban = Type(t, "/unban ann");
                await server.Expect("MODE #a +b");
                await server.Send(":s 367 me #a ann!*@* me 1", ":s 367 me #a $~j:#members me 1", ":s 367 me #a $~z me 1", ":s 367 me #a U:* me 1", ":s 368 me #a :End");
                Assert.True(await unban);
                var sent = await server.Rest(t);
                Assert.Equal("MODE #a -b ann!*@*", Assert.Single(sent, l => l.StartsWith("MODE #a -", StringComparison.Ordinal)));
                Assert.Contains("3 bans can't be judged and stay: $~j:#members, $~z, U:*", t.Listener.Said[^1], StringComparison.Ordinal);
            }
        }
    });

    [Theory]
    [InlineData("-time 30m -nick ann bob")]
    [InlineData("ann -nick -time 30m bob")]
    [InlineData("ann bob -nick -time 30m")]
    [InlineData("-nick ann,bob -time 30m")]
    public void Ban_options_apply_to_each_nick_in_any_position(string options) => OneThread.Run(async () =>
    {
        var (server, t) = await In(prefer: p => p.BanType = BanKind.Nick);
        using (server)
        {
            await using (t)
            {
                Assert.True(await Type(t, "/ban " + options));
                Assert.Equal("MODE #a +bb ann!*@* bob!*@*", Assert.Single(await server.Rest(t), l => l.StartsWith("MODE #a +b", StringComparison.Ordinal)));
                Assert.Equal(2, t.Network.Config.TimedModes.Count);
            }
        }
    });

    [Theory]
    [InlineData("/ban -nick ann -tiem 30m")]
    [InlineData("/ban ann -99")]
    [InlineData("/op ann -yess")]
    [InlineData("/kick ann -yess")]
    [InlineData("/kickban -nick ann -tiem 30m")]
    public void An_unknown_option_changes_nothing(string text) => OneThread.Run(async () =>
    {
        var (server, t) = await In();
        using (server)
        {
            await using (t)
            {
                var start = server.Received.Count;
                Assert.False(await Type(t, text));
                Assert.Contains("no option", t.Listener.Said[^1], StringComparison.Ordinal);
                Assert.DoesNotContain(await server.Rest(t, start), line => line.StartsWith("MODE #a +", StringComparison.Ordinal) || line.StartsWith("KICK ", StringComparison.Ordinal));
                Assert.Empty(t.Network.Config.TimedModes);
            }
        }
    });

    [Theory]
    [InlineData("/kick ann -yes no -more", "KICK #a ann :no -more")]
    [InlineData("/kick ann -- -yes", "KICK #a ann -yes")]
    [InlineData("/op ann -yes bob", "MODE #a +oo ann bob")]
    [InlineData("/kickban -nick ann -time 30m -- -last chance", "KICK #a ann :-last chance")]
    [InlineData("/kickban -nick ann enough -time 30m", "KICK #a ann :enough -time 30m")]
    public void Only_options_before_a_reason_count(string text, string line) => OneThread.Run(async () =>
    {
        var (server, t) = await In();
        using (server)
        {
            await using (t)
            {
                Assert.True(await Type(t, text));
                Assert.Contains(line, await server.Rest(t));
            }
        }
    });

    [Fact]
    public void Query_opens_each_nick_and_writes_to_each_one() => OneThread.Run(async () =>
    {
        var (server, t) = await In();
        using (server)
        {
            await using (t)
            {
                Assert.True(await Type(t, "/query ann,bob hello"));
                var sent = await server.Rest(t);
                Assert.Contains("PRIVMSG ann hello", sent);
                Assert.Contains("PRIVMSG bob hello", sent);
                Assert.Null(t.Network.Find("ann,bob"));
                Assert.Same(t.Conversation("bob"), t.App.Current);
            }
        }
    });

    [Theory]
    [InlineData("/ignore -tiem ann")]
    [InlineData("/ignore -patterned stuff")]
    [InlineData("/speechignore ann -tiem 20")]
    [InlineData("/speechignore ann WRONG")]
    public void An_unknown_ignore_option_or_level_does_not_hide_anything(string line) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.App.Current = t.Network.Server;
        Assert.False(await Type(t, line));
        Assert.Empty(t.Network.Config.Ignored);
        Assert.Contains("There is no", t.Listener.Said[^1], StringComparison.Ordinal);
    });

    [Fact]
    public void A_speech_ignore_can_have_a_time_and_pattern() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.App.Current = t.Network.Server;
        Assert.True(await Type(t, "/speechignore ann -time 30m -pattern with -words"));
        var said = Assert.Single(t.Listener.Take());
        Assert.Contains("Not speaking ann", said, StringComparison.Ordinal);
        Assert.Contains("NO_SPEECH", said, StringComparison.Ordinal);
        Assert.Contains("with -words", said, StringComparison.Ordinal);
        Assert.Contains("until", said, StringComparison.Ordinal);
        Assert.Contains("Net", said, StringComparison.Ordinal);
        Assert.False(t.Network.IsIgnored(new IrcSource("ann")));
    });

    [Fact]
    public void Bans_go_by_what_was_asked_and_can_be_lifted_after_someone_left() => OneThread.Run(async () =>
    {
        var (server, t) = await In();
        using (server)
        {
            await using (t)
            {
                Assert.True(await Type(t, "/ban ann"));
                await server.Expect("MODE #a +b *!*@home.example.org");
                Assert.True(await Type(t, "/ban -nick ann"));
                await server.Expect("MODE #a +b ann!*@*");
                Assert.True(await Type(t, "/ban -domain ann bob!*@*"));
                await server.Expect("MODE #a +bb *!*@*.example.org bob!*@*");
                await server.Send(":ann!a@home.example.org PART #a");
                await t.Until(() => t.Network.Find("#a")!.FindPerson("ann") is null, "gone");
                Assert.True(await Type(t, "/unban ann"));
                await server.Expect("MODE #a -b *!*@home.example.org");

                await server.Send(":s 367 me #a one!*@* me 1", ":s 367 me #a *!*@home.example.org me 1", ":s 368 me #a :End");
                await t.Until(() => t.Network.Find("#a")!.Listings.ContainsKey('b'), "listed");
                Assert.True(await Type(t, "/unban 1"));
                await server.Expect("MODE #a -b one!*@*");
                Assert.False(await Type(t, "/unban 9"));
                Assert.False(await Type(t, "/ban -time never ann"));
            }
        }
    });

    [Fact]
    public void Bans_for_a_time_end_by_themselves() => OneThread.Run(async () =>
    {
        var (server, t) = await In();
        using (server)
        {
            await using (t)
            {
                Assert.True(await Type(t, "/knockout 30 ann too loud"));
                await server.Expect("MODE #a +b *!*@home.example.org");
                await server.Expect("KICK #a ann :too loud");
                var timed = Assert.Single(t.Network.Config.TimedModes);
                Assert.Equal(("#a", 'b', "*!*@home.example.org"), (timed.Channel, timed.Mode, timed.Mask));
                Assert.InRange((timed.At - t.App.Clock.GetUtcNow()).TotalMinutes, 29, 30);
                timed.At = t.App.Clock.GetUtcNow();
                t.App.Tick();
                await server.Expect("MODE #a +b");
                await server.Send(":s 367 me #a *!*@home.example.org me!u@h", ":s 368 me #a :End");
                await server.Expect("MODE #a -b *!*@home.example.org");
                await server.Send(":me!u@h MODE #a -b *!*@home.example.org");
                await t.Until(() => t.Network.Config.TimedModes.Count == 0, "done");
            }
        }
    });

    [Fact]
    public void Someone_who_is_not_here_is_looked_up_for_a_ban() => OneThread.Run(async () =>
    {
        var (server, t) = await In();
        using (server)
        {
            await using (t)
            {
                var ban = Type(t, "/ban dan");
                await server.Expect("WHOIS dan");
                await server.Send(":s 311 me dan d away.test * :Dan", ":s 318 me dan :End");
                Assert.True(await ban);
                await server.Expect("MODE #a +b *!*@away.test");
                Assert.DoesNotContain(t.Network.Server.Lines, l => l.Text.Contains("away.test", StringComparison.Ordinal));

                ban = Type(t, "/ban nobody");
                await server.Expect("WHOIS nobody");
                await server.Send(":s 401 me nobody :No such nick", ":s 318 me nobody :End");
                Assert.False(await ban);
            }
        }
    });

    [Fact]
    public void Comes_back_once_after_a_kick_and_does_its_own_commands_on_connect() => OneThread.Run(async () =>
    {
        var (server, t) = await In(c => (c.CommandsOnConnect, c.UserModes) = (["/msg bob early", "/wait 0.1", "/join #later"], "+ix"), p => p.RejoinsAfterKick = true);
        using (server)
        {
            await using (t)
            {
                await server.Expect("PRIVMSG bob early");
                await server.Expect("MODE me +ix");
                await server.Expect("JOIN #later");
                await server.Send(":me MODE me :+ix");
                await t.Until(() => t.Network.OwnModeText == "Your modes: +ix", "modes");

                await server.Send(":ann!a@h KICK #a me :bye");
                await t.Until(() => t.Network.Find("#a")!.IsIn == false, "kicked");
                await Task.Delay(3200, TestContext.Current.CancellationToken);
                t.App.Tick();
                await server.Expect("JOIN #a");
            }
        }
    });

    [Fact]
    public void People_can_be_ignored_for_a_time_everywhere_and_only_in_speech() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.App.Current = t.Network.Server;
        Assert.True(await Type(t, "/ignore -time 30 ann PUBLIC"));
        Assert.Contains("Ignoring ann, PUBLIC, until", Assert.Single(t.Listener.Take()), StringComparison.Ordinal);
        Assert.True(await Type(t, "/ignore -all bob"));
        Assert.True(await Type(t, "/speechignore cy"));
        Assert.True(await Type(t, "/ignore -except *!*@friend.test"));
        Assert.True(await Type(t, "/ignore *!*@*.test"));
        Assert.True(t.Network.IsIgnored(new IrcSource("ann"), Levels.Public));
        Assert.True(t.Network.IsIgnored(new IrcSource("bob")));
        Assert.False(t.Network.IsIgnored(new IrcSource("cy")));
        Assert.True(t.Network.IsIgnored(new IrcSource("dan", "d", "bad.test")));
        Assert.False(t.Network.IsIgnored(new IrcSource("eve", "e", "friend.test")));
        Assert.Equal(["bob"], t.App.Preferences.Ignored);

        t.Network.Config.Ignored = [.. t.Network.Config.Ignored.Select(i => i.StartsWith("ann", StringComparison.Ordinal) ? "ann -until 2020-01-01T00:00:00Z" : i)];
        t.App.Tick();
        Assert.False(t.Network.IsIgnored(new IrcSource("ann"), Levels.Public));
        Assert.DoesNotContain(t.Network.Config.Ignored, i => i.StartsWith("ann", StringComparison.Ordinal));
        t.Listener.Take();
        Assert.False(await Type(t, "/ignore -time soon ann"));
        Assert.True(await Type(t, "/speechignore"));
        Assert.Equal("! Not spoken: cy, NO_SPEECH", t.Listener.Take()[^1]);
    });

    [Theory]
    [InlineData("a", LogSplit.Conversation, LogPeriod.Never, LogFolders.Network, "Net/#cats.log")]
    [InlineData("b", LogSplit.Conversation, LogPeriod.Day, LogFolders.Conversation, "Net/#cats/2026-12-26.log")]
    [InlineData("c", LogSplit.Conversation, LogPeriod.Week, LogFolders.None, "Net #cats 2026-W52.log")]
    [InlineData("d", LogSplit.Network, LogPeriod.Month, LogFolders.Network, "Net/2026-12.log")]
    [InlineData("e", LogSplit.None, LogPeriod.Year, LogFolders.None, "AppleCat 2026.log")]
    public void Logs_can_be_split_up_in_many_ways(string folder, LogSplit split, LogPeriod period, LogFolders folders, string path)
    {
        var name = LogStyle.NameFor(split, period, folders);
        Assert.Equal(Path.Combine([folder, .. path.Split('/')]), new LogStyle(folder, name).PathOf("Net", "#cats", Noon));
        Assert.Equal(name, LogStyle.WayOf(name) is { } way ? LogStyle.NameFor(way.Split, way.Period, way.Folders) : null);
    }

    [Fact]
    public void Logs_that_are_shared_say_where_a_line_is_from_and_start_a_new_file_when_full() => OneThread.Run(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("applecat-logs").FullName;
        try
        {
            var style = new LogStyle(folder, "all.log") { Time = "", MostBytes = 30 };
            foreach (var text in new[] { "one", "two", "three" })
            {
                await using var log = new TextLog();
                log.Add(style, "Net", "#cats", new StoredLine(Noon, LineKind.Message, "ann", text));
            }

            Assert.Equal(["Net/#cats <ann> one", "Net/#cats <ann> two"], await File.ReadAllLinesAsync(Path.Combine(folder, "all.log"), TestContext.Current.CancellationToken));
            Assert.Equal(["Net/#cats <ann> three"], await File.ReadAllLinesAsync(Path.Combine(folder, "all (2).log"), TestContext.Current.CancellationToken));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    });

    [Theory]
    [InlineData("mentions.log HILIGHT", "mentions.log", Levels.Hilight, 0)]
    [InlineData("-network Net -targets #a,#b \"my files/{year}.txt\" PUBLIC ACTIONS", "my files/{year}.txt", Levels.Public | Levels.Actions, 2)]
    [InlineData("-cats x.log", null, Levels.None, 0)]
    [InlineData("my file.log", null, Levels.None, 0)]
    public void More_logs_can_be_kept(string text, string? name, Levels levels, int targets)
    {
        var log = ExtraLog.Read(text, out var problem);
        Assert.Equal(name, log?.Name);
        Assert.Equal(name is null, problem is not null);
        Assert.Equal((levels, targets), (log?.Levels ?? Levels.None, log?.Targets.Count ?? 0));
    }
}
