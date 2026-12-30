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
using Microsoft.Extensions.Time.Testing;

namespace AppleCat.Core.Tests;

public sealed class GapTests
{
    private static readonly DateTimeOffset Noon = new(2026, 5, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _clock = new(Noon);

    private TestApp InChannel(out Conversation a, params string[] nicks)
    {
        var t = new TestApp(clock: _clock);
        a = t.Network.Open("#a", ConversationKind.Channel);
        a.IsIn = true;
        a.SetPeople([.. nicks.Select(n => new ChannelMember(new(n), ""))]);
        return t;
    }

    private static string[] Texts(Conversation where) => [.. where.Lines.Where(l => l.Kind == LineKind.Traffic).Select(l => l.PlainText)];

    private void Pass(TestApp t, double seconds)
    {
        _clock.Advance(TimeSpan.FromSeconds(seconds));
        t.App.Tick();
    }

    [Fact]
    public void A_netsplit_is_one_line_and_so_is_its_end() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a, [.. Enumerable.Range(1, 12).Select(i => $"n{i}"), "ann"]);
        for (var i = 1; i <= 12; i++)
        {
            t.Network.Handle(new QuitEvent(new($"n{i}"), "a.net b.net", ["#a"], true));
        }

        Assert.Empty(Texts(a));
        Assert.Single(a.People);
        Pass(t, 1);
        Assert.Empty(Texts(a));
        Pass(t, 2);
        Assert.Equal(["Netsplit between a.net and b.net: n1, n2, n3, n4, n5, n6, n7, n8, n9, n10 and 2 others quit"], Texts(a));

