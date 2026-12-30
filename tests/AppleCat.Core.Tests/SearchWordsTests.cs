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

/// <summary>What is typed to search for, and that everything that searches reads it the same way.</summary>
public sealed class SearchWordsTests
{
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    private static SearchWords Read(string text) => SearchWords.Read(text, Now, Berlin);

    private static string Texts(IEnumerable<FoundLine> found) => string.Join('|', found.Select(f => f.Line.Text));

    [Theory]
    [InlineData("dinner tomorrow", "dinner tomorrow", "", "")]
    [InlineData("  a  b ", "a  b", "", "")]
    [InlineData("from:ann dinner", "dinner", "", "ann")]
    [InlineData("dinner FROM:Ann  tomorrow", "dinner tomorrow", "", "Ann")]
    [InlineData("from:ann from:bob", "", "", "ann,bob")]
    [InlineData("from: ann", "from: ann", "", "")]
    [InlineData("from:\"Ann B\" x", "x", "", "Ann B")]
    [InlineData("\"exact words\" more", "more", "exact words", "")]
    [InlineData("\"say \"hi\", now\"", "", "say \"hi\", now", "")]
    [InlineData("\"from:ann\" x", "x", "from:ann", "")]
    [InlineData("\"\" x", "x", "", "")]
    [InlineData("5\" disk", "5\" disk", "", "")]
    [InlineData("\"not closed", "\"not closed", "", "")]
    [InlineData("http://x.example.org re:cats 12:30 ::", "http://x.example.org re:cats 12:30 ::", "", "")]
    [InlineData("has:cats mentions:ann xfrom:ann", "has:cats mentions:ann xfrom:ann", "", "")]
    public void Words_quotes_and_people(string typed, string text, string exact, string senders)
    {
        var words = Read(typed);
        Assert.Equal((text, exact, senders, null), (words.Text, string.Join('|', words.Exact), string.Join(',', words.Senders), words.Problem));
    }

    [Theory]
    [InlineData("before:2026-12-28", null, "2026-12-28 00:00 +1")]
    [InlineData("after:2026-12-28", "2026-12-29 00:00 +1", null)]
    [InlineData("during:2026-12-28", "2026-12-28 00:00 +1", "2026-12-29 00:00 +1")]
    [InlineData("during:2026-7", "2026-07-01 00:00 +2", "2026-08-01 00:00 +2")]
    [InlineData("during:2026", "2026-01-01 00:00 +1", "2027-01-01 00:00 +1")]
    [InlineData("after:2025", "2026-01-01 00:00 +1", null)]
    [InlineData("before:TODAY", null, "2026-12-28 00:00 +1")]
    [InlineData("during:yesterday", "2026-12-27 00:00 +1", "2026-12-28 00:00 +1")]
    [InlineData("after:2026-01-01 before:2026-02-01 before:2026-03", "2026-01-02 00:00 +1", "2026-02-01 00:00 +1")]

    // The day on which the clocks change has 23 or 25 hours.
    [InlineData("during:2026-03-29", "2026-03-29 00:00 +1", "2026-03-30 00:00 +2")]
    [InlineData("during:2026-10-25", "2026-10-25 00:00 +2", "2026-10-26 00:00 +1")]
    public void Days_are_those_where_the_user_is(string typed, string? since, string? until)
    {
        static string? Written(DateTimeOffset? time) => time?.ToString("yyyy-MM-dd HH:mm z", System.Globalization.CultureInfo.InvariantCulture);
        var words = Read(typed);
        Assert.Equal((since, until, null), (Written(words.Since), Written(words.Until), words.Problem));
    }

