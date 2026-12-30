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

using AppleCat.Irc.Net;

namespace AppleCat.Core.Tests;

/// <summary>Status windows: one for each network or one for all, closed and opened again.</summary>
public sealed class StatusWindowTests
{
    [Fact]
    public void A_program_with_its_own_status_leaves_the_choices_of_another_alone() => OneThread.Run(async () =>
    {
        var settings = new Settings { Networks = [new NetworkConfig { Name = "Net", Host = "irc.test", Nick = "me", HidesStatus = true }] };
        settings.Preferences.UsesStatusWindow = true;
        settings.Windows.Add(new WindowConfig { Name = "Status", IsStatus = true, IsClosed = true });
        await using var t = new TestApp(settings: settings, hasOwnStatus: true);
        var cats = t.Network.Open("#cats", ConversationKind.Channel);
        var dogs = t.Network.Open("#dogs", ConversationKind.Channel);
        t.App.LookAtList();
        Assert.Null(t.App.StatusWindow);
        Assert.False(t.Network.Server.IsStatusClosed);
        Assert.True(t.Network.Server.IsListed);
        Assert.False(t.App.CloseStatus(t.Network.Server));
        Assert.True(t.Network.Config.HidesStatus);
        Assert.True(Assert.Single(t.App.Settings.Windows).IsClosed);

        // Its numbers are the ones that commands take.
        t.App.Numbering = () => [null, dogs, cats];
        t.App.Current = cats;
        Assert.True(await Commands.TypedAsync(t.App, cats, "/buffer 2"));
        Assert.Same(dogs, t.App.Current);
        Assert.True(await Commands.TypedAsync(t.App, dogs, "/buffer close 3"));
        await t.Until(() => t.Network.Find("#cats") is null, "closed");
        Assert.NotNull(t.Network.Find("#dogs"));
    });

    private static Task<bool> Type(TestApp t, string text) => Commands.TypedAsync(t.App, t.App.Current!, text);

    private static TestApp Two(out Conversation cats, out ChatNetwork other, Settings? settings = null)
    {
        var t = new TestApp(settings: settings);
        cats = t.Network.Open("#cats", ConversationKind.Channel);
        cats.IsIn = true;
        other = t.App.AddNetwork(new NetworkConfig { Name = "Other", Host = "other.test", Nick = "me" });
        other.IsShown = true;
        t.App.Current = cats;
        t.Listener.Take();
        return t;
    }

    [Fact]
    public void A_closed_one_stays_out_of_the_list_and_goes_on_taking_lines() => OneThread.Run(async () =>
    {
        await using var t = Two(out var cats, out var other);
        var status = t.Network.Server;
        Assert.Contains(status, t.App.Conversations);
        Assert.Same(status, cats.Above);
        t.App.Current = status;
        Assert.True(await Type(t, "/buffer close"));
        Assert.Same(cats, t.App.Current);
        Assert.DoesNotContain(status, t.App.Conversations);
        Assert.Null(cats.Above);
        Assert.True(t.Network.IsListed);
        Assert.Equal("#cats on Net", cats.Spoken);
        Assert.Equal("#cats (Net)", cats.ListedName);

        t.Network.Tell(null, LineKind.Info, Levels.ClientNotice, "Quiet news");
        Assert.Contains(status.Lines, l => l.Text == "Quiet news");
        Assert.DoesNotContain(cats.Lines, l => l.Text == "Quiet news");
        Assert.DoesNotContain(status, t.App.Conversations);

        // It is only one network's.
        Assert.Contains(other.Server, t.App.Conversations);
        Assert.True(await Type(t, "/buffer status"));
        Assert.Same(status, t.App.Current);
        t.App.Current = cats;
        Assert.Contains(status, t.App.Conversations);
        Assert.Equal("#cats", cats.Spoken);
    });

    [Theory]
    [InlineData(RoutePlace.ServerAndCurrent, true)]
    [InlineData(RoutePlace.Everywhere, false)]
    [InlineData(RoutePlace.Server, false)]
    public void Errors_go_to_the_open_buffer_while_it_is_closed(RoutePlace place, bool isThere) => OneThread.Run(async () =>
    {
        await using var t = Two(out var cats, out var other);
        t.App.Preferences.ErrorsGo = place;
        other.Tell(null, LineKind.Error, Levels.ClientError, "First", place: place);
        Assert.DoesNotContain(cats.Lines, l => l.Text == "First");
        Assert.True(t.App.CloseStatus(other.Server));
        other.Tell(null, LineKind.Error, Levels.ClientError, "Second", place: place);
        Assert.Equal(isThere, cats.Lines.Any(l => l.Text == "Second" && l.From == "Other"));
        Assert.Contains(other.Server.Lines, l => l.Text == "Second");
        other.Handle(new DisconnectedEvent(DisconnectReason.Unreachable, "no route", TimeSpan.FromSeconds(5), null));
        Assert.Equal(place != RoutePlace.Server, cats.Lines.Any(l => l.Kind == LineKind.Error && l.Text != "Second"));
    });

