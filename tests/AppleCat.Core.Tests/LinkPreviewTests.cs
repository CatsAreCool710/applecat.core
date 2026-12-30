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

using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace AppleCat.Core.Tests;

public sealed class LinkPreviewTests
{
    /// <summary>A few pages, and what was asked for.</summary>
    private sealed class Site : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];

        public HttpStatusCode Busy { get; init; } = HttpStatusCode.ServiceUnavailable;

        private static HttpResponseMessage Marked(Encoding encoding) => new()
        {
            Content = new ByteArrayContent([.. encoding.GetPreamble(), .. encoding.GetBytes("<head><title>Café 猫</title></head>")])
            {
                Headers = { ContentType = MediaTypeHeaderValue.Parse("text/html; charset=iso-8859-1") },
            },
        };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked.Add(request.RequestUri!.AbsoluteUri);
            var answer = request.RequestUri.AbsolutePath switch
            {
                "/cats" => Page("<head><title>\n Feeding &amp;  keeping cats</title><meta property='og:site_name' content='Cat Weekly'><meta property='og:image' content='/cat.png'><meta property='og:image:alt' content='A gray cat'></head>"),
                "/old" => new HttpResponseMessage(HttpStatusCode.Moved) { Headers = { Location = new("/cats", UriKind.Relative) } },
                "/inside" => new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new("http://192.168.1.1/restart") } },
                "/round" => new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new("/round", UriKind.Relative) } },
                "/cat.png" => new HttpResponseMessage { Content = new ByteArrayContent([1, 2, 3]) { Headers = { ContentType = new("image/png") } } },
                "/deep" => Page("<head><title>Deep</title></head><body><div>" + string.Concat(Enumerable.Range(0, 520).Select(i => $"<b a={i}>")) + "</div>" + string.Concat(Enumerable.Repeat("<div>x</div>", 41000))),
                "/latin" => new HttpResponseMessage { Content = new ByteArrayContent([.. "<title>Caf"u8, 0xE9, .. "</title>"u8]) { Headers = { ContentType = MediaTypeHeaderValue.Parse("text/html; charset=iso-8859-1") } } },
                "/empty" => Page("<head></head><body>Text</body>"),
                "/utf8" => Marked(Encoding.UTF8),
                "/little" => Marked(Encoding.Unicode),
                "/big" => Marked(Encoding.BigEndianUnicode),
                "/busy" when Asked.Count == 1 => new HttpResponseMessage(Busy),
                "/busy" => Page("<title>Cats</title>"),
                "/large" => Page("<title>Long one</title>" + new string('x', 2_000_000)),
                "/file.zip" => new HttpResponseMessage { Content = new ByteArrayContent([1]) { Headers = { ContentType = new("application/zip") } } },
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            };
            answer.RequestMessage = request;
            return Task.FromResult(answer);
        }

        private static HttpResponseMessage Page(string html) => new() { Content = new StringContent(html, Encoding.UTF8, "text/html") };
    }

    [Theory]
    [InlineData("utf8")]
    [InlineData("little")]
    [InlineData("big")]
    public void The_mark_at_the_start_of_a_page_comes_before_the_headers(string name) => OneThread.Run(async () =>
    {
        using var site = new Site();
        await using var t = new TestApp();
        var links = new LinkPreviews(t.App) { Handler = site };
        var preview = await links.LookAsync("https://example.org/" + name, null, false).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("Café 猫", preview?.Title);
        Assert.Single(site.Asked);
    });

    [Fact]
    public void A_page_without_a_title_gets_an_answer_each_time() => OneThread.Run(async () =>
    {
        using var site = new Site();
        await using var t = new TestApp();
        t.App.LinkPreviews = new(t.App) { Handler = site };
        var here = t.Network.Open("#cats", ConversationKind.Channel);
        t.Network.Handle(new AppleCat.Irc.Session.MessageEvent
        {
            Sender = new("ann", "u", "h"),
            Conversation = "#cats",
            Text = "https://example.org/empty",
            Kind = AppleCat.Irc.Session.MessageKind.Message,
        });
        for (var i = 0; i < 2; i++)
        {
            Assert.True(await Commands.TypedAsync(t.App, here, "/title").WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.Equal("No title found for https://example.org/empty", t.App.Announcer.Last);
        }

        Assert.Null(await t.App.LinkPreviews.LookAsync("https://example.org/empty", null, true).WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Single(site.Asked);
    });

    [Theory]
    [InlineData(408, false)]
    [InlineData(425, false)]
    [InlineData(429, false)]
    [InlineData(500, false)]
    [InlineData(503, false)]
    [InlineData(503, true)]
    [InlineData(599, true)]
    public void A_busy_site_can_be_asked_again(int status, bool byHand) => OneThread.Run(async () =>
    {
        using var site = new Site { Busy = (HttpStatusCode)status };
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        await using var t = new TestApp(clock: clock);
        var links = t.App.LinkPreviews = new(t.App) { Handler = site };
        const string Target = "https://example.org/busy";
        var limit = TimeSpan.FromSeconds(10);
        Task<LinkPreview?> Look() => links.LookAsync(Target, null, false).WaitAsync(limit);
        Assert.Null(await Look());
        Assert.Null(await Look());
        Assert.Single(site.Asked);
        if (byHand)
        {
            var here = t.Network.Open("#cats", ConversationKind.Channel);
            t.Network.Handle(new AppleCat.Irc.Session.MessageEvent
            {
                Sender = new("ann", "u", "h"),
                Conversation = "#cats",
                Text = Target,
                Kind = AppleCat.Irc.Session.MessageKind.Message,
            });
            Assert.True(await Commands.TypedAsync(t.App, here, "/title").WaitAsync(limit));
            Assert.Equal("Title: Cats", t.App.Announcer.Last);
        }
        else
        {
            clock.Advance(TimeSpan.FromMinutes(6));
        }

        Assert.Equal("Cats", (await Look())?.Title);
        Assert.Equal(2, site.Asked.Count);
    });

    [Fact]
    public void Pages_and_pictures_say_what_they_are() => OneThread.Run(async () =>
    {
        using var site = new Site();
        await using var t = new TestApp();
        var links = new LinkPreviews(t.App) { Handler = site };
        async Task<string?> Spoken(string path) => (await links.LookAsync("https://example.org" + path, null, isWithPicture: false))?.Spoken;
        Assert.Equal("title: Feeding & keeping cats, Cat Weekly", await Spoken("/cats"));
        Assert.Equal("title: Feeding & keeping cats, Cat Weekly", await Spoken("/old"));
        Assert.Equal("title: Café", await Spoken("/latin"));
        Assert.Equal("title: Long one", await Spoken("/large"));
        Assert.Equal("picture", await Spoken("/cat.png"));
        var started = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal("title: Deep", await Spoken("/deep"));
        Assert.InRange(started.Elapsed.TotalSeconds, 0, 3);
        Assert.Null(await Spoken("/file.zip"));
        Assert.Null(await Spoken("/none"));
        Assert.Null(await Spoken("/round"));

        // Nobody can have a device at home asked for something.
        Assert.Null(await Spoken("/inside"));
        Assert.DoesNotContain(site.Asked, a => a.Contains("192.168", StringComparison.Ordinal));
        site.Asked.Clear();
        foreach (var inside in new[] { "http://127.0.0.1/cats", "http://[::1]/cats", "http://localhost/cats", "http://printer/cats", "http://[::ffff:10.0.0.1]/cats", "ftp://example.org/cats", "https://ann:pass@example.org/cats" })
        {
            Assert.Null(await links.LookAsync(inside, null, isWithPicture: false));
        }

        Assert.Empty(site.Asked);
        var found = await links.LookAsync("https://example.org/cats", null, isWithPicture: true);
        Assert.Equal(3, found!.Image.Length);
        Assert.Equal("title: Feeding & keeping cats, Cat Weekly, picture: A gray cat", found.Spoken);
    });

    [Fact]
    public void Pictures_can_be_had_without_titles() => OneThread.Run(async () =>
    {
        using var site = new Site();
        await using var t = new TestApp();
        t.App.LinkPreviews = new LinkPreviews(t.App) { Handler = site };
        var a = t.Network.Open("#cats", ConversationKind.Channel);
        ChatLine Said(string text)
        {
            t.Network.Handle(new AppleCat.Irc.Session.MessageEvent { Sender = new("ann", "u", "h"), Conversation = "#cats", Text = text, Kind = AppleCat.Irc.Session.MessageKind.Message });
            return a.Lines[^1];
        }

        Said("https://example.org/cats");
        Assert.Empty(site.Asked);
        t.App.Preferences.ShowsLinkPictures = true;
        var line = Said("see https://example.org/cats");
        await t.Until(() => line.Preview is not null, "the picture");
        Assert.Equal(("", "picture: A gray cat"), (line.Preview!.Title, line.Preview.Spoken));
        var shown = await t.App.LinkPreviews.PictureOfAsync(a, line);
        Assert.Equal(("A gray cat", 3, "https://example.org/cats"), (shown!.Text, shown.Image.Length, shown.Link));

        // A page without a picture has nothing to show then.
        var plain = Said("https://example.org/latin");
        await t.Until(() => site.Asked.Contains("https://example.org/latin"), "the page");
        Assert.Null(plain.Preview);
        Assert.Null(await t.App.LinkPreviews.PictureOfAsync(a, plain));
        Assert.Null(await t.App.LinkPreviews.PictureOfAsync(a, Said("no link")));
    });

    [Fact]
    public void Pointing_at_a_link_shows_its_page_only_when_that_is_wanted_and_safe() => OneThread.Run(async () =>
    {
        using var site = new Site();
        await using var t = new TestApp();
        var links = new LinkPreviews(t.App) { Handler = site };
        var cats = t.Network.Open("#cats", ConversationKind.Channel);
        t.Network.Handle(new AppleCat.Irc.Session.MessageEvent { Sender = new("ann", "u", "h"), Conversation = "#cats", Text = "hi", Kind = AppleCat.Irc.Session.MessageKind.Message });
        var line = cats.Lines[^1];
        const string Link = "https://example.org/cats";
        Assert.Null(await links.CardAsync(cats, line, Link));
        Assert.Empty(site.Asked);
        t.App.Preferences.ShowsLinkCards = true;
        var card = await links.CardAsync(cats, line, Link);
        Assert.Equal(("Feeding & keeping cats", 3), (card!.Title, card.Image.Length));
        var asked = site.Asked.Count;
        Assert.Same(card, await links.CardAsync(cats, line, Link));
        Assert.Equal(asked, site.Asked.Count);

        t.App.Preferences.GuardsLinks = true;
        t.App.Preferences.UnwantedSites = ["example.org"];
        Assert.Null(await links.CardAsync(cats, line, Link));
        Assert.Null(line.Preview);
    });

    [Theory]
    [InlineData("93.184.216.34", true)]
    [InlineData("2606:2800:220:1::1", true)]
    [InlineData("172.32.0.1", true)]
    [InlineData("172.16.0.1", false)]
    [InlineData("100.64.1.1", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("fd00::1", false)]
    [InlineData("fe80::1", false)]
    [InlineData("::ffff:192.168.0.1", false)]
    [InlineData("64:ff9b::7f00:1", false)]
    [InlineData("255.255.255.255", false)]
    public void Only_the_internet_is_asked(string address, bool isPublic) => Assert.Equal(isPublic, LinkPreviews.IsPublic(IPAddress.Parse(address)));

    [Theory]
    [InlineData("2001:db8:1:2::9", true)]
    [InlineData("2001:db8:1:3::9", false)]
    [InlineData("203.0.113.9", true)]
    [InlineData("::ffff:203.0.113.9", true)]
    [InlineData("203.0.113.200", false)]
    [InlineData("8.8.8.8", false)]
    public void Devices_at_home_with_addresses_of_the_internet_are_not_asked(string address, bool isNear) =>
        Assert.Equal(isNear, LinkPreviews.IsNear(IPAddress.Parse(address), [(IPAddress.Parse("2001:db8:1:2::5"), 128), (IPAddress.Parse("203.0.113.5"), 25), (IPAddress.Parse("10.0.0.1"), 0)]));

    [Fact]
    public void New_messages_get_titles_only_when_that_is_wanted() => OneThread.Run(async () =>
    {
        using var site = new Site();
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config("#cats")) { Server = server };
        t.App.LinkPreviews = new(t.App) { Handler = site };
        var connecting = t.Network.ConnectAsync();
        await server.Accept();
        await connecting;
        await server.Expect("JOIN #cats");
        await server.Send(":me!u@h JOIN #cats", ":ann!u@h PRIVMSG #cats :see https://example.org/cats");
        var cats = t.Conversation("#cats");
        await t.Until(() => cats.Lines.Any(l => l.Sender == "ann"), "the message");
        t.App.Current = cats;
        Assert.Empty(site.Asked);

        await Commands.TypedAsync(t.App, cats, "/title");
        await t.Until(() => cats.Lines.Last(l => l.IsChat).Preview is not null, "the title");
        Assert.EndsWith("https://example.org/cats, title: Feeding & keeping cats, Cat Weekly, picture: A gray cat", cats.Lines.Last(l => l.IsChat).Listed.Split(", 1")[0], StringComparison.Ordinal);

        t.App.Preferences.ShowsLinkTitles = true;
        t.Listener.Said.Clear();
        await server.Send(":ann!u@h PRIVMSG #cats :and https://example.org/latin");
        await t.Until(() => t.Listener.Said.Any(s => s.Contains("Title: Café", StringComparison.Ordinal)), "the title is spoken");

        // A network can have it off for itself.
        t.Network.Config.Own["link_titles"] = "off";
        site.Asked.Clear();
        await server.Send(":ann!u@h PRIVMSG #cats :and https://example.org/large", ":ann!u@h PRIVMSG #cats :last");
        await t.Until(() => cats.Lines.Any(l => l.Text == "last"), "the last one");
        Assert.Empty(site.Asked);
    });
}

public sealed class ServerNoticeTests
{
    [Theory]
    [InlineData("*** Notice -- Client connecting: ann (~a@example.org) [192.0.2.1] {users} [Ann]", ServerNoticeKind.Connections)]
    [InlineData("*** Notice -- Client exiting: ann (~a@example.org) [Quit: bye] [192.0.2.1]", ServerNoticeKind.Connections)]
    [InlineData("*** CONNECT: Client connecting on port 6697 (class main): ann!a@example.org (192.0.2.1) [Ann]", ServerNoticeKind.Connections)]
    [InlineData("*** QUIT: Client exiting: ann!a@example.org (192.0.2.1) [bye]", ServerNoticeKind.Connections)]
    [InlineData("*** Notice -- Nick change: From ann to bob [~a@example.org]", ServerNoticeKind.Nicks)]
    [InlineData("*** Notice -- Received KILL message for ann!a@h. From bob Path: s (spam)", ServerNoticeKind.Floods)]
    [InlineData("*** Notice -- Received KILL message for ann!a@h. From bob Path: s (bye)", ServerNoticeKind.Kills)]
    [InlineData("*** Notice -- bob!b@h{bob} added temporary 60 min. K-Line for [*@192.0.2.1] [no]", ServerNoticeKind.Bans)]
    [InlineData("*** XLINE: bob added a timed G-line on *@192.0.2.1, expires in 1h: no", ServerNoticeKind.Bans)]
    [InlineData("*** Notice -- bob (b@h) is now an operator", ServerNoticeKind.Operators)]
    [InlineData("*** Notice -- Possible Flooder ann[a@h] on s target: #cats", ServerNoticeKind.Floods)]
    [InlineData("*** Notice -- Rejecting K-Lined user ann [192.0.2.1]", ServerNoticeKind.Refused)]
    [InlineData("*** Notice -- ann is creating new channel #dogs", ServerNoticeKind.Channels)]
    [InlineData("*** Notice -- Netjoin a.example <-> b.example (3S 20C)", ServerNoticeKind.Links)]
    [InlineData("Your host is running a new version", ServerNoticeKind.Other)]
    public void They_are_told_apart(string text, ServerNoticeKind kind) => Assert.Equal(kind, ServerNotices.KindOf(text));

    [Theory]
    [InlineData("LOCAL_CLIENT_CONNECT", ServerNoticeKind.Connections)]
    [InlineData("REMOTE_CLIENT_DISCONNECT", ServerNoticeKind.Connections)]
    [InlineData("LOCAL_CLIENT_JOIN", ServerNoticeKind.Other)]
    [InlineData("TKL_EXPIRE", ServerNoticeKind.Bans)]
    [InlineData("OPER_FAILED", ServerNoticeKind.Operators)]
    [InlineData("OPEROVERRIDE_KICK", ServerNoticeKind.Operators)]
    [InlineData("LINK_DENIED_AUTH_FAILED", ServerNoticeKind.Links)]
    [InlineData("SPAMFILTER_MATCH", ServerNoticeKind.Floods)]
    [InlineData("SOMETHING_NEW", ServerNoticeKind.Other)]
    public void What_the_server_says_they_are_about_wins(string happened, ServerNoticeKind kind) => Assert.Equal(kind, ServerNotices.KindOf("killed a client connecting", happened));

    [Fact]
    public void Each_kind_goes_where_it_should() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        var connecting = t.Network.ConnectAsync();
        await server.Accept();
        await connecting;
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/set notices_connections window"));
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/set notices_nicks hidden"));
        await server.Send(
            ":s NOTICE * :*** Notice -- Client connecting: ann (~a@example.org) [192.0.2.1] {users} [Ann]",
            ":s NOTICE * :*** Notice -- Nick change: From ann to bob [~a@example.org]",
            ":s NOTICE * :*** Notice -- Client exiting: bob (~a@example.org) [Quit: bye] [192.0.2.1]",
            ":s NOTICE * :Lunch");
        await t.Until(() => t.Network.Server.Lines.Any(l => l.Text == "Lunch"), "the last one");
        Assert.Equal(2, Assert.Single(t.App.Windows, w => w.Name == "Users connecting").Lines.Count(l => l.IsChat));
        Assert.DoesNotContain(t.Network.Server.Lines, l => l.Text.Contains("Client", StringComparison.Ordinal) || l.Text.Contains("Nick change", StringComparison.Ordinal));
    });
}
