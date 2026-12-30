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

public class TypedServerTests
{
    [Theory]
    [InlineData("irc.example.org:6697", "6697")]
    [InlineData("irc.example.org/path", "address")]
    [InlineData("irc.example.org:", "address")]
    [InlineData("2001:db8::", null)]
    [InlineData("[2001:db8::1]", null)]
    [InlineData("[2001:db8::1]:7000", "7000")]
    [InlineData("2001:db8::1", null)]
    [InlineData("irc.example.org", null)]
    public void The_host_field_takes_only_an_address(string host, string? part)
    {
        var config = new NetworkConfig { Host = host, Nick = "me" };
        var why = NetworkEdits.WhyNot(config, false);
        if (part is null)
        {
            Assert.Null(why);
        }
        else
        {
            Assert.Equal(nameof(config.Host), why?.Field);
            Assert.Contains(part, why?.Text, StringComparison.Ordinal);
        }

        Assert.Equal(host, config.Copy().Host);
    }

    [Theory]
    [InlineData("irc.libera.chat", "second.libera.chat", true)]
    [InlineData("second.libera.chat", "third.libera.chat", true)]
    [InlineData("second.libera.chat", "irc.example.org", false)]
    [InlineData("irc.example.org", "other.example.org", false)]
    public void Another_server_of_the_same_known_network_keeps_the_service_address(string first, string second, bool same) => OneThread.Run(async () =>
    {
        await using var t = new TestApp(new NetworkConfig { Host = first, NickServAddress = "from.test", ConnectAtStart = false });
        var changed = t.Network.Config.Copy();
        changed.Host = second;
        NetworkEdits.Change(t.Network, changed, new Dictionary<string, string>());
        Assert.Equal(same ? "from.test" : "", t.Network.Config.NickServAddress);
    });

    [Theory]
    [InlineData("irc.example.org", null, null, 6697)]
    [InlineData("irc.example.org:7000", 7000, null, 7000)]
    [InlineData("irc.example.org/7000", 7000, null, 7000)]
    [InlineData("irc.example.org 7000", 7000, null, 7000)]
    [InlineData("irc.example.org +6697", 6697, true, 6697)]
    [InlineData("irc.example.org:+6697", 6697, true, 6697)]
    [InlineData("irc.example.org/+6697", 6697, true, 6697)]
    [InlineData("ircs://irc.example.org", null, true, 6697)]
    [InlineData("ircs://irc.example.org:7000", 7000, true, 7000)]
    [InlineData("irc://irc.example.org:6667", 6667, false, 6667)]
    public void Reads_any_way_to_type_a_server(string text, int? port, bool? usesTls, int usedPort)
    {
        var (server, problem) = TypedServer.Read(text);
        Assert.Null(problem);
        Assert.Equal(("irc.example.org", port, usesTls, usedPort), (server!.Host, server.Port, server.UsesTls, server.UsedPort));
        Assert.Null(server.Password);
    }

    [Theory]
    [InlineData("[2001:db8::1]:+7000", 7000)]
    [InlineData("[2001:db8::1] +7000", 7000)]
    [InlineData("2001:db8::1", null)]
    [InlineData("2001:db8::1 7000", 7000)]
    public void An_address_of_IPv6_has_colons_of_its_own(string text, int? port)
    {
        var server = TypedServer.Read(text).Server;
        Assert.Equal(("2001:db8::1", port), (server?.Host, server?.Port));
    }

    [Theory]
    [InlineData("")]
    [InlineData("irc.example.org:0")]
    [InlineData("irc.example.org:70000")]
    [InlineData("irc.example.org password")]
    [InlineData("irc.example.org 6697 a password")]
    [InlineData("irc..org!")]
    [InlineData("[2001:db8::1")]
    public void Tells_what_is_wrong(string text)
    {
        var (server, problem) = TypedServer.Read(text);
        Assert.Null(server);
        Assert.False(string.IsNullOrEmpty(problem));
    }

    [Fact]
    public void A_password_and_a_channel_can_come_along()
    {
        Assert.Equal("-hunter2", TypedServer.Read("irc.example.org:6697 -hunter2").Server?.Password);
        Assert.Equal("#cats", TypedServer.Read("ircs://irc.example.org/#cats").Server?.Channel);
        Assert.True(TypedServer.Read("irc.example.org 6667").Server?.IsUsuallyPlain);
        Assert.False(TypedServer.Read("irc.example.org +6667").Server?.IsUsuallyPlain);
    }

    [Theory]
    [InlineData("irc2.example.org", "irc2.example.org")]
    [InlineData("irc2.example.org:7000", "irc2.example.org 7000")]
    [InlineData("irc2.example.org +7000 -4", "irc2.example.org +7000 -4")]
    [InlineData("-notls irc2.example.org 6667 -6 -host 192.0.2.1", "irc2.example.org 6667 -notls -6 -host 192.0.2.1")]
    public void A_server_of_a_network_is_kept_as_text(string text, string kept)
    {
        var server = ServerEntry.Read(text);
        Assert.Equal(kept, server?.ToString());
        Assert.Equal(server, ServerEntry.Read(kept));
    }

    [Theory]
    [InlineData("irc2.example.org 7000 password")]
    [InlineData("irc2.example.org -host cat")]
    [InlineData("irc2.example.org -nothing")]
    public void A_server_that_cannot_be_kept_is_refused(string text) => Assert.Null(ServerEntry.Read(text));

    [Fact]
    public void The_first_server_says_how_the_others_are_encrypted()
    {
        var config = new NetworkConfig { Host = "one.test", Port = 6667, UseTls = false, ServerOptions = "-4", OtherServers = ["two.test", "three.test +6697"] };
        Assert.Equal([(6667, false), (6667, false), (6697, true)], config.Servers.Select(s => (s.PortIn(config.UseTls), s.IsEncrypted(config.UseTls))));
        Assert.Equal(AddressKind.IPv4, config.Servers[0].AddressKind);
        Assert.Empty(new NetworkConfig { Host = "" }.Servers);
    }
}
