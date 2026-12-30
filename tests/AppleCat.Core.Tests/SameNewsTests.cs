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

/// <summary>Channels that take others into their buffer, buffers that can't be closed, and closing several.</summary>
public sealed class SameNewsTests
{
    private static readonly UserInfo _ann = new("ann", "u", "host.test");

    private static TestApp Two(out Conversation cats, out Conversation dogs)
    {
        var t = new TestApp();
        (cats, dogs) = (t.Network.Open("#cats", ConversationKind.Channel), t.Network.Open("#dogs", ConversationKind.Channel));
        cats.IsIn = dogs.IsIn = true;
        t.App.Current = cats;
        Assert.True(t.App.Share(cats, dogs));
        t.App.Preferences.LimitsSounds = false;
        t.App.Preferences.SoundSwitches[SoundEvent.Quit] = t.App.Preferences.SoundSwitches[SoundEvent.Join] = true;
        t.Listener.Take();
        t.Sounds.Clear();
        return t;
    }

    private static int Heard(TestApp t, string what) => t.Listener.Take().Count(s => s.Contains(what, StringComparison.Ordinal));

    private static ChatLine[] Of(Conversation where, string text) => [.. where.Lines.Where(l => l.Text.Contains(text, StringComparison.Ordinal))];

    [Fact]
    public void A_quit_is_told_once_with_both_channels() => OneThread.Run(async () =>
    {
        await using var t = Two(out var cats, out var dogs);
        var both = cats.Buffer;
        t.Network.Handle(new QuitEvent(_ann, "bye", ["#cats", "#dogs"], IsNetsplit: false) { Time = t.App.Clock.GetUtcNow() });
        Assert.Equal("#cats, #dogs", Assert.Single(Of(both, "ann quit")).From);
        Assert.Single(Of(cats, "ann quit"));
        Assert.Single(Of(dogs, "ann quit"));
        Assert.Equal(1, Heard(t, "ann quit"));
        Assert.Single(t.Sounds, SoundEvent.Quit);

        // Each channel has its own line again without the other one.
        Assert.True(t.App.Release(cats));
        Assert.Equal("", Assert.Single(Of(cats, "ann quit")).From);
        Assert.Equal("", Assert.Single(Of(dogs, "ann quit")).From);

        // It is the same for lines that were there before.
        Assert.True(t.App.Share(dogs, cats));
        Assert.Equal("#dogs, #cats", Assert.Single(Of(dogs.Buffer, "ann quit")).From);
    });

    [Fact]
    public void The_line_stays_when_the_channel_that_had_it_is_cleared() => OneThread.Run(async () =>
    {
        await using var t = Two(out var cats, out var dogs);
        var both = cats.Buffer;
        t.Network.Handle(new NickChangedEvent("ann", "anna", ["#cats", "#dogs"], IsSelf: false) { Time = t.App.Clock.GetUtcNow() });
        Assert.Equal("#cats, #dogs", Assert.Single(Of(both, "ann is now anna")).From);
        Assert.Equal(1, Heard(t, "ann is now anna"));
        var line = Of(cats, "ann is now anna")[0];
        cats.Lines.Remove(line);
        Assert.Equal("#dogs", Assert.Single(Of(both, "ann is now anna")).From);
        dogs.Lines.Remove(Of(dogs, "ann is now anna")[0]);
        Assert.Empty(Of(both, "ann is now anna"));
    });

    [Fact]
    public void Joins_are_told_once_only_when_that_is_wanted() => OneThread.Run(async () =>
    {
        await using var t = Two(out var cats, out var dogs);
        var both = cats.Buffer;
        void Join(string nick, params string[] channels)
        {
            foreach (var channel in channels)
            {
                t.Network.Handle(new JoinedEvent(channel, new UserInfo(nick, "u", "host.test"), IsSelf: false) { Time = t.App.Clock.GetUtcNow() });
            }
        }

        Join("ann", "#cats", "#dogs");
        Assert.Equal(2, Of(both, "ann joined").Length);
        Assert.Equal(2, Heard(t, "ann joined"));

        t.App.Preferences.ShowsJoinsOnce = true;
        t.Sounds.Clear();
        Join("bob", "#cats", "#dogs");
        Assert.Equal("#cats, #dogs", Assert.Single(Of(both, "bob joined")).From);
        await t.Until(() => t.Listener.Said.Any(s => s.Contains("bob joined", StringComparison.Ordinal)), "the join");
        Assert.Contains(t.Listener.Said, s => s.Contains("#cats, #dogs", StringComparison.Ordinal));
        Assert.Equal(1, Heard(t, "bob joined"));
        Assert.Single(t.Sounds, SoundEvent.Join);

        // Someone in only one of them, and somebody else, have their own.
        Join("carl", "#dogs");
        Join("dora", "#cats");
        Assert.Equal("#dogs", Assert.Single(Of(both, "carl joined")).From);
        Assert.Single(Of(both, "dora joined"));
    });

    [Fact]
    public void A_muted_channel_does_not_silence_the_other() => OneThread.Run(async () =>
    {
        await using var t = Two(out var cats, out _);
        cats.IsMuted = true;
        t.Network.Handle(new QuitEvent(_ann, "bye", ["#cats", "#dogs"], IsNetsplit: false) { Time = t.App.Clock.GetUtcNow() });
        Assert.Equal(1, Heard(t, "ann quit"));
        Assert.Single(t.Sounds, SoundEvent.Quit);
    });
}
