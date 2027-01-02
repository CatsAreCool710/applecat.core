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

namespace AppleCat.Core.Tests;

/// <summary>What sites answer to a file or a text, other than its link.</summary>
public sealed class UploadSiteTests
{
    private static async Task<TestApp> Start(ScriptedServer server, Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answers)
    {
        var t = new TestApp(server.Config(), web: new Site(answers)) { Server = server };
        _ = t.Network.ConnectAsync();
        await server.Accept();
        await server.Send(":me!u@h JOIN #a");
        await t.Until(() => t.Network.Find("#a")?.IsIn == true, "in #a");
        t.App.Preferences.UploadSite = "https://paste.example/";
        return t;
    }

    [Fact]
    public void Says_why_when_it_took_too_long_and_not_when_it_was_stopped() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var isSlow = true;
        await using var t = await Start(server, async (_, stop) =>
        {
            // What HttpClient throws when its time is up.
            await Task.Delay(isSlow ? TimeSpan.Zero : Timeout.InfiniteTimeSpan, stop);
            throw new TaskCanceledException("late", new TimeoutException());
        });
        Assert.False(await t.App.Uploads.SendAsync(t.Conversation("#a"), new MemoryStream([1, 2, 3]), "cat.mp4"));
        Assert.Contains(t.Listener.Said, s => s.EndsWith("cat.mp4 wasn't sent. It took longer than 30 minutes", StringComparison.Ordinal));

