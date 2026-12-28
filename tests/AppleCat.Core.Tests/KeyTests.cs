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
using AppleCat.Core.Extensions;

namespace AppleCat.Core.Tests;

/// <summary>Keys that scripts and plugins need for a site.</summary>
public sealed class KeyTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("applecat-key-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private (TestApp App, ExtensionWindowTests.Program Client) Start(string script, HttpMessageHandler? web = null)
    {
        var t = new TestApp(folder: _folder, web: web);
        var client = new ExtensionWindowTests.Program();
        t.App.Client = client;
        t.App.Current = t.Network.OpenChat("ann");
        Directory.CreateDirectory(t.App.Extensions.ScriptFolder);
        File.WriteAllText(Path.Combine(t.App.Extensions.ScriptFolder, "own.js"), script);
        Assert.Null(t.App.Extensions.Load("own", isPlugin: false));
        return (t, client);
    }

    private static Task<bool> Type(TestApp t, string text) => Commands.TypedAsync(t.App, t.App.Current!, text);

    private static string Last(TestApp t) => t.Listener.Said[^1].Replace("! ", "", StringComparison.Ordinal);

    private const string Rooms = """
        const key = applecat.key("Sensibo", {
          page: "https://home.example.org/me/api", command: "roomtemp", about: "Keep it to yourself.",
          check: async key => key === "good1" ? { works: true, text: "Your rooms: Bedroom" } : key === "away" ? { works: null, text: "The site can't be reached" } : { works: false },
        });
        let ran = "";
        applecat.command("roomtemp", { usage: "[room]", about: "Rooms", complete: ["bedroom"], run: text => key.value ? void (ran = text) : key.missing });
        applecat.on("typed", e => { ran += "|" + e.text; });
        applecat.command("ran", { run: () => ran || "nothing" });
        applecat.command("refused", { run: () => key.refused });
        """;

    [Fact]
    public void A_key_is_asked_for_tried_and_kept() => OneThread.Run(async () =>
    {
        var (t, client) = Start(Rooms);
        await using var one = t;
        var opened = new List<string>();
        t.App.WindowAsked += (what, _, text) => opened.Add($"{what} {text}");
        Assert.False(await Type(t, "/roomtemp"));
        Assert.Equal("Sensibo needs an API key. /roomtemp signin takes one, and opens the page where you get it", Last(t));

        client.Answers = [" good1 "];
        Assert.True(await Type(t, "/roomtemp signin"));
        Assert.Equal(["Browse https://home.example.org/me/api"], opened);
        Assert.Equal("Sign in to Sensibo", client.Asked!.Title);
        Assert.EndsWith("Keep it to yourself.", client.Asked.Text, StringComparison.Ordinal);
        Assert.Equal(ExtensionSettingKind.Secret, Assert.Single(client.Asked.Fields).Kind);
        Assert.Equal("The API key works and is saved. Your rooms: Bedroom", Last(t));
        Assert.Equal("good1", t.Secrets.Find("script/own/api_key"));

        // One that is refused doesn't take the place of one that works, and one that can't be tried does.
        client.Answers = ["bad"];
        Assert.False(await Type(t, "/roomtemp SignIn"));
        Assert.Equal("Sensibo didn't accept that API key, so the one before stays", Last(t));
        Assert.Equal("good1", t.Secrets.Find("script/own/api_key"));
        client.Answers = null;
        Assert.False(await Type(t, "/roomtemp signin"));
        Assert.Equal("The API key stays as it was", Last(t));
        Assert.True(await Type(t, "/roomtemp signin away"));
        Assert.Equal("The API key is saved, but couldn't be tried. The site can't be reached", Last(t));

        Assert.True(await Type(t, "/roomtemp signout"));
        Assert.Equal("The API key is deleted from this computer. To end it everywhere, delete it at home.example.org/me/api too", Last(t));
        Assert.Null(t.Secrets.Find("script/own/api_key"));
        Assert.False(await Type(t, "/roomtemp signout"));
        Assert.Empty(t.Failures);
    });

    [Fact]
    public void A_typed_key_is_not_shown_or_remembered() => OneThread.Run(async () =>
    {
        var (t, client) = Start(Rooms);
        await using var one = t;
        foreach (var text in new[] { "/roomtemp signin good1", "/set own.api_key good1", "/set own.api good1", "/set gone.api_key good1" })
        {
            Assert.True(Commands.HasSecret(t.App, t.App.Current!, text), text);
            await Type(t, text);
            t.App.WasSent(t.App.Current!, text);
        }

        Assert.False(Commands.HasSecret(t.App, t.App.Current!, "/roomtemp signin"));
        Assert.False(Commands.HasSecret(t.App, t.App.Current!, "/set own.api_key"));
        Assert.Empty(t.App.SentFrom(t.App.Current!));
        Assert.Equal("good1", t.Secrets.Find("script/own/api_key"));
        await Type(t, "/ran");
        Assert.DoesNotContain(t.Listener.Said, s => s.Contains("good1", StringComparison.Ordinal));
        Assert.DoesNotContain(t.App.Current!.Lines, l => l.Text.Contains("good1", StringComparison.Ordinal));

        // Nor is one that is still in the message box.
        client.Input = "/roomtemp signin good1";
        Assert.Equal("[]", t.App.Extensions.Evaluate("JSON.stringify([applecat.current.draft, applecat.fill('$L')].filter(Boolean))"));
        Assert.Contains("signin", CommandCompletion.After(t.App.Current!, ["roomtemp"], "")!);
        Assert.Contains("bedroom", CommandCompletion.After(t.App.Current!, ["roomtemp"], "")!);
    });

    private sealed class Site(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(answer(request));
    }

    [Fact]
    public void A_site_is_asked_once_and_not_followed_elsewhere() => OneThread.Run(async () =>
    {
        var asked = new List<string>();
        using var site = new Site(r =>
        {
            asked.Add(r.RequestUri!.Host);
            var answer = new HttpResponseMessage(HttpStatusCode.Found);
            answer.Headers.Location = new("https://other.example.org/");
            return answer;
        });
        var (t, _) = Start("", site);
        await using var one = t;
        var own = t.App.Extensions.Find("own")!;
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://home.example.org/");
        request.Headers.Add("X-Api-Key", "good1");
        using var answer = await own.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Found, answer.StatusCode);
        Assert.Equal(["home.example.org"], asked);
        using var file = new HttpRequestMessage(HttpMethod.Get, "file:///C:/a");
        await Assert.ThrowsAsync<ArgumentException>(() => own.SendAsync(file, TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentException>(() => own.AddKey(new ExtensionKey("Site") { Page = new("http://home.example.org/") }));
        Assert.Equal("Site needs an API key. It goes in the settings of own", own.AddKey(new ExtensionKey("Site")).Missing);
    });
}
