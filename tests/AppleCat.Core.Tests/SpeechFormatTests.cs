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

namespace AppleCat.Core.Tests;

public sealed class SpeechFormatTests
{
    private static string Fill(string format, string nick = "ann", string channel = "", string message = "hi") =>
        SpeechFormats.Fill(format, name => name switch { "nick" => nick, "channel" => channel, "message" => message, _ => "" });

    [Theory]
    [InlineData("{nick}[ on {channel}][, {network}]: {message}", "ann: hi")]
    [InlineData("[{time} ]{nick} says {message}", "ann says hi")]
    [InlineData("[note] {MESSAGE}", "[note] hi")]
    [InlineData("{message}", "hi")]
    [InlineData("[[{nick}]] [ {channel}]{message}", "[ann] hi")]
    [InlineData("[[[{channel}, ]{nick}]] {message}", "[ann] hi")]
    public void Leaves_out_what_has_nothing_to_say(string format, string expected) => Assert.Equal(expected, Fill(format));

    [Fact]
    public void What_others_write_is_never_filled_in()
    {
        Assert.Equal("ann on #a: {nick} [x]", Fill("{nick}[ on {channel}]: {message}", channel: "#a", message: "{nick} [x]"));
        Assert.Equal("[a]: hi", Fill("{nick}: {message}", nick: "[a]"));
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("{nick}: {message}", true)]
    [InlineData("{nick}", false)]
    [InlineData("{who}: {message}", false)]
    [InlineData("{message} {", false)]
    public void Says_what_is_wrong(string format, bool isGood) => Assert.Equal(isGood, SpeechFormats.WhyNot(format) is null);

    [Fact]
    public void The_word_mention_is_where_the_format_has_it()
    {
        var preferences = new Preferences { ListTime = TimePlace.None };
        string Read(string format)
        {
            preferences.ReadFormats.Message = format;
            return new ChatLine(new Wording(() => preferences)) { Kind = LineKind.Message, Time = DateTimeOffset.UnixEpoch, Sender = "ann", Text = "hello me", IsMention = true, Level = Levels.Public }.ToString();
        }

        Assert.Equal("ann: hello me, mention", Read(""));
        Assert.Equal("mention, ann: hello me", Read("[{mention}, ]{nick}: {message}"));
        Assert.Equal("ann: hello me", Read("{nick}: {message}"));
        Assert.Equal("ann, mention: hello me", Read("{nick}[, {mention}]: {message}"));
    }

    [Fact]
    public void Presets_say_mention_where_their_names_have_it()
    {
        foreach (var set in new[] { SpeechFormats.Speech, SpeechFormats.Reading })
        {
            foreach (var (name, formats) in set.Presets.Where(p => p.Name.Contains("mention", StringComparison.OrdinalIgnoreCase)))
            {
                var preferences = new Preferences { ListTime = TimePlace.None, SpokenTime = TimePlace.None, ReadFormats = formats.Copy(), SpeechFormats = formats.Copy() };
                var wording = new Wording(() => preferences);
                var line = new ChatLine(wording) { Kind = LineKind.Message, Time = DateTimeOffset.UnixEpoch, Sender = "ann", Text = "hello", IsMention = true, Level = Levels.Public };
                var read = set == SpeechFormats.Speech ? wording.Line(line) : line.ToString();
                var (at, message) = (read.IndexOf("mention", StringComparison.Ordinal), read.IndexOf("hello", StringComparison.Ordinal));
                Assert.True(name.StartsWith("Without", StringComparison.Ordinal) ? at < 0 : name.Contains("at the end", StringComparison.Ordinal) ? at > message : at >= 0 && at < message, $"{name}: {read}");
            }
        }
    }

