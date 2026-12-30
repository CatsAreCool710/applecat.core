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

using AppleCat.Core;
using AppleCat.Irc.Protocol;

namespace AppleCat.Core.Tests;

/// <summary>What the user can change about the message list.</summary>
public sealed class MessageListTests
{
    private static readonly DateTimeOffset Noon = new(DateTime.Today.AddHours(12));

    private static (Wording Wording, Preferences Preferences) Custom()
    {
        var preferences = new Preferences { Layout = MessageLayout.Custom, TimeFormat = TimeFormat.Hours24 };
        return (new Wording(() => preferences), preferences);
    }

    private static ChatLine Line(Wording wording, LineKind kind = LineKind.Message, string text = "hi \u0002all\u0002", string status = "@", bool isBot = false, string from = "") => new(wording)
    {
        Kind = kind,
        Level = kind == LineKind.Traffic ? Levels.Joins : Levels.Public,
        Time = Noon,
        Sender = kind == LineKind.Traffic ? "" : "ann",
        SenderStatus = status,
        IsFromBot = isBot,
        Text = text,
        From = from,
    };

    [Fact]
    public void A_message_by_itself_has_the_formatting_of_each_part()
    {
        var line = Line(Custom().Wording, text: "Meet at \u001efive\u001e \u0002six\u0002 \u000304red");
        var first = Line(Custom().Wording, text: "\u001dWhen?");
        line.RepliesTo = first;
        var answer = Wording.Viewed(line, out var parts);
        Assert.Equal(Wording.Viewed(line), answer);
        Assert.StartsWith("Meet at five six red\n\nReply to ann: When?", answer.Text, StringComparison.Ordinal);
        Assert.Equal(answer.Text, string.Concat(parts.Select(p => p.Text)));
        Assert.Equal("five", Assert.Single(parts, p => p.Style.Strikethrough).Text);
        Assert.Equal("six", Assert.Single(parts, p => p.Style.Bold).Text);
        Assert.Equal("red", Assert.Single(parts, p => p.Style.Foreground?.Value == 4).Text);
        Assert.Equal("When?", Assert.Single(parts, p => p.Style.Italic).Text);
        Assert.Equal("Meet at five struck out six bold red in red", Wording.DescribeFormatting(line.ShownText));
        first.Delete();
        Assert.DoesNotContain("When?", Wording.Viewed(line, out var left).Text, StringComparison.Ordinal);
        Assert.DoesNotContain(left, p => p.Text.Contains("When?", StringComparison.Ordinal));
        line.Delete();
        Assert.Equal(line.Listed, Wording.Viewed(line, out var gone).Text);
        Assert.DoesNotContain(gone, p => p.Text.Contains("five", StringComparison.Ordinal));
    }

    [Fact]
    public void Reading_a_buffer_keeps_the_marks_in_the_message_only()
    {
        var (wording, preferences) = Custom();
        preferences.SpeechFormats.Message = "{message} said {nick}";
        var line = Line(wording, text: "at \u001efive\u001e \u0002six");
        var parts = wording.MarkedLine(line, TimePlace.Before);
        Assert.Equal(wording.Time(line) + " at five six said ann", string.Concat(parts.Select(p => p.Text)));
        Assert.Equal("five", Assert.Single(parts, p => p.Style.Strikethrough).Text);
        Assert.Equal("six", Assert.Single(parts, p => p.Style.Bold).Text);
        Assert.Contains("five struck out", wording.Line(line), StringComparison.Ordinal);
        line.Delete();
        Assert.DoesNotContain(wording.MarkedLine(line, TimePlace.Before), p => p.Text.Contains("five", StringComparison.Ordinal));
    }