        t.Listener.Take();
        isSlow = false;
        var sending = t.App.Uploads.SendAsync(t.Conversation("#a"), new MemoryStream([1, 2, 3]), "cat.mp4");
        Assert.True(await Commands.TypedAsync(t.App, t.Conversation("#a"), "/upload stop"));
        Assert.False(await sending);
        Assert.Contains(t.Listener.Said, s => s.EndsWith("cat.mp4 wasn't sent", StringComparison.Ordinal));
    });

    [Fact]
    public void Goes_only_to_the_site_that_was_chosen_and_reads_short_answers() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        List<Uri?> asked = [];
        var answer = () => new HttpResponseMessage();
        await using var t = await Start(server, (request, _) =>
        {
            asked.Add(request.RequestUri);
            return Task.FromResult(answer());
        });
        var where = t.Conversation("#a");
        Func<Task<bool>>[] ways =
        [
            () => t.App.Uploads.SendAsync(where, new MemoryStream([1, 2, 3]), "cat.mp4"),
            () => Paste("https://paste.example/"), () => Paste("privatebin https://paste.example/"), () => Paste("dpaste.com"),
        ];
        foreach (var way in ways)
        {
            foreach (var code in new[] { 301, 302, 303, 307, 308 })
            {
                answer = () => new HttpResponseMessage((HttpStatusCode)code) { Headers = { Location = new Uri("https://other.example/in") }, Content = new StringContent("https://other.example/x1") };
                Assert.False(await way());
                Assert.Contains(t.Listener.Take(), s => s.Contains("wasn't sent", StringComparison.Ordinal) && s.Contains("https://other.example/in", StringComparison.Ordinal));
            }

            answer = () => new HttpResponseMessage(HttpStatusCode.Redirect);
            Assert.False(await way());

            answer = () => new HttpResponseMessage { Content = new StringContent("https://paste.example/x1 " + new string('x', 2_000_000)) };
            Assert.False(await way());
            Assert.Contains(t.Listener.Take(), s => s.Contains("too long to look for the link", StringComparison.Ordinal));
            Assert.Equal(7, asked.Count);
            Assert.DoesNotContain(asked, a => a!.Host == "other.example");
            asked.Clear();
        }

        answer = () => new HttpResponseMessage { Content = new StringContent("https://paste.example/x1") };
        Assert.True(await ways[0]());
        Assert.True(await ways[1]());

        Task<bool> Paste(string site)
        {
            t.App.Preferences.PasteSite = site;
            return t.App.Uploads.PasteAsync(where, "a text");
        }
    });

    private static async Task<string> Written(HttpRequestMessage request)
    {
        var head = string.Join('|', request.Headers.Where(h => h.Key != "User-Agent").Select(h => $"{h.Key}: {string.Join(", ", h.Value)}"));
        var form = Assert.IsType<MultipartFormDataContent>(request.Content);
        List<string> parts = [];
        foreach (var part in form)
        {
            var its = part.Headers.ContentDisposition!;
            parts.Add(its.Name!.Trim('"') + (its.FileName is { } file ? $" is {file.Trim('"')} ({part.Headers.ContentType})" : $"={await part.ReadAsStringAsync()}"));
        }

        return $"{request.Method} {request.RequestUri} [{head}] {string.Join("; ", parts)}";
    }

    [Theory]
    [InlineData("catbox.moe", "", "https://files.catbox.moe/x1.png", "POST https://catbox.moe/user/api.php [] reqtype=fileupload; fileToUpload is cat.png (image/png)", "https://files.catbox.moe/x1.png")]
    [InlineData("catbox.moe", "k1", "https://files.catbox.moe/x1.png", "POST https://catbox.moe/user/api.php [] reqtype=fileupload; userhash=k1; fileToUpload is cat.png (image/png)", "https://files.catbox.moe/x1.png")]
    [InlineData("imgbb.com", "k1", """{"data":{"url_viewer":"https:\/\/ibb.co\/x1","url":"https:\/\/i.ibb.co\/x1\/cat.png"}}""", "POST https://api.imgbb.com/1/upload [] key=k1; image is cat.png (image/png)", "https://i.ibb.co/x1/cat.png")]
    [InlineData("0x0 https://up.example", "", "https://up.example/x1.png\n", "POST https://up.example/ [] file is cat.png (image/png)", "https://up.example/x1.png")]
    [InlineData("Zipline https://up.example/", "k1", """{"files":[{"id":"1","url":"https://up.example/u/x1.png"}]}""", "POST https://up.example/api/upload [Authorization: k1] file is cat.png (image/png)", "https://up.example/u/x1.png")]
    [InlineData("chibisafe https://up.example", "k1", """{"uuid":"1","identifier":"x1","filename":"x1.png"}""", "POST https://up.example/api/v1/upload [x-api-key: k1] file is cat.png (image/png)", "https://up.example/x1.png")]
    [InlineData("xbackbone https://up.example/sub/", "k1", """{"message":"OK","url":"https://up.example/sub/me/x1.png"}""", "POST https://up.example/sub/upload [] token=k1; upload is cat.png (image/png)", "https://up.example/sub/me/x1.png")]
    [InlineData("rustypaste https://up.example", "k1", "https://up.example/x1.png", "POST https://up.example/ [Authorization: k1] file is cat.png (image/png)", "https://up.example/x1.png")]
    [InlineData("linx https://up.example", "k1", """{"direct_url":"https://up.example/selif/x1.png","url":"https://up.example/x1.png"}""", "POST https://up.example/upload [Accept: application/json|X-Requested-With: AppleCat|Linx-Api-Key: k1] file is cat.png (image/png)", "https://up.example/x1.png")]
    public void Knows_how_sites_want_files(string site, string key, string answer, string expected, string link) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var asked = "";
        await using var t = await Start(server, async (request, _) =>
        {
            asked = await Written(request);
            return new() { Content = new StringContent(answer) };
        });
        List<string> links = [];
        t.App.Uploads.Finished += (_, l) => links.Add(l);
        var where = t.Conversation("#a");
        Assert.True(await Commands.TypedAsync(t.App, where, "/set upload_site " + site));
        if (key.Length > 0)
        {
            Assert.True(await Commands.TypedAsync(t.App, where, "/set upload_key " + key));
            Assert.DoesNotContain(t.Listener.Take(), s => s.Contains(key, StringComparison.Ordinal));
        }

        Assert.True(await t.App.Uploads.SendAsync(where, new MemoryStream([1, 2, 3]), "cat.png"), t.App.Announcer.Last);
        Assert.Equal(expected, asked);
        Assert.Equal([link], links);
    });

    [Fact]
    public void The_key_goes_only_to_the_site_it_is_for() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        List<string> asked = [];
        var code = HttpStatusCode.OK;
        await using var t = await Start(server, async (request, _) =>
        {
            asked.Add(await Written(request));
            return new(code) { Content = new StringContent("https://one.example/x1") };
        });
        var where = t.Conversation("#a");
        async Task<string> Type(string text)
        {
            await Commands.TypedAsync(t.App, where, text);
            return t.App.Announcer.Last;
        }

        Task<bool> Send(string name = "cat.png") => t.App.Uploads.SendAsync(where, new MemoryStream([1]), name);

        await Type("/set upload_site none");
        Assert.Equal("Choose the site first, with /set upload_site", await Type("/set upload_key secret-1"));
        await Type("/set upload_site https://one.example/up");
        await Type("/set upload_headers Authorization: Bearer {key}; Accept: text/plain");
        await Type("/set upload_fields expires=24; name={filename}");
        await Type("/set upload_key secret-1");
        Assert.Equal("upload_key: (hidden)", await Type("/set upload_key"));
        Assert.True(await Send());
        Assert.Equal("POST https://one.example/up [Authorization: Bearer secret-1|Accept: text/plain] expires=24; name=cat.png; file is cat.png (image/png)", asked[^1]);
        Assert.DoesNotContain("secret-1", System.Text.Json.JsonSerializer.Serialize(t.App.Settings, SettingsJson.Default.Settings), StringComparison.Ordinal);

        // Another site doesn't get it, and says so when it wants one.
        await Type("/set upload_site https://two.example/up");
        code = HttpStatusCode.Unauthorized;
        Assert.False(await Send());
        Assert.Equal("POST https://two.example/up [Accept: text/plain] expires=24; name=cat.png; file is cat.png (image/png)", asked[^1]);
        Assert.Equal("cat.png wasn't sent. two.example says 401 Unauthorized. It may need a key, which /set upload_key takes", t.App.Announcer.Last);
        await Type("/set upload_key secret-2");
        await Type("/set -clear upload_headers");
        Assert.False(await Send());
        Assert.EndsWith("upload_headers or upload_fields need {key} where the key goes", t.App.Announcer.Last, StringComparison.Ordinal);

        // What can't work isn't tried.
        var before = asked.Count;
        await Type("/set upload_site imgbb.com");
        Assert.False(await Send());
        Assert.Equal("cat.png wasn't sent. imgbb.com needs a key from your account there. /set upload_key takes it", t.App.Announcer.Last);
        await Type("/set upload_key k");
        Assert.False(await Send("cat.mp4"));
        Assert.Equal("cat.mp4 wasn't sent. imgbb.com takes only pictures", t.App.Announcer.Last);
        Assert.Equal(before, asked.Count);

        Assert.Contains("Write {key} for the key in Authorization", await Type("/set upload_headers Authorization: Bearer 1234567890"), StringComparison.Ordinal);
        Assert.Contains("Write {key} for the key in token", await Type("/set upload_fields token=1234567890"), StringComparison.Ordinal);
        Assert.Equal("Content-Length can't be a header here", await Type("/set upload_headers Content-Length: 5"));
        Assert.StartsWith("Type a name, a colon and a value", await Type("/set upload_headers Accept"), StringComparison.Ordinal);
        Assert.Equal("A key has no spaces", await Type("/set upload_key two words"));
        Assert.StartsWith("Type the address of the site after zipline", await Type("/set upload_site zipline"), StringComparison.Ordinal);
        Assert.StartsWith("Type catbox.moe", await Type("/set upload_site http://one.example"), StringComparison.Ordinal);
    });

    [Theory]
    [InlineData("data.url", """{"data":{"url":"https://a.example/1"}}""", "https://a.example/1")]
    [InlineData("$.data[1].url", """{"data":[1,{"url":"https://a.example/1"}]}""", "https://a.example/1")]
    [InlineData("['a b'].url", """{"a b":{"url":"/files/1"}}""", "https://up.example/files/1")]
    [InlineData("https://cdn.example/{json:id}.{json:ext}", """{"id":17,"ext":"png"}""", "https://cdn.example/17.png")]
    [InlineData("{response}/raw", "https://a.example/1\n", "https://a.example/1/raw")]
    [InlineData("data.url", """{"data":{}}""", null)]
    [InlineData("data[3]", """{"data":[1]}""", null)]
    [InlineData("data.url", "<html>", null)]
    [InlineData("data..url]", """{"data":{"url":"https://a.example/1"}}""", null)]
    [InlineData("url", """{"url":"javascript:alert(1)"}""", null)]
    [InlineData("url", """{"url":""}""", null)]
    [InlineData("", """{"status":"ok","url":"https:\/\/a.example\/1"}""", "https://a.example/1")]
    public void Finds_the_link_in_an_answer(string place, string answer, string? link) =>
        Assert.Equal(link, UploadSite.Of(new() { UploadSite = "https://up.example/in", UploadLink = place })!.LinkIn(answer)?.AbsoluteUri);

    [Theory]
    [InlineData("""{"Version":"17.0.0","Name":"Zipline - https://up.example - File","DestinationType":"ImageUploader, TextUploader, FileUploader","RequestMethod":"POST","RequestURL":"https://up.example/api/upload","Headers":{"authorization":"MTcw.abc.def12345","x-zipline-format":"random"},"URL":"{json:files[0].url}","Body":"MultipartFormData","FileFormName":"file"}""",
        "https://up.example/api/upload", "file", "authorization: {key}; x-zipline-format: random", "", "{json:files[0].url}", "MTcw.abc.def12345")]
    [InlineData("""{"Name":"me-ShareX","RequestURL":"https://up.example/upload","Body":"MultipartFormData","Arguments":{"file":"{filename}","text":"{input}","token":"token_12345678"},"FileFormName":"upload","URL":"{json:url}","DeletionURL":"{json:url}/delete/token_12345678"}""",
        "https://up.example/upload", "upload", "", "file={filename}; token={key}", "{json:url}", "token_12345678")]
    [InlineData("""{"RequestType":"POST","RequestURL":"https://up.example/api/v1/upload","Headers":{"Accept":"application/json","Authorization":"Bearer 12\\|abcdefgh1234"},"FileFormName":"file","URL":"$json:data.url$",}""",
        "https://up.example/api/v1/upload", "file", "Accept: application/json; Authorization: Bearer {key}", "", "{json:data.url}", "12|abcdefgh1234")]
    [InlineData("""{"RequestURL":"https://up.example/in","Parameters":{"public":"no no"},"URL":"{json:{response}|link}"}""", "https://up.example/in?public=no%20no", "file", "", "", "{json:link}", "")]
    [InlineData("""{"RequestURL":"https://up.example/in"}""", "https://up.example/in", "file", "", "", "", "")]
    public void Reads_ShareX_files(string json, string address, string field, string headers, string fields, string link, string key)
    {
        var site = ShareXSite.Read(json);
        Assert.Equal((address, field, headers, fields, link, key), (site.Address, site.Field, site.Headers, site.Fields, site.Link, site.Key));
        if (key.Length > 0)
        {
            Assert.DoesNotContain(key, site.Says, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("not json", "This isn't a ShareX file")]
    [InlineData("[]", "This isn't a ShareX file")]
    [InlineData("""{"RequestURL":"\ud800"}""", "This isn't a ShareX file")]
    [InlineData("""{"RequestURL":"https://up.example/","FileFormName":"a\r\nb"}""", "no form can have")]
    [InlineData("{}", "doesn't start with https://")]
    [InlineData("""{"RequestURL":"http://up.example/"}""", "doesn't start with https://")]
    [InlineData("""{"RequestURL":"https://me:pass@up.example/"}""", "doesn't start with https://")]
    [InlineData("""{"DestinationType":"URLShortener","RequestURL":"https://up.example/"}""", "something else than sending files")]
    [InlineData("""{"RequestMethod":"PUT","RequestURL":"https://up.example/"}""", "only sends with POST")]
    [InlineData("""{"Body":"Binary","RequestURL":"https://up.example/"}""", "as web forms send them")]
    [InlineData("""{"RequestURL":"https://up.example/?key=1234567890"}""", "key in the web address")]
    [InlineData("""{"RequestURL":"https://up.example/","Parameters":{"token":"1234567890"}}""", "key in the web address")]
    [InlineData("""{"RequestURL":"https://up.example/","Headers":{"X-Key":"1234567890","X-Token":"0987654321"}}""", "two keys")]
    [InlineData("""{"RequestURL":"https://up.example/","Headers":{"Host":"other.example"}}""", "Host can't be a header")]
    [InlineData("""{"RequestURL":"https://up.example/","Arguments":{"a":"1;2"}}""", "a ; in its Arguments")]
    [InlineData("""{"RequestURL":"https://up.example/","Arguments":{"a":"{prompt:Name}"}}""", "doesn't know {prompt:Name}")]
    [InlineData("""{"RequestURL":"https://up.example/","URL":"{regex:a(.)}"}""", "doesn't know {regex:a(.)}")]
    public void Says_why_a_ShareX_file_is_no_use(string json, string why) =>
        Assert.Contains(why, Assert.Throws<InvalidDataException>(() => ShareXSite.Read(json)).Message, StringComparison.Ordinal);

    [Fact]
    public void Takes_a_site_from_a_ShareX_file_once_the_user_agrees() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var asked = "";
        await using var t = await Start(server, async (request, _) =>
        {
            asked = await Written(request);
            return new() { Content = new StringContent("""{"files":[{"url":"https://up.example/u/x1.png"}]}""") };
        });
        var where = t.Conversation("#a");
        var file = Path.Combine(Directory.CreateDirectory(t.App.DataFolder!).FullName, "my site.sxcu");
        await File.WriteAllTextAsync(file, """{"Name":"Mine","RequestURL":"https://up.example/api/upload","Headers":{"authorization":"abcdefgh12345"},"URL":"{json:files[0].url}"}""", TestContext.Current.CancellationToken);
        Assert.True(await Commands.TypedAsync(t.App, where, $"/upload -import \"{file}\""));
        Assert.Equal($"Mine sends your files to https://up.example/api/upload, with a key. To use it, type /upload -import -yes {file}", t.App.Announcer.Last);
        Assert.Equal("https://paste.example/", t.App.Preferences.UploadSite);
        Assert.True(await Commands.TypedAsync(t.App, where, $"/upload -import -yes {file}"));
        Assert.Equal("Your upload site is up.example now. Its key is kept with your passwords, so you can delete the file", t.App.Announcer.Last);
        Assert.DoesNotContain("abcdefgh12345", t.App.Preferences.UploadHeaders, StringComparison.Ordinal);
        Assert.True(await t.App.Uploads.SendAsync(where, new MemoryStream([1]), "cat.png"));
        Assert.Equal("POST https://up.example/api/upload [Authorization: abcdefgh12345] file is cat.png (image/png)", asked);

        await File.WriteAllTextAsync(file, new string(' ', 200_000), TestContext.Current.CancellationToken);
        await Commands.TypedAsync(t.App, where, $"/upload -import {file}");
        Assert.Equal("This is too long for a ShareX file", t.App.Announcer.Last);
    });

    [Fact]
    public void Files_go_to_the_site_first_when_wanted() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config(), web: new Site((_, _) => Task.FromResult(new HttpResponseMessage { Content = new StringContent("https://paste.example/x1") }))) { Server = server };
        _ = t.Network.ConnectAsync();
        await server.Accept(tokens: "soju.im/FILEHOST=https://files.example/up ");
        await t.Until(() => t.Network.CanUpload, "the server takes files");
        t.App.Preferences.UploadSite = "https://paste.example/";
        Assert.Equal(t.Network.Title, t.App.Uploads.Place(t.Network));
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/set upload_prefer_site on"));
        Assert.Equal("paste.example", t.App.Uploads.Place(t.Network));
        Assert.True(await t.App.Uploads.SendAsync(t.Network.Server, new MemoryStream([1]), "cat.png"));
    });

    [Fact]
    public void The_real_client_does_not_go_on_to_another_address() => OneThread.Run(async () =>
    {
        var stop = TestContext.Current.CancellationToken;
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        await using var app = new TestApp();
        using var own = new SocketsHttpHandler();
        using var web = app.App.Uploads.Web(app.Network, own);
        using var content = new StringContent("secret");
        var sending = web.PostAsync(new Uri($"http://127.0.0.1:{port}/"), content, stop);
        using (var connection = await listener.AcceptTcpClientAsync(stop))
        {
            await using var stream = connection.GetStream();
            _ = await stream.ReadAsync(new byte[4096], stop);
            await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes($"HTTP/1.1 307 On\r\nLocation: http://127.0.0.1:{port}/other\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"), stop);
            await stream.FlushAsync(stop);

            // Otherwise it would come back for the other address.
            var next = listener.AcceptTcpClientAsync(stop).AsTask();
            Assert.Same(sending, await Task.WhenAny(sending, next));
            using var answer = await sending;
            Assert.Equal(HttpStatusCode.TemporaryRedirect, answer.StatusCode);
        }
    });

    private sealed class Site(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answers) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => answers(request, cancellationToken);
    }
}
