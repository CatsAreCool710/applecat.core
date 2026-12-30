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
using AppleCat.Irc.Net;

namespace AppleCat.Core.Tests;

/// <summary>Whoever reached a network through a proxy in another program never connects without one by importing it.</summary>
public sealed class ImportProxyTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "applecat-tests-" + Guid.NewGuid().ToString("N"));

    public ImportProxyTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static string Braces(string settings, string server = "") => $$"""
        servers = (
          { address = "127.0.0.1"; chatnet = "Example"; port = "1"; use_tls = "yes"; autoconnect = "yes"; {{server}} },
          { address = "127.0.0.2"; chatnet = "Example"; port = "1"; use_tls = "yes"; }
        );
        chatnets = { Example = { type = "IRC"; nick = "ann"; }; };
        settings = { core = { {{settings}} }; };
        """;

    private const string Http = """use_proxy = "yes"; proxy_address = "proxy.test"; proxy_port = "8080"; proxy_string = "CONNECT %s:%d HTTP/1.0\n\n"; proxy_password = "hunter2";""";

    private static string Dotted(string proxy, string type = "socks5") => $$"""
        [proxy]
        tor.address = "127.0.0.1"
        tor.password = "hunter2"
        tor.port = 9050
        tor.type = {{type}}
        tor.username = "ann"
        [server_default]
        autoconnect = on
        [server]
        example.addresses = "127.0.0.1/1"
        {{proxy}}
        """;

    /// <param name="flags">8 connects at the start, 4 encrypts, and 16 goes through the proxy of the program.</param>
    private static string Letters(int flags = 28) => $"v=2.0\n\nN=Example\nI=ann\nF={flags}\nD=0\nS=127.0.0.1/1\n\n";

    private static string Program(int type) => $"net_proxy_auth = 1\nnet_proxy_host = proxy.test\nnet_proxy_pass = hunter2\nnet_proxy_port = 1081\nnet_proxy_type = {type}\nnet_proxy_use = 0\nnet_proxy_user = ann\n";

    private static TestApp App(params NetworkConfig[] networks) => new(settings: new Settings { Networks = [.. networks] });

    private static async Task<(ChatNetwork Network, string Text)> Import(TestApp t, IReadOnlyList<ImportedNetwork> read, ImportConnect connects = ImportConnect.Starting)
    {
        // Whatever would go out goes to a port of this computer where nobody is.
        var result = Importing.AddAll(t.App, read, connects);
        var network = Assert.Single(result.Networks);
        if (network.Config.ProxyUse != ProxyUse.On)
        {
            await result.ConnectAsync(connects);
            Assert.Equal(ConnectionState.Disconnected, network.State);
        }

        return (network, result.Text);
    }

    private static (ProxyKind?, string?, int?, string?, string?, bool) Proxy(TestApp t, ChatNetwork network)
    {
        var its = network.BuildSettings(null).Proxy;
        return (its?.Kind, its?.Host, its?.Port, its?.UserName, t.Secrets.Find(Secrets.Proxy(network.Config.Id)), network.Config.ConnectAtStart);
    }

    [Fact]
    public void The_proxy_of_the_file_comes_along() => OneThread.Run(async () =>
    {
        await using (var t = App())
        {
            var (network, text) = await Import(t, Importing.Read(Braces(Http)));
            Assert.Equal((ProxyKind.Http, "proxy.test", 8080, null, "hunter2", true), Proxy(t, network));
            Assert.DoesNotContain("proxy", text, StringComparison.Ordinal);
        }

        await using (var t = App())
        {
            var (network, _) = await Import(t, Importing.Read(Dotted("example.proxy = \"tor\"")));
            Assert.Equal((ProxyKind.Socks5, "127.0.0.1", 9050, "ann", "hunter2", true), Proxy(t, network));
        }

        // As the usual one of all its networks.
        await using (var t = App())
        {
            var (network, _) = await Import(t, Importing.Read(Dotted("example.proxy = null").Replace("autoconnect = on", "autoconnect = on\nproxy = \"tor\"", StringComparison.Ordinal)));
            Assert.Equal((ProxyKind.Socks5, "127.0.0.1", 9050, "ann", "hunter2", true), Proxy(t, network));
        }
    });

    [Fact]
    public void The_proxy_is_found_in_the_file_beside_it() => OneThread.Run(async () =>
    {
        var file = Path.Combine(_folder, "networks.conf");
        await File.WriteAllTextAsync(file, Letters());
        await using (var t = App())
        {
            await File.WriteAllTextAsync(Path.Combine(_folder, "program.conf"), Program(3));
            var (network, _) = await Import(t, await Importing.ReadAsync([file]));
            Assert.Equal((ProxyKind.Socks5, "proxy.test", 1081, "ann", "hunter2", true), Proxy(t, network));
        }

        // It says that there is none, so the network connects as it did.
        await using (var t = App())
        {
            await File.WriteAllTextAsync(Path.Combine(_folder, "program.conf"), Program(0));
            var result = Importing.AddAll(t.App, await Importing.ReadAsync([file]), ImportConnect.None);
            Assert.Equal((null, null, null, null, null, true), Proxy(t, result.Networks[0]));
        }

        // A network that went around it goes on doing so.
        await using (var t = App())
        {
            await File.WriteAllTextAsync(Path.Combine(_folder, "program.conf"), Program(3));
            await File.WriteAllTextAsync(file, Letters(12));
            var result = Importing.AddAll(t.App, await Importing.ReadAsync([file]), ImportConnect.None);
            Assert.Equal((null, null, null, null, null, true), Proxy(t, result.Networks[0]));
        }

        await using (var t = App())
        {
            await File.WriteAllTextAsync(Path.Combine(_folder, "program.conf"), Dotted("").Split("[server_default]")[0]);
            await File.WriteAllTextAsync(file, "[server_default]\n" + Dotted("example.proxy = \"tor\"").Split("[server_default]")[1]);
            var (network, _) = await Import(t, await Importing.ReadAsync([file]));
            Assert.Equal((ProxyKind.Socks5, "127.0.0.1", 9050, "ann", "hunter2", true), Proxy(t, network));
        }
    });

    public static TheoryData<string> Lacking => new(
        Braces("""use_proxy = "yes"; proxy_address = "proxy.test"; proxy_port = "8080"; proxy_string = "conn %s %d";"""),
        Braces("""use_proxy = "yes"; proxy_string = "CONNECT %s:%d HTTP/1.0";"""),
        Braces("""use_proxy = "yes"; proxy_address = "proxy.test"; proxy_port = "no"; proxy_string = "CONNECT %s:%d HTTP/1.0";"""),
        Dotted("example.proxy = \"tor\"", "socks4"),
        Dotted("example.proxy = \"other\""),
        Dotted("example.proxy = \"${env:PROXY}\""),
        Letters() + Program(2),
        """{"networks":[{"name":"Example","host":"127.0.0.1","port":1,"nick":"ann","autoConnect":true,"useProxy":true}]}""");

    [Theory]
    [MemberData(nameof(Lacking))]
    public void Without_its_proxy_a_network_does_not_connect_by_itself(string file) => OneThread.Run(async () =>
    {
        foreach (var connects in Enum.GetValues<ImportConnect>())
        {
            await using var t = App();
            var (network, text) = await Import(t, Importing.Read(file), connects);
            Assert.False(network.Config.ConnectAtStart);
            Assert.Contains("Example went through a proxy that isn't set here, so it doesn't connect by itself", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Connecting now", text, StringComparison.Ordinal);
        }
    });

    [Fact]
    public void When_nobody_knows_about_a_proxy_that_is_said() => OneThread.Run(async () =>
    {
        await using (var t = App())
        {
            var (network, text) = await Import(t, Importing.Read(Letters()));
            Assert.False(network.Config.ConnectAtStart);
            Assert.Contains("The file doesn't say whether Example went through a proxy, so it doesn't connect by itself", text, StringComparison.Ordinal);
        }

        // With a proxy for everything here, it goes through that one.
        await using (var t = App())
        {
            t.App.Preferences.UsesProxy = true;
            t.App.Preferences.ProxyHost = "127.0.0.1";
            var result = Importing.AddAll(t.App, Importing.Read(Letters()), ImportConnect.None);
            Assert.True(result.Networks[0].Config.ConnectAtStart);
            Assert.DoesNotContain("proxy", result.Text, StringComparison.Ordinal);
        }
    });

    [Fact]
    public void A_proxy_that_is_set_here_stays() => OneThread.Run(async () =>
    {
        foreach (var file in new[] { Braces(Http), Dotted("example.proxy = \"tor\"", "socks4"), Letters(), Letters(12) })
        {
            // Set up and never connected.
            await using var t = App(new NetworkConfig { Name = "Example", Host = "127.0.0.1", Port = 1, Nick = "me", ConnectAtStart = false, ProxyUse = ProxyUse.On, ProxyKind = ProxyKind.Socks5, ProxyHost = "own.test", ProxyPort = 1 });
            t.Secrets.Keep(Secrets.Proxy(t.Network.Config.Id), "own");
            var result = Importing.AddAll(t.App, Importing.Read(file), ImportConnect.None);
            Assert.Same(t.Network, Assert.Single(result.Networks));
            var its = t.Network.BuildSettings(null).Proxy;
            Assert.Equal((ProxyKind.Socks5, "own.test", 1, "own"), (its!.Kind, its.Host, its.Port, its.Password));
            Assert.DoesNotContain("proxy", result.Text, StringComparison.Ordinal);
        }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_network_here_that_never_connected_waits_for_its_proxy_too(bool wasUsed) => OneThread.Run(async () =>
    {
        foreach (var file in new[] { Braces(Http), Dotted("example.proxy = \"tor\"", "socks4"), Letters() })
        {
            await using var t = App(new NetworkConfig
            {
                Name = "Example",
                Host = "127.0.0.1",
                Port = 1,
                Nick = "me",
                Channels = [new ChannelConfig { Name = "#a" }],
                SeenUpTo = wasUsed ? DateTimeOffset.UnixEpoch : null,
            });
            var result = Importing.AddAll(t.App, Importing.Read(file));
            Assert.Null(t.Network.BuildSettings(null).Proxy);
            Assert.Equal(wasUsed, t.Network.Config.ConnectAtStart);
            if (!wasUsed)
            {
                await result.ConnectAsync(ImportConnect.All);
                Assert.Equal(ConnectionState.Disconnected, t.Network.State);
                Assert.Contains("proxy", result.Text, StringComparison.Ordinal);
            }
        }
    });

    [Fact]
    public void Only_a_network_that_never_took_the_proxy_goes_around_it()
    {
        Assert.Equal(ProxyUse.On, Assert.Single(Importing.Read(Braces(Http, """no_proxy = "yes";"""))).Config.ProxyUse);
        Assert.Equal(ProxyUse.Off, Assert.Single(Importing.Read(Braces(Http).Replace("use_tls = \"yes\";", "use_tls = \"yes\"; no_proxy = \"yes\";", StringComparison.Ordinal))).Config.ProxyUse);
        Assert.Equal(ProxyUse.Default, Assert.Single(Importing.Read(Braces(Http.Replace("use_proxy = \"yes\"", "use_proxy = \"no\"", StringComparison.Ordinal)))).Config.ProxyUse);
    }
}