    [Fact]
    public void A_lost_connection_is_told_once_in_a_channel_of_that_network() => OneThread.Run(async () =>
    {
        await using var t = Two(out var cats, out _);
        Assert.True(t.App.CloseStatus(t.Network.Server));
        var before = cats.Lines.Count(l => !l.IsSeparator);
        t.Network.Handle(new DisconnectedEvent(DisconnectReason.Lost, "", TimeSpan.FromSeconds(5), null));
        Assert.Equal(before + 1, cats.Lines.Count(l => !l.IsSeparator));
    });

    [Fact]
    public void It_stays_closed_after_a_restart_and_the_last_buffer_stays_open() => OneThread.Run(async () =>
    {
        var settings = new Settings { Networks = { new NetworkConfig { Name = "Net", Host = "irc.test", Nick = "me", HidesStatus = true } } };
        await using var t = new TestApp(settings: settings);
        var network = t.App.Networks[0];

        // There is nothing else to show yet.
        Assert.Equal([network.Server], t.App.Conversations);
        Assert.False(t.App.CloseStatus(network.Server));
        var cats = network.Open("#cats", ConversationKind.Channel);
        t.App.Current = cats;
        Assert.Equal([cats], t.App.Conversations);
        Assert.True(network.Config.HidesStatus);

        // Closing the only channel leaves the Status window to be at.
        await network.CloseAsync(cats);
        Assert.Same(network.Server, t.App.Current);
    });

    [Fact]
    public void One_for_all_networks_has_their_lines_and_types_to_one() => OneThread.Run(async () =>
    {
        await using var t = Two(out var cats, out var other);
        Assert.True(await Type(t, "/set use_status_window on"));
        t.App.LookAtList();
        var status = t.App.StatusWindow!;
        Assert.Equal([status, cats], t.App.Conversations);
        Assert.Equal([t.Network.Server, other.Server], status.Parts);
        Assert.StartsWith("Status: Net", status.Spoken, StringComparison.Ordinal);
        Assert.Equal("#cats on Net", cats.Spoken);

        t.Network.Tell(null, LineKind.Info, Levels.ClientNotice, "From one");
        other.Tell(null, LineKind.Info, Levels.ClientNotice, "From the other");
        Assert.Equal(["Net", "Other"], status.Lines.Where(l => l.Text.StartsWith("From", StringComparison.Ordinal)).Select(l => l.From));

        Assert.True(await Type(t, "/buffer status Other"));
        Assert.Same(other.Server, t.App.Current);
        Assert.Same(status, t.App.Current!.Buffer);
        Assert.True(await Type(t, "/buffer next_channel"));
        Assert.Same(t.Network.Server, t.App.Current);
        Assert.True(await Type(t, "/buffer server Other"));
        Assert.Same(other.Server, t.App.Current);

        // It can't be named, and nothing is put in it or taken out.
        Assert.False(await Type(t, "/buffer name Mine"));
        Assert.False(await Type(t, "/buffer add #cats"));
        Assert.False(t.App.Release(other.Server));

        Assert.True(await Type(t, "/buffer close"));
        Assert.Equal([cats], t.App.Conversations);
        Assert.Same(cats, t.App.Current);
        other.Tell(null, LineKind.Error, Levels.ClientError, "Trouble", place: RoutePlace.ServerAndCurrent);
        Assert.Contains(cats.Lines, l => l is { Text: "Trouble", From: "Other" });
        Assert.True(await t.App.ReopenBufferAsync());
        Assert.Equal([status, cats], t.App.Conversations);

        Assert.True(await Type(t, "/set use_status_window off"));
        t.App.LookAtList();
        Assert.Null(t.App.StatusWindow);
        Assert.Equal([t.Network.Server, cats, other.Server], t.App.Conversations);
        Assert.Equal("", t.Network.Server.Lines[^1].From);
        Assert.Contains(t.App.Current, t.App.Conversations);
    });

    [Fact]
    public void A_buffer_called_status_keeps_its_name() => OneThread.Run(async () =>
    {
        await using var t = Two(out _, out _);
        var own = t.App.AddWindow("status", Levels.Notices)!;
        t.App.Preferences.UsesStatusWindow = true;
        t.App.LookAtList();
        Assert.Equal("status", own.Name);
        Assert.Equal("Server status", t.App.StatusWindow!.Name);
        Assert.Same(own, t.App.Conversations.Last());
    });

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    public void A_buffer_of_the_users_closes_with_its_last_channel_when_wanted(bool isWanted, bool hasLevels, bool isGone) => OneThread.Run(async () =>
    {
        await using var t = Two(out var cats, out _);
        t.App.Preferences.ClosesEmptyWindows = isWanted;
        var dogs = t.Network.Open("#dogs", ConversationKind.Channel);
        var pets = t.App.AddWindow("pets", hasLevels ? Levels.Notices : Levels.None)!;
        Assert.True(t.App.Hold(pets, cats));
        Assert.True(t.App.Hold(pets, dogs));
        await t.Network.CloseAsync(dogs);
        Assert.Contains(pets, t.App.Windows);
        await t.Network.CloseAsync(cats);
        Assert.Equal(!isGone, t.App.Windows.Contains(pets));
        Assert.Contains(t.App.Current!.Buffer, t.App.Conversations);
    });
}
