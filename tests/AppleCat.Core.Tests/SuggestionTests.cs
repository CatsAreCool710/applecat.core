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
using AppleCat.Irc.Session;
using Xunit;

namespace AppleCat.Core.Tests;

public sealed class SuggestionTests
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("heart", "❤️")]
    [InlineData("redheart", "❤️")]
    [InlineData("red_heart", "❤️")]
    [InlineData("thumbs", "👍")]
    [InlineData("+1", "👍")]
    [InlineData("-1", "👎")]
    [InlineData("tada", "🎉")]
    [InlineData("jacol", "🎃")]
    [InlineData("fire", "🔥")]
    [InlineData("pencil", "✏️")]
    public void Emoji_are_found_by_name(string name, string emoji) => Assert.Equal(emoji, Emoji.Find(name).FirstOrDefault()?.Text);

    [Theory]
    [InlineData("I :heart:", "I ❤️")]
    [InlineData(":tada:", "🎉")]
    [InlineData("see you at 10:30:", null)]
    [InlineData("http://a.test:", null)]
    [InlineData(":zzqqxx:", null)]
    [InlineData("a::", null)]
    public void A_second_colon_puts_the_emoji_in(string typed, string? result)
    {
        var done = Emoji.Finish(typed, typed.Length);
        Assert.Equal(result, done?.Text);
        Assert.True(done is null || done.Value.Caret == done.Value.Text.Length);
    }

    [Fact]
    public void Offers_commands_nicks_channels_and_emoji_but_not_for_plain_words_or_passwords() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var a = t.Network.Open("#a", ConversationKind.Channel);
        a.SetPeople([new(new("ann"), "")]);
        Completion? Offer(string text) => Completion.Suggest(a, text, text.Length);

        var commands = Offer("/jo")!;
        Assert.Contains("/join", commands.Choices);
        Assert.NotEqual("", commands.About(commands.Choices.ToList().IndexOf("/join")));
        Assert.Equal(["ann"], Offer("hello @a")!.Choices);
        Assert.Equal(["#a"], Offer("see #")?.Choices ?? ["#a"]);
        var emoji = Offer("so :thum")!;
        Assert.Equal(("👍", "thumbs up"), (emoji.Choices[0], emoji.Spoken(0)));
        emoji.Choose(0);
        Assert.Equal(("so 👍 ", "thumbs up"), (emoji.Text, emoji.Chosen));
        Assert.Null(Offer("hello an"));
        Assert.Null(Offer("/"));
        Assert.Null(Offer("/msg NickServ identify :heart"));
        Assert.Null(Offer("at 10:30"));
    });

    [Fact]
    public void Replies_say_whom_they_are_for_and_quote_where_replies_are_not_known() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var a = t.Network.Open("#a", ConversationKind.Channel);
        var chat = t.Network.Open("ann", ConversationKind.Chat);
        ChatLine Said(Conversation where, string text, string onlyFor = "", bool isOwn = false)
        {
            var line = new ChatLine(t.App.Wording) { Kind = LineKind.Message, Time = Noon, Sender = isOwn ? "me" : "ann", Text = text, OnlyFor = onlyFor, IsOwn = isOwn };
            where.Add(line);
            return line;
        }

        var hello = Said(a, "are you around?");
        Assert.Equal("ann: yes", Replies.Write(a, hello, "yes"));
        Assert.Equal("Ann, yes", Replies.Write(a, hello, "Ann, yes"));
        Assert.Equal("yes", Replies.Write(chat, Said(chat, "hi"), "yes"));
        t.App.Preferences.QuotesReplies = true;
        Assert.Equal("ann: (are you around?) - yes", Replies.Write(a, hello, "yes"));
        Assert.Equal("(mine) - more", Replies.Write(a, Said(a, "mine", isOwn: true), "more"));
        Assert.Equal("ann: yes", Replies.Write(a, Said(a, "for operators", onlyFor: "@"), "yes"));
        Assert.Equal("ann: yes", Replies.Write(a, Said(chat, "private"), "yes"));
        t.App.Preferences.NamesInReplies = false;
        Assert.Equal("(are you around?) - yes", Replies.Write(a, hello, "yes"));
    });
}
