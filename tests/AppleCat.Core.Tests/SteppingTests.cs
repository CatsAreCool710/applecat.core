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

/// <summary>Going through messages, and back through what was spoken.</summary>
public sealed class SteppingTests
{
    [Fact]
    public void Steps_go_to_the_same_person_or_a_link() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var a = t.Network.Open("#a", ConversationKind.Channel);
        ChatLine Line(string sender, string text, LineKind kind = LineKind.Message) => new(t.App.Wording) { Kind = kind, Sender = sender, Text = text, Level = Levels.Public, Time = DateTimeOffset.UtcNow };
        ChatLine?[] lines =
        [
            Line("ann", "one"), Line("bob", "see https://cats.example/"), null, Line("", "carol joined", LineKind.Info), Line("Ann", "two in #cats"), Line("bob", "three"),
        ];
        int Go(int from, bool isBack, StepTo to) => Stepping.Find(a, lines, from, isBack, to).At;

        // From nowhere, it is who wrote last.
        Assert.Equal(5, Go(6, true, StepTo.SamePerson));
        Assert.Equal(1, Go(5, true, StepTo.SamePerson));
        Assert.Equal(0, Go(4, true, StepTo.SamePerson));
        Assert.Equal(4, Go(0, false, StepTo.SamePerson));

        // At a line that nobody wrote, it is who wrote before.
        Assert.Equal(5, Go(3, false, StepTo.SamePerson));
        Assert.Equal(1, Go(6, true, StepTo.Link));
        Assert.Equal("No earlier link here", Stepping.Find(a, lines, 1, true, StepTo.Link).Problem);
        Assert.Equal("No later message of Ann here", Stepping.Find(a, lines, 4, false, StepTo.SamePerson).Problem);
        Assert.Equal("No later mention here", Stepping.Find(a, lines, 0, false, StepTo.Mention).Problem);
        Assert.Equal(new StepResult(-1, "No messages"), Stepping.Find(a, [], 0, true, StepTo.SamePerson));
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Repeating_an_announcement_shows_it_again_without_adding_to_the_list(bool speaks) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var speech = t.App.Announcer;
        t.App.Preferences.Speaks = speaks;
        var shown = new List<string>();
        speech.Answered += shown.Add;
        speech.Repeat();
        speech.Answer("one");
        speech.AnswerAs("two", "two at noon");
        t.Listener.Take();
        speech.Repeat();
        speech.Earlier();
        speech.Earlier();
        Assert.Equal(["Nothing yet", "one", "two", "two", "one", "Nothing earlier"], shown);
        Assert.Equal(["! two at noon", "! one", "! Nothing earlier"], t.Listener.Take());
        Assert.True(speech.Again(2));
        Assert.Equal("one", shown[^1]);
        Assert.False(speech.Again(3));
        Assert.Equal("two at noon", speech.Last);
    });

    [Fact]
    public void Where_the_user_arrives_is_said_but_does_not_stay_on_screen() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var shown = new List<string>();
        t.App.Announcer.Answered += shown.Add;
        t.Listener.Take();
        t.App.Announcer.Arrived("#cats, not joined");
        Assert.Equal(["! #cats, not joined"], t.Listener.Take());
        Assert.Empty(shown);

        // Whoever asks for it again wants to read it, too.
        t.App.Announcer.Repeat();
        Assert.Equal(["#cats, not joined"], shown);
    });

    [Fact]
    public void Changing_how_something_sounds_does_not_change_how_it_reads_again() => OneThread.Run(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("applecat-answer-");
        try
        {
            await using var t = new TestApp(folder: folder.FullName);
            var all = t.App.Extensions;
            Directory.CreateDirectory(all.ScriptFolder);
            await File.WriteAllTextAsync(all.ScriptPath("say"), "applecat.on('spoken', e => { e.text = 'heard'; });", TestContext.Current.CancellationToken);
            Assert.Null(all.Load("say", isPlugin: false));
            t.Listener.Take();
            var shown = new List<string>();
            t.App.Announcer.Answered += shown.Add;
            t.App.Announcer.Answer("read");
            t.App.Announcer.Repeat();
            Assert.Equal(["! heard", "! heard"], t.Listener.Take());
            Assert.Equal(["read", "read"], shown);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    });

    [Fact]
    public void Earlier_speech_goes_back_one_by_one() => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero));
        await using var t = new TestApp(clock: clock);
        var speech = t.App.Announcer;
        string Went()
        {
            t.Listener.Take();
            speech.Earlier();
            return Assert.Single(t.Listener.Take());
        }

        foreach (var text in new[] { "one", "two", "three", "four" })
        {
            speech.Say(text);
        }

        Assert.Equal("! three", Went());
        Assert.Equal("! two", Went());

        // What comes meanwhile doesn't make it say the same again.
        speech.Say("five");
        Assert.Equal("! one", Went());
        speech.Repeat();
        Assert.Equal("! four", Went());
        clock.Advance(TimeSpan.FromSeconds(31));
        Assert.Equal("! four", Went());
        Assert.Equal("! three", Went());
        Assert.Equal("! two", Went());
        Assert.Equal("! one", Went());
        while (Went() is not "! Nothing earlier")
        {
        }

        Assert.Equal("! Nothing earlier", Went());
    });
}