        // Someone who wasn't in it joins as always.
        t.Network.Handle(new JoinedEvent("#a", new("n1"), false));
        t.Network.Handle(new JoinedEvent("#a", new("n2"), false));
        t.Network.Handle(new JoinedEvent("#a", new("bob"), false));
        Pass(t, 3);
        Assert.Equal(["bob joined", "Netsplit between a.net and b.net over: n1 and n2 joined again"], Texts(a)[1..]);
        t.Network.Handle(new QuitEvent(new("n1"), "bye", ["#a"], false));
        t.Network.Handle(new JoinedEvent("#a", new("n1"), false));
        Assert.Equal(["n1 quit: bye", "n1 joined"], Texts(a)[^2..]);
    });

    [Fact]
    public void Netsplits_can_be_told_one_by_one() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a, "ann", "bob");
        t.App.Preferences.FoldsNetsplits = false;
        t.Network.Handle(new QuitEvent(new("ann"), "a.net b.net", ["#a"], true));
        t.Network.Handle(new QuitEvent(new("bob"), "a.net b.net", ["#a"], true));
        Assert.Equal(["ann quit (netsplit)", "bob quit (netsplit)"], Texts(a));
    });

    [Fact]
    public void A_mute_can_end_by_itself() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a);
        Assert.True(await Commands.TypedAsync(t.App, a, "/alerts off 30"));
        Assert.True(a.IsMuted);
        Pass(t, 29 * 60);
        Assert.True(a.IsMuted);
        Pass(t, 60);
        Assert.False(a.IsMuted);
        Assert.Contains("#a no longer muted", t.Listener.Said);

        a.IsMuted = true;
        Pass(t, 1_000_000);
        Assert.Equal(DoNotDisturb.Always, a.MutedUntil);
        await Commands.TypedAsync(t.App, a, "/alerts on");
        Assert.False(a.IsMuted);
    });

    [Fact]
    public void A_list_says_who_added_each() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a);
        t.Network.Handle(new ChannelListEvent("#a", 'b', [new("*!*@x", "ann!u@h", Noon), new("*!*@y", null, null)]));
        Assert.Equal(["*!*@x", "*!*@y"], a.ListOf('b'));
        Assert.Equal("ann!u@h", a.EntriesOf('b')[0].SetBy);
    });

    [Fact]
    public void Channels_stay_open_and_are_only_joined_if_wanted() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config("#a", "#b")) { Server = server };
        t.App.Preferences.KeepsLeftChannels = true;
        t.Network.Find("#b")!.JoinsOnConnect = false;
        Assert.Equal(["#a"], t.Network.BuildSettings(null).Channels.Select(c => c.Name));
        _ = t.Network.ConnectAsync();
        await server.Accept();
        Assert.Equal("JOIN #a", await server.Expect("JOIN"));
        await server.Send(":me!u@h JOIN #a", ":s 366 me #a :End");
        var a = t.Network.Find("#a")!;
        await t.Until(() => a.IsIn, "it");
        await Commands.TypedAsync(t.App, a, "/part");
        await server.Expect("PART #a");
        await server.Send(":me!u@h PART #a");
        await t.Until(() => !a.IsIn, "it");
        Assert.Same(a, t.Network.Find("#a"));
        Assert.False(a.JoinsOnConnect);
        Assert.Empty(t.Network.BuildSettings(null).Channels);

        // Once more closes it.
        await Commands.TypedAsync(t.App, a, "/part");
        Assert.Null(t.Network.Find("#a"));
        Assert.Equal(["#b"], t.Network.Config.Channels.Select(c => c.Name));
        await Commands.TypedAsync(t.App, t.Network.Find("#b")!, "/chanset join_on_connect on");
        Assert.Equal(["#b"], t.Network.BuildSettings(null).Channels.Select(c => c.Name));
    });

    [Theory]
    [InlineData("REGISTER", "invalid_username")]
    [InlineData("VERIFY", "OTHER_REASON")]
    public void Only_an_error_for_the_account_command_answers_the_window(string command, string code) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        await t.App.StartAsync();
        await server.Accept("draft/account-registration");
        await t.Until(() => t.Network.MakesAccounts, "offered");
        var answer = command == "REGISTER" ? t.Network.MakeAccountAsync("me", "me@example.org", "example") : t.Network.VerifyAccountAsync("me", "123");
        await server.Expect(command);
        await server.Send(":s FAIL AWAY TEMPORARILY_UNAVAILABLE me :Busy", $":s FAIL {command} {code} me :Try again");
        Assert.Equal(new AccountAnswer(false, false, "Try again"), await answer.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
    });

    [Fact]
    public void Making_an_account_answers_the_window() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        _ = t.Network.ConnectAsync();
        await server.Accept("draft/account-registration");
        await t.Until(() => t.Network.MakesAccounts, "it");
        var made = t.Network.MakeAccountAsync("", "me@example.org", "pass word");
        Assert.Equal("REGISTER * me@example.org :pass word", await server.Expect("REGISTER"));
        await server.Send(":s FAIL REGISTER WEAK_PASSWORD me :Too short");
        Assert.Equal(new AccountAnswer(false, false, "Too short"), await made);
        made = t.Network.MakeAccountAsync("me", "me@example.org", "longer");
        await server.Expect("REGISTER");
        await server.Send(":s REGISTER VERIFICATION_REQUIRED me :Look at your mail");
        Assert.Equal(new AccountAnswer(false, true, "Look at your mail"), await made);
        made = t.Network.VerifyAccountAsync("me", "123");
        Assert.Equal("VERIFY me 123", await server.Expect("VERIFY"));
        await server.Send(":s VERIFY SUCCESS me :Done");
        Assert.True((await made).IsDone);
    });

    [Fact]
    public void An_account_made_with_NickServ_is_used_from_then_on() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        _ = t.Network.ConnectAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "the network");
        Assert.False(t.Network.MakesAccounts);
        Assert.True(await t.Network.AskNickServForAccountAsync("me@example.org", "secret"));
        Assert.Equal("PRIVMSG NickServ :REGISTER secret me@example.org", await server.Expect("PRIVMSG"));
        Assert.Equal(LoginKind.None, t.Network.Config.Login);
        await server.Send(":s 900 me me!u@h Me :You are now logged in as Me");
        await t.Until(() => t.Network.Config.Login == LoginKind.NickServ, "the login");
        Assert.Equal(("Me", "secret"), (t.Network.Config.Account, t.App.Secrets.Find(Secrets.Account(t.Network.Config.Id))));
    });

    [Fact]
    public void One_of_several_ignored_can_be_taken_away() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out _);
        await Commands.TypedAsync(t.App, t.Network.Server, "/ignore ann JOINS");
        await Commands.TypedAsync(t.App, t.Network.Server, "/ignore ann PUBLIC -pattern cats");
        await Commands.TypedAsync(t.App, t.Network.Server, "/ignore -all bob");
        var all = t.Network.IgnoredEntries;
        Assert.Equal([("ann", false), ("ann", false), ("bob", true)], all.Select(i => (i.Mask, i.IsEverywhere)));
        t.Network.StopIgnoring(all[0]);
        t.Network.StopIgnoring(all[2]);
        Assert.Equal([all[1]], t.Network.IgnoredEntries);
    });

    [Fact]
    public void Leaving_can_keep_one_channel_open() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        _ = t.Network.ConnectAsync();
        await server.Accept();
        await server.Send(":me!u@h JOIN #a", ":me!u@h JOIN #b");
        await t.Until(() => t.Network.Find("#b") is { IsIn: true }, "the channels");
        await t.Network.LeaveAsync(t.Network.Find("#a")!, staysOpen: true);
        await t.Network.LeaveAsync(t.Network.Find("#b")!);
        await server.Expect("PART");
        await server.Send(":me!u@h PART #a", ":me!u@h PART #b");
        await t.Until(() => t.Network.Find("#a") is { IsIn: false } && t.Network.Find("#b") is null, "leaving");
        Assert.True(t.Network.Config.Channels.Single(c => c.Name == "#a").IsLeft);
    });

    [Fact]
    public void One_conversation_can_be_deleted_from_the_history() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a);
        foreach (var channel in new[] { "#a", "#b" })
        {
            t.Network.Open(channel, ConversationKind.Channel);
            t.Network.Handle(ModelTests.Said("ann", "hello", channel, id: channel));
        }

        Assert.Equal(["#a", "#b"], (await t.App.History.ListAsync()).Select(s => t.App.NameOf(s)).Order());
        await Commands.TypedAsync(t.App, a, "/deletehistory");
        Assert.Contains(t.Listener.Said, s => s.Contains("1 line", StringComparison.Ordinal));
        Assert.Equal(2, (await t.App.History.ListAsync()).Length);
        await Commands.TypedAsync(t.App, a, "/deletehistory -yes");
        Assert.Equal("#b", Assert.Single(await t.App.History.ListAsync()).Name);
        Assert.DoesNotContain(a.Lines, l => l.PlainText == "hello");
    });

    [Theory]
    [InlineData("Fault with Jean Example in it", "Jean")]
    [InlineData("Fault with ~jexam in it", "jexam")]
    [InlineData("Fault with jean|gone in it", "jean")]
    [InlineData("Fault with friendly in it", "friendly")]
    [InlineData("Fault with [Someone] in it", "someone")]
    [InlineData("Fault with proxy.home.test in it", "proxy.home")]
    [InlineData("Fault with other.server.test in it", "other.server")]
    [InlineData("Fault in the line 'PRIVMSG NickServ :identify hunter2'", "hunter2")]
    [InlineData("Fault in PASS me:hunter2", "hunter2")]
    [InlineData("Fault in :me!u@h NICKSERV IDENTIFY hunter2", "hunter2")]
    [InlineData("Fault in JOIN #cats hunter2", "hunter2")]
    [InlineData("Fault in PRIVMSG Helper :login me hunter2", "hunter2")]
    public void The_debug_report_has_no_names_or_passwords_from_errors(string error, string secret) => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var cats);
        var c = t.Network.Config;
        (c.RealName, c.UserName, c.AwayNick, c.ProxyHost, c.NickServName) = ("Jean Example", "jexam", "jean|gone", "proxy.home.test", "Helper");
        c.Friends.Add("friendly");
        c.OtherServers.Add("other.server.test");
        cats.SetPerson(new ChannelMember(new UserInfo("[Someone]", "u", "h", null), ""));
        cats.SetPerson(new ChannelMember(new UserInfo("System", "u", "h", null), ""));
        var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        var before = ErrorLog.Path;
        try
        {
            ErrorLog.Path = path;
            ErrorLog.Write(error + "\n   at System.Text.Json.Read()\nLogin failed for a reason");
            var report = DebugReport.Of(t.App);
            Assert.Contains("Fault", report, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, report, StringComparison.OrdinalIgnoreCase);

            // What helps to find the fault is still there.
            Assert.Contains("   at System.Text.Json.Read()", report, StringComparison.Ordinal);
            Assert.Contains("Login failed for a reason", report, StringComparison.Ordinal);
        }
        finally
        {
            ErrorLog.Path = before;
            File.Delete(path);
        }
    });

    [Fact]
    public void The_debug_report_tells_nothing_of_the_user() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out _);
        t.Network.Open("#secretplace", ConversationKind.Channel);
        t.App.Preferences.QuitMessage = "my own words";
        t.App.Preferences.KeepsLeftChannels = true;
        var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        var before = ErrorLog.Path;
        try
        {
            ErrorLog.Path = path;
            ErrorLog.Write($"Fault in #secretplace at 10.1.2.3 for me@example.org in {Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)}");
            var report = DebugReport.Of(t.App, "NVDA is running");
            Assert.Contains("NVDA is running", report, StringComparison.Ordinal);
            Assert.Contains("keep_left_channels: on", report, StringComparison.Ordinal);
            Assert.Contains("quit_message: changed", report, StringComparison.Ordinal);
            Assert.Contains("Fault in", report, StringComparison.Ordinal);
            foreach (var secret in new[] { "secretplace", "my own words", "10.1.2.3", "example.org", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) })
            {
                Assert.DoesNotContain(secret, report, StringComparison.OrdinalIgnoreCase);
            }
        }
        finally
        {
            ErrorLog.Path = before;
            File.Delete(path);
        }
    });

    [Theory]
    [InlineData("smile", "grinning face with smiling eyes")]
    [InlineData("heart", "red heart")]
    [InlineData("joy", "face with tears of joy")]
    [InlineData("tada", "party popper")]
    public void Emoji_names_mean_what_they_do_elsewhere(string name, string emoji) => Assert.Equal(emoji, Emoji.Find(name)[0].Name);

    [Fact]
    public void A_sentence_ends_once() => Assert.Equal(
        "There is no server by that name, or no internet: No such host. Trying again in 5 seconds",
        Wording.Disconnected(new DisconnectedEvent(DisconnectReason.Unreachable, "No such host.", TimeSpan.FromSeconds(5), null)));
}
