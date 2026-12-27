// AppleCat, an accessible IRC client for Windows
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

using System.Windows;
using System.Windows.Interop;
using AppleCat.Core;
using Microsoft.Extensions.Time.Testing;

namespace AppleCat.Tests;

/// <summary>Where the user was stays known: in the message list, after closing, and after a crash.</summary>
public sealed class PlaceTests : IDisposable
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
    private readonly string _folder = Directory.CreateTempSubdirectory("applecat-place").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static StoredLine Said(int second, string text) => new(Noon.AddSeconds(second), LineKind.Message, "ann", text) { Level = Levels.Public };

    private static NetworkConfig Cats() => new() { Name = "Net", Host = "irc.test", Nick = "me", Channels = [new() { Name = "#cats" }, new() { Name = "#dogs" }] };

    [Fact]
    public void The_line_and_the_conversation_come_back_after_closing() => OneThread.Run(async () =>
    {
        var path = Path.Combine(_folder, "history.db");
        var settings = new Settings { Networks = [Cats()] };
        var history = new HistoryStore(path);
        for (var i = 0; i < 500; i++)
        {
            history.Add(settings.Networks[0].Id, "#cats", Said(i, $"line {i}"));
        }

        await using (var t = new TestApp(settings: settings, history: history))
        {
            await t.App.StartAsync();
            var cats = t.Conversation("#cats");
            t.App.Current = cats;
            await cats.Loading;
            await t.Network.LoadStoredAsync(cats);
            await t.Network.LoadStoredAsync(cats);
            cats.Place = cats.Lines.First(l => l.Text == "line 120");
        }

        Assert.False(settings.IsRunning);
        await using var again = new TestApp(settings: settings.Copy(), history: new HistoryStore(path));
        await again.App.StartAsync();
        Assert.Equal("#cats", again.App.Current?.Name);
        await again.Until(() => again.Conversation("#cats").Place is not null, "the place");
        Assert.Equal("line 120", again.Conversation("#cats").Place!.Text);
        Assert.DoesNotContain(again.Listener.Said, s => s.Contains("properly", StringComparison.Ordinal));
    });

    [Fact]
    public void A_place_that_was_not_kept_comes_back_near_it_without_loading_everything() => OneThread.Run(async () =>
    {
        var config = Cats();
        var history = new HistoryStore(null);
        for (var i = 0; i < 1500; i++)
        {
            history.Add(config.Id, "#cats", Said(i, $"line {i}"));
        }

        config.Conversations.Add(new ConversationConfig { Name = "#cats", PlaceTime = Noon.AddSeconds(1200.5) });
        await using var t = new TestApp(config, history);
        await t.App.StartAsync();
        t.App.Current = t.Conversation("#cats");
        await t.Until(() => t.Conversation("#cats").Place is not null, "the place");
        Assert.Equal("line 1200", t.Conversation("#cats").Place!.Text);
        Assert.InRange(t.Conversation("#cats").Lines.Count, 300, 500);
    });

    [Fact]
    public void Unread_starts_at_the_oldest_missed_line_and_moves_on_when_read_elsewhere() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(Cats(), new HistoryStore(null));
        await t.App.StartAsync();
        var cats = t.Conversation("#cats");
        await cats.Loading;
        t.App.Current = t.Network.Server;
        ChatLine Line(int second) => new(t.App.Wording) { Time = Noon.AddSeconds(second), Kind = LineKind.Message, Sender = "ann", Text = $"line {second}", Level = Levels.Public, IsHistory = true };
        ChatLine[] lines = [Line(9), Line(3), Line(5)];
        foreach (var line in lines)
        {
            cats.Add(line);
            cats.CountUnread(line);
        }

        Assert.Same(lines[1], cats.FirstUnread);
        cats.ReadUpTo(Noon.AddSeconds(4));
        Assert.Same(lines[2], cats.FirstUnread);
        Assert.Equal(2, cats.Unread);
        cats.ReadUpTo(Noon.AddSeconds(20));
        Assert.Null(cats.FirstUnread);
    });

    [Fact]
    public void Two_people_stay_apart_when_one_takes_the_nick_of_the_other() => OneThread.Run(async () =>
    {
        var config = Cats();
        var history = new HistoryStore(null);
        history.Add(config.Id, "bob", Said(0, "the real bob"));
        history.Add(config.Id, "ann", Said(1, "from ann"));
        config.Conversations.AddRange([new() { Name = "bob" }, new() { Name = "ann", IsOpenChat = true }]);
        await using var t = new TestApp(config, history);
        await t.App.StartAsync();
        await t.Conversation("ann").Loading;
        t.Network.Handle(new Irc.Session.NickChangedEvent("ann", "bob", [], IsSelf: false));
        await t.Conversation("bob").Loading;
        Assert.Contains(t.Conversation("ann").Lines, l => l.Text == "from ann");
        Assert.Contains(t.Conversation("bob").Lines, l => l.Text == "the real bob");
        Assert.DoesNotContain(t.Conversation("bob").Lines, l => l.Text == "from ann");
        Assert.Equal("from ann", Assert.Single(await history.LatestAsync(config.Id, "ann", 9), l => l.Kind == LineKind.Message).Text);
        Assert.Contains(config.Conversations, c => c.Name == "ann");
    });

    [Fact]
    public void Loading_older_lines_leaves_the_date_at_the_top_behind() => OneThread.Run(async () =>
    {
        var config = Cats();
        var history = new HistoryStore(null);
        for (var i = 0; i < 700; i++)
        {
            history.Add(config.Id, "#cats", Said(i, $"line {i}"));
        }

        await using var t = new TestApp(config, history);
        await t.App.StartAsync();
        var cats = t.Conversation("#cats");
        await cats.Loading;
        Assert.Equal(LineKind.Day, cats.Lines[0].Kind);
        for (var wanted = 500; wanted > 200; wanted -= 200)
        {
            // From the date at the top, which older lines of its day come in under.
            var stays = cats.StayingAt(cats.Lines[0]);
            Assert.Equal($"line {wanted}", stays?.Text);
            Assert.Equal(200, await t.Network.LoadOlderAsync(cats));
            Assert.Equal(LineKind.Day, cats.Lines[0].Kind);
            Assert.Equal(201, cats.Lines.IndexOf(stays!));
        }

        Assert.Same(cats.Lines[5], cats.StayingAt(cats.Lines[5]));
    });

    [Fact]
    public void A_crash_is_told_of_and_a_damaged_history_makes_way() => OneThread.Run(async () =>
    {
        var path = Path.Combine(_folder, "history.db");
        await File.WriteAllTextAsync(path, new string('x', 5000), TestContext.Current.CancellationToken);
        var settings = new Settings { IsRunning = true, Networks = [Cats()] };
        await using (var t = new TestApp(settings: settings, history: new HistoryStore(path)))
        {
            await t.App.StartAsync();
            Assert.Contains(t.Listener.Said, s => s.Contains("didn't close properly", StringComparison.Ordinal));
            Assert.Contains(t.Listener.Said, s => s.Contains("was damaged", StringComparison.Ordinal));
            Assert.Contains(t.Network.Server.Lines, l => l.Text.Contains("didn't close properly", StringComparison.Ordinal));
            Assert.True(settings.IsRunning);
            Assert.Null(t.App.History.Problem);
            t.App.History.Add("n", "#cats", Said(0, "kept"));
        }

        Assert.True(File.Exists(path + ".broken"));
        await using var store = new HistoryStore(path);
        Assert.Equal("kept", Assert.Single(await store.LatestAsync("n", "#cats", 5)).Text);
    });

    [Fact]
    public void What_was_said_is_on_the_disk_before_a_crash_ends_it() => OneThread.Run(async () =>
    {
        var path = Path.Combine(_folder, "history.db");
        var app = new ChatApp(new Settings(), null, new MemorySecretStore(), new Irc.Net.MemorySecurePromiseStore(), new HistoryStore(path), new Listener());
        for (var i = 0; i < 3000; i++)
        {
            app.History.Add("n", "#cats", Said(i, $"line {i}"));
        }

        // From another thread, as the window's own may be the one that failed.
        await Task.Run(() => app.Rescue(TimeSpan.FromSeconds(20)), TestContext.Current.CancellationToken);
        await using var store = new HistoryStore(path);
        Assert.Equal("line 2999", (await store.LatestAsync("n", "#cats", 1))[^1].Text);
    });

    [Fact]
    public void Settings_are_saved_in_order_and_an_older_file_stands_in_for_a_damaged_one() => OneThread.Run(async () =>
    {
        var store = new SettingsStore(_folder);
        var settings = new Settings();
        var saves = new List<Task>();
        for (var i = 1; i <= 20; i++)
        {
            settings.Preferences.SoundVolume = i;
            saves.Add(store.SaveAsync(settings));
        }

        await Task.WhenAll(saves);
        Assert.Equal(20, new SettingsStore(_folder).Load().Preferences.SoundVolume);
        settings.Preferences.SoundVolume = 21;
        store.Save(settings);
        var file = Path.Combine(_folder, "settings.json");
        await File.WriteAllTextAsync(file, new string('\0', 100), TestContext.Current.CancellationToken);
        var after = new SettingsStore(_folder);
        Assert.InRange(after.Load().Preferences.SoundVolume, 1, 20);
        Assert.True(after.IsOlder);
        Assert.True(File.Exists(file + ".broken"));

        // Nor is one lost that was being put in place.
        File.Delete(file);
        Assert.InRange(new SettingsStore(_folder).Load().Preferences.SoundVolume, 1, 20);
    });

    /// <summary>The list itself, which only one test can make, as WPF has one program for each process.</summary>
    internal static List<string> LookAtList()
    {
        List<string> wrong = [];
        void Is(object? wanted, object? got, string what)
        {
            if (!Equals(wanted, got))
            {
                wrong.Add($"{what}: {got ?? "nothing"}, not {wanted ?? "nothing"}");
            }
        }

        var app = new TestApp(Cats()).App;
        var (cats, dogs) = (app.Networks[0].Find("#cats")!, app.Networks[0].Find("#dogs")!);
        ChatLine Line(int i) => new(app.Wording) { Time = Noon.AddSeconds(i), Kind = LineKind.Message, Level = Levels.Public, Sender = "ann", Text = $"line {i}" };
        for (var i = 0; i < 30; i++)
        {
            cats.Add(Line(i));
        }

        var list = new MessageList();
        using var source = new HwndSource(new HwndSourceParameters("List", 600, 400) { ParentWindow = -3, WindowStyle = 0 }) { RootVisual = list };
        list.Show(cats);
        list.Arrange(new Rect(0, 0, 600, 400));
        list.UpdateLayout();
        Is(null, list.Selected, "nothing was gone to");
        Is("line 29", list.Step(-1)?.Text, "reading starts at the newest");
        Is("line 28", list.Step(-1)?.Text, "and goes up");
        Is("line 28", cats.Place?.Text, "the place is kept");
        list.Show(dogs);
        list.Show(cats);
        Is("line 28", (list.SelectedItem as ChatLine)?.Text, "coming back selects it");
        Is("line 28", list.Selected?.Text, "and it is what commands are about");
        cats.Add(Line(30));
        Is("line 28", (list.SelectedItem as ChatLine)?.Text, "new lines leave it selected");
        list.GoToEnd();
        Is("line 28", (list.SelectedItem as ChatLine)?.Text, "sending leaves it selected");
        Is(null, list.Selected, "commands are about the newest after sending");
        Is("line 30", list.Step(-1)?.Text, "and reading starts at the newest again");
        return wrong;
    }
}
