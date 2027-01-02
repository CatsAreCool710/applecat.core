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

using System.Globalization;
using AppleCat.Irc.Protocol;
using AppleCat.Irc.Session;

namespace AppleCat.Core.Tests;

public class SpamTests
{
    private readonly Microsoft.Extensions.Time.Testing.FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero));

    private TestApp Start(out Conversation cats)
    {
        var t = ModelTests.InChannel(out cats, _clock);
        cats.SetPeople([.. new[] { "me", "ann", "bob", "carl", "dora" }.Select(n => new ChannelMember(new UserInfo(n, "u", "h", null), n == "dora" ? "@" : ""))]);
        t.App.Preferences.GuardsSpam = true;
        return t;
    }

    private void Say(TestApp t, string who, string text, string where = "#a") =>
        t.Network.Handle(new MessageEvent { Sender = new IrcSource(who, "u", "h"), Conversation = where == "me" ? who : where, Text = text, Kind = MessageKind.Message, Time = _clock.GetUtcNow() });

    [Theory]
    [InlineData("th-TH")]
    [InlineData("fa-IR")]
    [InlineData("ar-SA")]
    [InlineData("fi-FI")]
    [InlineData("id-ID")]
    public void Ignoring_for_an_hour_ends_after_one_hour(string culture) => OneThread.Run(async () =>
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
        await using var t = Start(out var cats);
        Assert.True(await Commands.TypedAsync(t.App, cats, "/ignore -time 1h bob"));
        Assert.Equal("bob -until 2026-12-27T13:00:00Z", Assert.Single(t.Network.Config.Ignored));
        _clock.Advance(TimeSpan.FromSeconds(3599));
        Assert.True(t.Network.IsIgnored(new IrcSource("bob")));
        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.False(t.Network.IsIgnored(new IrcSource("bob")));
        t.App.Tick();
        Assert.Empty(t.Network.Config.Ignored);
    });

    [Fact]
    public void A_malformed_time_is_refused_when_typed() => OneThread.Run(async () =>
    {
        await using var t = Start(out var cats);
        Assert.False(await Commands.TypedAsync(t.App, cats, "/ignore bob -until later"));
        Assert.Empty(t.Network.Config.Ignored);
        Assert.Single(t.Listener.Said, s => s.Contains("isn't a time", StringComparison.Ordinal));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_flood_in_two_places_keeps_the_original_entry(bool stops) => OneThread.Run(async () =>
    {
        await using var t = Start(out var cats);
        (t.App.Preferences.AutoIgnoreLevels, t.App.Preferences.AutoIgnoreLines) = (Levels.Public | Levels.Msgs, 2);
        Assert.True(await Commands.TypedAsync(t.App, cats, "/ignore *!u@h CTCPS"));
        for (var i = 1; i <= 3; i++)
        {
            Say(t, "bob", $"line {i}", "me");
            Say(t, "bob", $"line {i}");
        }

        Assert.Equal(3, t.Network.IgnoredEntries.Count);
        if (stops)
        {
            Assert.True(await Commands.TypedAsync(t.App, cats, "/unignore *!u@h"));
            Assert.Empty(t.Network.IgnoredEntries);
        }
        else
        {
            _clock.Advance(TimeSpan.FromMinutes(5));
            t.App.Tick();
            Assert.Equal("*!u@h CTCPS", Assert.Single(t.Network.Config.Ignored));
        }
    });

    [Fact]
    public void Spam_does_not_replace_other_entries() => OneThread.Run(async () =>
    {
        await using var t = Start(out _);
        t.App.Preferences.SpamIgnoreMinutes = 5;
        t.Network.Config.Ignored = ["*!u@h CTCPS", "*!u@h JOINS -until 2039-01-01T01:00:00Z", "*!u@h PUBLIC -pattern *rare*"];
        for (var i = 1; i <= 3; i++)
        {
            Say(t, "ann", $"Cheap fish for everyone here! {i}");
        }

        Assert.Equal(4, t.Network.IgnoredEntries.Count);
        _clock.Advance(TimeSpan.FromMinutes(5));
        t.App.Tick();
        Assert.Equal(3, t.Network.Config.Ignored.Count);
    });

    [Fact]
    public void A_permanent_entry_that_covers_the_flood_is_enough() => OneThread.Run(async () =>
    {
        await using var t = Start(out _);
        (t.App.Preferences.AutoIgnoreLevels, t.App.Preferences.AutoIgnoreLines) = (Levels.Public, 1);
        t.Network.Config.Ignored = ["*!u@h PUBLIC MSGS"];
        var source = new IrcSource("bob", "u", "h");
        Assert.False(t.Network.AutoIgnore.Count(source, Levels.Public));
        Assert.True(t.Network.AutoIgnore.Count(source, Levels.Public));
        Assert.Equal("*!u@h PUBLIC MSGS", Assert.Single(t.Network.Config.Ignored));
    });

    [Fact]
    public void Whoever_floods_is_ignored_for_a_while() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config("#a")) { Server = server };
        (t.App.Preferences.AutoIgnoreLevels, t.App.Preferences.AutoIgnoreLines) = (Levels.Public | Levels.Ctcps, 4);
        _ = t.Network.ConnectAsync();
        await server.Accept();
        await server.Send(":me!u@h JOIN #a");
        await t.Until(() => t.Network.Find("#a")?.IsIn == true, "in #a");
        for (var i = 1; i <= 6; i++)
        {
            await server.Send($":bob!b@b.example PRIVMSG #a :{i}");
        }

        await server.Send(":ann!a@a.example PRIVMSG #a :hello");
        bool Has(string text) => t.Conversation("#a").Lines.Any(l => l.Text == text);
        await t.Until(() => Has("hello"), "ann");
        Assert.True(Has("4"));
        Assert.False(Has("5"));
        Assert.Contains(t.Network.Server.Lines, l => l.Text == "Ignoring PUBLIC from bob for 5 minutes, for flooding. /unignore *!b@b.example ends it");

        // Only what flooded is ignored.
        await server.Send(":bob!b@b.example PRIVMSG me :sorry");
        await t.Until(() => t.Network.Find("bob")?.Lines.Any(l => l.Text == "sorry") == true, "the private message");
        for (var i = 1; i <= 6; i++)
        {
            await server.Send(":eve!e@e.example PRIVMSG me :\u0001VERSION\u0001");
        }

        await t.Until(() => t.Network.IgnoredEntries.Count == 2, "eve");
        Assert.Contains("CTCPS", t.Network.IgnoredEntries[1].Description, StringComparison.Ordinal);
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/unignore *!e@e.example"));
        Assert.True(await Commands.TypedAsync(t.App, t.Conversation("#a"), "/unignore *!b@b.example"));
        Assert.Empty(t.Network.IgnoredEntries);
    });

    [Fact]
    public void A_quit_can_be_shown_only_once() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config("#a", "#b")) { Server = server };
        _ = t.Network.ConnectAsync();
        await server.Accept();
        await server.Send(":me!u@h JOIN #a", ":s 353 me = #a :me ann bob", ":s 366 me #a :End", ":me!u@h JOIN #b", ":s 353 me = #b :me ann bob", ":s 366 me #b :End");
        await t.Until(() => t.Network.Find("#b")?.People.Count == 3, "in both");
        t.App.Current = t.Conversation("#b");
        string[] Quits() => [.. new[] { "#a", "#b" }.SelectMany(c => t.Conversation(c).Lines.Where(l => l.Text.Contains("quit", StringComparison.Ordinal)).Select(l => $"{c} {l.Text}"))];
        t.App.Preferences.ShowsQuitOnce = true;
        await server.Send(":ann!a@h QUIT :bye");
        await t.Until(() => Quits().Length > 0, "ann");
        Assert.Equal(["#b ann quit: bye, from #a and #b"], Quits());
        Assert.All(new[] { "#a", "#b" }, c => Assert.Null(t.Conversation(c).FindPerson("ann")));
        t.App.Preferences.ShowsQuitOnce = false;
        await server.Send(":bob!b@h QUIT :bye");
        await t.Until(() => Quits().Length > 1, "bob");
        Assert.Equal(["#a bob quit: bye", "#b ann quit: bye, from #a and #b", "#b bob quit: bye"], Quits());
    });

    [Fact]
    public void The_same_again_and_again_is_quiet() => OneThread.Run(async () =>
    {
        await using var t = Start(out var cats);
        t.App.Current = cats;
        for (var i = 1; i <= 4; i++)
        {
            Say(t, "ann", $"Cheap fish for everyone here! {i}");
            Say(t, "dora", "Cheap fish for me too");
            Say(t, "bob", "lol");
        }

        Assert.Equal(12, cats.Lines.Count(l => l.IsChat));
        Assert.Equal(2, t.Listener.Said.Count(s => s.Contains("for everyone", StringComparison.Ordinal)));
        Assert.Equal(4, t.Listener.Said.Count(s => s.Contains("for me too", StringComparison.Ordinal)));
        Assert.Equal(["Written 3 times", "Written 4 times"], t.Network.Spam.Caught.Select(c => c.Reason));
        var shown = CaughtSpam.Of(t.App);
        Assert.Equal(["Written 4 times", "Written 3 times"], shown.Select(c => c.Message.Reason).Order().Reverse());
        Assert.Contains(", ann in #a: Cheap fish for everyone here! ", shown[0].Describe(t.App), StringComparison.Ordinal);

        // Much later it is no flood.
        _clock.Advance(TimeSpan.FromMinutes(5));
        Say(t, "ann", "Cheap fish for everyone here! 5");
        Assert.Equal(2, t.Network.Spam.Caught.Count);
    });

    [Fact]
    public void Many_who_write_the_same_and_those_who_name_everyone_are_hidden() => OneThread.Run(async () =>
    {
        await using var t = Start(out var cats);
        (t.App.Preferences.HidesSpam, t.App.Preferences.SpamNames) = (true, 3);
        t.Network.Config.Friends.Add("carl");
        foreach (var nick in new[] { "x1", "x2", "x3" })
        {
            Say(t, nick, "Come and see my new site");
        }

        Say(t, "bob", "ann, carl: dora look here");
        Say(t, "carl", "ann, bob: dora look here");
        Assert.Equal(["x1", "x2", "carl"], cats.Lines.Where(l => l.IsChat).Select(l => l.Sender));
        t.Listener.Take();
        await Commands.TypedAsync(t.App, cats, "/spam");
        Assert.Contains("x3 on #a: Come and see my new site, 3 people wrote the same", string.Join(" ", t.Listener.Take()), StringComparison.Ordinal);
        Assert.Contains("names 3 people", string.Join(" ", t.Network.Spam.Caught.Select(c => c.Reason)), StringComparison.OrdinalIgnoreCase);
    });

    private void SayFrom(TestApp t, string who, string host, string text) =>
        t.Network.Handle(new MessageEvent { Sender = new IrcSource(who, "u", host), Conversation = "#a", Text = text, Kind = MessageKind.Message, Time = _clock.GetUtcNow() });

    [Fact]
    public void Nobody_is_spam_for_what_others_repeat() => OneThread.Run(async () =>
    {
        await using var t = Start(out var cats);
        (t.App.Preferences.HidesSpam, t.App.Preferences.SpamIgnoreMinutes) = (true, 5);
        const string text = "Good morning to all of you";
        int From(string nick) => cats.Lines.Count(l => l.IsChat && l.Sender == nick);

        // Two others repeat her, and she says it again, also when her first one is long ago.
        SayFrom(t, "ann", "a.test", text);
        _clock.Advance(TimeSpan.FromSeconds(t.App.Preferences.SpamSeconds - 10));
        SayFrom(t, "x1", "x1.test", text);
        SayFrom(t, "x2", "x2.test", text);
        SayFrom(t, "x1", "x1.test", text);
        _clock.Advance(TimeSpan.FromSeconds(20));
        SayFrom(t, "Ann", "a.test", text);
        SayFrom(t, "x2", "x2.test", text);
        Assert.Equal((1, 1, 1, 0), (From("ann"), From("Ann"), From("x1"), From("x2")));

        // Nobody is ignored for what several wrote.
        Assert.Empty(t.Network.IgnoredEntries);

        // What she repeats doesn't make spam of somebody else's answer.
        SayFrom(t, "ann", "a.test", "Is anyone here at all");
        SayFrom(t, "ann", "a.test", "Is anyone here at all");
        SayFrom(t, "bob", "b.test", "Is anyone here at all?");
        Assert.Equal(1, From("bob"));

        // But three times from her is as with anyone.
        SayFrom(t, "ann", "a.test", "Is anyone here at all");
        Assert.Contains("a.test", Assert.Single(t.Network.IgnoredEntries).Mask, StringComparison.Ordinal);
    });

    [Theory]
    [InlineData("x1", "x2", "x3")]
    [InlineData("x1", "x1", "x1")]
    public void One_who_repeats_it_is_ignored_with_any_nick(params string[] nicks) => OneThread.Run(async () =>
    {
        await using var t = Start(out _);
        t.App.Preferences.SpamIgnoreMinutes = 5;
        foreach (var nick in nicks)
        {
            Assert.Empty(t.Network.IgnoredEntries);
            SayFrom(t, nick, "same.test", "Come and see my new site");
        }

        Assert.Equal("*!u@same.test", Assert.Single(t.Network.IgnoredEntries).Mask);
    });

    [Theory]
    [InlineData("NickSerV", "hello", null)]
    [InlineData("N1ckServ", "Your password is needed", "isn't NickServ")]
    [InlineData("CaRI", "hi", "isn't carl")]
    [InlineData("stan", "type //write $decode(aaaa,m)", "wants you to type a command")]
    [InlineData("stan", "hello there", null)]
    [InlineData("carl", "try /raw LINKS", null)]
    public void Tricks_are_warned_of_once(string who, string text, string? warning) => OneThread.Run(async () =>
    {
        await using var t = Start(out _);
        t.Network.Config.Friends.Add("carl");
        Say(t, who, text, "me");
        Say(t, who, text, "me");
        var warnings = t.App.Conversations.SelectMany(c => c.Lines).Where(l => l.PlainText.StartsWith("Careful", StringComparison.Ordinal)).ToList();
        if (warning is null)
        {
            Assert.Empty(warnings);
        }
        else
        {
            Assert.Contains(warning, Assert.Single(warnings).PlainText, StringComparison.Ordinal);
        }
    });

    [Fact]
    public void Mail_addresses_are_links_and_nick_addresses_are_not()
    {
        static IEnumerable<string> In(string text) => Links.Find(text, ServerRules.Default, hasMail: true).Select(l => l.Target);
        Assert.Equal(["mailto:ann.lee+cats@example.org"], In("Write to ann.lee+cats@example.org."));
        Assert.Equal(["https://example.org/a@example.net"], In("https://example.org/a@example.net"));
        Assert.Empty(In("bob!user@host.example and *!*@host.example and ~me@host.example"));
        Assert.Empty(Links.Find("ann@example.org", ServerRules.Default));
    }

    [Fact]
    public void The_user_can_trust_sites_or_not()
    {
        Assert.Null(LinkGuard.Check("https://example.com.cdn.example.net/", ["example.net"]));
        Assert.NotNull(LinkGuard.Check("https://www.example.org/", [], ["example.org"]));
        Assert.Null(LinkGuard.Check("https://myexample.org/", [], ["example.org"]));
    }
}
