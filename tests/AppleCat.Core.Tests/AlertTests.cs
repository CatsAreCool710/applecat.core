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

public sealed class AlertTests
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);

    private static MessageEvent Said(string who, string text, string? where = "#a") => ModelTests.Said(who, text, where == "me" ? who : where, id: text);

    private static TestApp InChannel(out Conversation a, List<Alert> alerts)
    {
        var t = new TestApp();
        a = t.Network.Open("#a", ConversationKind.Channel);
        a.SetPeople([new(new("ann"), "@"), new(new("bob") { IsServerOperator = true }, "+"), new(new("robo") { IsBot = true }, "")]);
        t.App.Current = t.Network.Server;
        t.App.IsActive = false;
        t.App.Alerted += alerts.Add;
        return t;
    }

    [Fact]
    public void Notifies_of_what_was_chosen_and_says_what_it_is() => OneThread.Run(async () =>
    {
        var alerts = new List<Alert>();
        await using var t = InChannel(out var a, alerts);
        t.Network.Handle(Said("ann", "hello all"));
        Assert.Empty(alerts);
        t.Network.Handle(Said("ann", "me: hi"));
        var mention = Assert.Single(alerts);
        Assert.Equal((AlertKind.Mention, "ann in #a", "me: hi", true), (mention.Kind, mention.Title, mention.Text, mention.CanReply));

        t.Network.Handle(Said("bob", "psst", "me"));
        Assert.Equal((AlertKind.PrivateMessage, "bob", "psst"), (alerts[^1].Kind, alerts[^1].Title, alerts[^1].Text));

        a.NotifiesAll = true;
        t.Network.Handle(Said("ann", "again"));
        Assert.Equal((AlertKind.Message, "ann in #a", 3), (alerts[^1].Kind, alerts[^1].Title, alerts.Count));
        a.NotificationsMutedUntil = DoNotDisturb.Always;
        t.Network.Handle(Said("ann", "me: quiet?"));
        Assert.Equal(3, alerts.Count);

        Assert.True(a.Unread > 0);
        await mention.ReplyAsync(" ");
        Assert.Equal(0, a.Unread);
    });

    [Fact]
    public void Friends_kicks_and_reactions_notify_when_wanted() => OneThread.Run(async () =>
    {
        var alerts = new List<Alert>();
        await using var t = InChannel(out var a, alerts);
        t.Network.Handle(new KickedEvent("#a", "me", new("ann"), "bye", true) { Time = Noon });
        Assert.Equal((AlertKind.Kick, "#a"), (alerts[^1].Kind, alerts[^1].Title));
        t.App.Preferences.NotifiesKicks = false;
        t.Network.Handle(new KickedEvent("#a", "me", new("ann"), "bye", true) { Time = Noon });
        Assert.Single(alerts);
    });

    [Fact]
    public void Roles_are_words_in_the_nick_list_and_in_speech_when_wanted() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a, []);
        Assert.Equal(["ann, op", "bob, voiced, server operator", "robo, bot"], a.People.Select(p => p.Spoken));
        t.App.Preferences.ReadsRolesFirst = true;
        Assert.Equal(["op, ann", "voiced, server operator, bob", "bot, robo"], a.People.Select(p => p.Spoken));

        t.App.IsActive = true;
        t.App.Current = a;
        t.Listener.Take();
        t.Network.Handle(Said("ann", "one"));
        t.App.Preferences.SpeaksRoles = true;
        t.Network.Handle(Said("ann", "two"));
        t.Network.Handle(Said("robo", "three"));
        t.App.Preferences.SpeechFormats.Message = "{nick}[, {role}]: {message}";
        t.Network.Handle(Said("ann", "four"));
        t.Network.Handle(Said("dan", "five"));
        Assert.Equal(["ann: one", "op ann: two", "bot robo: three", "ann, op: four", "dan: five"], t.Listener.Take());
    });

    [Fact]
    public void Waiting_mentions_sound_again_until_read() => OneThread.Run(async () =>
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(Noon);
        await using var t = new TestApp(clock: clock);
        var sounds = new List<SoundEvent>();
        t.App.Sounded += sounds.Add;
        var a = t.Network.Open("#a", ConversationKind.Channel);
        t.App.IsActive = false;
        t.App.Preferences.RemindMinutes = 2;
        t.Network.Handle(Said("ann", "me: hi"));
        sounds.Clear();
        clock.Advance(TimeSpan.FromMinutes(1));
        t.App.Tick();
        Assert.Empty(sounds);
        clock.Advance(TimeSpan.FromMinutes(1));
        t.App.Tick();
        Assert.Equal([SoundEvent.Mention], sounds);
        a.MarkAllRead();
        clock.Advance(TimeSpan.FromMinutes(5));
        t.App.Tick();
        Assert.Single(sounds);
    });
}
