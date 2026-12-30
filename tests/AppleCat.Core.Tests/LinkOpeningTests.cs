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

public class LinkOpeningTests
{
    private const string Ftp = "This ftp link goes to cats.test and opens in another program. Open it?";

    [Theory]
    [InlineData("ftp://cats.test/a.txt", Ftp)]
    [InlineData("FTP://CATS.test:2121/a.txt", Ftp)]
    [InlineData("ftp://ann:secret@cats.test/", Ftp)]
    [InlineData("gemini://cats.test/", "This gemini link goes to cats.test and opens in another program. Open it?")]
    [InlineData("https://cats.test/", null)]
    [InlineData("http://cats.test/", null)]
    [InlineData("mailto:ann@cats.test", null)]
    [InlineData("ircs://cats.test/cats", null)]
    public void Links_for_unusual_programs_are_asked_about(string target, string? question)
    {
        foreach (var isGuarded in new[] { true, false })
        {
            var opening = LinkOpening.For(target, isGuarded);
            Assert.Equal((question, null, target), (opening.Question, opening.Problem, opening.Target));
        }
    }

    [Fact]
    public void A_site_that_the_user_trusts_is_not_asked_about()
    {
        foreach (var isGuarded in new[] { true, false })
        {
            Assert.Null(LinkOpening.For("ftp://files.cats.test/a.txt", isGuarded, ["cats.test"]).Question);
            Assert.NotNull(LinkOpening.For("ftp://notcats.test/a.txt", isGuarded, ["cats.test"]).Question);
            Assert.NotNull(LinkOpening.For("ftp://cats.test@dogs.test/a.txt", isGuarded, ["cats.test"]).Question);
            Assert.NotNull(LinkOpening.For("ftp://files.cats.test/a.txt", isGuarded, ["cats.test"], ["files.cats.test"]).Question);
        }
    }

    [Theory]
    [InlineData("ftp://cats.test/a.scr", "can do anything")]
    [InlineData("ftp://cats.test/a.SCR;type=i", "can do anything")]
    [InlineData("ftp://cats.test/a%2Escr", "can do anything")]
    [InlineData("ftp://cats.test/a.scr.", "can do anything")]
    [InlineData("gemini://cats.test/a.jpg.exe", "It passes for a jpg file")]
    public void Programs_are_told_apart_on_them_too(string target, string reason)
    {
        var question = LinkOpening.For(target).Question!;
        Assert.StartsWith("This link may be fake.", question, StringComparison.Ordinal);
        Assert.Contains(reason, question, StringComparison.Ordinal);
        Assert.Contains("link opens in another program.", question, StringComparison.Ordinal);
        Assert.EndsWith("Open it anyway?", question, StringComparison.Ordinal);
        Assert.EndsWith("and opens in another program. Open it?", LinkOpening.For(target, isGuarded: false).Question, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("mailto:ann@cats.test?subject=Hi&attach=C:/a.txt", "mailto:ann@cats.test")]
    [InlineData("mailto:ann@cats.test#a", "mailto:ann@cats.test")]
    [InlineData("MAILTO:ann.lee+cats@cats.test", "mailto:ann.lee+cats@cats.test")]
    [InlineData("mailto:ann%40cats.test", null)]
    [InlineData("mailto:ann%2540dogs.test@cats.test", null)]
    [InlineData("mailto:ann%3Fattach=a@cats.test", null)]
    [InlineData("mailto:ann@cats.test,bob@cats.test", null)]
    [InlineData("mailto:ann%0D%0ABcc:bob@cats.test", null)]
    [InlineData("mailto:%22ann%20/attach%22@cats.test", null)]
    [InlineData("mailto:?to=ann@cats.test", null)]
    [InlineData("mailto:", null)]
    public void Mail_links_pass_on_the_address_only(string target, string? address)
    {
        var opening = LinkOpening.For(target);
        Assert.Equal(address, opening.Problem is null ? opening.Target : null);
        Assert.Null(opening.Question);
    }

    [Theory]
    [InlineData("irc://cats.test/cats", null)]
    [InlineData("ircs://cats.test:6697/#cats?key", null)]
    [InlineData("irc:///cats", "That link can't be opened, because it names no server")]
    [InlineData("ircs:cats", "That link can't be opened, because it names no server")]
    [InlineData("ircs://cats.test/a%20b", "That link can't be opened, because its channel can't have such a name")]
    [InlineData("gemini:cats", "That link can't be opened, because it names no site")]
    [InlineData("file:///C:/a.txt", "That link can't be opened")]
    [InlineData("cats", "That link can't be opened")]
    [InlineData("", "That link can't be opened")]
    public void Links_to_servers_stay_here_and_what_cannot_be_read_is_refused(string target, string? problem)
    {
        var opening = LinkOpening.For(target);
        Assert.Equal((problem, problem is null), (opening.Problem, opening.IsHere));
    }

    [Fact]
    public void Links_that_may_be_fake_are_asked_about_as_before()
    {
        const string fake = "https://example.org@example.net/";
        Assert.Equal(LinkGuard.Check(fake)!.Question, LinkOpening.For(fake).Question);
        Assert.Null(LinkOpening.For(fake, isGuarded: false).Question);
        Assert.NotNull(LinkOpening.For("ircs://irc.ex\u0430mple.org/cats").Question);
    }

    [Fact]
    public void The_command_opens_only_what_can_be_opened() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var asked = new List<string>();
        t.App.WindowAsked += (request, _, text) => asked.Add($"{request} {text}");
        foreach (var link in new[] { "ircs://cats.test/a%20b", "gemini://cats.test/a", "irc://cats.test/a" })
        {
            t.Network.Handle(new MessageEvent { Kind = MessageKind.Message, Sender = new IrcSource("ann", "u", "h"), Conversation = "ann", Text = "see " + link, Time = DateTimeOffset.UtcNow });
            Assert.Equal(!link.Contains("%20", StringComparison.Ordinal), await Commands.TypedAsync(t.App, t.App.Conversations.Single(c => c.Title == "ann"), "/url"));
        }

        Assert.Equal(["Browse gemini://cats.test/a", "Browse irc://cats.test/a"], asked);
        Assert.Contains(t.Listener.Take(), s => s.Contains("its channel can't have such a name", StringComparison.Ordinal));

        // The question is there without the guard too, and a trusted site isn't asked about.
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/set link_guard off"));
        Assert.NotNull(t.App.OpeningOf("gemini://cats.test/a").Question);
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/set -add link_trusted cats.test"));
        Assert.Null(t.App.OpeningOf("gemini://cats.test/a").Question);
    });
}
