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

using System.Reflection;
using AppleCat.Core;

namespace AppleCat.Core.Tests;

[CollectionDefinition(nameof(SavingTests), DisableParallelization = true)]
public sealed class SavingGroup;

/// <summary>The last settings and history, even when a sound fails or the disk is busy.</summary>
[Collection(nameof(SavingTests))]
public sealed class SavingTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("applecat-saving-").FullName;

    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string History => Path.Combine(_folder, "history.db");

    private ChatApp Open(SettingsStore store, Listener listener, NetworkConfig? config = null) =>
        new(new Settings { Networks = [config ?? new NetworkConfig { Name = "Net", Host = "irc.test", ConnectAtStart = false }] },
            store, new MemorySecretStore(), new Irc.Net.MemorySecurePromiseStore(), new HistoryStore(History), listener)
        {
            DataFolder = _folder,
            UsualLogFolder = _folder,
            MayCheckForUpdates = false,
            IsActive = true,
            Pace = Irc.Net.SendPace.None,
        };

    private static void LastLine(ChatApp app) =>
        app.History.Add("n", "#a", new StoredLine(DateTimeOffset.UtcNow, LineKind.Message, "ann", "last"));

    private async Task CheckHistoryAsync()
    {
        await using var history = new HistoryStore(History);
        Assert.Equal("last", Assert.Single(await history.LatestAsync("n", "#a", 1)).Text);
    }

    [Fact]
    public void A_sound_that_fails_cannot_prevent_quitting_or_saving() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var store = new SettingsStore(_folder);
        var app = Open(store, new Listener(), server.Config());
        app.Preferences.UserModes = "+i";
        var errors = new List<Exception>();
        app.Failed += errors.Add;
        var closed = false;
        try
        {
            await app.StartAsync();
            await server.Accept();
            await server.Expect("MODE me +i");
            LastLine(app);
            app.Sounded += OnSound;
            var leaving = app.DisposeAsync().AsTask();
            if (leaving.IsFaulted)
            {
                await leaving;
            }

            await server.Expect("QUIT");
            server.Hang();
            await leaving.WaitAsync(TimeSpan.FromSeconds(10), Stop);
            closed = true;
        }
        finally
        {
            if (!closed)
            {
                app.Sounded -= OnSound;
                server.Hang();
                await app.DisposeAsync();
            }
        }

        Assert.Equal("disconnected", Assert.Single(errors).Message);
        Assert.False(store.Load().IsRunning);
        Assert.Null(store.Problem);
        await CheckHistoryAsync();

        static void OnSound(SoundEvent sound)
        {
            if (sound == SoundEvent.Disconnected)
            {
                throw new IOException("disconnected");
            }
        }
    });

    [Fact]
    public void Save_answers_each_time_and_only_says_saved_after_a_write() => OneThread.Run(async () =>
    {
        var path = Path.Combine(_folder, "settings");
        await File.WriteAllTextAsync(path, "busy", Stop);
        var listener = new Listener();
        var store = new SettingsStore(path);
        await using var app = Open(store, listener);
        await app.StartAsync();
        var here = app.Networks[0].Server;
        listener.Take();
        for (var i = 0; i < 2; i++)
        {
            Assert.False(await Commands.TypedAsync(app, here, "/save"));
            Assert.Contains("Settings couldn't be saved: ", Assert.Single(listener.Take()), StringComparison.Ordinal);
        }

        File.Delete(path);
        Assert.True(await Commands.TypedAsync(app, here, "/save"));
        Assert.Contains("Settings saved", Assert.Single(listener.Take()), StringComparison.Ordinal);
        Assert.True(store.Load().IsRunning);
    });

    [Fact]
    public void A_failed_last_save_is_logged_and_told_once_on_starting_again() => OneThread.Run(async () =>
    {
        var before = ErrorLog.Path;
        try
        {
            ErrorLog.Path = Path.Combine(_folder, "errors.txt");
            var path = Path.Combine(_folder, "settings");
            await File.WriteAllTextAsync(path, "busy", Stop);
            var store = new SettingsStore(path);
            await using (var app = Open(store, new Listener()))
            {
                await app.StartAsync();
            }

            Assert.Contains("Settings couldn't be saved", ErrorLog.Latest(4096), StringComparison.Ordinal);
            File.Delete(path);
            var listener = new Listener();
            await using (var again = Open(store, listener))
            {
                await again.StartAsync();
                Assert.Contains(listener.Take(), line => line.Contains("weren't saved", StringComparison.Ordinal));
            }

            await using var onceMore = Open(store, listener);
            await onceMore.StartAsync();
            Assert.DoesNotContain(listener.Take(), line => line.Contains("weren't saved", StringComparison.Ordinal));
        }
        finally
        {
            ErrorLog.Path = before;
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_window_goes_on_while_an_earlier_save_is_waiting_for_the_disk(bool isLeaving) => OneThread.Run(async () =>
    {
        var store = new SettingsStore(_folder);
        var app = Open(store, new Listener());
        await app.StartAsync();
        app.LeavingLimit = TimeSpan.FromMilliseconds(250);
        LastLine(app);
        // Stand in for a write that already has the disk.
        var gate = (Lock)typeof(SettingsStore).GetField("_writing", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(store)!;
        using var release = new ManualResetEventSlim();
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // The writer stands in for a busy disk. It mustn't take a worker away from the saves and their time limits.
        var writer = Task.Factory.StartNew(() =>
        {
            lock (gate)
            {
                held.SetResult();
                return release.Wait(TimeSpan.FromSeconds(5), Stop);
            }
        }, Stop, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        bool released;
        await held.Task.WaitAsync(TimeSpan.FromSeconds(10), Stop);
        try
        {
            if (isLeaving)
            {
                await app.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10), Stop);
                Assert.False(writer.IsCompleted);
            }
            else
            {
                var saving = Commands.TypedAsync(app, app.Networks[0].Server, "/save");
                var finished = saving.IsCompleted;
                release.Set();
                Assert.True(await saving.WaitAsync(TimeSpan.FromSeconds(10), Stop));
                Assert.False(finished);
            }
        }
        finally
        {
            release.Set();
            released = await writer;
            if (!isLeaving)
            {
                await app.DisposeAsync();
            }

            await store.SaveAsync(new Settings());
        }

        Assert.True(released, "The writer let go before the window released it");
        await CheckHistoryAsync();
    });
}