    [Fact]
    public void A_reply_in_the_buffer_keeps_the_marks_after_the_name()
    {
        var (wording, preferences) = Custom();
        preferences.SpeechFormats.Message = "{message} {nick} {message}";
        var answer = Line(wording, text: "\u001dann: when?");
        answer.RepliesTo = Line(wording, text: "one");
        var parts = wording.MarkedLine(answer, TimePlace.None);
        Assert.Equal(["when?", "when?"], parts.Where(p => p.Style.Italic).Select(p => p.Text));
        Assert.Contains("replying to ann", string.Concat(parts.Select(p => p.Text)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("\u0002")]
    public void Reading_as_text_keeps_links_and_emoji_even_if_speech_leaves_them_out(string mark)
    {
        var (wording, preferences) = Custom();
        preferences.SpokenEmoji = SpokenEmoji.None;
        preferences.SpokenLinks = SpokenLinks.Site;
        const string Words = "hello \U0001F408 https://example.org/path";
        var line = Line(wording, text: mark + Words + mark);
        Assert.DoesNotContain("\U0001F408", wording.Line(line), StringComparison.Ordinal);
        Assert.DoesNotContain("/path", wording.Line(line), StringComparison.Ordinal);
        Assert.EndsWith(Words, string.Concat(wording.MarkedLine(line, TimePlace.Before).Select(p => p.Text)), StringComparison.Ordinal);
    }

    [Fact]
    public void Formatting_stops_where_a_message_is_folded_even_with_a_reply()
    {
        var (wording, preferences) = Custom();
        preferences.FoldsMessagesAt = 10;
        var first = Line(wording, text: "when?");
        var answer = Line(wording, text: "\u0002ann: \u0002at \u001eseven\u001e");
        answer.RepliesTo = first;
        Assert.Contains("at seven struck out", answer.Listed, StringComparison.Ordinal);
        Assert.DoesNotContain("more character", answer.Listed, StringComparison.Ordinal);
        var longAnswer = Line(wording, text: "ann: at \u001eseven\u001e then \u001eeight");
        longAnswer.RepliesTo = first;
        Assert.Contains("at seven struck out… 11 more characters", longAnswer.Listed, StringComparison.Ordinal);
        Assert.DoesNotContain("eight", longAnswer.Listed, StringComparison.Ordinal);
        Assert.Contains("eight struck out", longAnswer.Spoken, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\u001eat \u000304five\u000f", "at five struck out")]
    [InlineData("\u001efive\u000304 \u000fsix", "five struck out six")]
    [InlineData("Meet at \u001efive\u0002 \u000fsix", "Meet at five struck out six")]
    [InlineData("\u001efive\u000fsix", "five struck out six")]
    public void A_change_of_color_does_not_break_up_struck_out_words(string text, string said)
        => Assert.Equal(said, Wording.DescribeFormatting(text, SpeechFormatting.StruckOut));

    [Fact]
    public void What_lines_look_like_and_how_they_read_are_two_choices()
    {
        var (wording, preferences) = Custom();
        var line = Line(wording);
        Assert.Equal("12:00 op ann: hi all", line.Listed);
        Assert.Equal(["time", "", "role", "", "nick", "", "message"], wording.Pieces(line).Select(p => p.Name));

        // What is spoken as it comes has formats of its own.
        Assert.DoesNotContain("op", line.Spoken, StringComparison.Ordinal);
        preferences.ListFormats.Message = "[[{time}]] <{sign}{nick}> {message}";
        line.Changed();
        Assert.Equal("12:00 op ann: hi all", line.Listed);
        Assert.Equal("[12:00] <@ann> hi all", string.Concat(wording.Pieces(line).Select(p => p.Text)));
        Assert.Equal("12:00 op, bot ann on #b: hi all", Line(wording, isBot: true, from: "#b").Listed);
        Assert.Equal("12:00 bob joined", Line(wording, LineKind.Traffic, "bob joined").Listed);

        preferences.Layout = MessageLayout.Line;
        preferences.ReadFormats.Message = "{message}, {nick}[, {role}]";
        line.Changed();
        Assert.Equal("12:00 hi all, ann, op", line.Listed);
        Assert.Equal("12:00 hi all, ann", Line(wording, status: "").Listed);
        preferences.ReadFormats.Message = "{nick}: {message}[, {time}]";
        line.Changed();
        Assert.Equal("ann: hi all, 12:00", line.Listed);

        // Without the time there is none, unless a format asks for it.
        (preferences.ReadFormats.Message, preferences.ListTime) = ("", TimePlace.None);
        line.Changed();
        Assert.Equal("op ann: hi all", line.Listed);
    }

    [Fact]
    public void Roles_are_the_highest_status_and_what_someone_is_on_the_network()
    {
        Assert.Equal([Role.Owner, Role.ServerOperator, Role.Bot], RoleMark.Of("~@+", true, true).Select(r => r.Role));
        Assert.Equal(("@", "op", "op"), RoleMark.Of("@+", false, false).Select(r => (r.Sign, r.Name, r.Color)).Single());
        Assert.Equal((Role.Other, "!", "!"), RoleMark.Of("!", false, false).Select(r => (r.Role, r.Sign, r.Name)).Single());
        Assert.Empty(RoleMark.Of("", false, false));
        Assert.All(Enum.GetValues<Role>(), r => Assert.Contains(ChatColors.All, c => c.Name == new RoleMark(r, "", "").Color));
    }

    [Theory]
    [InlineData("orange", "#FFA500")]
    [InlineData("#f80", "#FF8800")]
    [InlineData(" 00ff00 ", "#00FF00")]
    [InlineData("window", null)]
    [InlineData("bluish", null)]
    [InlineData("#12", null)]
    [InlineData("#zzzzzz", null)]
    [InlineData("", null)]
    public void Colors_have_names_and_numbers(string text, string? expected) =>
        Assert.Equal(expected, ChatColors.Parse(text) is { } color ? ChatColors.Write(color) : null);

    [Fact]
    public void Every_color_can_be_read_whatever_the_user_chose()
    {
        var preferences = new Preferences();
        Rgb[] backgrounds = [Rgb.White, Rgb.From(0xCCE4F7), Rgb.From(0xFFF3C4), Rgb.From(0x1E1E1E), Rgb.From(0x264F78), Rgb.From(0x4A3F12)];
        foreach (var chosen in new[] { "", "yellow", "navy", "#808080" })
        {
            foreach (var color in ChatColors.All)
            {
                Assert.Null(ChatColors.Set(preferences, color.Name, chosen));
                Assert.Equal(chosen.Length > 0, preferences.Colors.ContainsKey(color.Name));
                Assert.All(backgrounds, b => Assert.True(ReadableColors.Contrast(ChatColors.Of(preferences, color, b.R < 100, b), b) >= 4.45, $"{color.Name} {chosen} on {b}"));
            }
        }

        Assert.NotNull(ChatColors.Set(preferences, "op", "bluish"));
        Assert.Equal("#808080", preferences.Colors["op"]);
    }

    [Fact]
    public void A_number_pressed_again_is_for_the_message_that_was_read() => OneThread.Run(async () =>
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(Noon);
        await using var t = ModelTests.InChannel(out var a, clock);
        var twice = TimeSpan.FromMilliseconds(500);
        var recent = new RecentMessages(clock);
        t.App.Preferences.TimeFormat = TimeFormat.Hours24;
        a.Add(Line(t.App.Wording, text: "first"));
        var (line, presses) = recent.Ask(a, 1, false, twice);
        Assert.Equal(("first", 1), (line!.Text, presses));

        // Another message comes in between, and it is still about the one that was read.
        a.Add(Line(t.App.Wording, text: "second"));
        clock.Advance(TimeSpan.FromMilliseconds(300));
        Assert.Equal((line, 2), recent.Ask(a, 1, false, twice));
        clock.Advance(TimeSpan.FromMilliseconds(300));
        Assert.Equal((line, 3), recent.Ask(a, 1, false, twice));

        // The fourth time starts again, and so do a pause, another number and the other keys.
        var (newer, count) = recent.Ask(a, 1, false, twice);
        Assert.Equal(("second", 1), (newer!.Text, count));
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(1, recent.Ask(a, 1, false, twice).Presses);
        Assert.Equal((line, 1), recent.Ask(a, 2, false, twice));
        Assert.Equal((line, 1), recent.Ask(a, 2, true, twice));
        Assert.Equal((line, 2), recent.Ask(a, 2, true, twice));
        Assert.Equal((null, 1), recent.Ask(a, 10_000, false, twice));
        Assert.Equal((null, 1), recent.Ask(a, 10_000, false, twice));

        var wording = t.App.Wording;
        var action = Line(wording, LineKind.Action, "waves");
        var joined = Line(wording, LineKind.Traffic, "bob joined");
        Assert.Equal(("ann: first", "* ann waves", "bob joined"), (wording.Copied(line), wording.Copied(action), wording.Copied(joined)));
        Assert.Equal([("Nick and message", "ann: first"), ("Only the message", "first"), ("Time, nick and message", "[12:00] ann: first"), ("Only the nick", "ann")], wording.CopiesOf(line));
        Assert.Equal([("Only the text", "bob joined"), ("Time and text", "[12:00] bob joined")], wording.CopiesOf(joined));
        Assert.Equal("first", wording.CopiedOtherwise(line));
        t.App.Preferences.CopyFormat = "{message}";
        t.App.Preferences.OtherCopyFormat = "{nick}";
        Assert.Equal(("first", "ann"), (wording.Copied(line), wording.CopiedOtherwise(line)));
        t.App.Preferences.CopyFormat = Wording.CopyFormats[2].Format;
        Assert.Equal(("[12:00] ann: first", "[12:00] * ann waves", "[12:00] bob joined"), (wording.Copied(line), wording.Copied(action), wording.Copied(joined)));
        string? copied = null;
        t.App.WindowAsked += (request, _, text) => copied = request == WindowRequest.Copy ? text : null;
        Assert.True(await Commands.TypedAsync(t.App, a, "/copy 2"));
        Assert.Equal("[12:00] ann: first", copied);
        Assert.False(await Commands.TypedAsync(t.App, a, "/copy cats"));

        // By itself, to read by letter and word.
        var time = Wording.Moment(line.Time);
        Assert.Equal([("Message from ann", "first\n\n" + time), ("Action from ann", "waves\n\n" + time), ("Message", "bob joined\n\n" + time)],
            new[] { line, action, joined }.Select(Wording.Viewed));
        string? viewed = null;
        t.App.WindowAsked += (request, _, text) => viewed = request == WindowRequest.View ? text : null;
        Assert.True(await Commands.TypedAsync(t.App, a, "/view"));
        Assert.Equal("1", viewed);
        Assert.False(await Commands.TypedAsync(t.App, a, "/view 9000"));
    });

    [Fact]
    public void Every_other_line_keeps_its_background() => OneThread.Run(async () =>
    {
        await using var t = ModelTests.InChannel(out var a);
        for (var i = 0; i < 4; i++)
        {
            a.Add(Line(t.App.Wording, text: "line " + i));
        }

        var last = a.Lines.TakeLast(4).Select(l => l.IsShaded).ToArray();
        Assert.True(last[0] != last[1] && last[1] != last[2] && last[2] != last[3]);
        a.Lines[^2].Follow(null);
        Assert.Equal(last[2], a.Lines[^2].IsShaded);
    });
}
