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
using Microsoft.Extensions.Time.Testing;

namespace AppleCat.Core.Tests;

/// <summary>What the user can choose about speech, sounds, notifications and what is shown.</summary>
public sealed class ChosenTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("applecat-test-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static MessageEvent From(string nick, string text, string to = "") => new()
    {
        Sender = new IrcSource(nick, "u", "h"),
        Conversation = to.Length > 0 ? to : nick,
        Text = text,
        Kind = MessageKind.Message,
    };

    private static (Conversation Cats, List<Alert> Alerts) Set(TestApp t)
    {
        List<Alert> alerts = [];
        t.App.Alerted += alerts.Add;
        var cats = t.Network.Open("#cats", ConversationKind.Channel);
        t.App.Current = cats;
        t.Listener.Take();
        t.Sounds.Clear();
        return (cats, alerts);
    }

    private static Task<bool> Type(TestApp t, string text) => Commands.TypedAsync(t.App, t.App.Current!, text);

    [Fact]
    public void In_the_background_only_what_is_for_the_user_is_spoken() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Set(t);
        await Type(t, "/set speech_background_personal on");
        t.Listener.Take();
        t.App.IsActive = false;
        t.Network.Handle(From("ann", "hello", "#cats"));
        Assert.Empty(t.Listener.Take());
        t.Network.Handle(From("ann", $"{t.Network.Nick}: hello", "#cats"));
        t.Network.Handle(From("bob", "psst"));
        Assert.Equal(2, t.Listener.Take().Length);
        t.App.IsActive = true;
        t.Network.Handle(From("ann", "hello again", "#cats"));
        Assert.Single(t.Listener.Take());
    });

    [Fact]
    public void Speech_can_stop_while_the_computer_is_locked() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Set(t);
        t.App.ComputerLocked(true);
        t.Network.Handle(From("ann", "hello", "#cats"));
        Assert.Single(t.Listener.Take());
        t.App.Preferences.SpeaksWhenLocked = false;
        t.Network.Handle(From("ann", "hello", "#cats"));
        Assert.Empty(t.Listener.Take());
        t.App.ComputerLocked(false);
        t.Network.Handle(From("ann", "hello", "#cats"));
        Assert.Single(t.Listener.Take());
    });

    [Fact]
    public void Notifications_are_chosen_by_kind() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var (_, alerts) = Set(t);
        t.App.IsActive = false;
        t.Network.Handle(From("ann", $"{t.Network.Nick}: hello", "#cats"));
        t.Network.Handle(From("bob", "psst"));
        Assert.Equal([AlertKind.Mention, AlertKind.PrivateMessage], alerts.Select(a => a.Kind));
        alerts.Clear();
        await Type(t, "/set notify_mentions off");
        t.Network.Handle(From("ann", $"{t.Network.Nick}: hello", "#cats"));
        t.Network.Handle(From("bob", "psst"));
        Assert.Equal([AlertKind.PrivateMessage], alerts.Select(a => a.Kind));
        alerts.Clear();
        await Type(t, "/set notify_private off");
        t.Network.Handle(From("bob", "psst"));
        Assert.Empty(alerts);
    });

    [Fact]
    public void A_nick_needs_not_be_a_mention() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var (cats, _) = Set(t);
        await Type(t, "/set highlight_nick off");
        await Type(t, "/set highlight_words tuna");
        t.Network.Handle(From("ann", $"{t.Network.Nick}: hello", "#cats"));
        Assert.False(cats.Lines[^1].IsMention);
        t.Network.Handle(From("ann", "tuna time", "#cats"));
        Assert.True(cats.Lines[^1].IsMention);
    });

    [Fact]
    public void Typing_is_told_as_it_was_chosen_for_a_conversation() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var (cats, _) = Set(t);
        t.App.Preferences.SpeaksTyping = false;
        void Typed(string nick) => t.Network.Handle(new TypingEvent(new IrcSource(nick, "u", "h"), "#cats", TypingState.Active));
        Assert.True(await Type(t, "/chanset typing speech"));
        t.Listener.Take();
        t.Sounds.Clear();
        Typed("ann");
        Assert.Contains("ann is typing", Assert.Single(t.Listener.Take()), StringComparison.Ordinal);
        Assert.Empty(t.Sounds);
        cats.Typing = TypingNews.Sound;
        Typed("bob");
        Assert.Empty(t.Listener.Take());
        Assert.Equal([SoundEvent.Typing], t.Sounds);
        t.Sounds.Clear();
        cats.Typing = TypingNews.Nothing;
        Typed("eve");
        Assert.Empty(t.Listener.Take());
        Assert.Empty(t.Sounds);
    });

    [Fact]
    public void Someone_away_says_so_once() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Set(t);
        int Told(string text) => t.Network.Server.Lines.Concat(t.App.Current!.Lines).Count(l => l.PlainText.Contains(text, StringComparison.Ordinal));
        t.Network.Handle(new AwayReplyEvent("ann", "lunch"));
        var first = Told("lunch");
        Assert.True(first > 0);
        t.Network.Handle(new AwayReplyEvent("ann", "lunch"));
        Assert.Equal(first, Told("lunch"));
        t.Network.Handle(new AwayReplyEvent("ann", "sleep"));
        Assert.True(Told("sleep") > 0);
        t.App.Preferences.ShowsAwayReplyOnce = false;
        t.Network.Handle(new AwayReplyEvent("ann", "sleep"));
        Assert.Equal(first * 2, Told("sleep"));
    });

    [Fact]
    public void Reminders_stop_after_as_many_as_were_chosen() => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UnixEpoch.AddYears(56));
        await using var t = new TestApp(clock: clock);
        Set(t);
        (t.App.Preferences.RemindMinutes, t.App.Preferences.RemindTimes) = (1, 2);
        t.App.Current = t.Network.Server;
        t.App.IsActive = false;
        t.Network.Handle(From("bob", "psst"));
        t.Sounds.Clear();
        for (var i = 0; i < 10; i++)
        {
            clock.Advance(TimeSpan.FromMinutes(1));
            t.App.Tick();
        }

        Assert.Equal(2, t.Sounds.Count);
    });

    [Fact]
    public void Events_and_a_history_that_is_too_large_are_forgotten() => OneThread.Run(async () =>
    {
        var path = Path.Combine(_folder, "history.db");
        await using var history = new HistoryStore(path);
        var now = DateTimeOffset.UnixEpoch.AddYears(56);
        StoredLine Line(int i, LineKind kind) => new(now.AddMinutes(i), kind, "ann", new string('x', 500) + i);
        for (var i = 0; i < 4000; i++)
        {
            history.Add("net", "#cats", Line(i, i % 2 == 0 ? LineKind.Message : LineKind.Traffic));
        }

        history.ForgetBefore(now.AddMinutes(1000), onlyEvents: true);
        var kept = await history.LatestAsync("net", "#cats", 5000);
        Assert.Equal(3500, kept.Length);
        Assert.Equal(500, kept.Count(l => l.Time < now.AddMinutes(1000)));

        history.ShrinkTo(1024 * 1024);
        kept = await history.LatestAsync("net", "#cats", 5000);
        Assert.InRange(kept.Length, 100, 2500);
        Assert.Equal(now.AddMinutes(3999), kept.Max(l => l.Time));
        await history.FinishForgettingAsync().WaitAsync(TimeSpan.FromSeconds(20));
        await history.DisposeAsync();
        Assert.InRange(new FileInfo(path).Length, 1, 1024 * 1024);
    });
}
