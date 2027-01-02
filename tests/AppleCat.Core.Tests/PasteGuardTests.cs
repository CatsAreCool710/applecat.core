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

    private sealed class SlowSite : HttpMessageHandler
    {
        public TaskCompletionSource Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Ready.Task.WaitAsync(TimeSpan.FromSeconds(40), cancellationToken);
            return new(System.Net.HttpStatusCode.Created) { Content = new StringContent("https://p.example/x1") };
        }
    }

    private sealed class Saved : IDisposable
    {
        private readonly string _folder = Directory.CreateTempSubdirectory("applecat-paste-").FullName;

        public SettingsStore Store => new(_folder);

        public string FileName => Path.Combine(_folder, "settings.json");

        public ChatApp Open(HttpMessageHandler site, Settings settings) =>
            new(settings, Store, new MemorySecretStore(), new Irc.Net.MemorySecurePromiseStore(), new HistoryStore(null), new Listener())
            {
                DataFolder = _folder,
                UsualLogFolder = _folder,
                MayCheckForUpdates = false,
                IsActive = true,
                WebHandler = site,
                Pace = Irc.Net.SendPace.None,
            };

        public void Dispose() => Directory.Delete(_folder, recursive: true);
    }

    [Theory]
    [InlineData(false, "")]
    [InlineData(true, "")]
    [InlineData(false, "next")]
    [InlineData(true, "next")]
    public void A_text_still_on_its_way_returns_after_a_restart(bool asFile, string next) => OneThread.Run(async () =>
    {
        using var saved = new Saved();
        using var server = new ScriptedServer();
        using var site = new SlowSite();
        var config = server.Config();
        config.ConnectAtStart = false;
        var texts = new List<Task<bool>>();
        try
        {
            await using var app = saved.Open(site, new Settings { Networks = [config] });
            app.Preferences.UserModes = "+i";
            app.Preferences.UploadSite = "https://files.example/up";
            app.Preferences.PasteSite = "paste.rs";
            app.Uploads.Finished += (_, _) => { };
            var network = app.Networks[0];
            try
            {
                await network.ConnectAsync();
                await server.Accept();
                await server.Expect("MODE me +i");
                var ann = network.OpenChat("ann");
                texts.Add(asFile ? app.Uploads.SendTextAsync(ann, Lines(8)) : app.Uploads.PasteAsync(ann, Lines(8)));
                if (next.Length > 0)
                {
                    texts.Add(app.Uploads.PasteAsync(ann, "second"));
                    ann.Draft = next;
                    ann.IsDraftTyped = true;
                }

                Assert.Equal(texts.Count, app.Uploads.Running.Count);
                Assert.Null(await app.SaveNowAsync());
                Assert.Equal(next, ann.Draft);
            }
            finally
            {
                server.Hang();
            }
        }
        finally
        {
            site.Ready.SetResult();
            await Task.WhenAll(texts);
        }

        await using var again = saved.Open(site, saved.Store.Load());
        var draft = again.Networks[0].OpenChat("ann");
        Assert.Equal(next.Length == 0 ? Lines(8) : Lines(8) + "\nsecond\nnext", draft.Draft);
        Assert.False(draft.IsDraftTyped);
    });

    [Fact]
    public void Only_texts_that_cannot_be_saved_need_a_question_when_closing() => OneThread.Run(async () =>
    {
        using var saved = new Saved();
        using var site = new SlowSite();
        await using var app = saved.Open(site, new Settings { Networks = [new NetworkConfig { Name = "Net", ConnectAtStart = false }] });
        app.Preferences.PasteSite = "paste.rs";
        app.Uploads.Finished += (_, _) => { };
        var network = app.Networks[0];
        var ann = network.OpenChat("ann");
        ann.IsKept = false;
        var bob = network.OpenChat("bob");
        var first = app.Uploads.PasteAsync(ann, Lines(5));
        var second = app.Uploads.PasteAsync(bob, "keep this");
        try
        {
            Assert.Same(ann, Assert.Single(app.Uploads.UnsavedTexts).Where);
            Assert.Equal("If AppleCat closes now, this is cut off: a long text for ann. Close anyway?", app.WhatClosingCutsOff());
            Assert.Null(await app.SaveNowAsync());
            Assert.DoesNotContain("line 1", await File.ReadAllTextAsync(saved.FileName, TestContext.Current.CancellationToken), StringComparison.Ordinal);
            Assert.Equal("keep this", saved.Store.Load().Networks[0].Conversations.Single(c => c.Name == "bob").Draft);
            Assert.Null(await app.RemoveNetworkAsync(network, forgetsHistory: false));
            Assert.Equal(2, app.Uploads.UnsavedTexts.Count);
            Assert.Null(await app.SaveNowAsync());
            Assert.DoesNotContain("keep this", await File.ReadAllTextAsync(saved.FileName, TestContext.Current.CancellationToken), StringComparison.Ordinal);
        }
        finally
        {
            site.Ready.SetResult();
            await Task.WhenAll(first, second);
        }

        Assert.Empty(app.Uploads.UnsavedTexts);
    });

    [Fact]
    public void A_text_is_only_in_the_saved_draft_until_it_arrives() => OneThread.Run(async () =>
    {
        using var saved = new Saved();
        using var site = new SlowSite();
        await using var app = saved.Open(site, new Settings { Networks = [new NetworkConfig { Name = "Net", ConnectAtStart = false }] });
        app.Preferences.PasteSite = "paste.rs";
        app.Uploads.Finished += (_, _) => { };
        var network = app.Networks[0];
        var ann = network.OpenChat("ann");
        var sending = app.Uploads.PasteAsync(ann, Lines(5));
        try
        {
            var changed = network.Config.Copy();
            changed.Name = "Other";
            app.ChangeNetwork(network, changed);
            Assert.Null(await app.SaveNowAsync());
            Assert.Equal(Lines(5), saved.Store.Load().Networks[0].Conversations.Single(c => c.Name == "ann").Draft);
            await network.CloseAsync(ann);
            var back = network.OpenChat("ann");
            Assert.Empty(back.Draft);
            back.Draft = "next";
            Assert.Null(await app.SaveNowAsync());
            Assert.Equal(Lines(5) + "\nnext", saved.Store.Load().Networks[0].Conversations.Single(c => c.Name == "ann").Draft);
        }
        finally
        {
            site.Ready.SetResult();
            await sending;
        }

        Assert.True(await sending);
        Assert.Null(await app.SaveNowAsync());
        Assert.Equal("next", saved.Store.Load().Networks[0].Conversations.Single(c => c.Name == "ann").Draft);
    });

    [Theory]
    [InlineData("utf8")]
    [InlineData("windows-1252")]
    [InlineData("\"utf-8\"")]
    [InlineData("another-encoding")]
    public void An_unusual_name_for_an_encoding_still_gives_the_link(string encoding) => OneThread.Run(async () =>
    {
        using var site = new Site { EncodingName = encoding };
        await using var t = new TestApp(web: site);
        t.App.Preferences.PasteSite = "paste.rs";
        string? link = null;
        t.App.Uploads.Finished += (_, text) => link = text;
        Assert.True(await t.App.Uploads.PasteAsync(t.Network.OpenChat("ann"), Lines(6)));
        Assert.Equal("https://p.example/x1", link);
    });

    [Fact]
    public void An_unexpected_failure_is_reported_and_the_text_was_not_sent() => OneThread.Run(async () =>
    {
        using var site = new Site { Fails = true };
        await using var t = new TestApp(web: site);
        t.App.Preferences.PasteSite = "paste.rs";
        Assert.False(await t.App.Uploads.PasteAsync(t.Network.OpenChat("ann"), Lines(5)));
        Assert.Equal("no reply", Assert.Single(t.Failures).Message);
        t.Failures.Clear();
        Assert.Contains("wasn't sent", t.App.Announcer.Last, StringComparison.Ordinal);
        Assert.Empty(t.App.Uploads.Running);
    });

    private sealed class Pictures : HttpMessageHandler
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Finish { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var form = await request.Content!.ReadAsStringAsync(cancellationToken);
            Assert.DoesNotContain("black cat", form, StringComparison.Ordinal);
            Assert.DoesNotContain("white dog", form, StringComparison.Ordinal);
            var first = form.Contains("first.png", StringComparison.Ordinal);
            if (first)
            {
                Started.SetResult();
                await Finish.Task.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken);
            }

            return new(System.Net.HttpStatusCode.Created) { Content = new StringContent(first ? "https://files.example/1" : "https://files.example/2") };
        }
    }

    [Theory]
    [InlineData(false, "A black cat", "A black cat https://files.example/1")]
    [InlineData(true, "A black cat", "A black cat https://files.example/1")]
    [InlineData(false, "", "https://files.example/1")]
    public void Each_picture_keeps_its_description_with_its_link(bool closed, string description, string expected) => OneThread.Run(async () =>
    {
        using var site = new Pictures();
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config(), web: site) { Server = server };
        t.App.Preferences.UserModes = "+i";
        t.App.Preferences.UploadSite = "https://files.example/up";
        t.App.Preferences.CleansPictures = false;
        var connecting = t.Network.ConnectAsync();
        await server.Accept();
        await server.Expect("MODE me +i");
        await connecting;
        var ann = t.Network.OpenChat("ann");
        var texts = new List<string>();
        t.App.Uploads.Finished += (_, text) => texts.Add(text);
        var file = Path.Combine(Directory.CreateDirectory(t.App.DataFolder).FullName, "second.png");
        await File.WriteAllTextAsync(file, "second", TestContext.Current.CancellationToken);
        var first = t.App.Uploads.SendAsync(ann, new MemoryStream([1]), "first.png", description);
        try
        {
            await site.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.True(await t.App.Uploads.SendFileAsync(ann, file, "A white dog"));
            Assert.Single(texts);
            if (closed)
            {
                await t.Network.CloseAsync(ann);
            }
        }
        finally
        {
            site.Finish.SetResult();
            await first;
        }

        Assert.True(await first);
        if (closed)
        {
            Assert.Contains(t.Network.Server.Lines, l => l.Text.Contains(expected, StringComparison.Ordinal));
            Assert.Contains(expected, t.App.Announcer.Last, StringComparison.Ordinal);
            Assert.Equal("A white dog https://files.example/2", Assert.Single(texts));
        }
        else
        {
            Assert.Equal(["A white dog https://files.example/2", expected], texts);
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_link_is_told_in_a_buffer_that_is_still_there(bool removesNetwork) => OneThread.Run(async () =>
    {
        using var site = new SlowSite();
        await using var t = new TestApp(web: site);
        var network = t.Network;
        var other = t.App.AddNetwork(new NetworkConfig { Name = "Other", ConnectAtStart = false });
        t.App.Current = other.Server;
        t.App.Preferences.PasteSite = "paste.rs";
        var ann = network.OpenChat("ann");
        var shown = false;
        t.App.Uploads.Finished += (_, _) => shown = true;
        var sending = t.App.Uploads.PasteAsync(ann, Lines(5));
        try
        {
            if (removesNetwork)
            {
                Assert.Null(await t.App.RemoveNetworkAsync(network, forgetsHistory: false));
            }
            else
            {
                await network.CloseAsync(ann);
            }
        }
        finally
        {
            site.Ready.SetResult();
            await sending;
        }

        Assert.True(await sending);
        Assert.False(shown);
        var target = removesNetwork ? other.Server : network.Server;
        Assert.Contains(target.Lines, l => l.Text.Contains("https://p.example/x1", StringComparison.Ordinal));
        Assert.Contains("https://p.example/x1", t.App.Announcer.Last, StringComparison.Ordinal);
        Assert.Same(other.Server, t.App.Current);
    });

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

        Assert.False(t.Network.CanSendFiles);
        t.App.Preferences.UploadSite = "https://files.example/up";
        Assert.True(t.Network.CanSendFiles);
        Assert.Equal("files.example", t.App.Uploads.Place(t.Network));
        t.App.KeepUnsent(here, Lines(5));
        Assert.Equal(Lines(5), t.App.SentFrom(here)[^1]);
        Assert.Contains(here.Lines, l => l.Text == "Your long text is kept. The Up key brings it back");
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
    [InlineData("privatebin.net", "https://privatebin.net/", "https://privatebin.net/?ab12#")]
    [InlineData("privatebin https://bin.example/paste/", "https://bin.example/paste/", "https://bin.example/paste/?ab12#")]
    public void PrivateBin_gets_only_what_it_cannot_read(string site, string address, string start) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var web = new Site { Answer = "{\"status\":0,\"id\":\"ab12\",\"url\":\"/?ab12\",\"deletetoken\":\"x\"}", EncodingName = "utf8" };
        await using var t = new TestApp(server.Config(), web: web) { Server = server };
        _ = t.Network.ConnectAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/set paste_site " + site));
        Assert.Contains(PasteGuard.Choices(t.Network.OpenChat("ann"), Lines(5)), c => c.Text.Contains("for 7 days, encrypted, and send the link", StringComparison.Ordinal));
        Assert.True(await t.App.Uploads.PasteAsync(t.Network.OpenChat("ann"), "cats é"));
        Assert.Equal(address, web.Address);
        Assert.DoesNotContain("cats", web.Got, StringComparison.Ordinal);
        var link = (await server.Expect("PRIVMSG"))["PRIVMSG ann ".Length..];
        Assert.StartsWith(start, link, StringComparison.Ordinal);
        Assert.DoesNotContain(link[start.Length..], web.Got, StringComparison.Ordinal);
        Assert.Equal("{\"paste\":\"cats \\u00E9\"}", Decrypt(web.Got, link[start.Length..]));

        web.Answer = "{\"status\":1,\"message\":\"Please wait 10 seconds\"}";
        Assert.False(await t.App.Uploads.PasteAsync(t.Network.OpenChat("ann"), "cats"));
        Assert.Contains(t.Listener.Said, s => s.Contains("says: Please wait 10 seconds", StringComparison.Ordinal));
        web.Answer = "<html>";
        Assert.False(await t.App.Uploads.PasteAsync(t.Network.OpenChat("ann"), "cats"));
    });

    /// <summary>As the site's page does it in a browser, with the key from the link.</summary>
    private static string Decrypt(string got, string key)
    {
        const string Digits = "123456789ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz";
        var secret = key.Aggregate(System.Numerics.BigInteger.Zero, (sum, c) => (sum * 58) + Digits.IndexOf(c, StringComparison.Ordinal)).ToByteArray(isUnsigned: true, isBigEndian: true);
        secret = [.. new byte[32 - secret.Length], .. secret];
        using var json = System.Text.Json.JsonDocument.Parse(got);
        var about = json.RootElement.GetProperty("adata");
        var how = about[0];
        Assert.Equal("1week", json.RootElement.GetProperty("meta").GetProperty("expire").GetString());
        var hidden = json.RootElement.GetProperty("ct").GetBytesFromBase64();
        var plain = new byte[hidden.Length - 16];
        using var cipher = new System.Security.Cryptography.AesGcm(System.Security.Cryptography.Rfc2898DeriveBytes.Pbkdf2(
            secret, how[1].GetBytesFromBase64(), how[2].GetInt32(), System.Security.Cryptography.HashAlgorithmName.SHA256, 32), 16);
        cipher.Decrypt(how[0].GetBytesFromBase64(), hidden.AsSpan(..^16), hidden.AsSpan(^16..), plain, System.Text.Encoding.UTF8.GetBytes(about.GetRawText()));
        return System.Text.Encoding.UTF8.GetString(plain);
    }

    [Fact]
    public void A_key_in_a_link_keeps_its_zeros()
    {
        Assert.Equal("112", PrivateBin.Base58([0, 0, 1]));
        Assert.Equal("StV1DL6CwTryKyV", PrivateBin.Base58("hello world"u8));
    }

    [Fact]
    public void Pastebin_needs_a_key() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var web = new Site();
        await using var t = new TestApp(server.Config(), web: web) { Server = server };
        _ = t.Network.ConnectAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");
        var ann = t.Network.OpenChat("ann");
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/set paste_site pastebin.com"));
        Assert.False(await t.App.Uploads.PasteAsync(ann, "cats"));
        Assert.Equal("", web.Got);
        Assert.DoesNotContain(PasteGuard.Choices(ann, Lines(5)), c => c.Choice == PasteChoice.Site);

        // A chat that is about to be encrypted offers no site either.
        t.App.Preferences.PasteSite = "dpaste.org";
        Assert.Contains(PasteGuard.Choices(ann, Lines(5)), c => c.Choice == PasteChoice.Site);
        if (await Commands.TypedAsync(t.App, ann, "/otr init"))
        {
            Assert.Equal(OtrState.Waiting, t.Network.Otr.StateOf("ann"));
            Assert.DoesNotContain(PasteGuard.Choices(ann, Lines(5)), c => c.Choice == PasteChoice.Site);
            await Commands.TypedAsync(t.App, ann, "/otr finish");
        }

        t.App.Preferences.PasteSite = "pastebin.com";

        const string Typed = "/set paste_key made-up-key";
        Assert.True(Commands.HasSecret(t.App, t.Network.Server, Typed));
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, Typed));
        Assert.DoesNotContain(t.Listener.Said, s => s.Contains("made-up-key", StringComparison.Ordinal));
        Assert.True(await t.App.Uploads.PasteAsync(ann, "cats"));
        Assert.Equal("https://pastebin.com/api/api_post.php", web.Address);
        Assert.Equal("api_dev_key=made-up-key&api_option=paste&api_paste_private=1&api_paste_expire_date=1W&api_paste_code=cats", web.Got);

        web.Answer = "Bad API request, invalid api_dev_key";
        Assert.False(await t.App.Uploads.PasteAsync(ann, "cats"));
        Assert.Contains(t.Listener.Said, s => s.Contains("pastebin.com says: invalid api_dev_key", StringComparison.Ordinal));
    });

    [Fact]
    public void Long_messages_get_marks() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        _ = t.Network.ConnectAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/set split_line_end ..."));
        Assert.False(await Commands.TypedAsync(t.App, t.Network.Server, "/set split_line_start much too long"));
        t.App.Tick();
        Assert.True(await t.Network.SayAsync(t.Network.OpenChat("ann"), string.Join(' ', Enumerable.Range(1000, 150))));
        Assert.EndsWith("...", await server.Expect("PRIVMSG"), StringComparison.Ordinal);
        Assert.EndsWith(" 1149", await server.Expect("PRIVMSG"), StringComparison.Ordinal);
    });

    [Theory]
    [InlineData("privatebin", false)]
    [InlineData("privatebin http://bin.example", false)]
    [InlineData("http://paste.example", false)]
    [InlineData("paste.example", false)]
    [InlineData("none", true)]
    [InlineData("", true)]
    public void Only_a_safe_address_is_a_paste_site(string typed, bool isGood)
    {
        Assert.Equal(isGood, PasteSite.WhyNot(typed) is null);
        Assert.Null(PasteSite.Of(new Preferences { PasteSite = typed }, "key"));
    }

    private sealed class Site : HttpMessageHandler
    {
        public string Answer { get; set; } = "https://p.example/x1\n";

        public string? EncodingName { get; set; }

        public bool Fails { get; set; }

        public string Got { get; private set; } = "";

        public string Address { get; private set; } = "";

        public System.Net.HttpStatusCode Says { get; set; } = System.Net.HttpStatusCode.Created;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Contains("AppleCat", request.Headers.UserAgent.ToString(), StringComparison.Ordinal);
            (Got, Address) = (await request.Content!.ReadAsStringAsync(cancellationToken), request.RequestUri!.AbsoluteUri);
            if (Fails)
            {
                throw new InvalidOperationException("no reply");
            }

            var content = new StringContent(Answer);
            if (EncodingName is not null)
            {
                content.Headers.ContentType!.CharSet = EncodingName;
            }

            return new(Says) { Content = content };
        }
    }
}
