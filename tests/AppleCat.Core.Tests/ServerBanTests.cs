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

namespace AppleCat.Core.Tests;

public class ServerBanTests
{
    [Theory]
    [InlineData("UnrealIRCd-6.1.8", "GLINE *@bad.example 120m Go away now", "GLINE -*@bad.example")]
    [InlineData("InspIRCd-4", "GLINE *@bad.example 120m Go away now", "GLINE *@bad.example")]
    [InlineData("", "GLINE *@bad.example 120m Go away now", "GLINE -*@bad.example")]
    public void The_time_comes_after_the_address(string program, string add, string remove)
    {
        Assert.Equal(add, string.Join(' ', ServerBans.Add(ServerBanKind.GLine, program, "*@bad.example", "2h", "Go away now")));
        Assert.Equal(remove, string.Join(' ', ServerBans.Remove(ServerBanKind.GLine, program, "*@bad.example")));
    }

    [Theory]
    [InlineData("solanum-1.0-dev", "KLINE 120 *@bad.example Bye", "UNKLINE *@bad.example")]
    [InlineData("ergo-v2.19.1", "KLINE 120m *@bad.example Bye", "UNKLINE *@bad.example")]
    public void The_time_comes_first(string program, string add, string remove)
    {
        Assert.Equal(add, string.Join(' ', ServerBans.Add(ServerBanKind.KLine, program, "*@bad.example", "120", "Bye")));
        Assert.Equal(remove, string.Join(' ', ServerBans.Remove(ServerBanKind.KLine, program, "*@bad.example")));
        Assert.Equal(["KLINE", "*@bad.example", "Bye"], ServerBans.Add(ServerBanKind.KLine, program, "*@bad.example", "", "Bye"));
    }

    [Theory]
    [InlineData("$~j:#members")]
    [InlineData("$j:*")]
    [InlineData("$~z")]
    [InlineData("$z")]
    [InlineData("U:*")]
    [InlineData("!U:*")]
    [InlineData("$~unknown:ann")]
    [InlineData("~time:30:$~z")]
    public void Unknown_bans_never_match_even_when_reversed(string mask)
    {
        foreach (var name in new[] { "ann", "bob" })
        {
            var user = new Irc.Session.UserInfo(name, "u", "home.example");
            Assert.False(BanMasks.Fits(mask, user, Irc.Protocol.CaseMapping.Rfc1459));
            Assert.Null(BanMasks.Match(mask, user, Irc.Protocol.CaseMapping.Rfc1459));
        }
    }

    [Fact]
    public void A_nick_is_reserved_where_there_are_no_Q_lines() =>
        Assert.Equal(["RESV", "10", "NickServ1", "No reason given"], ServerBans.Add(ServerBanKind.QLine, "solanum", "NickServ1", "10m", " "));

    [Theory]
    [InlineData("", true)]
    [InlineData("30", true)]
    [InlineData("2w", true)]
    [InlineData("0", false)]
    [InlineData("soon", false)]
    public void Times_are_checked(string time, bool isFine) => Assert.Equal(isFine, ServerBans.WhyNotTime(time) is null);
}
