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
    [InlineData("“https://example.org/x”", "https://example.org/x", "“link”")]
    [InlineData("‘https://example.org/x’", "https://example.org/x", "‘link’")]
    [InlineData("«https://example.org/x»", "https://example.org/x", "«link»")]
    [InlineData("‹https://example.org/x›…", "https://example.org/x", "‹link›…")]
    [InlineData("猫https://example.org/_。", "https://example.org/_", "猫link。")]
    [InlineData("本www.example.org、，．；：！？", "https://www.example.org", "本link、，．；：！？")]
    [InlineData("https://one.example,HTTP://two.example/", "https://one.example|HTTP://two.example/", "link,link")]
    [InlineData("https://one.example/a,http,b_", "https://one.example/a,http,b_", "link")]
    [InlineData("（https://example.org/（字））", "https://example.org/（字）", "（link）")]
    [InlineData("【https://example.org/【字】】", "https://example.org/【字】", "【link】")]
    [InlineData("「https://example.org/「字」」", "https://example.org/「字」", "「link」")]
    [InlineData("『https://example.org/『字』』", "https://example.org/『字』", "『link』")]
    [InlineData("《https://example.org/《字》》", "https://example.org/《字》", "《link》")]
    [InlineData("caféhttps://example.org/ xwww.example.org", "", "caféhttps://example.org/ xwww.example.org")]
    public void What_is_around_a_link_stays_out_of_it(string text, string expected, string spoken)
    {
        var links = Links.Find(text, ServerRules.Default);
        Assert.Equal(expected, string.Join('|', links.Select(l => l.Target)));
        foreach (var link in links)
        {
            Assert.EndsWith(text.Substring(link.Start, link.Length), link.Target, StringComparison.Ordinal);
        }

        Assert.Equal(spoken, Links.Shorten(text, keepsSite: false));
    }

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

    // The site's name in front of an @.
    [InlineData("https://www.example.org@example.net", "example.net", "\"www.example.org\" in front")]
    [InlineData("https://www.example.org%2Flogin:x@example.net/", "example.net", "\"www.example.org/login\" in front")]

    // A Cyrillic a and e in a Latin name, also written as xn--, and names that are all Cyrillic, Greek or phonetic.
    [InlineData("https://ex\u0430mple.org/cats", "xn--exmple-4nf.org", "looks like example.org")]
    [InlineData("https://xn--exmple-4nf.org/cats", "xn--exmple-4nf.org", "looks like example.org")]
    [InlineData("https://\u0430\u0440\u0440\u04CF\u0435.example.org", "xn--80ak6aa92e.example.org", "looks like appl")]
    [InlineData("https://examp\u217Ce.org", null, null)]
    [InlineData("https://\u0261oogle.example", "xn--oogle-qmc.example", "looks like google.example")]
    [InlineData("irc://irc.ex\u0430mple.org/cats", "irc.xn--exmple-4nf.org", "looks like irc.example.org")]
    [InlineData("https://example.org/\u202Egnp.exe", "example.org", "invisible")]

    // Ordinary ones, also in other alphabets.
    [InlineData("https://example.org/a@b", null, null)]
    [InlineData("https://m\u00FCnchen.example", null, null)]
    [InlineData("https://caf\u00E9.example", null, null)]
    [InlineData("https://\u0442\u0435\u0441\u0442.example", null, null)]
    [InlineData("https://\u0441\u043E\u0440.\u0440\u0444", null, null)]
    [InlineData("https://\u4F8B\u3048.example", null, null)]
    [InlineData("https://example\u4F8B.example", null, null)]
    [InlineData("https://\u05D3\u05D5\u05D2\u05DE\u05D4.example", null, null)]
    [InlineData("https://\u0131\u015F\u0131k.example.tr", null, null)]
    [InlineData("ftp://ann@example.org/", null, null)]
    [InlineData("mailto:ann@example.org", null, null)]
    [InlineData("mailto:ann.lee@example.org", null, null)]
    [InlineData("mailto:ann@ex\u0430mple.org", "xn--exmple-4nf.org", "letters of another alphabet")]
    [InlineData("https://3221225985/cats", "192.0.2.1", "written as a number")]
    [InlineData("https://192.0.2.1:8080/cats", null, null)]
    [InlineData("https://example.org.sign-in.example/", "example.org.sign-in.example", "is a part of sign-in.example")]
    [InlineData("https://www.example.com.sign-in.example.net/", "www.example.com.sign-in.example.net", "It starts with www.example.com, but is a part of example.net")]
    [InlineData("https://example.com.br/", null, null)]
    [InlineData("https://example.org/cat.jpg.exe", "example.org", "It passes for a jpg file")]
    [InlineData("https://example.org/cat.scr?x=1", "example.org", "can do anything")]
    [InlineData("https://example.org/setup-1.2.exe", null, null)]
    [InlineData("#cats", null, null)]
    public void Links_that_may_be_fake_are_found(string target, string? site, string? reason)
    {
        var warning = LinkGuard.Check(target);
        Assert.Equal(site, warning?.Site);
        if (reason is not null)
        {
            Assert.Contains(reason, warning!.Reason, StringComparison.Ordinal);
            Assert.Contains($"It goes to {site}.", warning.Question, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("me", "ann", 'v', true, SoundEvent.OwnVoice)]
    [InlineData("me", "ann", 'v', false, SoundEvent.OwnDevoice)]
    [InlineData("me", "ann", 'o', true, SoundEvent.OwnOp)]
    [InlineData("me", "ann", 'o', false, SoundEvent.OwnDeop)]
    [InlineData("ann", "me", 'v', true, SoundEvent.Voice)]
    [InlineData("me", "me", 'o', false, SoundEvent.Deop)]
    [InlineData("ann", "bob", 'v', true, null)]
    [InlineData("me", "*!*@example.org", 'b', true, SoundEvent.OwnBan)]
    [InlineData("me", "*!*@example.org", 'b', false, SoundEvent.OwnUnban)]
    [InlineData("ann", "*!*@example.org", 'b', true, null)]
    public void Changes_to_the_user_and_by_the_user_have_sounds(string by, string who, char mode, bool isAdded, SoundEvent? sound) => OneThread.Run(async () =>
    {
        await using var t = ModelTests.InChannel(out _);
        t.Sounds.Clear();
        var change = new ModeChange(isAdded, mode, mode == 'b' ? ModeKind.List : ModeKind.Status, who);
        t.Network.Handle(new ChannelModeChangedEvent("#a", new IrcSource(by, "u", "h"), [change, change], []));
        Assert.Equal(sound is { } one ? [one] : [], t.Sounds);
    });

    [Fact]
    public void Modes_of_a_channel_follow_what_people_change() => OneThread.Run(async () =>
    {
        await using var t = ModelTests.InChannel(out var channel);
        ChannelModeChangedEvent Changed(params ModeChange[] changes) => new("#a", new IrcSource("ann"), [.. changes], []);
        ModeChange Switch(char mode, bool isAdded = true) => new(isAdded, mode, ModeKind.Switch, null);

        // What was on before is unknown, so this isn't all of it.
        t.Network.Handle(Changed(Switch('m')));
        Assert.False(channel.KnowsModes);
        t.Network.Handle(new ChannelModesEvent("#a", [Switch('n'), Switch('t')]));
        t.Network.Handle(Changed(Switch('t', isAdded: false), new ModeChange(true, 'l', ModeKind.Setting, "20"), new ModeChange(true, 'o', ModeKind.Status, "bob")));
        Assert.Equal("+nl", channel.ModeText);
        Assert.Equal("20", channel.ModeValue('l'));
    });

    [Fact]
    public void Topics_and_invites_of_the_user_have_sounds_of_their_own() => OneThread.Run(async () =>
    {
        await using var t = ModelTests.InChannel(out _);
        t.Sounds.Clear();
        t.Network.Handle(new TopicEvent("#a", "Cats", "me!u@h", IsNew: true));
        t.Network.Handle(new TopicEvent("#a", "Dogs", "ann!u@h", IsNew: true));
        t.Network.Handle(new InvitedEvent("#a", "bob", new IrcSource("me"), IsSelf: false));
        Assert.Equal([SoundEvent.OwnTopic, SoundEvent.Topic, SoundEvent.OwnInvite], t.Sounds);
    });

    [Fact]
    public void Fake_links_are_told_when_copied_or_read_and_not_looked_up() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Assert.Equal("", t.App.CopyNotice("ann: see https://example.org and #cats"));
        Assert.StartsWith(". Careful, this link may be fake. It goes to example.net.", t.App.CopyNotice("ann: see https://example.org@example.net"), StringComparison.Ordinal);
        Assert.Equal("see link that may be fake, to example.net.", Links.Shorten("see https://example.org@example.net.", keepsSite: false, t.App.WarningAbout));
        Assert.NotNull(t.App.WarningAbout("https://example.org@example.net"));
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/set link_guard off"));
        Assert.Null(t.App.WarningAbout("https://example.org@example.net"));
        Assert.Equal("", t.App.CopyNotice("https://example.org@example.net"));
    });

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