    [Theory]
    [InlineData("none", "free five stop surprise")]
    [InlineData("struck_out", "free five struck out stop surprise")]
    [InlineData("all", "free bold five struck out stop in red on blue surprise hidden")]
    public void Formatting_can_be_left_out_or_said_in_words(string choice, string expected) => OneThread.Run(async () =>
    {
        await using var t = ModelTests.InChannel(out var a);
        Assert.True(await Commands.TypedAsync(t.App, a, "/set speech_formatting " + choice));
        t.Listener.Take();
        t.Network.Handle(ModelTests.Said("ann", "\u0002free\u0002 \u001efive\u001e \u000304,02stop\u000f \u000301,01surprise\u000f"));
        Assert.Contains(expected, Assert.Single(t.Listener.Take()), StringComparison.Ordinal);
        var line = Assert.Single(a.Lines, l => l.IsChat);
        Assert.Contains(expected, line.Spoken, StringComparison.Ordinal);
        Assert.Contains(expected, line.Listed, StringComparison.Ordinal);
        Assert.Equal("free five stop surprise", line.PlainText);
        Assert.Equal("ann: free five stop surprise", t.App.Wording.Copied(line));
    });

    [Fact]
    public void By_default_only_struck_out_words_are_named() => OneThread.Run(async () =>
    {
        await using var t = ModelTests.InChannel(out var a);
        t.Network.Handle(ModelTests.Said("ann", "Meet at \u001efive\u001e \u0002six\u0002"));
        Assert.Contains("Meet at five struck out six", Assert.Single(t.Listener.Take()), StringComparison.Ordinal);
        Assert.Contains("Meet at five struck out six", Assert.Single(a.Lines, l => l.IsChat).Spoken, StringComparison.Ordinal);
    });

    [Fact]
    public void The_network_and_the_buffer_can_each_choose_how_to_say_formatting() => OneThread.Run(async () =>
    {
        await using var t = ModelTests.InChannel(out var a);
        var other = t.Network.Open("#b", ConversationKind.Channel);
        const string Text = "\u0002bold\u0002 \u001eold\u001e";
        t.Network.Handle(ModelTests.Said("ann", Text));
        t.Network.Handle(ModelTests.Said("ann", Text, "#b"));
        var first = Assert.Single(a.Lines, l => l.IsChat);
        var second = Assert.Single(other.Lines, l => l.IsChat);
        async Task Set(string value) => Assert.True(await Commands.TypedAsync(t.App, a, value), t.App.Announcer.Last);
        await Set("/set speech_formatting none");
        Assert.EndsWith("bold old", first.Spoken, StringComparison.Ordinal);
        await Set("/network set speech_formatting all");
        Assert.EndsWith("bold bold old struck out", first.Spoken, StringComparison.Ordinal);
        await Set("/chanset speech_formatting struck_out");
        Assert.EndsWith("bold old struck out", first.Spoken, StringComparison.Ordinal);
        Assert.EndsWith("bold bold old struck out", second.Listed, StringComparison.Ordinal);
        await Set("/chanset -default speech_formatting");
        Assert.EndsWith("bold bold old struck out", first.Listed, StringComparison.Ordinal);
        await Set("/network set -default speech_formatting");
        Assert.EndsWith("bold old", first.Spoken, StringComparison.Ordinal);
    });

    /// <summary>Screen readers say the period of "hello., mention".</summary>
    [Fact]
    public void No_comma_follows_the_end_of_a_sentence()
    {
        var preferences = new Preferences { ListTime = TimePlace.None, SpokenTime = TimePlace.None };
        preferences.SpeechFormats.Action = "{nick} {message}[, {mention}]";
        var wording = new Wording(() => preferences);
        ChatLine Line(string text, LineKind kind = LineKind.Action) => new(wording) { Kind = kind, Time = DateTimeOffset.UnixEpoch, Sender = "ann", Text = text, IsMention = true, Level = Levels.Public };
        Assert.Equal("ann hugs me. mention", Line("hugs me.").ToString());
        Assert.Equal("ann hugs me. mention", wording.Line(Line("hugs me.")));
        Assert.Equal("ann hugs me! mention", Line("hugs me!").ToString());
        Assert.Equal("ann hugs me, mention", Line("hugs me").ToString());
        preferences.ListTime = TimePlace.After;
        preferences.ReadFormats.Action = "{nick} {message}";
        Assert.StartsWith("ann hugs me. ", Line("hugs me.").ToString(), StringComparison.Ordinal);
        preferences.ListTime = TimePlace.None;
        preferences.ReadFormats.Message = "{message}, {nick}";
        Assert.Equal("Hello me. ann", Line("Hello me.", LineKind.Message).ToString());
    }

