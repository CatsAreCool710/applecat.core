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
