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
    [InlineData("lol")]
    [InlineData("jacol")]
    [InlineData("thum")]
    public void A_guess_is_offered_but_is_not_sent(string name)
    {
        Assert.NotEmpty(Emoji.Find(name));
        Assert.Null(Emoji.Finish($":{name}:", name.Length + 2));
    }

    [Theory]
    [InlineData("I :heart:", "I ❤️")]
    [InlineData(":tada:", "🎉")]
    [InlineData(":smile:", "😄")]
    [InlineData(":+1:", "👍")]
    [InlineData(":100:", "💯")]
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

    [Theory]
    [InlineData("plugin")]
    [InlineData("script")]
    [InlineData("history")]
    public void Tab_offers_the_actions_the_command_describes(string name) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var usage = Commands.Find(t.App, name)!.Usage;
        var actions = usage.Trim('[', ']').Split(", ").Select(part => part.Split(' ')[part.StartsWith("or ", StringComparison.Ordinal) ? 1 : 0]);
        var text = $"/{name} ";
        var choices = Completion.Start(t.Network.Server, text, text.Length)!.Choices;
        Assert.Equal(actions.Order(StringComparer.Ordinal), choices.Order(StringComparer.Ordinal));
        foreach (var word in choices)
        {
            var start = text + word;
            Assert.Contains(word, Completion.Start(t.Network.Server, start, start.Length)!.Choices);
        }
    });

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

    [Theory]
    [InlineData("msg")]
    [InlineData("query")]
    [InlineData("whois")]
    public void A_command_offers_private_chats_after_the_people_here(string command) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var here = t.Network.Open("#cats", ConversationKind.Channel);
        here.SetPeople([new(new("allie"), "")]);
        t.Network.Open("alice", ConversationKind.Chat);
        t.Network.Open("Allie", ConversationKind.Chat);
        var text = $"/{command} al";
        Assert.Equal(["allie", "alice"], Completion.Start(here, text, text.Length)!.Choices);
        Assert.Equal(["allie"], Completion.Start(here, "hello al", 8)!.Choices);
    });

    [Fact]
    public void Replies_say_whom_they_are_for_and_quote_for_older_clients() => OneThread.Run(async () =>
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

    [Theory]
    [InlineData("/upload ")]
    [InlineData("/upload -keep ")]
    [InlineData("/dcc send alice ")]
    [InlineData("/cat ")]
    public void A_path_can_start_with_a_quote(string command) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var folder = Directory.CreateTempSubdirectory("applecat-path-");
        try
        {
            var pictures = folder.CreateSubdirectory("my pictures").FullName + Path.DirectorySeparatorChar;
            var file = Path.Combine(folder.FullName, "our cat.png");
            await File.WriteAllTextAsync(file, "");
            string? Complete(string path)
            {
                var text = command + path;
                var offer = Completion.Start(t.Network.Server, text, text.Length);
                offer?.Move(1);
                return offer?.Text;
            }

            foreach (var quote in new[] { "", "\"" })
            {
                Assert.Equal(command + quote + pictures, Complete(quote + pictures[..^10]));
                Assert.Equal(command + quote + pictures, Complete(quote + pictures[..^6]));
                Assert.Equal(command + quote + file + " ", Complete(quote + file[..^9]));
                Assert.Equal(command + quote + file + " ", Complete(quote + file[..^5]));
            }
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    });

    [Fact]
    public void Times_are_the_servers_unless_the_user_wants_when_it_got_here() => OneThread.Run(async () =>
    {
        // The server is ten minutes ahead.
        await using var t = new TestApp(clock: new Microsoft.Extensions.Time.Testing.FakeTimeProvider(Noon));
        var a = t.Network.Open("#a", ConversationKind.Channel);
        ChatLine Said(bool isHistory) => new(t.App.Wording) { Kind = LineKind.Message, Level = Levels.Public, Time = Noon.AddMinutes(10), Sender = "ann", Text = "hi", IsHistory = isHistory };
        var (line, older) = (Said(false), Said(true));
        a.Add(line);
        a.Add(older);
        string At(int minutes) => t.App.Wording.Time(Noon.AddMinutes(minutes));
        Assert.False(t.App.Preferences.UsesOwnClock);
        Assert.Equal((At(10), At(10)), (t.App.Wording.Time(line), t.App.Wording.Time(older)));
        t.App.Preferences.UsesOwnClock = true;
        Assert.Equal((At(0), At(10)), (t.App.Wording.Time(line), t.App.Wording.Time(older)));
    });

    [Fact]
    public void A_quote_is_sent_with_a_linked_reply_too_and_read_only_once() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config("#a")) { Server = server };
        t.App.Preferences.QuotesReplies = true;
        await t.App.StartAsync();
        await server.Accept("message-tags");
        await server.Send(":me!u@h JOIN #a", "@msgid=1 :ann!a@h PRIVMSG #a :are you around?");
        await t.Until(() => t.Network.Find("#a")?.Find("1") is not null, "the question");
        var a = t.Conversation("#a");
        Assert.True(await Commands.TypedAsync(t.App, a, "yes", a.Find("1")));
        var sent = await server.Expect("@");
        Assert.Contains("+draft/reply=1", sent, StringComparison.Ordinal);
        Assert.EndsWith("PRIVMSG #a :ann: (are you around?) - yes", sent, StringComparison.Ordinal);

        // Bob's program does the same, and cy's doesn't link the reply.
        await server.Send(
            "@msgid=2;+draft/reply=1 :bob!b@h PRIVMSG #a :ann: (are you around?) - \u0002me\u0002 too",
            "@msgid=3;+draft/reply=2 :ann!a@h PRIVMSG #a :bob: (ann: me too) - good",
            "@msgid=4 :cy!c@h PRIVMSG #a :ann: (are you around?) - no");
        await t.Until(() => a.Find("4") is not null, "the answers");
        Assert.Equal("ann: \u0002me\u0002 too", a.Find("2")!.ShownText);
        Assert.Equal("ann: (are you around?) - me too", a.Find("2")!.PlainText);
        Assert.Contains("me too", a.Find("2")!.Spoken, StringComparison.Ordinal);
        Assert.Equal(a.Find("2")!.Spoken.IndexOf("are you around", StringComparison.Ordinal), a.Find("2")!.Spoken.LastIndexOf("are you around", StringComparison.Ordinal));
        Assert.Equal("bob: good", a.Find("3")!.ShownText);
        Assert.Equal("ann: (are you around?) - no", a.Find("4")!.ShownText);
    });

    [Theory]
    [InlineData(false, "Enter")]
    [InlineData(true, "Return")]
    public void It_is_said_how_to_choose(bool mac, string key)
    {
        var before = Needs.IsMac;
        try
        {
            Needs.IsMac = () => mac;
            Assert.Equal("cat, 1 of 5. Tab to use it, Down arrow to choose", Wording.Suggestion("cat", 0, 5, Wording.SuggestionKeys(5, isChosen: false, enterTakesFirst: false)));
            Assert.Equal($"cat, 1 of 5. {key} to use it, Down arrow to choose", Wording.Suggestion("cat", 0, 5, Wording.SuggestionKeys(5, isChosen: false, enterTakesFirst: true)));
            Assert.Equal("cat, 1 suggestion. Tab to use it", Wording.Suggestion("cat", 0, 1, Wording.SuggestionKeys(1, isChosen: false, enterTakesFirst: false)));
            Assert.Equal($"dog, 2 of 5. {key} to use it", Wording.Suggestion("dog", 1, 5, Wording.SuggestionKeys(5, isChosen: true, enterTakesFirst: false)));
            Assert.Equal("dog, 2 of 5", Wording.Suggestion("dog", 1, 5, ""));
        }
        finally
        {
            Needs.IsMac = before;
        }
    }
}
