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
using Xunit;

namespace AppleCat.Core.Tests;

/// <summary>Settings for what happens in channels and private chats every day.</summary>
public sealed class DailyTests
{
    private static async Task<(ScriptedServer Server, TestApp App)> In(Action<Preferences>? prefer = null, TimeProvider? clock = null, Action<NetworkConfig>? change = null)
    {
        var server = new ScriptedServer();
        var config = server.Config("#a");
        change?.Invoke(config);
        var t = new TestApp(config, clock: clock) { Server = server };
        prefer?.Invoke(t.App.Preferences);
        await t.App.StartAsync();
        await server.Accept();
        await server.Send(":me!u@h JOIN #a", ":s 353 me = #a :@me", ":s 366 me #a :End", ":ann!a@home.example.org JOIN #a", ":ann!a@home.example.org PRIVMSG #a :hello");
        await t.Until(() => t.Network.Find("#a")?.Lines.Any(l => l.Text == "hello") == true, "in");
        t.App.Current = t.Network.Find("#a");
        return (server, t);
    }

    private static Task<bool> Type(TestApp t, string text) => Commands.TypedAsync(t.App, t.App.Current!, text);

    private static void Run(Func<ScriptedServer, TestApp, Task> test, Action<Preferences>? prefer = null, TimeProvider? clock = null, Action<NetworkConfig>? change = null) => OneThread.Run(async () =>
    {
        var (server, t) = await In(prefer, clock, change);
        using (server)
        {
            await using (t)
            {
                await test(server, t);
            }
        }
    });

    private static MessageEvent From(string nick, string text, string? where = null, string host = "h.test", MessageKind kind = MessageKind.Message) => new()
    {
        Sender = new IrcSource(nick, "u", host),
        Conversation = where ?? nick,
        Text = text,
        Kind = kind,
        Time = DateTimeOffset.UtcNow,
    };

    [Fact]
    public void A_wildcard_stands_for_some_people_but_not_too_many() => Run(async (server, t) =>
    {
        await server.Send([.. Enumerable.Range(1, 3).Select(i => $":bot{i}!b@x JOIN #a"), ":bob!b@x PRIVMSG #a :there"]);
        await t.Until(() => t.App.Current!.Lines.Any(l => l.Text == "there"), "there");
        Assert.True(await Type(t, "/kick bot* no bots"));
        await server.Expect("KICK #a bot1 :no bots");
        await server.Expect("KICK #a bot3 :no bots");

        t.App.Preferences.MostByWildcard = 2;
        Assert.False(await Type(t, "/kick bot* no bots"));
        Assert.Contains("bot* stands for 3 people. /kick -yes bot* no bots does it anyway", t.Listener.Said[^1], StringComparison.Ordinal);
        Assert.False(await Type(t, "/op zz*"));
        Assert.True(await Type(t, "/voice -yes bot*"));
        await server.Expect("MODE #a +vvv bot1 bot2 bot3");

        // Everyone, but never the user.
        Assert.True(await Type(t, "/deop -yes *"));
        Assert.DoesNotContain(" me", await server.Expect("MODE #a -ooo"), StringComparison.Ordinal);
    });

    [Fact]
    public void Kicking_can_come_before_the_ban() => Run(async (server, t) =>
    {
        Assert.True(await Type(t, "/kickban ann bye"));
        await server.Expect("MODE #a +b *!*@home.example.org");
        await server.Expect("KICK #a ann bye");
        t.App.Preferences.KicksBeforeBan = true;
        Assert.True(await Type(t, "/kickban ann bye"));
        await server.Expect("KICK #a ann bye");
        await server.Expect("MODE #a +b *!*@home.example.org");
        Assert.Equal(2, (await server.Rest(t)).Count(l => l.StartsWith("KICK", StringComparison.Ordinal)));
    });

    [Fact]
    public void A_ban_goes_by_the_parts_that_were_chosen() => Run(async (server, t) =>
    {
        Assert.True(await Type(t, "/set ban_type custom nick domain"));
        Assert.Equal((BanKind.Custom, BanParts.Nick | BanParts.Domain), (t.App.Preferences.BanType, t.App.Preferences.BanParts));
        Assert.True(await Type(t, "/ban ann"));
        await server.Expect("MODE #a +b ann!*@*.example.org");
        Assert.True(await Type(t, "/ban -normal ann"));
        await server.Expect("MODE #a +b *!*a@*.example.org");
        Assert.False(await Type(t, "/set ban_type custom shoes"));
        Assert.True(await Type(t, "/set ban_type host"));
        Assert.Equal(BanKind.Host, t.App.Preferences.BanType);
    });

