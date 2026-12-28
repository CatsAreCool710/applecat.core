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

using AppleCat.Irc.Protocol;
using AppleCat.Irc.Session;

namespace AppleCat.Core.Tests;

/// <summary>Emoji in messages, the words that were found, and the marks beside the scroll bar.</summary>
public sealed class MarkingTests
{
    private static int _minute;

    private static void Say(TestApp t, string text, string nick = "ann", string? id = null) => t.Network.Handle(new MessageEvent
    {
        Sender = new IrcSource(nick, "u", "h"),
        Conversation = "#a",
        Text = text,
        Kind = MessageKind.Message,
        MessageId = id,
        Time = DateTimeOffset.UnixEpoch.AddMinutes(Interlocked.Increment(ref _minute)),
    });

    private static string Marked(Conversation where, string text) =>
        where.Lines.First(l => l.PlainText == text) is var line && where.Found is { } found ? string.Join("|", found.In(line, text).Select(p => text.Substring(p.Start, p.Length))) : "";

    [Theory]
    [InlineData("nothing here, 1 # * © ✔ 日本語 é", "")]
    [InlineData("hi 😀!", "😀")]
    [InlineData("😀😁 👍🏽", "😀|😁|👍🏽")]
    [InlineData("👨‍👩‍👧 and 👩🏽‍⚕️ and 🏳️‍🌈", "👨‍👩‍👧|👩🏽‍⚕️|🏳️‍🌈")]
    [InlineData("🇩🇪🇫🇷 1️⃣ ❤️ ⭐ ❤", "🇩🇪|🇫🇷|1️⃣|❤️|⭐")]
    [InlineData("as text \u2B50\uFE0E", "")]
    [InlineData("half \uD83D of one", "")]
    public void Emoji_are_found_whole(string text, string wanted) =>
        Assert.Equal(wanted, string.Join("|", EmojiText.Find(text).Select(p => text.Substring(p.Start, p.Length))));

    [Fact]
    public void Every_emoji_there_is_is_found_in_every_tone()
    {
        foreach (var emoji in Emoji.All.SelectMany(e => Enum.GetValues<SkinTone>().Select(t => SkinTones.Apply(e.Text, t))).Distinct())
        {
            Assert.Equal([new TextPart(1, emoji.Length)], EmojiText.Find("a" + emoji + "b"));
        }
    }

    [Theory]
    [InlineData("🎉", true)]
    [InlineData(" 😀 👍🏽👨‍👩‍👧 ", true)]
    [InlineData("😀😀😀😀😀", true)]
    [InlineData("😀😀😀😀😀😀", false)]
    [InlineData("😀 yes", false)]
    [InlineData("123", false)]
    [InlineData("", false)]
    [InlineData("  ", false)]
    public void A_message_can_be_only_emoji(string text, bool isOnly) => Assert.Equal(isOnly, EmojiText.IsOnly(text));

    [Fact]
    public void Emoji_joined_without_end_are_none() => Assert.Empty(EmojiText.Find(string.Join('\u200D', Enumerable.Repeat("😀", 5000))));

    [Fact]
    public void Words_that_were_found_are_marked_until_the_search_ends() => OneThread.Run(async () =>
    {
        await using var t = ModelTests.InChannel(out var a);
        t.App.Current = a;
        Say(t, "Cat and cat");
        Say(t, "a dog");
        Say(t, "my CAT", "bob");
        Assert.Null(a.Found);
        t.Listener.Take();
        await Commands.TypedAsync(t.App, a, "/find cat");
        Assert.Equal(("Cat|cat", "", "CAT"), (Marked(a, "Cat and cat"), Marked(a, "a dog"), Marked(a, "my CAT")));

        // Put away, it is only no longer marked. Going on marks it again.
        Finding.Unmark(a);
        Assert.Null(a.Found);
        await Commands.TypedAsync(t.App, a, "/find -older");
        Assert.Equal("Cat|cat", Marked(a, "Cat and cat"));

        Assert.Equal(1, a.Lines.Count(l => l.Text.EndsWith(" found here", StringComparison.Ordinal)));
        await Commands.TypedAsync(t.App, a, "/find from:bob cat");
        Assert.Equal(("", "CAT"), (Marked(a, "Cat and cat"), Marked(a, "my CAT")));
        await Commands.TypedAsync(t.App, a, "/find from:bob");
        Assert.Equal("", Marked(a, "my CAT"));
        Assert.True(a.Found!.Fits(a.Lines.First(l => l.PlainText == "my CAT")));

        t.App.Current = t.Network.Server;
        Assert.Null(a.Found);
        Assert.True(Finding.HasStarted(a));

        t.App.Current = a;
        await Commands.TypedAsync(t.App, a, "/find cat");
        t.Listener.Take();
        await Commands.TypedAsync(t.App, a, "/find -clear");
        Assert.Contains(t.Listener.Take(), s => s.Contains("Search cleared", StringComparison.Ordinal));
        Assert.Null(a.Found);
        Assert.False(Finding.HasStarted(a));
        await Commands.TypedAsync(t.App, a, "/find -clear");
        Assert.Contains(t.Listener.Take(), s => s.Contains("Nothing was searched for here", StringComparison.Ordinal));
    });

