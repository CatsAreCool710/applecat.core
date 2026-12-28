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

namespace AppleCat.Core.Tests;

public sealed class PasteGuardTests
{
    private static string Lines(int count) => string.Join('\n', Enumerable.Range(1, count).Select(i => $"line {i}"));

    [Fact]
    public void Asks_by_how_many_messages_it_makes() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var here = t.Network.OpenChat("ann");
        Assert.Null(PasteGuard.Asks(here, Lines(4)));
        Assert.Equal(5, PasteGuard.Asks(here, Lines(5)));

        // Blank lines aren't sent, and one long line is many messages.
        Assert.Null(PasteGuard.Asks(here, "a\n\n\n\n\n\nb\n"));
        Assert.True(PasteGuard.Asks(here, string.Join(' ', Enumerable.Repeat("meow", 700))) >= 8);
        Assert.Equal(6, PasteGuard.Asks(here, "/me " + Lines(6)));
        t.App.Preferences.PasteAsksFrom = 0;
        Assert.Null(PasteGuard.Asks(here, Lines(500)));
    });

    [Fact]
    public void Tells_how_long_it_takes()
    {
        var pieces = Lines(40).Split('\n');
        Assert.InRange(PasteGuard.Wait(Irc.Net.SendPace.Usual, pieces).TotalSeconds, 75, 90);
        Assert.Equal(TimeSpan.Zero, PasteGuard.Wait(Irc.Net.SendPace.Usual, pieces[..4]));
        Assert.Equal(TimeSpan.Zero, PasteGuard.Wait(Irc.Net.SendPace.None, pieces));
    }

    [Fact]
    public void Offers_only_what_makes_sense() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        _ = t.Network.ConnectAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");
        var here = t.Network.OpenChat("ann");
        t.App.Preferences.PasteSite = PasteSite.None;
        PasteChoice[] Of(string text) => [.. PasteGuard.Choices(here, text).Select(c => c.Choice)];
        Assert.Equal([PasteChoice.InOneLine, PasteChoice.AsItIs], Of(Lines(5)));
        Assert.Equal([PasteChoice.AsItIs], Of(new string('a', 3000)));
        Assert.Equal("Send it as 5 messages", PasteGuard.Choices(here, Lines(5))[^1].Text);
        Assert.Equal("Send 40 messages to ann", PasteGuard.Question(here, Lines(40), 40));

        t.App.Preferences.UploadSite = "https://files.example/up";
        Assert.Equal([PasteChoice.Upload, PasteChoice.InOneLine, PasteChoice.AsItIs], Of(Lines(5)));
        Assert.Equal("Upload it to files.example as a text file, and send the link", PasteGuard.Choices(here, Lines(5))[0].Text);
        Assert.Equal([PasteChoice.InOneLine, PasteChoice.AsItIs], Of("/me " + Lines(5)));

        // Others can read what is on a paste site, so it is never the first.
        t.App.Preferences.PasteSite = "dpaste.org";
        t.App.Preferences.PasteDays = 8;
        Assert.Equal([PasteChoice.Upload, PasteChoice.InOneLine, PasteChoice.AsItIs, PasteChoice.Site], Of(Lines(5)));
        Assert.Equal("Put it on dpaste.org for 30 days, and send the link. Anyone who has the link can read it", PasteGuard.Choices(here, Lines(5))[^1].Text);
        Assert.Null(PasteGuard.Usual(here, Lines(5)));
        t.App.Preferences.LongPaste = LongPaste.PasteSite;
        Assert.Equal(PasteChoice.Site, PasteGuard.Usual(here, Lines(5)));
        Assert.Null(PasteGuard.Usual(here, "/me " + Lines(5)));

        // The file would be there without the encryption.
        Assert.True(Commands.SetKey(t.Network, "ann", "correct-horse"));
        Assert.Equal([PasteChoice.InOneLine, PasteChoice.AsItIs], Of(Lines(5)));
    });

    [Theory]
    [InlineData("dpaste.com", "https://dpaste.com/api/v2/", "content=cats+%26%0Adogs&expiry_days=7")]
    [InlineData("dpaste.org", "https://dpaste.org/api/", "content=cats+%26%0Adogs&format=url&expires=604800")]
    [InlineData("paste.rs", "https://paste.rs/", "cats &\ndogs")]
    [InlineData("https://paste.example/new", "https://paste.example/new", "content=cats+%26%0Adogs")]
    public void Puts_a_text_on_a_paste_site(string site, string address, string sent) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var web = new Site();
        await using var t = new TestApp(server.Config(), web: web) { Server = server };
        _ = t.Network.ConnectAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/set paste_site " + site));
        Assert.True(await t.App.Uploads.PasteAsync(t.Network.OpenChat("ann"), "cats &\r\ndogs"));
        Assert.Equal((address, sent), (web.Address, web.Got));
        Assert.Equal("PRIVMSG ann https://p.example/x1", await server.Expect("PRIVMSG"));

        // Only a part of it is there.
        web.Says = System.Net.HttpStatusCode.PartialContent;
        Assert.False(await t.App.Uploads.PasteAsync(t.Network.OpenChat("ann"), "cats"));
        web.Says = System.Net.HttpStatusCode.TooManyRequests;
        Assert.False(await t.App.Uploads.PasteAsync(t.Network.OpenChat("ann"), "cats"));
    });

    [Theory]
    [InlineData("http://paste.example", false)]
    [InlineData("paste.example", false)]
    [InlineData("none", true)]
    [InlineData("", true)]
    public void Only_a_safe_address_is_a_paste_site(string typed, bool isGood)
    {
        Assert.Equal(isGood, PasteSite.WhyNot(typed) is null);
        Assert.Null(PasteSite.Of(new Preferences { PasteSite = typed }));
    }

    private sealed class Site : HttpMessageHandler
    {
        public string Got { get; private set; } = "";

        public string Address { get; private set; } = "";

        public System.Net.HttpStatusCode Says { get; set; } = System.Net.HttpStatusCode.Created;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Contains("AppleCat", request.Headers.UserAgent.ToString(), StringComparison.Ordinal);
            (Got, Address) = (await request.Content!.ReadAsStringAsync(cancellationToken), request.RequestUri!.AbsoluteUri);
            return new(Says) { Content = new StringContent("https://p.example/x1\n") };
        }
    }
}
