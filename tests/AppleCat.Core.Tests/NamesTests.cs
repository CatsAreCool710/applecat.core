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

using System.Collections.Immutable;
using AppleCat.Core;
using AppleCat.Irc.Protocol;
using AppleCat.Irc.Session;

namespace AppleCat.Core.Tests;

/// <summary>/names: who is in a channel, in columns, and how many.</summary>
public sealed class NamesTests
{
    private static ImmutableArray<ChannelMember> Members(params string[] nicks) =>
        [.. nicks.Select(n => new ChannelMember(new UserInfo(n.TrimStart('@', '%', '+')), n[..^n.TrimStart('@', '%', '+').Length]))];

    [Theory]
    [InlineData("zoë", false, true)]
    [InlineData("ann!", false, true)]
    [InlineData("1ann", true, false)]
    [InlineData("ann^", false, false)]
    [InlineData("ann b", true, false)]
    [InlineData("-ann", true, false)]
    [InlineData("Al_7[]\\`^{|}-", false, false)]
    public void A_nick_can_be_impossible_or_just_unusual(string nick, bool impossible, bool doubtful)
    {
        var (problem, question) = Nicks.WhyDoubtful(nick);
        Assert.Equal(impossible, problem is not null);
        Assert.Equal(doubtful, question is not null);
    }

    [Theory]
    [InlineData("bob[m]")]
    [InlineData("bob^")]
    [InlineData("bob\\away")]
    [InlineData("bob{work}")]
    [InlineData("[bob]")]
    [InlineData("away]bob")]
    public void A_longer_nick_counts_only_when_someone_has_it(string longer)
    {
        var mapping = CaseMapping.Rfc1459;
        bool Taken(string name) => mapping.Fold(name) == mapping.Fold(longer);
        Assert.False(Mentions.IsFor(longer + ": hello", "bob", mapping, Taken));
        Assert.False(Mentions.IsFor("hi @" + longer.ToUpperInvariant(), "bob", mapping, Taken));
        Assert.True(Mentions.IsFor("bob: hello", "bob", mapping, Taken));
        Assert.True(Mentions.IsFor(longer + ": hello", "bob", mapping, _ => false));
        Assert.True(Mentions.IsFor("[bob] hello", "bob", mapping, _ => false));
        Assert.True(Mentions.IsFor(longer + ": hello", longer, mapping, _ => false));
    }

    [Fact]
    public void Nicks_are_in_columns_that_fit_with_ops_first()
    {
        var sorted = NickColumns.Sort(Members("zoe", "bob", "+vic", "@ann", "a-long-nick"), ServerRules.Default);
        Assert.Equal("@ann, +vic, a-long-nick, bob, zoe", NickColumns.Text(sorted));
        Assert.Equal(
            ["[@ann] [+vic] [ a-long-nick]", "[ bob] [ zoe]"],
            NickColumns.Lay(sorted, 28).Select(r => r.Shown));
        Assert.Equal(["@ann, +vic, a-long-nick", "bob, zoe"], NickColumns.Lay(sorted, 28).Select(r => r.Text));
        Assert.Equal(5, NickColumns.Lay(sorted, 1).Length);
        Assert.Single(NickColumns.Lay(sorted, 200));

        // Every column starts at the same place in every row.
        var many = NickColumns.Lay(NickColumns.Sort(Members([.. Enumerable.Range(0, 50).Select(i => new string((char)('a' + (i % 26)), 1 + (i % 9)) + i)]), ServerRules.Default), 80);
        Assert.All(many, r => Assert.True(r.Shown.Length <= 80));
        var starts = many.Select(r => Enumerable.Range(0, r.Shown.Length).Where(i => r.Shown[i] == '[').ToArray()).ToArray();
        Assert.All(starts, s => Assert.Equal(starts[0].Take(s.Length), s));
        Assert.Empty(NickColumns.Lay([], 80));
    }

    [Fact]
    public void Names_lists_the_nicks_and_then_how_many_there_are() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config("#a")) { Server = server };
        await t.App.StartAsync();
        await server.Accept();
        await server.Send(":me!u@h JOIN #a", ":s 353 me = #a :me @ann +vic bob", ":s 366 me #a :End");
        await t.Until(() => t.Network.Find("#a")?.People.Count == 4, "the nicks");
        var a = t.Conversation("#a");
        t.App.Current = a;

        async Task<string[]> Typed(string command, int lines)
        {
            var before = a.Lines.Count;
            Assert.True(await Commands.TypedAsync(t.App, a, command));
            await t.Until(() => a.Lines.Count >= before + lines, command);
            return [.. a.Lines.Skip(before).Select(l => l.LaidText ?? l.Text)];
        }

        const string Total = "#a: Total of 4 nicks [1 op, 1 voice, 2 normal]";
        Assert.Equal(["Users in #a:", "[@ann] [+vic] [ bob] [ me ]", Total], await Typed("/names", 3));
        Assert.Equal("@ann, +vic, bob, me", a.Lines[^2].Text);
        Assert.Contains("@ann, +vic, bob, me", a.Lines[^2].Listed, StringComparison.Ordinal);
        Assert.Equal([Total], await Typed("/names -count", 1));
        Assert.Equal(["Users in #a:", "[@ann] [+vic]", Total], await Typed("/n -ops -voices #a", 3));
        t.App.Preferences.ListsNicksInColumns = false;
        Assert.Equal(["Users in #a:", "bob, me", Total], await Typed("/names -normal", 3));

        // It was all known already, so the server is only asked about another channel.
        Assert.True(await Commands.TypedAsync(t.App, a, "/names -count #b"));
        Assert.Equal("NAMES #b", await server.Expect("NAMES"));
        Assert.DoesNotContain("NAMES #a", server.Received);
        await server.Send(":s 353 me = #b :~cat %dee", ":s 366 me #b :End");
        await t.Until(() => a.Lines[^1].Text.StartsWith("#b", StringComparison.Ordinal), "the other channel");
        Assert.False(await Commands.TypedAsync(t.App, a, "/names -what"));
    });
}
