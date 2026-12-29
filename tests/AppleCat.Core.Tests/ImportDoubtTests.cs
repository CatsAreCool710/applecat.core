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

namespace AppleCat.Core.Tests;

/// <summary>Bouncers that are listed in a file as a server of the network itself, and servers that nobody can place.</summary>
public sealed class ImportDoubtTests
{
    private static NetworkConfig Libera => new() { Name = "Libera", Host = "irc.libera.chat", Nick = "me", ConnectAtStart = true, Channels = [new ChannelConfig { Name = "#cats" }] };

    private static string Server(string net, string host, string more = "", string password = "ann:pw") =>
        $$"""{ address = "{{host}}"; chatnet = "{{net}}"; port = "6697"; use_tls = "yes"; {{(password.Length > 0 ? $"password = \"{password}\"; " : "")}}autoconnect = "yes"; {{more}} }""";

    private static IReadOnlyList<ImportedNetwork> Read(params string[] servers) => Importing.Read($"servers = ( {string.Join(", ", servers)} );");

    [Theory]
    [InlineData("terrible.example", "ann:pw")]
    [InlineData("terrible.example", "ann/libera:pw")]
    [InlineData("127.0.0.1", "ann:pw")]
    [InlineData("192.168.1.5", "ann/libera:pw")]
    [InlineData("100.101.102.103", "ann:pw")]
    [InlineData("box.tail1234.ts.net", "ann:pw")]
    [InlineData("box", "ann:pw")]
    public void A_bouncer_under_the_name_of_a_network_needs_no_question(string host, string password) => OneThread.Run(async () =>
    {
        // Alone, before the network's own server, and after it.
        var own = Server("libera", "irc.libera.chat", password: "");
        foreach (var servers in new[] { new[] { Server("libera", host, password: password) }, [Server("libera", host, password: password), own], [own, Server("libera", host, password: password)] })
        {
            await using var t = new TestApp(Libera);
            var found = Read(servers);
            Assert.All(found, n => Assert.Null(Importing.Doubt(t.App, n)));
            var result = Importing.AddAll(t.App, [.. found.Where(n => n.IsOwn).Take(1)], ImportConnect.None);
            var its = Assert.Single(t.App.Networks).Config;
            Assert.Equal((BouncerKind.Znc, host, "ann", 0), (its.Bouncer, its.Host, its.BouncerUser, its.OtherServers.Count));
            Assert.Equal("pw", t.App.Secrets.Find(Secrets.Bouncer(its.Id)));
            Assert.Contains($"your bouncer at {host}", result.Text, StringComparison.Ordinal);

            // The same file again adds nothing, and asks nothing.
            Assert.All(Read(servers).Where(n => n.IsOwn).Take(1), n => Assert.NotNull(Importing.Known(t.App, n)));
        }
    });

    [Fact]
    public void Networks_that_share_a_server_which_is_not_theirs_have_a_bouncer()
    {
        // One of the names isn't known, and still it is the same place.
        var all = Read(Server("libera", "terrible.example", password: "ann-l:pw"), Server("my-own", "terrible.example", password: "ann-o:pw"));
        Assert.Equal([(BouncerKind.Znc, "ann-l"), (BouncerKind.Znc, "ann-o")], all.Select(n => (n.Config.Bouncer, n.Config.BouncerUser)));

        // Two accounts on one server, and a network's own servers, are no sign of that.
        Assert.All(Read(Server("home", "irc.example.org"), Server("work", "irc.example.org")), n => Assert.Equal(BouncerKind.None, n.Config.Bouncer));
        Assert.All(Read(Server("libera", "irc.libera.chat"), Server("libera2", "irc.libera.chat")), n => Assert.Equal(BouncerKind.None, n.Config.Bouncer));
        Assert.Equal(BouncerKind.None, Assert.Single(Read(Server("my-own", "terrible.example"))).Config.Bouncer);
    }

    [Fact]
    public void A_server_without_any_sign_is_asked_about() => OneThread.Run(async () =>
    {
        async Task<(ChatNetwork Network, int Count)> Import(TestApp t, params ImportAnswer[] answers)
        {
            var found = Read(Server("libera", "irc.libera.chat", password: ""), Server("libera", "strange.example", password: ""));
            foreach (var answer in answers)
            {
                var doubt = Importing.Doubt(t.App, Assert.Single(found))!;
                Assert.Equal(("strange.example", "The file has strange.example as a server of Libera, but the address isn't like its own. What is it?"), (doubt.Host, doubt.Question));
                Assert.Equal([ImportAnswer.Server, ImportAnswer.Without], doubt.Answers);
                doubt.Answer(answer);
            }

            Assert.Equal(answers.Length > 0, Importing.Doubt(t.App, found[0]) is null);
            Importing.AddAll(t.App, found, ImportConnect.None);
            await Task.Yield();
            return (t.App.Networks[0], t.App.Networks.Count);
        }

        await using var yes = new TestApp(Libera);
        Assert.Equal(("strange.example +6697", 1), (await Import(yes, ImportAnswer.Server) is var a ? Assert.Single(a.Network.Config.OtherServers) : "", a.Count));
        await using var no = new TestApp(Libera);
        Assert.Empty((await Import(no, ImportAnswer.Without)).Network.Config.OtherServers);
        await using var none = new TestApp(Libera);
        Assert.Empty((await Import(none)).Network.Config.OtherServers);
    });

    [Fact]
    public void The_command_asks_with_what_to_type() => OneThread.Run(async () =>
    {
        var path = Path.GetTempFileName();
        try
        {
            var plain = Server("libera", "terrible.example").Replace("use_tls = \"yes\"", "use_tls = \"no\"", StringComparison.Ordinal);
            await File.WriteAllTextAsync(path, $"servers = ( {plain}, {Server("oftc", "irc.oftc.net", password: "")} );");
            await using var t = new TestApp(Libera);
            async Task<string> Type(string options)
            {
                await Commands.TypedAsync(t.App, t.App.Networks[0].Server, $"/import -noconnect {options}{path}");
                return t.App.Networks[0].Server.Lines[^1].Text;
            }

            // The other network of the file isn't held up by it.
            var asked = await Type("");
            Assert.Equal(["irc.libera.chat", "irc.oftc.net"], t.App.Networks.Select(n => n.Config.Host));
            Assert.Contains("libera isn't imported yet. libera in the file goes through a bouncer at terrible.example, without encryption", asked, StringComparison.Ordinal);
            Assert.EndsWith("Type /import -bouncer terrible.example if it's your bouncer or -apart terrible.example to keep it apart, and the file", asked, StringComparison.Ordinal);

            await Type("-bouncer terrible.example ");
            Assert.Equal((BouncerKind.Znc, "terrible.example", false, 2), (t.Network.Config.Bouncer, t.Network.Config.Host, t.Network.Config.UseTls, t.App.Networks.Count));
            Assert.Contains("There is no server other.example", await Type("-server other.example "), StringComparison.Ordinal);
            Assert.Contains("-server needs the address", await Type("-server "), StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    });
}
