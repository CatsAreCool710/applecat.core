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
using Xunit;

namespace AppleCat.Core.Tests;

/// <summary>What the lists beside the messages have, and in which order.</summary>
public sealed class ListLookTests
{
    private static ChannelMember Someone(string nick, string status = "") => new(new UserInfo(nick), status);

    private static string Order(Conversation where) => string.Join(' ', where.People.Select(p => p.Nick));

    private static async Task<(TestApp App, Conversation Cats)> CatsAsync()
    {
        var t = new TestApp();
        await Task.Yield();
        var cats = t.Network.Open("#cats", ConversationKind.Channel);
        cats.SetPeople([Someone("dan"), Someone("ann", "+"), Someone("cid", "@"), Someone("bea"), Someone("eve", "@+")]);
        return (t, cats);
    }

    [Fact]
    public void People_go_by_role_by_name_or_by_who_spoke_last() => OneThread.Run(async () =>
    {
        var (t, cats) = await CatsAsync();
        await using var _ = t;
        Assert.Equal("cid eve ann bea dan", Order(cats));
        Assert.True(await Commands.TypedAsync(t.App, cats, "/set nicklist_order name"));
        Assert.Equal("ann bea cid dan eve", Order(cats));
        Assert.True(await Commands.TypedAsync(t.App, cats, "/set nicklist_order spoke"));
        Assert.Equal("ann bea cid dan eve", Order(cats));

        var now = t.App.Clock.GetUtcNow();
        cats.Spoke("dan", now);
        cats.Spoke("cid", now.AddSeconds(1));
        Assert.Equal("cid dan ann bea eve", Order(cats));
        cats.Spoke("dan", now.AddSeconds(2));
        Assert.Equal("dan cid ann bea eve", Order(cats));

        // Another nick keeps the place, and who comes is with those who said nothing.
        cats.RenamePerson("dan", "zed");
        cats.SpokeAs("dan", "zed");
        cats.SetPerson(Someone("abe"));
        Assert.Equal("zed cid abe ann bea eve", Order(cats));
        cats.SetPerson(Someone("eve"));
        cats.RemovePerson("cid");
        Assert.Equal("zed abe ann bea eve", Order(cats));
        Assert.True(await Commands.TypedAsync(t.App, cats, "/set nicklist_order role"));
        Assert.Equal("ann abe bea eve zed", Order(cats));
    });

    [Fact]
    public void Each_role_has_its_name_above_the_first() => OneThread.Run(async () =>
    {
        var (t, cats) = await CatsAsync();
        await using var _ = t;
        string Heads() => string.Join(" | ", cats.People.Select(p => p.Heading));
        Assert.Equal(" |  |  |  | ", Heads());
        Assert.True(await Commands.TypedAsync(t.App, cats, "/set nicklist_headings on"));
        Assert.Equal("Ops, 2 |  | Voiced, 1 | Others, 2 | ", Heads());
        cats.RemovePerson("cid");
        Assert.Equal("Ops, 1 | Voiced, 1 | Others, 2 | ", Heads());
        cats.SetPerson(Someone("aaa", "@"));
        Assert.Equal("Ops, 2 |  | Voiced, 1 | Others, 2 | ", Heads());
        Assert.True(await Commands.TypedAsync(t.App, cats, "/set nicklist_order name"));
        Assert.Equal(" |  |  |  | ", Heads());
    });

    [Fact]
    public void How_many_people_there_are_is_said_with_the_ops() => OneThread.Run(async () =>
    {
        var (t, cats) = await CatsAsync();
        await using var _ = t;
        Assert.Equal("5 people, 2 ops", cats.PeopleCount);
        cats.SetPeople([Someone("ann", "+")]);
        Assert.Equal("1 person", cats.PeopleCount);
    });

    [Fact]
    public void Quiet_buffers_can_be_left_out_of_the_list() => OneThread.Run(async () =>
    {
        var (t, cats) = await CatsAsync();
        await using var _ = t;
        var dogs = t.Network.Open("#dogs", ConversationKind.Channel);
        t.App.Current = dogs;
        Assert.True(cats.IsInList);
        Assert.True(await Commands.TypedAsync(t.App, dogs, "/set tree_filter unread"));
        Assert.Equal((false, true, true), (cats.IsInList, dogs.IsInList, t.Network.Server.IsInList));
        cats.IsPinned = true;
        Assert.True(cats.IsInList);
        cats.IsPinned = false;
        Assert.False(cats.IsInList);
        t.App.Current = cats;
        Assert.Equal((true, false), (cats.IsInList, dogs.IsInList));
    });
}
