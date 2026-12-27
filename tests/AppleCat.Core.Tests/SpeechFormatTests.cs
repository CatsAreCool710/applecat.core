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
            return new ChatLine(new Wording(() => preferences)) { Kind = LineKind.Message, Time = DateTimeOffset.UnixEpoch, Sender = "ann", Text = "hello me", IsMention = true }.ToString();
        }

        Assert.Equal("ann: hello me, mention", Read(""));
        Assert.Equal("mention, ann: hello me", Read("[{mention}, ]{nick}: {message}"));
        Assert.Equal("ann: hello me", Read("{nick}: {message}"));
    }

    [Fact]
    public void Every_preset_can_be_used()
    {
        foreach (var (_, formats) in SpeechFormats.Speech.Presets.Concat(SpeechFormats.List.Presets).Concat(SpeechFormats.Reading.Presets))
        {
            Assert.All(SpeechFormats.Speech.All.Concat(SpeechFormats.List.All), f => Assert.Null(SpeechFormats.WhyNot(f.Read(formats))));
        }

        Assert.StartsWith("Current conversation: ann: hello", SpeechFormats.Examples(SpeechFormats.Speech, new(), null), StringComparison.Ordinal);
    }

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
