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
using Microsoft.Data.Sqlite;

namespace AppleCat.Core.Tests;

public sealed class ClosedHistoryTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("applecat-test-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static void Write(TestApp t, string? replyTo = null) => t.Network.Handle(new MessageEvent
    {
        Sender = new IrcSource("ann", "u", "h"),
        Conversation = "ann",
        Text = "new message",
        ReplyTo = replyTo,
        Kind = MessageKind.Message,
        Time = t.App.Clock.GetUtcNow(),
    });

    private static void Add(TestApp t, string nick, int count = 1)
    {
        var tomorrow = t.App.Clock.GetUtcNow().AddDays(1);
        for (var i = 1; i <= count; i++)
        {
            t.App.History.Add(t.Network.Config.Id, nick, new StoredLine(tomorrow.AddSeconds(i), LineKind.Message, nick, $"old line {i}"));
        }
    }

    [Fact]
    public void An_unreadable_history_is_not_an_empty_one_and_can_be_tried_again() => OneThread.Run(async () =>
    {
        var path = Path.Combine(_folder, "history.db");
        await using var t = new TestApp(history: new HistoryStore(path));
        var limit = TimeSpan.FromSeconds(10);
        var (empty, problem) = await t.App.TryKeptAsync().WaitAsync(limit, TestContext.Current.CancellationToken);
        Assert.Empty(empty);
        Assert.Null(problem);

        Add(t, "ann");
        var line = Assert.Single(await t.App.KeptAsync().WaitAsync(limit, TestContext.Current.CancellationToken));
        using var db = new SqliteConnection($"Data Source={path};Pooling=False");
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = "UPDATE lines SET time = $time";
        var time = command.Parameters.AddWithValue("$time", long.MaxValue);
        Assert.Equal(1, command.ExecuteNonQuery());
        t.Listener.Take();

        var failed = await t.App.TryKeptAsync().WaitAsync(limit, TestContext.Current.CancellationToken);
        Assert.Empty(failed.Rows);
        Assert.False(string.IsNullOrEmpty(failed.Problem));
        Assert.Empty(t.Listener.Take());

        time.Value = line.Last.ToUnixTimeMilliseconds();
        Assert.Equal(1, command.ExecuteNonQuery());
        var again = await t.App.TryKeptAsync().WaitAsync(limit, TestContext.Current.CancellationToken);
        Assert.Null(again.Problem);
        Assert.Equal(line, Assert.Single(again.Rows));
    });

    private static async Task CheckAsync(TestApp t)
    {
        var chat = t.Conversation("ann");
        await chat.Loading;
        Assert.Equal("new message", Assert.Single(chat.Lines, l => l.IsChat).Text);
        Assert.Equal(1, chat.Unread);
        Assert.Equal("new message", Assert.Single(await t.App.History.LatestAsync(t.Network.Config.Id, "ann", 10)).Text);
    }

    [Theory]
    [InlineData("export")]
    [InlineData("delete")]
    public void The_question_is_only_about_the_lines_there_on_closing(string answer) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var reply = new TaskCompletionSource<IReadOnlyList<string>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = new ExtensionWindowTests.Program { Pending = reply.Task };
        t.App.Client = client;
        t.App.IsActive = false;
        t.App.Preferences.ClosedHistory = ClosedHistory.Ask;
        Add(t, "ann", 2001);
        await t.Network.CloseAsync(t.Network.OpenChat("ann"));
        await t.Until(() => client.Asked is not null, "the question", 10);
        Write(t);
        await t.Conversation("ann").Loading;
        reply.SetResult([answer, "on"]);
        await t.Until(() => t.Network.Server.Lines.Any(l => l.Text.Contains("1 newer line stays", StringComparison.Ordinal)), "what stayed", 10);
        await CheckAsync(t);
        Assert.Contains("2,001 lines", client.Asked!.Text, StringComparison.Ordinal);
        if (answer == "export")
        {
            var lines = File.ReadAllLines(Assert.Single(Directory.GetFiles(t.App.LogFolder, "*.txt")));
            Assert.Equal(2001, lines.Count(l => l.Contains("old line ", StringComparison.Ordinal)));
            Assert.DoesNotContain(lines, l => l.Contains("new message", StringComparison.Ordinal));
            Assert.Contains(t.Network.Server.Lines, l => l.Text.Contains("Always works only", StringComparison.Ordinal));
            Assert.Equal(ClosedHistory.Ask, t.App.Preferences.ClosedHistory);
        }
    });

    [Fact]
    public void The_automatic_deletion_leaves_a_reopened_chat_alone() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.App.IsActive = false;
        t.App.Preferences.ClosedHistory = ClosedHistory.Delete;
        Add(t, "ann");
        await t.Network.CloseAsync(t.Network.OpenChat("ann"));
        Write(t);
        await t.Until(() => t.Network.Server.Lines.Any(l => l.Text.Contains("1 newer line stays", StringComparison.Ordinal)), "the automatic deletion", 10);
        await CheckAsync(t);
    });

    [Fact]
    public void The_confirmation_deletes_only_the_history_that_was_counted() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.App.IsActive = false;
        Add(t, "ann");
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/deletehistory ann"));
        Write(t);
        await t.Conversation("ann").Loading;
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/deletehistory ann -yes"));
        await CheckAsync(t);
        Assert.Contains(t.Network.Server.Lines, l => l.Text.Contains("1 newer line stays", StringComparison.Ordinal));
    });

    [Fact]
    public void Closing_several_buffers_asks_once_and_remembers_the_answer() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var reply = new TaskCompletionSource<IReadOnlyList<string>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = new ExtensionWindowTests.Program { Pending = reply.Task };
        t.App.Client = client;
        t.App.Preferences.ClosedHistory = ClosedHistory.Ask;
        foreach (var nick in new[] { "ann", "bob", "dan" })
        {
            Add(t, nick, 2);
            await t.Network.CloseAsync(t.Network.OpenChat(nick));
        }

        await t.Until(() => client.Asked is not null, "the question", 10);
        var first = client.Asked;
        Add(t, "eve");
        await t.Network.CloseAsync(t.Network.OpenChat("eve"));
        reply.SetResult(["delete", "on"]);
        await t.Until(() => t.App.Preferences.ClosedHistory == ClosedHistory.Delete, "the answer", 10);
        Assert.Contains("3 buffers", first!.Text, StringComparison.Ordinal);
        Assert.Contains("6 lines", first.Text, StringComparison.Ordinal);
        await t.App.History.ReadyAsync();
        Assert.Same(first, client.Asked);
        Assert.Empty(await t.App.KeptAsync());
    });

    [Fact]
    public void Deleting_a_listed_history_keeps_lines_added_since_the_list_was_read() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.App.IsActive = false;
        Add(t, "ann");
        var shown = Assert.Single(await t.App.KeptAsync());
        Write(t);
        await t.Conversation("ann").Loading;
        var path = Path.Combine(_folder, "today.txt");
        var result = await t.App.ExportAsync([shown], path, new ExportChoice { Until = t.App.Clock.GetUtcNow().AddHours(1) });
        Assert.Null(result.Problem);
        Assert.Contains("new message", File.ReadAllText(path), StringComparison.Ordinal);
        Assert.Equal(1, await t.App.DeleteHistoryAsync(shown));
        Assert.Equal(". 1 newer line stays", await t.App.NewerLinesAsync(shown));
        await CheckAsync(t);
    });

    [Fact]
    public void A_newer_reply_no_longer_quotes_a_deleted_line() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.App.IsActive = false;
        t.App.History.Add(t.Network.Config.Id, "ann", new StoredLine(t.App.Clock.GetUtcNow().AddMinutes(-1), LineKind.Message, "ann", "the old text", "old"));
        var shown = Assert.Single(await t.App.KeptAsync());
        var chat = t.Network.OpenChat("ann");
        await chat.Loading;
        Write(t, "old");
        var answer = Assert.Single(chat.Lines, l => l.Text == "new message");
        Assert.Equal("the old text", answer.RepliesTo?.Text);
        Assert.Equal(1, await t.App.DeleteHistoryAsync(shown));
        Assert.Null(answer.RepliesTo);
        Assert.DoesNotContain("the old text", answer.Listed, StringComparison.Ordinal);
        await CheckAsync(t);
    });

    [Fact]
    public void Closing_another_chat_waits_for_the_first_answer() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var reply = new TaskCompletionSource<IReadOnlyList<string>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = new ExtensionWindowTests.Program { Pending = reply.Task };
        t.App.Client = client;
        t.App.Preferences.ClosedHistory = ClosedHistory.Ask;
        Add(t, "ann");
        await t.Network.CloseAsync(t.Network.OpenChat("ann"));
        await t.Until(() => client.Asked is not null, "the first question", 10);
        var first = client.Asked;
        Add(t, "bob");
        await t.Network.CloseAsync(t.Network.OpenChat("bob"));
        await t.App.History.ReadyAsync();
        Assert.Same(first, client.Asked);
        reply.SetResult(["keep", "off"]);
        await t.Until(() => client.Asked != first, "the next question", 10);
        Assert.Contains("bob", client.Asked!.Text, StringComparison.Ordinal);
        Assert.Equal(2, (await t.App.KeptAsync()).Count);
    });

    [Fact]
    public void A_failed_automatic_deletion_is_reported() => OneThread.Run(async () =>
    {
        var path = Path.Combine(_folder, "history.db");
        await using var t = new TestApp(history: new HistoryStore(path));
        t.App.Preferences.ClosedHistory = ClosedHistory.Delete;
        Add(t, "ann");
        await t.App.History.ReadyAsync();
        using (var db = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            db.Open();
            using var no = db.CreateCommand();
            no.CommandText = "CREATE TRIGGER no BEFORE DELETE ON lines BEGIN SELECT RAISE(ABORT, 'full'); END";
            no.ExecuteNonQuery();
        }

        await t.Network.CloseAsync(t.Network.OpenChat("ann"));
        await t.Until(() => t.Network.Server.Lines.Any(l => l.Text.Contains("couldn't be deleted", StringComparison.Ordinal)), "the error", 10);
        Assert.Equal(1, Assert.Single(await t.App.KeptAsync()).Count);
    });
}
