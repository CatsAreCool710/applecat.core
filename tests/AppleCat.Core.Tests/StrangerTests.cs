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

namespace AppleCat.Core.Tests;

public sealed class StrangerTests
{
    private static MessageEvent From(string nick, string text) => new()
    {
        Sender = new IrcSource(nick, "u", "example.org"),
        Conversation = nick,
        Text = text,
        Kind = MessageKind.Message,
    };

    [Fact]
    public void A_stranger_waits_until_the_user_takes_what_they_wrote() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.App.Preferences.HoldsStrangers = true;
        t.App.Current = t.Network.Server;
        t.Network.Handle(From("bob", "buy this"));
        t.Network.Handle(From("bob", "please"));
        Assert.Null(t.Network.Find("bob"));
        Assert.Contains("bob (u@example.org) wants to talk to you", Assert.Single(t.Listener.Take()), StringComparison.Ordinal);
        Assert.DoesNotContain(t.Network.Server.Lines, l => l.Text.Contains("buy this", StringComparison.Ordinal));
        Assert.Equal(2, Assert.Single(t.Network.Strangers.Waiting).Count);

        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/requests"));
        Assert.Contains(t.Network.Server.Lines, l => l.Text.StartsWith("bob (u@example.org): 2 messages since", StringComparison.Ordinal));
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/requests accept"));
        Assert.Equal(["buy this", "please"], t.Conversation("bob").Lines.Where(l => l.IsChat).Select(l => l.PlainText));
        Assert.Empty(t.Network.Strangers.Waiting);
        t.Network.Handle(From("bob", "thanks"));
        Assert.Equal("thanks", t.Conversation("bob").Lines[^1].PlainText);
        Assert.Contains("bob", t.Network.Config.Known);
    });

    [Fact]
    public void A_stranger_who_waited_can_have_the_address_of_someone_else() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.App.Current = t.Network.Server;
        t.Network.Handle(From("ann", "a secret"));
        t.App.Preferences.HoldsStrangers = true;
        t.Network.Handle(From("bob", "hi"));
        Assert.Null(t.Network.Find("bob"));
        Assert.NotNull(t.Network.Find("ann"));
        Assert.True(t.Network.Strangers.Accept("bob"));
        Assert.Equal(["The same address as ann had. It can be someone else", "hi"], t.Conversation("bob").Lines.Where(l => l.IsChat || l.Kind == LineKind.Info).Select(l => l.PlainText));
    });

    [Theory]
    [InlineData("?OTRv23?", "wants to start OTR")]
    [InlineData("data", "said something Off-the-Record")]
    [InlineData("piece", "said something Off-the-Record")]
    [InlineData("?OTR Error: no", "The program of bob says: no")]
    public void Off_the_Record_waits_like_everything_else(string line, string told) => OneThread.Run(async () =>
    {
        var data = OtrLineTests.Data(0);
        line = line == "data" ? data : line == "piece" ? $"?OTR,1,2,{data[..40]}," : line;
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        t.App.Preferences.HoldsStrangers = true;
        t.App.Preferences.OtrAnswer = OtrAnswer.Everyone;
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");
        t.Sounds.Clear();
        for (var i = 0; i < 5; i++)
        {
            t.Network.Handle(From("bob", line));
        }

        t.Network.Handle(From("bob", "hello"));
        Assert.Null(t.Network.Find("bob"));
        Assert.Equal(2, Assert.Single(t.Network.Strangers.Waiting).Count);
        Assert.Equal([SoundEvent.Notice], t.Sounds);

        // Also after a start.
        t.Network.Strangers.Remember();
        Assert.Equal(2, Assert.Single(t.Network.Config.Requests).Texts.Count);
        await t.Network.SendAsync("PRIVMSG", "nobody", "last");
        await server.Expect("PRIVMSG nobody");
        Assert.DoesNotContain(server.Received, l => l.Contains("bob", StringComparison.Ordinal));

        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/requests accept bob"));
        Assert.Contains(t.Conversation("bob").Lines, l => l.Text.Contains(told, StringComparison.Ordinal));
        Assert.Equal("hello", Assert.Single(t.Conversation("bob").Lines, l => l.IsChat).PlainText);
    });

    [Fact]
    public void Who_wants_no_Off_the_Record_hears_nothing_of_strangers_who_do() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.App.Preferences.HoldsStrangers = true;
        t.App.Preferences.OtrAnswer = OtrAnswer.NoOne;
        t.Network.Handle(From("bob", "?OTRv23?"));
        Assert.Empty(t.Network.Strangers.Waiting);
    });

    [Fact]
    public void Someone_with_whom_there_was_an_Off_the_Record_chat_is_no_stranger() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(new NetworkConfig { Name = "Net", Host = "irc.test", Nick = "me", OtrChats = [new OtrKeptChat { Nick = "ann" }] });
        t.App.Preferences.HoldsStrangers = true;
        t.Network.Handle(From("ann", OtrLineTests.Data(0)));
        Assert.Contains(t.Conversation("ann").Lines, l => l.Text.Contains("can't be read", StringComparison.Ordinal));
        Assert.Empty(t.Network.Strangers.Waiting);
    });

    [Fact]
    public void Those_who_are_refused_are_heard_no_more_and_friends_never_wait() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.App.Preferences.HoldsStrangers = true;
        t.Network.SetFriend("ann", true);
        t.Network.Handle(From("ann", "hi"));
        Assert.NotNull(t.Network.Find("ann"));

        t.Network.Handle(From("eve", "hi"));
        t.Network.Handle(new NickChangedEvent("eve", "eva", [], false));
        t.Listener.Take();
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/requests refuse eva"));
        t.Listener.Take();
        t.Network.Handle(From("eva", "hello?"));
        Assert.Empty(t.Listener.Take());
        Assert.Null(t.Network.Find("eva"));
        Assert.False(await Commands.TypedAsync(t.App, t.Network.Server, "/requests refuse eva"));

        // Whoever the user opens a chat with isn't a stranger, and what they wrote is in it.
        t.Network.Handle(From("dan", "psst"));
        t.Network.OpenChat("dan");
        Assert.Contains(t.Conversation("dan").Lines, l => l.PlainText == "psst");
    });

    [Fact]
    public void People_in_a_channel_with_the_user_are_known_if_that_is_wanted() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.App.Preferences.HoldsStrangers = true;
        t.Network.Handle(new JoinedEvent("#a", new UserInfo("me"), IsSelf: true));
        t.Network.Handle(new MembersEvent("#a", [new ChannelMember(new UserInfo("me"), ""), new ChannelMember(new UserInfo("bob"), "")]));
        Assert.True(t.Network.Strangers.IsKnown("bob"));
        t.App.Preferences.KnowsChannels = false;
        Assert.False(t.Network.Strangers.IsKnown("bob"));
    });

    [Fact]
    public void Many_strangers_at_once_are_told_a_few_times_only() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.App.Preferences.HoldsStrangers = true;
        for (var i = 0; i < 150; i++)
        {
            t.Network.Handle(From("bot" + i, "spam"));
        }

        Assert.Equal(5, t.Listener.Take().Length);
        Assert.Equal(100, t.Network.Strangers.Waiting.Count);
    });

    [Theory]
    [InlineData("*!*@example.org", true)]
    [InlineData("ANN!*@*", true)]
    [InlineData("ann", true)]
    [InlineData("*@example.com", false)]
    [InlineData("*!*@example.org$#other", true)]
    [InlineData("$a:cat*", true)]
    [InlineData("$~a", false)]
    [InlineData("~account:other", false)]
    [InlineData("~quiet:*!*@example.org", true)]
    [InlineData("~time:60:ann!*@*", true)]
    [InlineData("$r:Ann*", true)]
    [InlineData("m:*!*@example.org", true)]
    [InlineData("R:catlover", true)]
    [InlineData("$x:whatever", false)]
    public void A_ban_fits_or_does_not(string mask, bool fits) =>
        Assert.Equal(fits, BanMasks.Fits(mask, new UserInfo("ann", "u", "example.org", "catlover", "Ann Other"), CaseMapping.Rfc1459));

    [Fact]
    public void Bans_are_searched_for_someone() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");
        await server.Send(":me!u@h JOIN #a", ":s 353 me = #a :@me ann", ":s 366 me #a :End", ":ann!u@example.org PRIVMSG #a :hi");
        await t.Until(() => t.Network.Find("#a")?.FindPerson("ann") is not null, "#a");
        t.Network.Handle(new JoinedEvent("#a", new UserInfo("bob", "b", "example.com"), false));
        t.Listener.Take();
        var searching = Commands.TypedAsync(t.App, t.Conversation("#a"), "/bans bob");
        await server.Expect("MODE #a +b");
        await server.Send(":s 367 me #a *!*@example.com eve!e@h 1700000000", ":s 367 me #a *!*@example.net eve!e@h 1700000000", ":s 368 me #a :End");
        if (t.Network.Rules.ListModes.Contains('q', StringComparison.Ordinal))
        {
            await server.Expect("MODE #a +q");
            await server.Send(":s 729 me #a q :End");
        }

        Assert.True(await searching);
        var said = t.Listener.Said[^1];
        Assert.Contains("1 ban in #a for bob", said, StringComparison.Ordinal);
        Assert.Contains("Ban *!*@example.com, by eve", said, StringComparison.Ordinal);
    });
}
