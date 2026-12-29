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

namespace AppleCat.Core.Tests;

/// <summary>What the outside of a line of Off-the-Record says, and what is done with those for another program.</summary>
public sealed class OtrLineTests
{
    private const uint Ours = 0x1234567;

    private static string Whole(byte kind, uint from, uint to, byte marks = 0, byte version = 3) => "?OTR:" + Convert.ToBase64String(
        [0, version, kind, .. version < 3 ? [] : BitConverter.GetBytes(from).Reverse().Concat(BitConverter.GetBytes(to).Reverse()), marks, .. new byte[40]]) + ".";

    internal static string Data(uint to, uint from = 0x500) => Whole(3, from, to);

    internal static MessageEvent From(string nick, string text) => new()
    {
        Sender = new IrcSource(nick, "u", "example.org"),
        Conversation = nick,
        Text = text,
        Kind = MessageKind.Message,
    };

    [Theory]
    [InlineData("?OTR is what exactly")]
    [InlineData("?OTR")]
    [InlineData("?OTR, or what?")]
    [InlineData("?OTR: what is that")]
    [InlineData("?OTR:hello")]
    [InlineData("?OTRvery good?")]
    [InlineData("?OTR| 1")]
    [InlineData("?OTR|12|13|14")]
    [InlineData("?OTR Errors")]
    [InlineData("?otrv23?")]
    [InlineData(" ?OTRv23?")]
    public void Text_that_only_begins_like_one_is_shown(string text) => OneThread.Run(async () =>
    {
        Assert.Null(OtrLine.Read(text));
        await using var t = new TestApp();
        t.Network.Handle(From("carol", text));
        Assert.Equal(text.Trim(), t.Conversation("carol").Lines[^1].PlainText.Trim());
    });

    [Fact]
    public void Each_kind_is_known_with_the_programs_that_it_is_between()
    {
        Assert.Equal(OtrLineKind.Request, OtrLine.Read("?OTR?")?.Kind);
        Assert.Equal(OtrLineKind.Request, OtrLine.Read("?OTR?v2?")?.Kind);
        Assert.Equal(OtrLineKind.Request, OtrLine.Read("?OTRv23? Ann wants to talk")?.Kind);
        Assert.Equal(OtrLineKind.Error, OtrLine.Read("?OTR Error: no")?.Kind);
        Assert.Equal(new OtrLine(OtrLineKind.Answer, 0x500, 0, true, false), OtrLine.Read(Whole(2, 0x500, 0)));
        Assert.Equal(new OtrLine(OtrLineKind.KeyExchange, 0x500, Ours, true, false), OtrLine.Read(Whole(0x0a, 0x500, Ours)));
        Assert.Equal(new OtrLine(OtrLineKind.Data, 0xfedcba98, Ours, true, false), OtrLine.Read(Data(Ours, 0xfedcba98)));
        Assert.Equal(new OtrLine(OtrLineKind.Data, 0x500, Ours, true, true), OtrLine.Read(Whole(3, 0x500, Ours, marks: 1)));
        Assert.Equal(new OtrLine(OtrLineKind.Data, 0, 0, true, false), OtrLine.Read(Whole(3, 0, 0, version: 2)));
        Assert.Equal(new OtrLine(OtrLineKind.Data, 0, 0, true, true), OtrLine.Read(Whole(3, 0, 0, marks: 1, version: 2)));

        // Pieces, of which the first shows what they are of.
        var data = Data(Ours);
        Assert.Equal(new OtrLine(OtrLineKind.Data, 0x500, Ours, false, false), OtrLine.Read($"?OTR|00000500|01234567,00001,00002,{data[..30]},"));
        Assert.Equal(new OtrLine(OtrLineKind.Piece, 0x500, Ours, true, false), OtrLine.Read($"?OTR|500|1234567,2,2,{data[30..]},"));
        Assert.Equal(new OtrLine(OtrLineKind.Data, 0, 0, false, false), OtrLine.Read($"?OTR,1,2,{Whole(3, 0, 0, version: 2)[..30]},"));
        Assert.Equal(new OtrLine(OtrLineKind.Piece, 0, 0, false, false), OtrLine.Read("?OTR,1,3,?OT,"));

        // Damaged ones and those too short to say more.
        Assert.Equal(OtrLineKind.Data, OtrLine.Read("?OTR:AAMD")?.Kind);
        Assert.Equal(OtrLineKind.Data, OtrLine.Read("?OTR:AAMDAAAB#")?.Kind);
        Assert.Equal(OtrLineKind.Data, OtrLine.Read("?OTR:AAM!")?.Kind ?? OtrLineKind.Data);
    }

    [Fact]
    public void What_is_for_another_program_of_the_user_is_left_to_it() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.Network.Config.OtrInstance = Ours;
        t.Network.Handle(From("dave", Data(0x9999)));
        t.Network.Handle(From("dave", $"?OTR|500|9999,1,2,{Data(0x9999)[..30]},"));
        t.Network.Handle(From("dave", $"?OTR|500|9999,2,2,{Data(0x9999)[30..]},"));
        Assert.Null(t.Network.Find("dave"));
        Assert.Empty(t.Sounds);
        Assert.Empty(t.Listener.Take());

        t.Network.Handle(From("dave", Data(Ours)));
        Assert.Contains("said something", t.Conversation("dave").Lines[^1].Text, StringComparison.Ordinal);

        // Nothing says for whom these are, and no other program is there.
        t.Network.Handle(From("erin", Data(0)));
        t.Network.Handle(From("frank", $"?OTR,1,2,{Whole(3, 0, 0, version: 2)[..30]},"));
        Assert.Contains("said something", t.Conversation("erin").Lines[^1].Text, StringComparison.Ordinal);
        Assert.Contains("said something", t.Conversation("frank").Lines[^1].Text, StringComparison.Ordinal);
    });

    [Fact]
    public void What_another_program_of_the_user_began_is_left_to_it() => OneThread.Run(async () =>
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        await using var t = new TestApp(clock: clock);
        t.Network.Config.OtrInstance = Ours;
        t.Network.Handle(From("me", "?OTRv23?") with { Conversation = "dave", IsOwn = true });
        t.Network.Handle(From("dave", Whole(2, 0x500, 0)));
        t.Network.Handle(From("dave", Whole(3, 0, 0, version: 2)));
        Assert.Null(t.Network.Find("dave"));

        // Someone who asks can mean this one too, and after a while nobody is talking there any more.
        t.Network.Handle(From("dave", "?OTRv23?"));
        Assert.Contains("wants to start OTR", t.Conversation("dave").Lines[^1].Text, StringComparison.Ordinal);
        clock.Advance(TimeSpan.FromMinutes(11));
        t.Network.Handle(From("dave", Whole(3, 0, 0, version: 2)));
        Assert.Contains("said something", t.Conversation("dave").Lines[^1].Text, StringComparison.Ordinal);
    });
}
