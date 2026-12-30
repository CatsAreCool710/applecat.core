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

/// <summary>What a script says to one site isn't said to the next that its answer leads to.</summary>
public sealed class RedirectTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("applecat-redirect-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static Task<bool> Type(TestApp t, string text) => Commands.TypedAsync(t.App, t.Network.Server, text);

    private static string Last(TestApp t) => t.Network.Server.Lines is [.., var last] ? last.Text : "";

    private void Write(string source) => File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(_folder, "scripts")).FullName, "ask.js"), source);

    /// <summary>Sites that lead to each other, and note which headers they got.</summary>
    private sealed class Sites : HttpMessageHandler
    {
        public List<string> Got { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var address = request.RequestUri!;
            Got.Add($"{request.Method} {address} {(request.Headers.TryGetValues("X-Key", out var key) ? key.Single() : "-")} {(request.Headers.Contains("Authorization") ? "login" : "-")} {request.Content?.Headers.ContentType?.MediaType ?? "-"}");
            var to = System.Web.HttpUtility.ParseQueryString(address.Query)["to"];
            var answer = new HttpResponseMessage(to is null ? HttpStatusCode.OK : address.AbsolutePath == "/307" ? HttpStatusCode.TemporaryRedirect : HttpStatusCode.Found) { Content = new StringContent("done") };
            answer.Headers.Location = to is null ? null : new Uri(to, UriKind.RelativeOrAbsolute);
            return Task.FromResult(answer);
        }
    }

    [Theory]
    [InlineData("https://a.example/302?to=/next", "GET https://a.example/next key login -")]
    [InlineData("http://a.example/302?to=https://A.example/next", "GET https://a.example/next key login -")]
    [InlineData("https://a.example/302?to=https://b.example/next", "GET https://b.example/next - - -")]
    [InlineData("https://a.example/302?to=https://sub.a.example/next", "GET https://sub.a.example/next - - -")]
    [InlineData("https://a.example/302?to=https://a.example:8443/next", "GET https://a.example:8443/next - - -")]
    [InlineData("https://a.example/307?to=https://b.example/next", "POST https://b.example/next - - text/csv")]
    [InlineData("https://a.example/302?to=http://a.example/next", null)]
    [InlineData("https://a.example/302?to=file:///c:/x", null)]
    public void A_key_goes_to_no_other_site(string address, string? then) => OneThread.Run(async () =>
    {
        var sites = new Sites();
        await using var t = new TestApp(folder: _folder, web: sites);
        Write($$"""applecat.command("ask", async (text, where) => where.print((await fetch("{{address}}", { method: "POST", body: "a", headers: { "X-Key": "key", Authorization: "login", "Content-Type": "text/csv" } })).url));""");
        Assert.Null(t.App.Extensions.Load("ask", isPlugin: false));
        Assert.True(await Type(t, "/ask"));
        await t.Until(() => Last(t).StartsWith("http", StringComparison.Ordinal), "it is answered");
        Assert.Equal(then is null ? 1 : 2, sites.Got.Count);
        Assert.EndsWith(" key login text/csv", sites.Got[0], StringComparison.Ordinal);
        Assert.Equal(then is null ? address : then.Split(' ')[1], Last(t));
        Assert.True(then is null || then == sites.Got[1], sites.Got[^1]);
    });

    [Fact]
    public void A_key_does_not_come_back_with_the_first_site() => OneThread.Run(async () =>
    {
        var sites = new Sites();
        await using var t = new TestApp(folder: _folder, web: sites);
        var back = Uri.EscapeDataString("https://b.example/302?to=https://a.example/last");
        Write($$"""applecat.command("ask", async (text, where) => where.print((await fetch("https://a.example/302?to={{back}}", { headers: { "X-Key": "key" } })).url));""");
        Assert.Null(t.App.Extensions.Load("ask", isPlugin: false));
        Assert.True(await Type(t, "/ask"));
        await t.Until(() => Last(t) == "https://a.example/last", "it is answered");
        Assert.Equal(["key", "-", "-"], sites.Got.Select(g => g.Split(' ')[2]));
    });
}
