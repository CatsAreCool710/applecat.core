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
using AppleCat.Irc.Protocol;
using AppleCat.Irc.Session;

namespace AppleCat.Core.Tests;

public class LookTests
{
    [Theory]
    [InlineData("compact", MessageSpacing.Tight, 100, true)]
    [InlineData("relaxed", MessageSpacing.Relaxed, 125, false)]
    [InlineData("normal", MessageSpacing.Normal, 100, false)]
    public void One_choice_sets_how_much_room_there_is(string choice, MessageSpacing spacing, int height, bool isCompact) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var p = t.App.Preferences;
        await Commands.TypedAsync(t.App, t.Network.Server, "/set density " + choice);
        Assert.Equal((spacing, height, isCompact), (p.Spacing, p.LineHeight, p.IsCompact));
        Assert.Equal(choice, Densities.Of(p).ToString().ToLowerInvariant());
        p.LineHeight = 150;
        Assert.Equal(Density.Custom, Densities.Of(p));
        Densities.Apply(p, Density.Custom);
        Assert.Equal(150, p.LineHeight);
    });

    [Fact]
    public void Long_messages_show_their_start_until_they_are_opened() => OneThread.Run(async () =>
    {
        await using var t = ModelTests.InChannel(out var a);
        t.App.Preferences.FoldsMessagesAt = 100;
        var text = string.Join(' ', Enumerable.Repeat("fish", 60)) + " end";
        t.Network.Handle(new MessageEvent { Sender = new IrcSource("ann", "u", "h"), Conversation = "#a", Text = text, Kind = MessageKind.Message, Time = DateTimeOffset.UnixEpoch });
        t.Network.Handle(new MessageEvent { Sender = new IrcSource("ann", "u", "h"), Conversation = "#a", Text = "short", Kind = MessageKind.Message, Time = DateTimeOffset.UnixEpoch });
        var line = a.Lines.First(l => l.IsChat);
        Assert.True(line.IsFolded);
        Assert.Contains("end", line.Spoken, StringComparison.Ordinal);
        Assert.Contains("… 204 more characters", line.Listed, StringComparison.Ordinal);
        Assert.Equal(100, line.VisibleText.Length);
        await Commands.TypedAsync(t.App, a, "/unfold");
        Assert.False(line.IsFolded);
        Assert.Contains("fish end", line.Listed, StringComparison.Ordinal);
        Assert.Equal(text, line.VisibleText);
    });

    [Fact]
    public void Pinned_conversations_have_the_order_that_the_user_gives_them() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        foreach (var name in new[] { "#c", "#a", "#b", "#z" })
        {
            t.Network.Open(name, ConversationKind.Channel);
        }

        await Commands.TypedAsync(t.App, t.Conversation("#a"), "/pin");
        await Commands.TypedAsync(t.App, t.Conversation("#c"), "/pin");
        await Commands.TypedAsync(t.App, t.Conversation("#c"), "/pin up");
        Assert.Equal(["#c", "#a", "#b", "#z"], t.Network.Conversations.Skip(1).Select(c => c.Name));
        t.Listener.Take();
        await Commands.TypedAsync(t.App, t.Conversation("#c"), "/pin up");
        Assert.Contains("! It is the first of them", t.Listener.Take());
        await Commands.TypedAsync(t.App, t.Conversation("#c"), "/pin down");
        Assert.Equal(["#a", "#c", "#b", "#z"], t.Network.Conversations.Skip(1).Select(c => c.Name));
        t.Network.Open("#d", ConversationKind.Channel);
        Assert.Equal(["#a", "#c", "#b", "#d", "#z"], t.Network.Conversations.Skip(1).Select(c => c.Name));
    });

    [Fact]
    public void Scripts_speak_as_much_as_the_user_allows() => OneThread.Run(async () =>
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        await using var t = new TestApp(clock: clock);
        t.App.Preferences.ScriptSpeechLimit = 2;
        for (var i = 1; i <= 3; i++)
        {
            t.App.Announcer.FromScript($"fish {i}");
        }

        Assert.Equal(["fish 1", "fish 2"], t.Listener.Take());
        clock.Advance(TimeSpan.FromSeconds(11));
        t.App.Quiet.Toggle();
        t.App.Announcer.FromScript("quiet");
        t.App.Quiet.Toggle();
        t.App.Preferences.SpeaksScripts = false;
        t.App.Announcer.FromScript("off");
        t.App.Preferences.SpeaksScripts = true;
        t.App.Announcer.FromScript("fish 4");
        Assert.Equal(["fish 4"], t.Listener.Take());
    });

    [Fact]
    public void Files_go_to_the_site_that_the_user_chose() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var site = new Site();
        await using var t = new TestApp(server.Config("#a"), web: site) { Server = server };
        _ = t.Network.ConnectAsync();
        await server.Accept();
        await server.Send(":me!u@h JOIN #a");
        await t.Until(() => t.Network.Find("#a")?.IsIn == true, "in #a");
        Assert.False(await t.App.Uploads.SendTextAsync(t.Conversation("#a"), "cats"));
        t.App.Preferences.UploadSite = "http://paste.example/";
        Assert.False(await t.App.Uploads.SendTextAsync(t.Conversation("#a"), "cats"));
        (t.App.Preferences.UploadSite, t.App.Preferences.UploadField) = ("https://paste.example/", "f");
        Assert.True(await t.App.Uploads.SendTextAsync(t.Conversation("#a"), "cats"));
        Assert.Contains("name=\"f\"", site.Got, StringComparison.Ordinal);
        Assert.Contains("cats", site.Got, StringComparison.Ordinal);
        Assert.Equal("PRIVMSG #a https://paste.example/x1.txt", await server.Expect("PRIVMSG"));
    });

    private sealed class Site : HttpMessageHandler
    {
        public string Got { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Got = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"url":"https:\/\/paste.example\/x1.txt"}""") };
        }
    }
}
