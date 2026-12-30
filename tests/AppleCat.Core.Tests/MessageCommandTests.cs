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

using AppleCat.Irc.Session;
using Microsoft.Extensions.Time.Testing;

namespace AppleCat.Core.Tests;

/// <summary>The commands for one message or some: copying, sending again, and going to mentions and links.</summary>
public class MessageCommandTests
{
    private static readonly DateTimeOffset Noon = new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Local);

    private static Task<bool> Type(TestApp t, string text) => Commands.TypedAsync(t.App, t.App.Current!, text);

    private static TestApp App(out Conversation cats, params string[] said)
    {
        var t = new TestApp(clock: new FakeTimeProvider(Noon));
        t.App.Preferences.TimeFormat = TimeFormat.Hours24;
        cats = t.Network.Open("#cats", ConversationKind.Channel);
        t.App.Current = cats;
        foreach (var text in said)
        {
            Say(t, "ann", "#cats", text);
        }

        return t;
    }

    private static void Say(TestApp t, string nick, string where, string text) => t.Network.Handle(new MessageEvent
    {
        Sender = new(nick, "u", "h"),
        Conversation = where,
        Text = text,
        Kind = MessageKind.Message,
        Time = Noon,
    });

    private static ChatLine Own(TestApp t, Conversation where, string text, SendState state)
    {
        var line = new ChatLine(t.App.Wording) { Kind = LineKind.Message, Level = Levels.Public, Sender = "me", Text = text, Time = Noon, IsOwn = true };
        line.SetSendState(state);
        where.Lines.Add(line);
        return line;
    }

    [Fact]
    public void Messages_are_copied_as_wanted() => OneThread.Run(async () =>
    {
        await using var t = App(out _, "one", "two", "three");
        string? copied = null;
        t.App.WindowAsked += (request, _, text) => copied = request == WindowRequest.Copy ? text : null;
        async Task<string?> Copy(string typed)
        {
            copied = null;
            Assert.True(await Type(t, "/copy" + typed));
            return copied;
        }

        Assert.Equal("ann: three", await Copy(""));
        Assert.Equal("ann: two", await Copy(" 2"));
        Assert.Equal("two", await Copy(" -words 2"));
        Assert.Equal("[12:00] ann: three", await Copy(" -time"));
        Assert.Equal("ann", await Copy(" -nick"));
        Assert.Equal($"ann: two{Environment.NewLine}ann: three", await Copy(" -last 2"));
        Assert.Equal($"one{Environment.NewLine}two", await Copy(" -words -last 2 2"));
        Assert.False(await Type(t, "/copy -words -time"));
        Assert.False(await Type(t, "/copy -last many"));
        Assert.False(await Type(t, "/copy 99"));
    });

    [Fact]
    public void Only_what_did_not_go_out_is_sent_again() => OneThread.Run(async () =>
    {
        await using var t = App(out var cats, "hello");
        Assert.False(await Type(t, "/resend"));
        Assert.Contains("Every message of yours here was sent", cats.Lines[^1].Text, StringComparison.Ordinal);
        cats.Clear();
        Own(t, cats, "lost", SendState.Failed);
        Own(t, cats, "there", SendState.Done);
        Assert.False(await Type(t, "/resend 1"));
        Assert.Equal("Message 1 was sent", cats.Lines[^1].Text);

        // It was sent again since.
        Own(t, cats, "lost", SendState.Done);
        Assert.False(await Type(t, "/resend"));
        Assert.Contains("Every message of yours here was sent", cats.Lines[^1].Text, StringComparison.Ordinal);
    });

    [Fact]
    public void A_message_goes_out_again_as_what_it_was() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        var connecting = t.Network.ConnectAsync();
        await server.Accept();
        await connecting;
        await t.Until(() => t.Network.IsConnected, "connected");
        var bob = t.Network.OpenChat("bob");
        t.App.Current = bob;
        Own(t, bob, "are you there?", SendState.Unknown);
        Assert.True(await Type(t, "/resend"));
        Assert.Equal("PRIVMSG bob :are you there?", await server.Expect("PRIVMSG"));
    });

    [Theory]
    [InlineData("/url 9")]
    [InlineData("/url copy 9")]
    [InlineData("/url goto 9")]
    public void An_out_of_range_link_gives_the_number_here(string typed) => OneThread.Run(async () =>
    {
        await using var t = App(out var cats);
        var went = false;
        t.App.LineAsked += (_, _) => went = true;
        t.App.WindowAsked += (_, _, _) => went = true;
        async Task Says(string text)
        {
            Assert.True(await Type(t, typed).WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.Equal(text, t.App.Announcer.Last);
            Assert.Equal(text, cats.Lines[^1].Text);
            Assert.False(went);
        }

        await Says("No links here");
        Say(t, "ann", "#cats", "https://one.example/");
        await Says("There is only 1 link here");
        Say(t, "bob", "#cats", "https://two.example/ and https://three.example/");
        await Says("There are only 3 links here");
    });

    [Fact]
    public void Mentions_and_links_have_numbers_to_go_to() => OneThread.Run(async () =>
    {
        await using var t = App(out var cats, "me: lunch?", "see https://one.example/ and #dogs", "me: now", "or https://two.example/");
        t.App.Current = t.Network.Server;
        ChatLine? at = null;
        t.App.LineAsked += (_, line) => at = line;
        Assert.True(await Type(t, "/mentions"));
        Assert.Contains(t.Network.Server.Lines, l => l.Text.StartsWith("1. #cats", StringComparison.Ordinal) && l.Text.Contains("now", StringComparison.Ordinal));
        Assert.Contains(t.Network.Server.Lines, l => l.Text.StartsWith("2. #cats", StringComparison.Ordinal) && l.Text.Contains("lunch", StringComparison.Ordinal));
        Assert.True(await Type(t, "/mentions goto 2"));
        Assert.Equal((cats, "me: lunch?"), (t.App.Current, at?.Text));
        Assert.False(await Type(t, "/mentions goto 3"));
        Assert.False(await Type(t, "/mentions all"));

        Assert.True(await Type(t, "/urls"));
        Assert.Equal(["2. ann: https://one.example/", "1. ann: https://two.example/"], cats.Lines.Select(l => l.Text).Where(x => x.Contains(". ann: ", StringComparison.Ordinal)));
        Assert.True(await Type(t, "/url goto 2"));
        Assert.Contains("one.example", at?.Text, StringComparison.Ordinal);
        string? opened = null;
        t.App.WindowAsked += (_, _, text) => opened = text;
        Assert.True(await Type(t, "/url 2"));
        Assert.Equal("https://one.example/", opened);
        Assert.True(await Type(t, "/url -all"));
        Assert.True(await Type(t, "/url all"));
    });

    [Fact]
    public void All_histories_are_searched_by_person_and_place() => OneThread.Run(async () =>
    {
        await using var t = App(out var cats);
        await t.App.History.ReadyAsync();
        t.Network.Open("#dogs", ConversationKind.Channel);
        Say(t, "ann", "#cats", "dinner at six");
        Say(t, "bob", "#cats", "dinner is late");
        Say(t, "bob", "#dogs", "no dinner -today");
        async Task<int> Found(string typed)
        {
            cats.Clear();
            Assert.True(await Type(t, "/gsearch " + typed));
            return cats.Lines.Count(l => l.Text.Contains("dinner", StringComparison.Ordinal));
        }

        Assert.Equal(3, await Found("dinner"));
        Assert.Equal(1, await Found("-nick ann dinner"));
        Assert.Equal(2, await Found("-channel #cats dinner"));
        Assert.Equal(1, await Found("-network Net -channel #dogs -nick bob dinner"));
        Assert.Equal(1, await Found("-channel #dogs"));
        Assert.False(await Type(t, "/gsearch -network Nowhere dinner"));
        Assert.False(await Type(t, "/gsearch -server dinner"));
        Assert.False(await Type(t, "/gsearch -nick ann"));
        Assert.False(await Type(t, "/gsearch"));
    });

    [Fact]
    public void An_older_message_is_unfolded_and_a_picture_is_hidden() => OneThread.Run(async () =>
    {
        await using var t = App(out var cats);
        t.App.Preferences.FoldsMessagesAt = 100;
        var text = string.Join(' ', Enumerable.Repeat("fish", 60));
        Say(t, "ann", "#cats", text);
        Say(t, "ann", "#cats", text + " two");
        Assert.True(await Type(t, "/unfold 2"));
        Assert.Equal([false, true], cats.Lines.Where(l => l.IsChat).Select(l => l.IsFolded));
        Assert.False(await Type(t, "/unfold 99"));

        Assert.False(await Type(t, "/picture -hide"));
        var line = cats.Lines.First(l => l.IsChat);
        line.Preview = new("https://one.example/", "") { Image = new byte[] { 1 } };
        Assert.True(await Type(t, "/picture -hide"));
        Assert.Null(line.Preview);
    });

    [Fact]
    public void A_channel_can_be_left_and_kept() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config("#cats", "#dogs")) { Server = server };
        var connecting = t.Network.ConnectAsync();
        await server.Accept();
        await connecting;
        foreach (var channel in new[] { "#cats", "#dogs" })
        {
            await server.Send($":me!u@h JOIN {channel}");
            await t.Until(() => t.Network.Find(channel) is { IsIn: true }, "in " + channel);
        }

        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/part -keep #cats see you"));
        Assert.Equal("PART #cats :see you", await server.Expect("PART"));
        await server.Send(":me!u@h PART #cats");
        await t.Until(() => t.Network.Find("#cats") is { IsIn: false }, "left");
        Assert.NotNull(t.Network.Find("#cats"));
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/part #dogs"));
        await t.Until(() => t.Network.Find("#dogs") is null, "closed");
    });

    [Fact]
    public void Bookmarks_are_copied_by_number() => OneThread.Run(async () =>
    {
        await using var t = App(out _, "flour and eggs");
        string? copied = null;
        t.App.WindowAsked += (request, _, text) => copied = request == WindowRequest.Copy ? text : null;
        Assert.True(await Type(t, "/bookmark 1 recipe"));
        Assert.True(await Type(t, "/bookmarks copy 1"));
        Assert.Contains("flour and eggs", copied, StringComparison.Ordinal);
        Assert.False(await Type(t, "/dcc show ann"));
    });
}
