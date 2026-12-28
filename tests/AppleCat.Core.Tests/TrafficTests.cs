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

using AppleCat.Irc.Session;
using Microsoft.Extensions.Time.Testing;

namespace AppleCat.Core.Tests;

/// <summary>Joins, parts and quits: in one line together, held back until they matter, and what else is told or not.</summary>
public sealed class TrafficTests
{
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero));

    private static string[] Texts(Conversation where) => [.. where.Lines.Where(l => !l.IsSeparator).Select(l => l.PlainText)];

    private void Join(TestApp t, string nick) => t.Network.Handle(new JoinedEvent("#a", new(nick), false) { Time = _clock.GetUtcNow() });

    private void Part(TestApp t, string nick) => t.Network.Handle(new PartedEvent("#a", new(nick), "", false) { Time = _clock.GetUtcNow() });

    private void Say(TestApp t, string nick, string text) =>
        t.Network.Handle(new MessageEvent { Sender = new Irc.Protocol.IrcSource(nick, "u", "h"), Conversation = "#a", Text = text, Kind = MessageKind.Message, Time = _clock.GetUtcNow() });

    [Fact]
    public void Three_or_more_in_a_row_are_one_line() => OneThread.Run(async () =>
    {
        await using var t = ModelTests.InChannel(out var a, _clock);
        t.App.Preferences.GroupsTraffic = true;
        t.App.ApplyPreferences();
        Join(t, "n1");
        Join(t, "n2");
        Assert.Equal(["n1 joined", "n2 joined"], Texts(a));
        var first = a.Lines[^2];
        Join(t, "n3");
        Part(t, "n1");
        Assert.Equal(["3 joined, 1 left"], Texts(a));
        Assert.Same(first, a.Lines[^1]);
        Assert.Contains("n3 joined", Wording.Viewed(first).Text, StringComparison.Ordinal);

        // Everything is still told as it comes.
        Assert.Contains(t.Listener.Take(), s => s.Contains("n3 joined", StringComparison.Ordinal));

        // A message ends it.
        Say(t, "n2", "hi");
        Join(t, "n4");
        Assert.Equal(["3 joined, 1 left", "hi", "n4 joined"], Texts(a));

        Assert.Equal(4, a.ShowEach(first));
        Assert.Equal(["n1 joined", "n2 joined", "n3 joined", "n1 left", "hi", "n4 joined"], Texts(a));
        Assert.Equal(0, a.ShowEach(first));
    });

    [Fact]
    public void Groups_come_and_go_with_the_setting_and_leave_the_users_line() => OneThread.Run(async () =>
    {
        await using var t = ModelTests.InChannel(out var a, _clock);
        foreach (var nick in new[] { "n1", "n2", "n3", "n4" })
        {
            Join(t, nick);
        }

        await Commands.TypedAsync(t.App, a, "/set group_traffic on");
        Assert.Contains("4 joined", Texts(a));
        await Commands.TypedAsync(t.App, a, "/unfold");
        Assert.Contains("n3 joined", Texts(a));
        await Commands.TypedAsync(t.App, a, "/set group_traffic off");
        Assert.Contains("n4 joined", Texts(a));

        t.App.Preferences.GroupsTraffic = true;
        a.Lines.Clear();
        Join(t, "n5");
        Join(t, "n6");
        a.Place = a.Lines[^1];
        Join(t, "n7");
        Assert.Equal(["n5 joined", "n6 joined", "n7 joined"], Texts(a)[^3..]);
        Join(t, "n8");
        Assert.Equal(["n5 joined", "3 joined"], Texts(a)[^2..]);
        Assert.Contains(a.Place, a.Lines);
    });

    [Fact]
    public void A_hidden_join_shows_when_that_person_talks() => OneThread.Run(async () =>
    {
        await using var t = ModelTests.InChannel(out var a, _clock);
        t.App.Preferences.HidesIdleTraffic = true;
        Join(t, "n1");
        Join(t, "n2");
        Assert.Empty(Texts(a));
        _clock.Advance(TimeSpan.FromMinutes(2));
        t.Network.Handle(new NickChangedEvent("n1", "n9", ["#a"], false) { Time = _clock.GetUtcNow() });
        _clock.Advance(TimeSpan.FromSeconds(5));
        Say(t, "ann", "hello");
        _clock.Advance(TimeSpan.FromMinutes(1));
        t.Listener.Take();
        Say(t, "n9", "hi");

        // They go where they belong by their time.
        Assert.Equal(["n1 joined", "n1 is now n9", "hello", "hi"], Texts(a));
        Assert.Contains(t.Listener.Take(), s => s.Contains("n1 joined", StringComparison.Ordinal));

        // Long after, it says nothing any more.
        _clock.Advance(TimeSpan.FromMinutes(30));
        Say(t, "n2", "late");
        Assert.DoesNotContain("n2 joined", Texts(a));
    });

    [Fact]
    public void Hidden_events_are_silent_unless_wanted() => OneThread.Run(async () =>
    {
        await using var t = ModelTests.InChannel(out var a, _clock);
        SoundProfiles.Use(t.App.Preferences, "everything");
        a.Hidden = Levels.Joins;
        Join(t, "n1");
        Assert.DoesNotContain(SoundEvent.Join, t.Sounds);
        t.App.Preferences.SoundsHiddenEvents = true;
        _clock.Advance(TimeSpan.FromMinutes(1));
        Join(t, "n2");
        Assert.Contains(SoundEvent.Join, t.Sounds);
        Assert.Empty(Texts(a));
    });

    [Fact]
    public void Errors_and_what_the_server_supports_are_told_when_wanted() => OneThread.Run(async () =>
    {
        await using var t = ModelTests.InChannel(out _, _clock);
        t.App.IsActive = false;
        var failed = new JoinFailedEvent("#z", "473", "Invite only");
        t.Network.Handle(failed);
        Assert.DoesNotContain(t.Alerts, x => x.Kind == AlertKind.Error);
        t.App.Preferences.NotifiesErrors = true;
        t.Network.Handle(failed);
        Assert.Contains(t.Alerts, x => x.Kind == AlertKind.Error && x.Text == "Couldn't join #z: Invite only");

        var support = new ServerSupportEvent(["CHANTYPES=#"], "are supported by this server");
        t.Network.Handle(support);
        Assert.DoesNotContain("CHANTYPES=# are supported by this server", Texts(t.Network.Server));
        t.App.Preferences.ShowsServerSupport = true;
        t.Network.Handle(support);
        Assert.Contains("CHANTYPES=# are supported by this server", Texts(t.Network.Server));

        t.Network.Handle(new ListedChannelEvent("#a", 3, "Cats") { Modes = "+nt" });
        Assert.Equal("Cats", t.Network.FindChannels("", true).Single().Topic);
        t.App.Preferences.ListsChannelModes = true;
        Assert.Equal("Cats Modes: +nt", t.Network.FindChannels("", true).Single().Topic);
    });

    [Fact]
    public void Unread_conversations_can_be_gone_through_both_ways() => OneThread.Run(async () =>
    {
        await using var t = ModelTests.InChannel(out var a, _clock);
        var b = t.Network.Open("#b", ConversationKind.Channel);
        var c = t.Network.Open("#c", ConversationKind.Channel);
        t.App.Current = b;
        foreach (var name in new[] { "#a", "#c" })
        {
            t.Network.Handle(new MessageEvent { Sender = new Irc.Protocol.IrcSource("ann", "u", "h"), Conversation = name, Text = "x", Kind = MessageKind.Message });
        }

        Assert.Same(c, t.App.NextWithActivity());
        Assert.Same(a, t.App.NextWithActivity(isBack: true));
        await Commands.TypedAsync(t.App, b, "/buffer active back");
        Assert.Same(a, t.App.Current);
    });

    [Fact]
    public async Task Only_text_files_that_were_written_here_are_deleted()
    {
        var folder = Directory.CreateTempSubdirectory("applecat-tests-").FullName;
        try
        {
            var logs = Path.Combine(folder, "logs");
            Directory.CreateDirectory(Path.Combine(logs, "Net"));
            var theirs = Path.Combine(logs, "Net", "mine.log");
            await File.WriteAllTextAsync(theirs, "x", TestContext.Current.CancellationToken);
            File.SetLastWriteTimeUtc(theirs, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            var list = Path.Combine(folder, "log-files.txt");
            var line = new StoredLine(DateTimeOffset.UtcNow, LineKind.Message, "ann", "hi");
            await using (var log = new TextLog { ListPath = list })
            {
                log.Add(new LogStyle(logs), "Net", "#old", line);
                log.Add(new LogStyle(logs), "Net", "#new", line);
            }

            var old = Path.Combine(logs, "Net", "#old.log");
            Assert.True(File.Exists(old));
            File.SetLastWriteTimeUtc(old, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            await using (var log = new TextLog { ListPath = list })
            {
                log.Forget(DateTimeOffset.UtcNow.AddDays(-14));
            }

            Assert.False(File.Exists(old));
            Assert.True(File.Exists(Path.Combine(logs, "Net", "#new.log")));
            Assert.True(File.Exists(theirs));
            Assert.Single(await File.ReadAllLinesAsync(list, TestContext.Current.CancellationToken));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