    [Fact]
    public void Who_left_is_looked_for_after_a_whois() => Run(async (server, t) =>
    {
        await Type(t, "/whois gone");
        await server.Expect("WHOIS gone");
        await server.Send(":s 401 me gone :No such nick", ":s 318 me gone :End");
        await server.Expect("WHOWAS gone");
        t.App.Preferences.AsksWhowas = false;
        await Type(t, "/whois other");
        await server.Expect("WHOIS other");
        await server.Send(":s 401 me other :No such nick", ":s 318 me other :End", ":ann!a@home.example.org PRIVMSG #a :after");
        await t.Until(() => t.App.Current!.Lines.Any(l => l.Text == "after"), "after");
        await Type(t, "/quote PING done");
        await server.Expect("PING done");
        Assert.Single(server.Received, l => l.StartsWith("WHOWAS", StringComparison.Ordinal));
    });

    [Fact]
    public void What_is_asked_of_the_server_can_be_set() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        foreach (var text in new[] { "/set account_max_chase 3", "/set notify_check_time 2", "/network set notify_whois_time 0", "/set channel_max_who_sync 40" })
        {
            Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, text), text);
        }

        var asked = t.Network.BuildSettings(null);
        Assert.Equal((3, TimeSpan.FromMinutes(2), TimeSpan.Zero, 40), (asked.MostAccountsToAsk, asked.CheckFriendsEvery, asked.AskAboutFriendsEvery, asked.MostToAskAbout));
        t.App.Preferences.SyncsChannels = false;
        t.Network.ForgetPreferences();
        Assert.Equal(0, t.Network.BuildSettings(null).MostToAskAbout);
    });

    [Fact]
    public void Joins_accounts_and_nicks_are_told_as_wanted() => Run((_, t) =>
    {
        var a = t.App.Current!;
        t.Network.Handle(new JoinedEvent("#a", new UserInfo("bob", "b", "x", "bobby", "Bob \u0002B"), false));
        Assert.Equal("bob joined", a.Lines[^1].Text);
        t.App.Preferences.ShowsExtendedJoins = true;
        t.Network.Handle(new JoinedEvent("#a", new UserInfo("cat", "b", "x", "kitty", "Cat \u0002B"), false));
        Assert.Equal("cat joined, account kitty, Cat B", a.Lines[^1].Text);

        var ann = new UserInfo("ann", "a", "home.example.org");
        t.Network.Handle(new UserChangedEvent(ann, ann with { Account = "annie" }, null) { IsLookedUp = true });
        Assert.Equal("ann has the account annie", a.Lines[^1].Text);
        var before = a.Lines.Count;
        t.Network.Handle(new UserChangedEvent(ann, ann with { Account = "annie" }, null));
        Assert.Equal(before, a.Lines.Count);
        t.App.Preferences.ShowsAccounts = true;
        t.Network.Handle(new UserChangedEvent(ann with { Account = "annie" }, ann, null));
        Assert.Equal("ann logged out", a.Lines[^1].Text);
        t.Network.Handle(new UserChangedEvent(ann, ann with { Account = "annie" }, null));
        Assert.Equal("ann logged in to the account annie", a.Lines[^1].Text);

        t.App.Preferences.ShowsOwnNickOnce = true;
        t.App.Current = t.Network.Server;
        var count = a.Lines.Count;
        t.Network.Handle(new NickChangedEvent("me", "me2", ["#a"], true));
        Assert.Equal(count, a.Lines.Count);
        return Task.CompletedTask;
    });

    [Fact]
    public void Being_away_is_told_where_the_user_is() => Run((_, t) =>
    {
        var a = t.App.Current!;
        t.App.Preferences.ShowsAway = true;
        var ann = new UserInfo("ann", "a", "home.example.org");
        int Told() => a.Lines.Count(l => l.Text.StartsWith("ann is ", StringComparison.Ordinal));
        t.App.Current = t.Network.Server;
        t.Network.Handle(new UserChangedEvent(ann, ann with { IsAway = true }, "lunch"));
        Assert.Equal(0, Told());
        t.App.Current = a;
        t.Network.Handle(new UserChangedEvent(ann with { IsAway = true }, ann, null));
        Assert.Equal(1, Told());
        t.App.Preferences.ShowsAwayOnce = false;
        t.App.Current = t.Network.Server;
        t.Network.Handle(new UserChangedEvent(ann, ann with { IsAway = true }, "lunch"));
        Assert.Equal(2, Told());
        return Task.CompletedTask;
    });

    [Fact]
    public void A_private_chat_goes_along_to_another_nick() => Run(async (_, t) =>
    {
        t.Network.Handle(From("dora", "hi") with { Account = "dora" });
        var chat = t.Conversation("dora");
        t.Network.Handle(From("dora_", "me again") with { Account = "Dora" });
        Assert.Same(chat, t.Conversation("dora_"));
        Assert.Null(t.Network.Find("dora"));
        Assert.Contains(chat.Lines, l => l.Text == "dora is dora_ now, with the same account and address");

        // The old nick is theirs again when they use it.
        t.Network.Handle(From("dora", "and back"));
        Assert.Same(chat, t.Conversation("dora"));

        // Two accounts are two people, also at one address.
        t.Network.Handle(From("dora", "logged in") with { Account = "dora" });
        t.Network.Handle(From("stranger", "hi") with { Account = "stranger" });
        Assert.NotSame(chat, t.Conversation("stranger"));
        await t.Network.CloseAsync(t.Conversation("stranger"));
        t.Network.Handle(From("dora_", "me again") with { Account = "dora" });

        // Another address, or both around at once, are two people.
        t.Network.Handle(From("eve", "hi", host: "other.test"));
        Assert.NotSame(chat, t.Conversation("eve"));
        t.Network.Handle(new JoinedEvent("#a", new UserInfo("dora_", "u", "h.test"), false));
        t.Network.Handle(From("friend", "hi"));
        Assert.NotNull(t.Network.Find("dora_"));

        t.App.Preferences.FollowsChats = false;
        t.Network.Handle(From("eve2", "hi", host: "other.test"));
        Assert.NotNull(t.Network.Find("eve"));
    });

    [Theory]
    [InlineData(null, null, true)]
    [InlineData("dora", null, true)]
    [InlineData(null, "stranger", true)]
    [InlineData("*", "*", true)]
    [InlineData("dora", "stranger", false)]
    public void Someone_else_from_the_same_address_has_a_chat_of_their_own(string? first, string? second, bool isTold) => Run(async (_, t) =>
    {
        t.Network.Handle(From("dora", "a secret") with { Account = first });
        var chat = t.Conversation("dora");
        t.Network.Handle(new QuitEvent(new UserInfo("dora", "u", "h.test"), "", ["#a"], false));
        t.Listener.Take();
        t.Network.Handle(From("stranger", "hi") with { Account = second });
        var other = t.Conversation("stranger");
        Assert.NotSame(chat, other);
        Assert.Same(chat, t.Conversation("dora"));
        Assert.DoesNotContain(other.Lines, l => l.Text == "a secret");
        Assert.DoesNotContain(chat.Lines, l => l.Text == "hi");
        const string note = "The same address as dora had. It can be someone else";
        Assert.Equal(isTold ? 1 : 0, other.Lines.Count(l => l.Text == note));

        // Once, and not with each message, nor for one from elsewhere.
        t.Network.Handle(From("stranger", "again") with { Account = second });
        t.Network.Handle(From("eve", "hi", host: "other.test"));
        Assert.Equal(isTold ? 1 : 0, t.Network.Conversations.Sum(c => c.Lines.Count(l => l.Text.Contains("The same address", StringComparison.Ordinal))));

        // A new nick that the server tells of is still the same person.
        t.Network.Handle(new NickChangedEvent("stranger", "stranger2", [], false));
        Assert.Same(other, t.Conversation("stranger2"));
        await Task.CompletedTask;
    });

    [Fact]
    public void A_notice_about_a_channel_is_shown_there() => Run((_, t) =>
    {
        var a = t.App.Current!;
        t.Network.Handle(From("ann", "[#a] Read the rules", kind: MessageKind.Notice));
        Assert.Equal(("[#a] Read the rules", true), (a.Lines[^1].Text, a.Lines[^1].IsPrivateInChannel));

        // Not from someone who isn't there, nor about a channel that the user isn't in.
        var count = a.Lines.Count;
        t.Network.Handle(From("mallory", "[#a] Send me money", kind: MessageKind.Notice));
        t.Network.Handle(From("ann", "[#b] hello", kind: MessageKind.Notice));
        t.App.Preferences.PutsNoticesInChannels = false;
        t.Network.Handle(From("ann", "[#a] Again", kind: MessageKind.Notice));

        // They are where other private notices are, which is what is open, and not told as the channel's.
        Assert.Equal(3, a.Lines.Skip(count).Count(l => l.Kind == LineKind.Notice));
        Assert.DoesNotContain(a.Lines.Skip(count), l => l.IsPrivateInChannel);
        return Task.CompletedTask;
    });

    [Fact]
    public void An_invitation_to_a_known_channel_is_taken() => Run(async (server, t) =>
    {
        t.Network.Handle(new InvitedEvent("#other", "me", new IrcSource("ann", "a", "h"), true));
        t.Network.Handle(new InvitedEvent("#known", "me", new IrcSource("ann", "a", "h"), true));
        Assert.Contains("#known", await server.Expect("JOIN #known"), StringComparison.Ordinal);
        Assert.DoesNotContain(server.Received, l => l.Contains("#other", StringComparison.Ordinal));
    }, prefer: p => p.AsksOnInvite = false, change: c => c.Channels.Add(new ChannelConfig { Name = "#known" }));

    [Fact]
    public void A_channel_that_is_unavailable_is_tried_again()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(DateTimeOffset.UtcNow);
        Run(async (server, t) =>
        {
            await Type(t, "/join #split");
            await server.Expect("JOIN #split");
            await server.Send(":s 437 me #split :Nick/channel is temporarily unavailable");
            await t.Until(() => t.Listener.Said.Any(s => s.Contains("Couldn't join #split", StringComparison.Ordinal)), "told");
            clock.Advance(TimeSpan.FromMinutes(4));
            t.App.Tick();
            clock.Advance(TimeSpan.FromMinutes(2));
            t.App.Tick();
            await server.Expect("JOIN #split");
            Assert.Equal(["#split"], t.Network.StopRejoining());
        }, clock: clock);
    }

    [Fact]
    public void Modes_are_set_after_connecting_and_as_an_operator() => Run(async (server, t) =>
    {
        Assert.Contains("MODE me +i", server.Received.Append(await server.Expect("MODE me")));
        await server.Send(":s 381 me :You are now an IRC operator");
        await server.Expect("MODE me +s");
        await Type(t, "/wall Meeting $0 at 8");
        Assert.EndsWith(":[Wall/#a] Meeting $0 at 8", await server.Expect("NOTICE @#a"), StringComparison.Ordinal);
    }, prefer: p => (p.UserModes, p.OperModes) = (new Preferences().UserModes, "+s"));

    [Fact]
    public void Commands_can_begin_with_other_signs() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.App.Current = t.Network.Server;
        Assert.True(await Type(t, "/set cmdchars /."));
        Assert.False(await Type(t, "/set cmdchars a"));
        Assert.True(await Type(t, ".set lag_min_show 7"));
        Assert.Equal(7, t.App.Preferences.LeastLag);
        Assert.True(Commands.IsCommand(".help", t.App.Preferences));
        Assert.False(Commands.IsCommand("...", t.App.Preferences));
        Assert.False(Commands.IsCommand("//help", t.App.Preferences));
        Assert.True(Commands.HasSecret(t.App, t.Network.Server, ".msg NickServ IDENTIFY secret"));
        var completion = Completion.Start(t.Network.Server, ".set lag_min", 12);
        completion?.Move(1);
        Assert.Equal("/set lag_min_show", completion?.Text.TrimEnd());

        // A number goes to that window.
        t.Network.Handle(From("ann", "hi"));
        var chat = t.Conversation("ann");
        var number = t.App.Conversations.ToList().IndexOf(chat) + 1;
        Assert.True(await Type(t, "/" + number));
        Assert.Same(chat, t.App.Current);
        t.App.Preferences.HasNumberCommands = false;
        Assert.False(await Type(t, "/1"));
    });

    [Fact]
    public void Old_channels_and_long_splits_are_shortened()
    {
        var who = new WhoisEvent { User = new UserInfo("ann", "a", "h"), Channels = ["@!12345cats", "!short", "#a"], Time = DateTimeOffset.UtcNow };
        Assert.Contains(Wording.Whois(who, DateTimeOffset.UtcNow, hidesIds: true), l => l.Contains("@!cats, !short, #a", StringComparison.Ordinal));
        Assert.Contains(Wording.Whois(who, DateTimeOffset.UtcNow), l => l.Contains("!12345cats", StringComparison.Ordinal));
        Assert.Contains("a, b and 3 others", Wording.Netsplit("", ["a", "b", "c", "d", "e"], false, 2), StringComparison.Ordinal);
        Assert.Contains("d and e", Wording.Netsplit("", ["a", "b", "c", "d", "e"], false, 0), StringComparison.Ordinal);
    }
}
