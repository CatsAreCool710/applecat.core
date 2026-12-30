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

/// <summary>The sounds of what the user does in the program itself.</summary>
public sealed class OwnSoundTests
{
    [Fact]
    public void Opening_closing_and_going_elsewhere_can_be_told_apart() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var t = new TestApp(server.Config(), clock: clock) { Server = server };
        t.App.Preferences.LimitsSounds = false;
        t.App.IsActive = true;
        await t.App.StartAsync();
        Task<bool> Type(string text) => Commands.TypedAsync(t.App, t.App.Current!, text);
        SoundEvent[] Heard()
        {
            SoundEvent[] heard = [.. t.Sounds];
            t.Sounds.Clear();
            clock.Advance(TimeSpan.FromMilliseconds(300));
            return heard;
        }

        Heard();
        Assert.True(await Type("/query ann"));
        Assert.Equal([SoundEvent.BufferOpened], Heard());
        Assert.True(await Type("/buffer new pets"));
        Assert.Equal([SoundEvent.BufferOpened], Heard());

        // Where the user goes then has no sound of its own.
        Assert.True(await Type("/set sound.switched on"));
        Assert.True(await Type("/buffer close"));
        Assert.Equal([SoundEvent.BufferClosed], Heard());
        t.App.Current = t.Network.Server;
        Assert.Equal([SoundEvent.Switched], Heard());

        // A key that is held down is not a buzz.
        for (var i = 0; i < 10; i++)
        {
            t.App.Current = i % 2 == 0 ? t.Network.Find("ann") ?? t.App.Windows[0] : t.Network.Server;
            clock.Advance(TimeSpan.FromMilliseconds(50));
        }

        Assert.Equal([SoundEvent.Switched, SoundEvent.Switched], Heard());
        t.App.Current = t.Network.Server;
        Heard();
        Assert.False(await Type("/nothing_of_the_sort"));
        Assert.Equal([SoundEvent.CommandFailed], Heard());
        t.App.OwnSound(SoundEvent.Copied);
        Assert.Empty(Heard());
        Assert.True(await Type("/set sound.copied on"));
        t.App.OwnSound(SoundEvent.Copied);
        Assert.Equal([SoundEvent.Copied], Heard());
    });

    [Fact]
    public void Where_one_goes_can_be_heard() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var t = new TestApp(server.Config("#a"), clock: clock) { Server = server };
        t.App.Preferences.LimitsSounds = false;
        t.App.IsActive = true;
        await t.App.StartAsync();
        var channel = t.Network.OpenLeft("#a");
        foreach (var nick in new[] { "ann", "bob" })
        {
            Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/query " + nick));
        }

        SoundEvent[] Goes(params Func<Conversation?>[] ways)
        {
            t.Sounds.Clear();
            foreach (var way in ways)
            {
                clock.Advance(TimeSpan.FromMilliseconds(300));
                t.App.Current = way();
            }

            return [.. t.Sounds];
        }

        Conversation? Server() => t.Network.Server;
        Conversation? Channel() => channel;
        Goes(Server, Channel, Server);

        // Off at first.
        Assert.Empty(Goes(Channel, t.App.NextQuery, t.App.NextQuery, t.App.NextQuery));
        t.App.Preferences.SoundSwitches[SoundEvent.SwitchedPrivate] = true;
        t.App.Preferences.SoundSwitches[SoundEvent.SwitchedBack] = true;
        Assert.Equal([SoundEvent.SwitchedPrivate, SoundEvent.SwitchedPrivate, SoundEvent.SwitchedBack], Goes(t.App.NextQuery, t.App.NextQuery, t.App.NextQuery));
        Assert.Equal(channel, t.App.Current);

        // There and back with the last viewed buffer, of any kind.
        Goes(Server);
        Assert.Equal([SoundEvent.SwitchedBack, SoundEvent.SwitchedBack], Goes(t.App.GoingBack, t.App.GoingBack));
        Assert.Equal(t.Network.Server, t.App.Current);

        // What has none that is on has the one for any buffer.
        Assert.Empty(Goes(Channel, Server));
        t.App.Preferences.SoundSwitches[SoundEvent.Switched] = true;
        Assert.Equal([SoundEvent.Switched, SoundEvent.Switched], Goes(Channel, Server));
        t.App.Preferences.SoundSwitches[SoundEvent.SwitchedChannel] = true;
        Assert.Equal([SoundEvent.SwitchedChannel, SoundEvent.Switched], Goes(Channel, Server));

        // Only looked up and not gone to, it isn't heard later.
        _ = t.App.GoingBack();
        Assert.Equal([SoundEvent.SwitchedPrivate, SoundEvent.SwitchedChannel], Goes(() => t.Network.Find("ann"), Channel));

        // A key that is held down is not a buzz, whatever it goes to.
        t.Sounds.Clear();
        clock.Advance(TimeSpan.FromMilliseconds(300));
        for (var i = 0; i < 10; i++)
        {
            t.App.Current = t.App.NextQuery();
            clock.Advance(TimeSpan.FromMilliseconds(50));
        }

        Assert.Equal(2, t.Sounds.Count);
    });

    [Fact]
    public void Joining_and_leaving_are_heard_and_leaving_the_program_once() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var t = new TestApp(server.Config("#a", "#b"));
        t.App.Preferences.PlaysSoundsInBackground = false;
        t.App.Preferences.SoundSwitches[SoundEvent.Switched] = true;
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");
        t.App.IsActive = true;
        await server.Send(":me!u@h JOIN #a", ":me!u@h JOIN #b", ":s 366 me #a :End", ":s 366 me #b :End");
        await t.Until(() => t.Network.Find("#b") is { IsIn: true }, "in both");
        Assert.Single(t.Sounds, SoundEvent.OwnJoin);
        Assert.DoesNotContain(SoundEvent.Switched, t.Sounds);
        Assert.DoesNotContain(SoundEvent.Join, t.Sounds);
        t.Sounds.Clear();
        await server.Send(":me!u@h PART #a");
        await t.Until(() => t.Network.Find("#a")?.IsIn != true, "left");
        Assert.Equal([SoundEvent.OwnPart], t.Sounds);

        // A channel that closes when it is left is not heard twice.
        t.Sounds.Clear();
        var closing = Commands.TypedAsync(t.App, t.Conversation("#b"), "/part #b");
        await server.Expect("PART #b");
        await server.Send(":me!u@h PART #b", ":bob!u@h PRIVMSG me :hi");
        await t.Until(() => t.Network.Find("bob") is not null, "what came after it");
        await closing;
        Assert.Single(t.Sounds, SoundEvent.BufferClosed);
        Assert.DoesNotContain(SoundEvent.OwnPart, t.Sounds);

        // The window is hidden by the time that the program ends.
        t.App.IsActive = false;
        t.Sounds.Clear();
        var end = t.DisposeAsync().AsTask();
        await server.Expect("QUIT");
        server.Hang();
        await end;
        Assert.Equal([SoundEvent.Disconnected], t.Sounds);
    });
}
