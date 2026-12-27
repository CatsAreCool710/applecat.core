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

namespace AppleCat.Core.Tests;

public sealed class ToolTests
{
    [Theory]
    [InlineData("hi ann!", true)]
    [InlineData("ANN: hi", true)]
    [InlineData("\u0002an\u0002n", true)]
    [InlineData("anna", false)]
    [InlineData("ann-marie", false)]
    [InlineData("joann ann_ ann", true)]
    [InlineData("we have CATS today", true)]
    [InlineData("", false)]
    public void Finds_mentions(string text, bool isMention) =>
        Assert.Equal(isMention, Mentions.IsIn(text, "ann", ["cats", ""], CaseMapping.Rfc1459));

    [Theory]
    [InlineData("apple", "I like apples", false)]
    [InlineData("apple", "pineapple", false)]
    [InlineData("apple", "I like Apple!", true)]
    [InlineData("apple", "apple: hi", true)]
    [InlineData("apple", "ask (apple) or \"apple\"", true)]
    [InlineData("apple", "is that apple's?", true)]
    [InlineData("apple", "thanks `apple`", true)]
    [InlineData("apple", "hey apple- look", true)]
    [InlineData("apple", "ask _apple_ then", true)]
    [InlineData("apple", "apple-pie", false)]
    [InlineData("apple", "apple|work", false)]
    [InlineData("apple", "apple_: hi", true)]
    [InlineData("apple", "bob_ and apple", true)]
    [InlineData("apple", "see #apple", false)]
    [InlineData("apple", "see https://example.org/apple", false)]
    [InlineData("apple", "https://example.org/apple is yours, apple", true)]
    [InlineData("bob", "bob_: hi", false)]
    [InlineData("bob", "bob: hi", true)]
    [InlineData("apple_", "apple: hi", true)]
    [InlineData("apple_", "@apple, hi", true)]
    [InlineData("apple_", "ann, apple: hi", true)]
    [InlineData("apple_", "I like apple", false)]
    [InlineData("bob_", "bob: hi", true)]
    [InlineData("bob__", "bob_: hi", false)]
    [InlineData("a[b]", "A{B}: hi", true)]
    [InlineData("", "hi", false)]
    public void Knows_a_nick_from_other_words(string nick, string text, bool isMention) =>
        Assert.Equal(isMention, Mentions.IsFor(text, nick, CaseMapping.Rfc1459, n => n == "bob_"));

    [Theory]
    [InlineData("apple: hi", true)]
    [InlineData("@apple hi", true)]
    [InlineData("apple hi", true)]
    [InlineData("ann, apple: hi", true)]
    [InlineData("I ate an apple", false)]
    [InlineData("ask apple: they know", false)]
    public void A_nick_can_count_only_at_the_start(string text, bool isMention) =>
        Assert.Equal(isMention, Mentions.IsFor(text, "apple", CaseMapping.Rfc1459, _ => false, isStartOnly: true));

    [Theory]
    [InlineData("see https://example.org/a_(b).", "https://example.org/a_(b)")]
    [InlineData("(https://example.org/x)", "https://example.org/x")]
    [InlineData("www.example.org, and #cats!", "https://www.example.org|#cats")]
    [InlineData("https://example.org/#top", "https://example.org/#top")]
    [InlineData("javascript:alert(1) file:///c:/x", "")]
    [InlineData("1#2 a#b C# is #1", "#1")]
    [InlineData("https://", "")]
    public void Finds_links(string text, string links) =>
        Assert.Equal(links, string.Join('|', Links.Find(text, ServerRules.Default).Select(l => l.Target)));

    [Theory]
    [InlineData("https://example.org", true)]
    [InlineData("file:///c:/windows/system32/calc.exe", false)]
    [InlineData("ms-settings:", false)]
    [InlineData("C:\\Windows", false)]
    public void Opens_only_safe_links(string target, bool isSafe) => Assert.Equal(isSafe, Links.IsSafe(target));

    [Theory]
    [InlineData("irc://irc.example.org/cats", "irc.example.org", 6697, true, "#cats", null)]
    [InlineData("irc://irc.example.org:6667/#cats", "irc.example.org", 6667, false, "#cats", null)]
    [InlineData("ircs://irc.example.org:7000/%23%23c?key", "irc.example.org", 7000, true, "##c", "key")]
    [InlineData("irc://irc.example.org", "irc.example.org", 6697, true, null, null)]
    public void Reads_irc_links(string text, string host, int port, bool tls, string? channel, string? key) =>
        Assert.Equal(new IrcLink(host, port, tls, channel, key), IrcLink.Parse(text));

    [Theory]
    [InlineData("https://example.org")]
    [InlineData("irc://h/a%0d%0aQUIT")]
    public void Refuses_other_links(string text) => Assert.Null(IrcLink.Parse(text));

    [Fact]
    public void Completes_nicks_channels_and_commands() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var where = t.Network.Open("#cats", ConversationKind.Channel);
        where.SetPeople([.. new[] { "anna", "Andy", "bob" }.Select(n => new Irc.Session.ChannelMember(new(n), ""))]);
        t.Network.Handle(new Irc.Session.MessageEvent
        {
            Sender = new IrcSource("bob"),
            Conversation = "#cats",
            Text = "x",
            Kind = Irc.Session.MessageKind.Message,
            Time = DateTimeOffset.Now,
        });
        t.Network.Handle(new Irc.Session.MessageEvent
        {
            Sender = new IrcSource("anna"),
            Conversation = "#cats",
            Text = "y",
            Kind = Irc.Session.MessageKind.Message,
            Time = DateTimeOffset.Now,
        });

        var first = Completion.Start(where, "an", 2)!;
        first.Move(1);
        Assert.Equal(("anna: ", 6, "anna"), (first.Text, first.Caret, first.Chosen));
        first.Move(1);
        Assert.Equal("Andy: ", first.Text);
        first.Move(1);
        Assert.Equal("anna: ", first.Text);

        var middle = Completion.Start(where, "hi @bo there", 6)!;
        middle.Move(-1);
        Assert.Equal(("hi @bob there", 8), (middle.Text, middle.Caret));
        var command = Completion.Start(where, "/joi", 4)!;
        command.Move(1);
        Assert.Equal("/join ", command.Text);
        var channel = Completion.Start(where, "see #c", 6)!;
        channel.Move(1);
        Assert.Equal("see #cats ", channel.Text);
        Assert.Null(Completion.Start(where, "zzz", 3));
        Assert.Null(Completion.Start(where, "", 0));
        Assert.Null(Completion.Start(where, "an ", 3));
    });

    [Fact]
    public void Commands_have_names_of_their_own()
    {
        var names = Commands.All.SelectMany(c => c.Aliases.Prepend(c.Name)).ToList();
        Assert.Equal(names.Count, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(Commands.All, c => Assert.NotEmpty(c.About));
    }
}
