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

namespace AppleCat.Core.Tests;

/// <summary>The last settings and history, even when a sound fails or the disk is busy.</summary>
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
}