    [Fact]
    public void The_search_window_finds_words_in_any_order() => OneThread.Run(async () =>
    {
        await using var t = ModelTests.InChannel(out var a);
        Say(t, "dinner is at eight tomorrow");
        Say(t, "tomorrow we have dinner");
        Finding.Start(a, "tomorrow dinner", a.Lines.First(l => l.PlainText.StartsWith("dinner", StringComparison.Ordinal)));
        Assert.Equal("dinner|tomorrow", Marked(a, "dinner is at eight tomorrow"));

        // F3 doesn't stop here, so it isn't marked either.
        Assert.Equal("", Marked(a, "tomorrow we have dinner"));
    });

    [Fact]
    public void Marks_are_where_their_lines_are() => OneThread.Run(async () =>
    {
        await using var t = ModelTests.InChannel(out var a);
        t.App.Current = a;
        await Commands.TypedAsync(t.App, a, "/clear");
        using var marks = new ScrollMarks(a);
        var changes = 0;
        marks.Changed += () => changes++;
        Say(t, "one");
        Say(t, "two");
        Assert.Empty(marks.List());
        Assert.Equal(0, changes);

        Say(t, "me: three", id: "m3");
        Say(t, "four");
        Assert.Equal(2, changes);
        var lines = a.Lines.ToList();
        double At(string text) => (lines.FindIndex(l => l.PlainText == text) + 0.5) / lines.Count;
        var mention = Assert.Single(marks.List());
        Assert.Equal((ScrollMarkKind.Mention, At("me: three")), (mention.Kind, mention.At));
        Assert.StartsWith("Mention, ann: me: three", mention.Text, StringComparison.Ordinal);

        // Bookmarks come from the history, whenever they are made.
        Assert.Null(t.App.Bookmarks.Add(a, a.Lines.First(l => l.PlainText == "two")));
        await t.Until(() => marks.List().Length == 2, "the bookmark");
        Assert.Equal([(ScrollMarkKind.Bookmark, At("two")), (ScrollMarkKind.Mention, At("me: three"))], marks.List().Select(m => (m.Kind, m.At)));

        await Commands.TypedAsync(t.App, a, "/find three");
        Assert.Equal([ScrollMarkKind.Bookmark, ScrollMarkKind.Mention, ScrollMarkKind.Found], marks.List().Select(m => m.Kind));
        Finding.Stop(a);
        a.Lines.First(l => l.PlainText == "me: three").Delete();
        Assert.Equal([ScrollMarkKind.Bookmark], marks.List().Select(m => m.Kind));
        t.App.Bookmarks.Remove((await t.App.Bookmarks.ListAsync())[0]);
        await t.Until(() => marks.List().IsEmpty, "no bookmark");
    });

    [Fact]
    public void The_first_unread_message_has_a_mark_until_the_conversation_is_left() => OneThread.Run(async () =>
    {
        await using var t = ModelTests.InChannel(out var a);
        t.App.Current = t.Network.Server;
        using var marks = new ScrollMarks(a);
        Say(t, "first");
        Say(t, "second");
        t.App.Current = a;
        Assert.Equal("first", Assert.Single(marks.List(), m => m.Kind == ScrollMarkKind.Unread).Line.PlainText);
        t.App.Current = t.Network.Server;
        Assert.DoesNotContain(marks.List(), m => m.Kind == ScrollMarkKind.Unread);
    });

    [Fact]
    public void Many_messages_at_once_cost_little() => OneThread.Run(async () =>
    {
        await using var t = ModelTests.InChannel(out var a);
        using var marks = new ScrollMarks(a);
        Finding.Start(a, "message 1");
        var looked = 0;
        marks.Changed += () => looked++;
        for (var i = 0; i < 1000; i++)
        {
            Say(t, $"message {i}");
        }

        // It tells at most once a line, or once more for one that is taken out, and never for each of the others.
        Assert.InRange(looked, 1, 2100);
        Assert.Equal(111, marks.List().Count(m => m.Kind == ScrollMarkKind.Found));
    });

    [Theory]
    [InlineData("")]
    [InlineData("#000000")]
    [InlineData("#FFFFFF")]
    [InlineData("#777777")]
    public void Found_words_can_be_read_on_any_color(string own)
    {
        foreach (var theme in new[] { ThemeChoice.Light, ThemeChoice.Dark })
        {
            var preferences = new Preferences { Theme = theme };
            ChatColors.Set(preferences, "found", own);
            var colors = WindowColors.Of(preferences, false);
            Assert.True(ReadableColors.Contrast(colors.FoundText, colors.Found) >= (own == "#777777" ? 4.4 : ReadableColors.Strong));
            Assert.Equal(own.Length > 0 ? own : ChatColors.Write(theme == ThemeChoice.Light ? WindowColors.Light.Found : WindowColors.Dark.Found), ChatColors.Write(colors.Found));
        }
    }

    [Fact]
    public void Each_kind_of_mark_has_a_name_and_a_color_of_its_own()
    {
        var kinds = Enum.GetValues<ScrollMarkKind>();
        Assert.Equal(kinds.Length, kinds.Select(ScrollMark.ColorOf).Distinct().Count());
        Assert.Equal(kinds.Length, kinds.Select(ScrollMark.NameOf).Distinct().Count());
        Assert.All(kinds, k => Assert.Contains(ChatColors.Every, c => c.Name == ScrollMark.ColorOf(k)));
    }
}
