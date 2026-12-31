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

using Microsoft.Extensions.Time.Testing;

namespace AppleCat.Core.Tests;

public sealed class RenamedChannelTests
{
    [Fact]
    public void The_channel_keeps_its_settings_and_its_place_in_a_buffer() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config("#a");
        var channel = Assert.Single(config.Channels);
        channel.Bots = "@bot";
        await using var t = new TestApp(config) { Server = server };
        _ = t.Network.ConnectAsync();
        await server.Accept("draft/channel-rename");
        await server.Send(":me!u@h JOIN #a");
        await t.Until(() => t.Network.Find("#a")?.IsIn == true, "in #a");
        var here = t.Conversation("#a");
        var buffer = t.App.AddWindow("Pets", Levels.None)!;
        Assert.True(t.App.Hold(buffer, here));
        t.Network.SetJoinsOnConnect(here, false);
        var own = here.Config;
        await server.Send(":s RENAME #a #b :moved");
        await t.Until(() => here.Name == "#b", "renamed");
        Assert.Same(channel, Assert.Single(config.Channels));
        Assert.Equal(("#b", "@bot"), (channel.Name, channel.Bots));
        Assert.False(t.Network.JoinsOnConnect(channel));
        Assert.Same(own, here.Config);
        Assert.Same(buffer, here.Buffer);
        Assert.Equal("#b", Assert.Single(buffer.Window!.Places).Name);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Replies_to_an_earlier_message_follow_the_renamed_channel(bool release) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config("#a")) { Server = server };
        _ = t.Network.ConnectAsync();
        await server.Accept("draft/channel-rename");
        await server.Send(":me!u@h JOIN #a", ":ann!u@h PRIVMSG #a :hello");
        await t.Until(() => t.Network.Find("#a")?.Lines.Any(l => l.Text == "hello") == true, "a message");
        var here = t.Conversation("#a");
        var buffer = t.App.AddWindow("Pets", Levels.None)!;
        Assert.True(t.App.Hold(buffer, here));
        var line = Assert.Single(buffer.Lines, l => l.Text == "hello");
        Assert.Same(here, ChatApp.ReplyPlace(buffer, line));

        var other = t.App.AddNetwork(new NetworkConfig { Name = "Other", Host = "other.test", Nick = "me", ConnectAtStart = false });
        var elsewhere = other.Open("#a", ConversationKind.Channel);
        var forwarded = new LineSource(other, elsewhere.Name);
        var note = new ChatLine(t.App.Wording) { Time = line.Time, Kind = LineKind.Notice, Text = "a notice", Source = forwarded };
        here.Add(note);
        Assert.Contains(note, buffer.Lines);
        var fromAnn = new LineSource(t.Network, "ann");
        var privateNote = new ChatLine(t.App.Wording) { Time = line.Time, Kind = LineKind.Notice, Text = "another notice", Source = fromAnn };
        here.Add(privateNote);
        Assert.Contains(privateNote, buffer.Lines);

        await server.Send(":s RENAME #a #b :moved");
        await t.Until(() => here.Name == "#b", "renamed");
        if (release)
        {
            Assert.True(t.App.Release(here));
            Assert.Null(line.Source);
            Assert.Empty(line.From);
        }
        else
        {
            Assert.Equal("#b", line.From);
            Assert.Equal("#b", line.Source?.Conversation);
        }

        var shown = here.Buffer;
        Assert.Same(here, ChatApp.HomeOf(shown, line));
        Assert.Same(here, ChatApp.ReplyPlace(shown, line));
        Assert.Same(fromAnn, privateNote.Source);
        Assert.Same(forwarded, note.Source);
        Assert.Same(elsewhere, ChatApp.ReplyPlace(shown, note));
    });

    [Fact]
    public void A_channel_put_back_in_the_list_after_a_rename_was_already_joined() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config("#a")) { Server = server };
        await t.Network.ConnectAsync();
        await server.Accept("draft/channel-rename");
        await server.Expect("JOIN #a");
        await server.Send(":me!u@h JOIN #a");
        await t.Until(() => t.Network.Find("#a")?.IsIn == true, "in #a");
        var here = t.Conversation("#a");
        Assert.True(await Commands.TypedAsync(t.App, here, "/channel remove #a"));
        Assert.Equal(ChannelKeeping.ForNow, Assert.Single(t.Network.Config.Channels).Keeping);
        Assert.True(here.IsIn);
        await server.Send(":s RENAME #a #b :moved");
        await t.Until(() => here.Name == "#b", "renamed");
        var known = Assert.Single(t.Network.Config.Copy().Channels);
        Assert.Equal("#b", known.Name);
        Assert.True(known.WasJoined);
    });

    [Fact]
    public void A_bookmark_names_the_channel_it_opens_after_a_rename() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config("#a")) { Server = server };
        _ = t.Network.ConnectAsync();
        await server.Accept("draft/channel-rename");
        await server.Send(":me!u@h JOIN #a", ":ann!u@h PRIVMSG #a :hello");
        await t.Until(() => t.Network.Find("#a")?.Lines.Any(l => l.Text == "hello") == true, "a message");
        var here = t.Conversation("#a");
        Assert.Null(t.App.Bookmarks.Add(here, Assert.Single(here.Lines, l => l.Text == "hello")));
        await server.Send(":s RENAME #a #b :moved");
        await t.Until(() => here.Name == "#b", "renamed");
        var bookmark = Assert.Single(await t.App.Bookmarks.ListAsync());
        Assert.Equal("#b", bookmark.Conversation);
        Assert.Equal("#b on Net", bookmark.Place);
    });

    [Fact]
    public void A_timed_ban_is_taken_back_under_the_new_name() => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config("#a"), clock: clock) { Server = server };
        _ = t.Network.ConnectAsync();
        await server.Accept("draft/channel-rename");
        await server.Send(":me!u@h JOIN #a", ":s 353 me = #a :@me", ":s 366 me #a :End");
        await t.Until(() => t.Network.Find("#a") is { KnowsPeople: true, IsOperator: true }, "op");
        t.Network.TakeBackLater("#A", 'b', "x!*@*", clock.GetUtcNow().AddMinutes(1));
        await server.Send(":s RENAME #a #b :moved");
        await t.Until(() => t.Network.Find("#b")?.IsIn == true, "renamed");
        Assert.Equal("#b", Assert.Single(t.Network.Config.TimedModes).Channel);
        clock.Advance(TimeSpan.FromMinutes(1));
        t.App.Tick();
        await server.Expect("MODE #b +b");
        await server.Send(":s 368 me #b :End");
        await server.Expect("MODE #b -b x!*@*");
        await t.Until(() => t.Network.Config.TimedModes.Count == 0, "done");
    });

    [Theory]
    [InlineData("closed")]
    [InlineData("left")]
    [InlineData("split")]
    public void A_draft_under_a_channels_new_name_waits_beside_what_is_being_typed(string place) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config("#a");
        await using var t = new TestApp(config) { Server = server };
        _ = t.Network.ConnectAsync();
        await server.Accept("draft/channel-rename");
        await server.Send(":me!u@h JOIN #a");
        await t.Until(() => t.Network.Find("#a")?.IsIn == true, "in #a");
        var here = t.Conversation("#a");
        t.App.Current = here;
        here.Draft = "still typing";
        config.Conversations.Add(new ConversationConfig { Name = "#b", Draft = "saved" });
        if (place != "closed")
        {
            var old = t.Network.Open("#b", ConversationKind.Channel);
            old.Draft = "more";
            old.Give("one more");
            if (place == "split")
            {
                Assert.Null(t.App.Splits.Open(old, isBelow: true));
                // The message box writes its last text back when it leaves.
                t.App.Splits.Changed += () => old.Draft = "latest";
            }
        }

        await server.Send(":s RENAME #a #b :moved");
        await t.Until(() => here.Name == "#b", "renamed");
        Assert.Equal("still typing", here.Draft);
        var expected = place switch { "closed" => "saved", "split" => "latest one more", _ => "more one more" };
        Assert.Equal(expected, here.TakeWaiting());
        Assert.Empty(here.Waiting);
    });

    [Fact]
    public void A_rename_takes_in_the_lines_that_were_still_loading() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config("#a")) { Server = server };
        _ = t.Network.ConnectAsync();
        await server.Accept("draft/channel-rename");
        await server.Send(":me!u@h JOIN #a");
        await t.Until(() => t.Network.Find("#a")?.IsIn == true, "in #a");
        var here = t.Conversation("#a");
        var old = t.Network.Open("#b", ConversationKind.Channel);
        await Task.WhenAll(here.Loading, old.Loading);
        var loading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        old.Loading = loading.Task;
        try
        {
            await server.Send(":s RENAME #a #b :moved");
            await t.Until(() => here.Name == "#b", "renamed");
            old.Add(new ChatLine(t.App.Wording)
            {
                Time = DateTimeOffset.UtcNow.AddDays(-1),
                Kind = LineKind.Message,
                Text = "from the earlier buffer",
                MessageId = "earlier",
                IsHistory = true,
            });
        }
        finally
        {
            loading.SetResult();
        }

        await here.Loading.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal("from the earlier buffer", here.Find("earlier")?.Text);
    });

    [Fact]
    public void An_old_buffer_with_the_new_name_gives_its_lines_to_the_channel() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config("#a");
        await using var t = new TestApp(config) { Server = server };
        _ = t.Network.ConnectAsync();
        await server.Accept("draft/channel-rename");
        await server.Send(":me!u@h JOIN #a");
        await t.Until(() => t.Network.Find("#a")?.IsIn == true, "in #a");
        var here = t.Conversation("#a");
        config.Channels.Add(new ChannelConfig { Name = "#B", IsLeft = true, Bots = "other" });
        var old = t.Network.Open("#B", ConversationKind.Channel);
        old.Remember().IsMuted = true;
        await Commands.TypedAsync(t.App, old, "/echo before");
        await Commands.TypedAsync(t.App, here, "/echo after");
        await server.Send(":s RENAME #a #b :moved");
        await t.Until(() => here.Name == "#b", "renamed");
        Assert.Same(here, Assert.Single(t.Network.Conversations, c => c.Kind == ConversationKind.Channel));
        await t.Until(() => here.Lines.Any(l => l.Text == "before"), "the lines of the earlier buffer");
        Assert.Equal(["before", "after"], here.Lines.Select(l => l.Text).Where(s => s is "before" or "after"));
        Assert.Empty(Assert.Single(config.Channels).Bots);
        Assert.False(here.Config?.IsMuted ?? false);
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/raw END"));
        await server.Expect("END");
        Assert.DoesNotContain(server.Received, l => l.StartsWith("PART", StringComparison.Ordinal));
    });
}