    [Fact]
    public void Every_preset_can_be_used()
    {
        foreach (var (_, formats) in SpeechFormats.Speech.Presets.Concat(SpeechFormats.List.Presets).Concat(SpeechFormats.Reading.Presets))
        {
            Assert.All(SpeechFormats.Speech.All.Concat(SpeechFormats.List.All), f => Assert.Null(SpeechFormats.WhyNot(f.Read(formats))));
        }

        Assert.StartsWith("Current buffer: ann: hello", SpeechFormats.Examples(SpeechFormats.Speech, new(), null), StringComparison.Ordinal);
    }

    [Fact]
    public void Signs_written_as_text_stay_when_emoji_are_left_out()
    {
        var p = new Preferences { SpokenEmoji = SpokenEmoji.None };
        Assert.Equal("go", SpokenText.Clean("⌚⏰ go", p));
        Assert.Equal("✗ no ✓ yes ★ ➡ ⬅", SpokenText.Clean("✗ no ✓ yes ★ ➡ ⬅", p));
        Assert.Equal("go", SpokenText.Clean("➡️⬅️ go", p));
    }

    [Fact]
    public void A_number_and_a_count_are_separated_without_an_extra_space() =>
        Assert.Equal("3, 3 😀", SpokenText.Clean("3 😀😀😀", new Preferences { SpokenEmoji = SpokenEmoji.CountRepeats }));

    [Fact]
    public void Copying_a_line_without_the_time_leaves_out_the_brackets()
    {
        var p = new Preferences { TimeLevels = Levels.None };
        var wording = new Wording(() => p);
        var line = new ChatLine(wording) { Kind = LineKind.Message, Time = DateTimeOffset.UnixEpoch, Sender = "ann", Text = "hello []", Level = Levels.Public };
        var format = Wording.CopyFormats[2].Format;
        Assert.Equal("ann: hello []", wording.Copied(line, format));
        p.TimeLevels = Levels.Public;
        Assert.Equal($"[{wording.Time(line)}] ann: hello []", wording.Copied(line, format));
    }

    [Fact]
    public void The_list_of_channels_after_joining_uses_plain_names() => OneThread.Run(async () =>
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        await using var t = ModelTests.InChannel(out var a, clock);
        var b = t.Network.Open("#new_cats", ConversationKind.Channel);
        b.IsIn = true;
        t.App.Preferences.SpeaksPlainNames = true;
        t.App.Announcer.JoinedToo(a);
        t.App.Announcer.JoinedToo(b);
        clock.Advance(TimeSpan.FromSeconds(3));
        t.App.Announcer.Tick();
        Assert.Contains(t.Listener.Said, s => s.Contains("joined a, new cats", StringComparison.OrdinalIgnoreCase));
    });

    [Fact]
    public void Emoji_and_links_can_be_short()
    {
        var p = new Preferences { SpokenEmoji = SpokenEmoji.CountRepeats, SpokenLinks = SpokenLinks.Site };
        Assert.Equal("so 3 😂 link to example.com.", SpokenText.Clean("so 😂😂😂 https://www.example.com/a?b=c.", p));
        p.SpokenEmoji = SpokenEmoji.None;
        p.SpokenLinks = SpokenLinks.Word;
        Assert.Equal("so  link", SpokenText.Clean("so 😂 http://example.com", p));
        Assert.Equal("emoji", SpokenText.Clean("👍", p));
        Assert.Equal("5 cats #1", SpokenText.Clean("5 cats #1", p));
    }
}