    [Theory]
    [InlineData("before:tomorow dinner")]
    [InlineData("after:2026-13")]
    [InlineData("during:2026-02-30")]
    [InlineData("during:26")]
    [InlineData("during:0001")]
    [InlineData("during:9999")]
    [InlineData("dinner before:12:30")]
    public void A_wrong_date_is_a_problem(string typed)
    {
        Assert.Contains("isn't a date. Type it as in ", Read(typed).Problem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("the cat sat", "cat", true)]
    [InlineData("concatenate", "cat", false)]
    [InlineData("concat cat", "cat", true)]
    [InlineData("Cat, sat", "cat, SAT", true)]
    [InlineData("well :-)", ":-)", true)]
    [InlineData("黒猫です", "猫", true)]
    [InlineData("", "cat", false)]
    public void Exact_words_are_no_part_of_others(string text, string words, bool isThere) => Assert.Equal(isThere, SearchWords.HasExact(text, words));

    private static StoredLine Line(int day, string text, string sender = "ann", bool isMention = false, LineKind kind = LineKind.Message) =>
        new(TypedTime.First(new DateTime(2026, 11, day, 12, 0, 0), TimeZoneInfo.Local), kind, sender, text, IsMention: isMention);

    private static TestApp App() => new(settings: new Settings
    {
        Networks = [new() { Name = "Example", Host = "irc.test", Nick = "me" }, new() { Name = "Other net", Host = "irc2.test", Nick = "me" }],
    });

    [Theory]
    [InlineData("😀", "nice 😀|hello 😀")]
    [InlineData(":)", "nice :)")]
    [InlineData("nice 😀", "nice 😀")]
    [InlineData("😀 nice", "nice 😀")]
    [InlineData("😀 from:bob", "hello 😀")]
    [InlineData("nice 😀 :)", "")]
    public void A_sign_counts_even_without_quotes(string typed, string wanted) => OneThread.Run(async () =>
    {
        await using var t = App();
        var history = t.App.History;
        var id = t.App.Networks[0].Config.Id;
        history.Add(id, "#a", Line(1, "hello 😀", "bob"));
        history.Add(id, "#a", Line(2, "nice 😀"));
        history.Add(id, "#a", Line(3, "nice :)"));
        history.Add(id, "#a", Line(4, "nice"));
        var found = await t.App.Finding.SearchAsync(typed, null, null, null, false).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(history.Problem);
        Assert.Equal(wanted, Texts(found));
    });

    [Theory]
    [InlineData("\u00034hello world", "hello")]
    [InlineData("\u000304hello world", "\"hello world\"")]
    [InlineData("\u000304,03hello world", "hello")]
    [InlineData("he\u0002llo", "hello")]
    [InlineData("he\u0016llo", "hello")]
    [InlineData("\u0003044ever", "4ever")]
    [InlineData("黑\u0002猫", "黑猫")]
    public void A_word_is_found_through_formatting(string text, string typed) => OneThread.Run(async () =>
    {
        await using var history = new HistoryStore(null);
        history.Add("n", "#a", Line(1, text) with { MessageId = "m" });
        var found = await history.SearchAsync(typed).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(history.Problem);
        Assert.Equal(text, Assert.Single(found).Line.Text);
        history.Delete("n", "#a", "m");
        Assert.Empty(await history.SearchAsync(typed).WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Null(history.Problem);
    });

    [Fact]
    public void The_history_finds_what_all_of_it_says() => OneThread.Run(async () =>
    {
        await using var t = App();
        var (one, two) = (t.App.Networks[0].Config.Id, t.App.Networks[1].Config.Id);
        var history = t.App.History;
        history.Add(one, "#cats", Line(1, "the black cat sat", "Ann"));
        history.Add(one, "#cats", Line(2, "cat the black", "bob"));
        history.Add(one, "#cats", Line(3, "concatenate https://example.org/a", "bob"));
        history.Add(one, "ann", Line(4, "me: the black cats", isMention: true));
        history.Add(two, "#cats", Line(5, "\u0002the\u0002 black cat, again"));
        history.Add(two, "#dogs", Line(6, "50% \\ of_it from:ann :-)"));
        history.Add(two, "#dogs", Line(7, "ann joined", "", kind: LineKind.Traffic));
        history.Add("gone", "#cats", Line(8, "an old cat"));

        async Task Finds(string typed, string wanted)
        {
            Assert.Equal((typed, wanted), (typed, Texts(await history.SearchAsync(typed))));
            Assert.Equal((typed, wanted), (typed, Texts(await t.App.Finding.SearchAsync(typed, null, null, null, false))));
        }

        await Finds("black cat", "\u0002the\u0002 black cat, again|me: the black cats|cat the black|the black cat sat");
        await Finds("\"black cat\"", "\u0002the\u0002 black cat, again|the black cat sat");
        await Finds("\"the black\" cat from:ANN", "\u0002the\u0002 black cat, again|me: the black cats|the black cat sat");
        await Finds("from:bob", "concatenate https://example.org/a|cat the black");
        await Finds("from:bob from:ann before:2026-11-03", "cat the black|the black cat sat");
        await Finds("in:#CATS on:example", "concatenate https://example.org/a|cat the black|the black cat sat");
        await Finds("cat in:#cats", "an old cat|\u0002the\u0002 black cat, again|cat the black|the black cat sat");
        await Finds("cat in:#cats in:ann on:example after:2026-11-01", "me: the black cats|cat the black");
        await Finds("on:\"other NET\" black", "\u0002the\u0002 black cat, again");
        await Finds("on:removed", "an old cat");
        await Finds("has:link", "concatenate https://example.org/a");
        await Finds("mentions:me", "me: the black cats");
        await Finds("mentions:me on:\"Other net\"", "");
        await Finds("mentions:me before:2026-11-04", "");
        await Finds("during:2026-11-02", "cat the black");
        await Finds("cat after:2026-11-04", "an old cat|\u0002the\u0002 black cat, again");
        await Finds("\"from:ann\"", "50% \\ of_it from:ann :-)");
        await Finds("\":-)\"", "50% \\ of_it from:ann :-)");
        await Finds("http://x", "");
        await Finds("https://example.org", "concatenate https://example.org/a");
        await Finds("in:#nowhere", "");
        await Finds("cat in:#nowhere", "");
        await Finds("before:never cat", "");
        await Finds("on:Nowhere cat", "");
        await Finds("", "");

        // Only so many, and those are the newest of all places.
        Assert.Equal("ann joined|50%", string.Join('|', (await history.LatestAsync(two, "#dogs", 9)).Reverse().Select(l => l.Text.Split(" \\")[0])));
        Assert.Equal("an old cat|50% \\ of_it from:ann :-)", Texts(await history.SearchAsync("after:2025", limit: 2)));
        Assert.Equal("cat the black", Texts(await history.SearchAsync("in:#cats before:2026-11-03", one, limit: 1)));
        Assert.Equal("", Texts(await history.SearchAsync("in:#dogs", one)));
        Assert.Null(history.Problem);
    });

    [Fact]
    public void Nothing_that_is_typed_is_a_command_for_the_history() => OneThread.Run(async () =>
    {
        await using var t = App();
        var history = t.App.History;
        var id = t.App.Networks[0].Config.Id;
        history.Add(id, "#cats", Line(1, "one cat"));
        string[] odd = ["'", "\"", "\\", "%", "_", "*", "(", ")", "OR", "NOT", "NEAR(a b)", "^cat", "text:cat", "'; DROP TABLE lines; --", "\0", "a\0b", "$v0", "\"\"\"", "{a}", "猫'\"%"];
        foreach (var one in odd)
        {
            foreach (var typed in new[] { one, $"\"{one}\"", $"from:{one}", $"in:{one}", $"cat {one}", $"\"cat {one}\" from:\"{one}\" in:\"{one}\"" })
            {
                await history.SearchAsync(typed);
                await history.SearchAsync(typed, id, "#cats", one);
                Assert.True(history.Problem is null, $"{typed}: {history.Problem}");
            }
        }

        Assert.Single(await history.SearchAsync("cat"));
    });

    [Fact]
    public void Many_places_are_gone_through_newest_first() => OneThread.Run(async () =>
    {
        await using var store = new HistoryStore(null);
        for (var i = 0; i < 300; i++)
        {
            store.Add("n" + (i % 3), $"#c{i % 40}", new(DateTimeOffset.UnixEpoch.AddMinutes(i * 7 % 300), LineKind.Message, i % 2 == 0 ? "ann" : "bob", $"line {i * 7 % 300}"));
        }

        var found = await store.SearchAsync("from:ann", limit: 20);
        var all = await store.SearchAsync("from:ann", limit: 500);
        Assert.Equal(150, all.Length);
        Assert.Equal(all.OrderByDescending(f => f.Line.Time).Take(20), found);
        Assert.Equal(all.Where(f => f.NetworkId == "n1").Take(20), await store.SearchAsync("from:ann", "n1", limit: 20));
    });

    [Fact]
    public void Finding_in_a_conversation_reads_the_same_and_goes_on() => OneThread.Run(async () =>
    {
        await using var t = App();
        var network = t.App.Networks[0];
        for (var i = 0; i < 4000; i++)
        {
            t.App.History.Add(network.Config.Id, "#cats", new(TypedTime.First(new DateTime(2020, 1, 1), TimeZoneInfo.Local).AddHours(i), LineKind.Message, i % 2 == 0 ? "ann" : "bob",
                i switch { 10 => "a black cat", 12 => "a cat, black", 14 => "black catalog www.example.org", _ => $"line {i}" }, IsMention: i == 12));
        }

        var here = network.OpenLeft("#cats");
        await here.Loading;
        var found = new List<string>();
        t.App.LineAsked += (_, l) => found.Add(l.Text);
        Task<bool> Type(string text) => Commands.TypedAsync(t.App, here, text);

        // Far back, and between two days.
        Assert.True(await Type("/find from:ann during:2020-01-01 cat"));
        Assert.True(await Type("/find -older"));
        Assert.True(await Type("/find -older"));
        var last = await Type("/find -older");
        Assert.Equal(["black catalog www.example.org", "a cat, black", "a black cat"], found);
        Assert.False(last);
        found.Clear();

        async Task First(string typed, string wanted)
        {
            Finding.Stop(here);
            found.Clear();
            Assert.True(await Type("/find " + typed), typed);
            Assert.Equal((typed, wanted), (typed, found[^1]));
        }

        await First("\"black cat\"", "a black cat");
        await First("black cat", "black catalog www.example.org");
        await First("has:link", "black catalog www.example.org");
        await First("mentions:me", "a cat, black");
        await First("in:#cats on:Example from:bob before:2020-01-02", "line 23");
        await First("after:2020-01-01", "line 3999");

        // What was found is marked where it stands.
        Finding.Start(here, "\"black\" from:ann cat");
        var line = here.Lines.First(l => l.Text == "a cat, black");
        Assert.Equal(["cat", "black"], here.Found!.In(line, line.PlainText).Select(p => line.PlainText.Substring(p.Start, p.Length)));

        // Told once, and the next asks for other words.
        t.Listener.Take();
        found.Clear();
        Assert.False(await Type("/find before:never cat"));
        Assert.StartsWith("! never isn't a date", Assert.Single(t.Listener.Take()), StringComparison.Ordinal);
        Assert.False(Finding.HasStarted(here));
        Assert.False(await Type("/find cat in:#dogs"));
        Assert.Equal("! " + Finding.Elsewhere, Assert.Single(t.Listener.Take()));
        Assert.False(await Type("/find cat on:Nowhere"));
        Assert.Equal("! There is no network Nowhere", Assert.Single(t.Listener.Take()));
        Assert.Empty(found);

        // The same in lists.
        Assert.True(await Type("/lastlog \"black cat\""));
        Assert.Contains("1 line. ", t.Listener.Take()[^1], StringComparison.Ordinal);
        Assert.True(await Type("/lastlog -count from:ann during:2020-01-01"));
        Assert.Equal("! 12 lines", t.Listener.Take()[^1]);
        Assert.False(await Type("/lastlog during:nonsense"));
        Assert.True(await Type("/lastlog -count -regex ^ann.*during:|black$"));
        Assert.Equal("! 1 line", t.Listener.Take()[^1]);
    });

    [Fact]
    public void A_problem_is_told_before_a_window_opens_and_after_one_searched() => OneThread.Run(async () =>
    {
        await using var t = App();
        var asked = new List<string>();
        t.App.WindowAsked += (_, _, text) => asked.Add(text);
        var here = t.App.Networks[0].Server;
        Assert.False(await Commands.TypedAsync(t.App, here, "/search during:nonsense"));
        Assert.Empty(asked);
        Assert.True(await Commands.TypedAsync(t.App, here, "/search during:2026 cats"));
        Assert.Equal(["during:2026 cats"], asked);
        Assert.False(await Commands.TypedAsync(t.App, here, "/gsearch after:nonsense cats"));
        Assert.StartsWith("! nonsense isn't a date", t.Listener.Take()[^1], StringComparison.Ordinal);

        // A window says that nothing was found, and what is wrong is what is heard last.
        Assert.Empty(await t.App.Finding.SearchAsync("after:nonsense", null, null, null, false));
        t.App.Announcer.Answer("Nothing found");
        await Task.Yield();
        Assert.StartsWith("! nonsense isn't a date", t.Listener.Said[^1], StringComparison.Ordinal);
    });

    [Fact]
    public void A_bouncer_gets_the_words_and_the_rest_is_left_out_here() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config("#a")) { Server = server };
        var connecting = t.Network.ConnectAsync();
        await server.Accept("message-tags server-time batch labeled-response soju.im/search");
        await connecting;
        await t.Until(() => t.Network.CanSearch, "it can search");
        var searching = t.App.Finding.SearchAsync("\"black cat\" from:ann in:#a during:2026-11 sat", null, null, null, asksBouncer: true);
        var sent = await server.Expect("@");
        Assert.Contains(@"text=black\scat\ssat", sent, StringComparison.Ordinal);
        Assert.Contains("from=ann", sent, StringComparison.Ordinal);
        Assert.Contains("in=#a", sent, StringComparison.Ordinal);
        Assert.DoesNotContain("during", sent, StringComparison.Ordinal);
        var label = sent[(sent.IndexOf("label=", StringComparison.Ordinal) + 6)..].Split(';', ' ')[0];
        await server.Send(
            $"@label={label} :s BATCH +b soju.im/search",
            "@batch=b;time=2026-11-02T12:00:00.000Z :ann!u@h PRIVMSG #a :sat: the black cat",
            "@batch=b;time=2026-11-03T12:00:00.000Z :ann!u@h PRIVMSG #a :a cat sat, black",
            "@batch=b;time=2025-11-03T12:00:00.000Z :ann!u@h PRIVMSG #a :the black cat sat",
            ":s BATCH -b");
        Assert.Equal("sat: the black cat", Texts(await searching));
    });
}
