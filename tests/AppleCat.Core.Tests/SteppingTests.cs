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
