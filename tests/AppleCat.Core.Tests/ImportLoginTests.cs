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

/// <summary>A login of another program comes along, or it is told that it didn't, and the network waits.</summary>
public sealed class ImportLoginTests
{
    private static string Letters(string lines, string server = "irc.example.org/+6697") => $"v=2.0\n\nN=Example\nI=ann\nU=annacc\n{lines}\nF=12\nD=0\nS={server}\n\nnet_proxy_type = 0\n";

    private static string Dotted(string lines) => $"""
        [server_default]
        autoconnect = on
        [server]
        example.addresses = "irc.example.org/6697"
        {lines}
        """;

    private static string Braces(string login) => $$"""
        servers = ( { address = "irc.example.org"; chatnet = "Example"; port = "6697"; use_tls = "yes"; autoconnect = "yes"; } );
        chatnets = { Example = { type = "IRC"; nick = "ann"; {{login}} }; };
        """;

    [Theory]
    [InlineData("L=6\nP=hunter2", LoginKind.Password)]
    [InlineData("L=11\nP=hunter2", LoginKind.Password)]
    [InlineData("L=1\nP=hunter2", LoginKind.NickServ)]
    [InlineData("L=2\nP=hunter2", LoginKind.NickServ)]
    [InlineData("A=hunter2", LoginKind.Password)]
    [InlineData("B=hunter2", LoginKind.NickServ)]
    [InlineData("L=8\nP=hunter2", LoginKind.NickServ, "irc.quakenet.org/+6697")]
    public void An_account_is_never_taken_for_the_password_of_the_server(string lines, LoginKind login, string server = "irc.example.org/+6697")
    {
        var its = Assert.Single(Importing.Read(Letters(lines, server)));
        Assert.Equal(login, its.Config.Login);
        Assert.Equal([Secrets.Account(its.Config.Id)], its.Secrets.Keys);
        Assert.Null(its.LostLogin);
    }

    [Theory]
    [InlineData("P=hunter2")]
    [InlineData("L=0\nP=hunter2")]
    [InlineData("L=7\nP=hunter2")]
    public void The_password_of_a_server_stays_one(string lines)
    {
        var its = Assert.Single(Importing.Read(Letters(lines)));
        Assert.Equal([Secrets.Server(its.Config.Id)], its.Secrets.Keys);
        Assert.Null(its.LostLogin);
    }

    public static TheoryData<string, string> Lost => new()
    {
        { Letters("L=8\nP=hunter2"), "logged in another way" },
        { Letters("L=8\nP=hunter2", "irc.quakenet.org.evil.example/+6697"), "logged in another way" },
        { Letters("L=9\nP=hunter2\nC=msg helper login ann"), "logged in with commands of its own" },
        { Letters("L=10\nP=hunter2"), "logged in with a certificate" },
        { Letters("L=99\nP=hunter2"), "logged in another way" },
        { Letters("L=-1\nP=hunter2"), "logged in another way" },
        { Letters("L=x\nP=hunter2"), "logged in another way" },
        { Dotted("example.sasl_mechanism = external"), "logged in with a certificate" },
        { Dotted("example.sasl_mechanism = ecdsa-nist256p-challenge\nexample.sasl_username = \"annacc\""), "logged in with a key" },
        { Dotted("example.sasl_username = \"annacc\"\nexample.sasl_password = \"${sec.data.example}\""), "logged in with a password that isn't in the file" },
        { Braces("sasl_mechanism = \"EXTERNAL\";"), "logged in with a certificate" },
        { Braces("sasl_mechanism = \"ECDSA-NIST256P-CHALLENGE\"; sasl_username = \"annacc\"; sasl_password = \"ann.pem\";"), "logged in with a key" },
        { """{"networks":[{"name":"Example","host":"irc.example.org","port":6697,"useTls":true,"nick":"ann","autoConnect":true,"saslEnabled":true,"saslMechanism":"EXTERNAL"}]}""", "logged in with a certificate" },
    };

    [Theory]
    [MemberData(nameof(Lost))]
    public void A_login_that_does_not_come_along_is_told_and_the_network_waits(string file, string told) => OneThread.Run(async () =>
    {
        await using var t = new TestApp(settings: new Settings());
        var its = Assert.Single(Importing.Read(file));
        var result = Importing.AddAll(t.App, [its], ImportConnect.All);
        var network = Assert.Single(result.Networks);
        Assert.Contains($"Example {told}", result.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("so it doesn't connect by itself. Set the login in its settings first", result.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("password again", result.Text, StringComparison.Ordinal);
        Assert.False(network.Config.ConnectAtStart);
        Assert.False(result.WillConnect(ImportConnect.All));
        Assert.Null(t.Secrets.Find(Secrets.Server(network.Config.Id)));
        Assert.Equal(LoginKind.None, network.Config.Login);
    });

    [Fact]
    public void A_network_that_logs_in_here_already_goes_on_doing_so() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(new NetworkConfig { Name = "Example", Host = "irc.example.org", Port = 6697, UseTls = true, Nick = "ann", Login = LoginKind.Password, Account = "annacc", ConnectAtStart = true });
        t.Secrets.Keep(Secrets.Account(t.Network.Config.Id), "own");
        var result = Importing.AddAll(t.App, Importing.Read(Letters("L=9\nP=hunter2\nC=msg helper login ann")), ImportConnect.None);
        Assert.Same(t.Network, Assert.Single(result.Networks));
        Assert.True(t.Network.Config.ConnectAtStart);
        Assert.Equal("own", t.Secrets.Find(Secrets.Account(t.Network.Config.Id)));
        Assert.DoesNotContain("logged in", result.Text, StringComparison.Ordinal);
    });
}
