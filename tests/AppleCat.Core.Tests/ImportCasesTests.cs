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

using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using AppleCat.Core;
using AppleCat.Irc.Net;
using AppleCat.Irc.Session;

namespace AppleCat.Core.Tests;

/// <summary>Settings files as people have them, taken over into networks that connect as they did there.</summary>
public sealed class ImportCasesTests
{
    private const string Znc = """
        servers = (
          { address = "znc.example.org"; chatnet = "libera-znc"; port = "6697"; password = "ann/libera:pw"; use_tls = "yes"; tls_verify = "no"; autoconnect = "yes"; },
          { address = "znc.example.org"; chatnet = "oftc-znc"; port = "6697"; password = "ann/oftc:pw"; use_tls = "yes"; tls_verify = "no"; autoconnect = "yes"; },
          { address = "znc.example.org"; chatnet = "tilde-znc"; port = "6697"; password = "ann@laptop/tilde:p:w/x@y"; use_tls = "yes"; tls_verify = "no"; }
        );
        chatnets = { libera-znc = { type = "IRC"; }; oftc-znc = { type = "IRC"; }; tilde-znc = { type = "IRC"; }; };
        channels = ( { name = "#cats"; chatnet = "libera-znc"; autojoin = "Yes"; } );
        settings = { core = { nick = "ann"; real_name = "Ann"; user_name = "ann"; }; };
        """;

    private static NetworkConfig Mine => new() { Name = "Mine", Host = "irc.mine.example", Nick = "me", ConnectAtStart = false };

    private static string Password(ImportedNetwork of) => of.Secrets.GetValueOrDefault(Secrets.Bouncer(of.Config.Id)) ?? "";

    private static (BouncerKind Kind, string User, string Device, string Network) Login(NetworkConfig config) => (config.Bouncer, config.BouncerUser, config.Device, config.BouncerNetwork);

    /// <summary>A file with one server entry and what else goes in.</summary>
    private static ImportedNetwork One(string server, string more = "") => Assert.Single(Importing.Read($"servers = ( {{ {server} }} );\n{more}"));

    private const string ServerList = """
        [servers]
        n0=AlphaSERVER:alpha.example
        n1=BetaSERVER:[2001:db8::1]:+7000
        n2=GammaSERVER:[2001:db8::2]
        n3=DeltaSERVER:delta.example:+
        n4=BadSERVER:bad.example:6667x
        n5=Also badSERVER:other.example:unknown
        n6=Too highSERVER:last.example:90000
        """;

    [Fact]
    public void A_list_takes_servers_without_a_port_and_with_brackets()
    {
        var all = Importing.Read(ServerList);
        Assert.Equal([("alpha.example", 6667, false), ("2001:db8::1", 7000, true), ("2001:db8::2", 6667, false), ("delta.example", 6697, true)],
            all.Select(n => (n.Config.Host, n.Config.Port, n.Config.UseTls)));
    }

    [Theory]
    [InlineData("servers.ini", "3 servers couldn't be read")]
    [InlineData("settings.ini", "servers.ini")]
    public void Import_names_the_file_with_the_servers_or_counts_what_it_could_not_read(string chosen, string answer) => OneThread.Run(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("applecat-import-");
        try
        {
            await using var t = new TestApp(Mine, folder: folder.FullName);
            string Here(string file) => Path.Combine(folder.FullName, file);
            File.WriteAllText(Here("settings.ini"), "[settings]\nnick=ann");
            File.WriteAllText(Here("servers.ini"), ServerList);
            await Commands.TypedAsync(t.App, t.Network.Server, $"/import -list {Here(chosen)}");
            Assert.Contains(answer, t.Listener.Said[^1], StringComparison.Ordinal);
            Assert.Contains(answer, t.Network.Server.Lines[^1].Text, StringComparison.Ordinal);
            Assert.Single(t.App.Networks);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    });

    [Fact]
    public void An_existing_bouncer_settles_ambiguous_names_on_each_import() => OneThread.Run(async () =>
    {
        var first = Importing.Read(Znc)[0].Config;
        var entry = new NetworkConfig
        {
            Name = "Mine",
            Host = first.Host,
            Port = first.Port,
            Bouncer = BouncerKind.Soju,
            BouncerUser = first.BouncerUser,
            Nick = "me",
            ConnectAtStart = false,
        };
        await using var t = new TestApp(entry);
        for (var count = 0; count < 2; count++)
        {
            Importing.AddAll(t.App, Importing.Read(Znc), ImportConnect.None);
            Assert.Equal(4, t.App.Networks.Count);
            Assert.All(t.App.Networks, n => Assert.Equal(BouncerKind.Soju, n.Config.Bouncer));
            Assert.Equal(["libera", "oftc", "tilde"], t.App.Networks.Skip(1).Select(n => n.Config.BouncerNetwork));
            Assert.Equal("laptop", t.App.Networks[^1].Config.Device);
        }
    });

    [Theory]
    [InlineData("elsewhere.example", 0, "")]
    [InlineData("", 1111, "")]
    [InlineData("", 0, "notAnn")]
    public void Bouncer_names_do_not_follow_another_host_port_or_user(string host, int port, string user) => OneThread.Run(async () =>
    {
        var first = Importing.Read(Znc)[0].Config;
        await using var t = new TestApp(new NetworkConfig
        {
            Name = "Mine",
            Host = host.Length == 0 ? first.Host : host,
            Port = port == 0 ? first.Port : port,
            Bouncer = BouncerKind.Soju,
            BouncerUser = user.Length == 0 ? first.BouncerUser : user,
            Nick = "me",
            ConnectAtStart = false,
        });
        Assert.Equal(BouncerKind.Znc, Importing.Add(t.App, Importing.Read(Znc)[0]).Config.Bouncer);
    });

    [Fact]
    public void Each_network_of_a_bouncer_stays_one() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(Mine);
        var found = Importing.Read(Znc);
        var result = Importing.AddAll(t.App, found);

        Assert.Equal(["Mine", "libera-znc", "oftc-znc", "tilde-znc"], t.App.Networks.Select(n => n.Title));
        Assert.Equal([(BouncerKind.Znc, "ann", "", "libera"), (BouncerKind.Znc, "ann", "", "oftc"), (BouncerKind.Znc, "ann", "laptop", "tilde")], t.App.Networks.Skip(1).Select(n => Login(n.Config)));
        Assert.Equal(["pw", "pw", "p:w/x@y"], t.App.Networks.Skip(1).Select(n => t.App.Secrets.Find(Secrets.Bouncer(n.Config.Id))));
        Assert.All(t.App.Networks.Skip(1), n => Assert.Null(t.App.Secrets.Find(Secrets.Server(n.Config.Id))));
        Assert.Equal([1, 0, 0], t.App.Networks.Skip(1).Select(n => n.Config.Channels.Count));
        Assert.Equal("3 networks imported. These connect now and when AppleCat starts: libera-znc, oftc-znc", result.Text);

        // Again, nothing changes and nothing is there twice.
        Assert.All(Importing.Read(Znc), n => Assert.NotNull(Importing.Known(t.App, n)));
        Importing.AddAll(t.App, Importing.Read(Znc));
        Assert.Equal(4, t.App.Networks.Count);
    });

    [Fact]
    public void One_added_at_a_time_stays_apart_too() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(Mine);
        foreach (var network in Importing.Read(Znc))
        {
            Importing.Add(t.App, network);
        }

        Assert.Equal(["Mine", "libera-znc", "oftc-znc", "tilde-znc"], t.App.Networks.Select(n => n.Title));
    });

    [Theory]

    // On this computer, at home, through a tunnel, and somewhere else.
    [InlineData("address = \"localhost\"; port = \"6667\"; password = \"ann/libera:pw\"", "localhost", 6667, false)]
    [InlineData("address = \"127.0.0.1\"; port = \"6697\"; password = \"ann/libera:pw\"", "127.0.0.1", 6697, false)]
    [InlineData("address = \"::1\"; port = \"1025\"; password = \"ann/libera:pw\"; use_ssl = \"yes\"", "::1", 1025, true)]
    [InlineData("address = \"raspberrypi\"; port = \"6697\"; password = \"ann/libera:pw\"", "raspberrypi", 6697, false)]
    [InlineData("address = \"192.168.1.5\"; port = \"1025\"; password = \"ann/libera:pw\"; use_tls = \"yes\"", "192.168.1.5", 1025, true)]
    [InlineData("address = \"znc.example.org\"; port = \"6697\"; password = \"ann/libera:pw\"", "znc.example.org", 6697, true)]
    [InlineData("address = \"shell.example.org\"; port = \"31337\"; password = \"ann/libera:pw\"; use_ssl = \"True\"", "shell.example.org", 31337, true)]
    public void A_bouncer_can_be_anywhere(string server, string host, int port, bool usesTls)
    {
        var its = One(server);

        Assert.Equal((host, port, usesTls), (its.Config.Host, its.Config.Port, its.Config.UseTls));
        Assert.Equal((BouncerKind.Znc, "ann", "", "libera"), Login(its.Config));
        Assert.Equal("pw", Password(its));

        // Without a name of its own, it is called after its network and not after the bouncer, as that has more of them.
        Assert.Equal("libera", its.Config.ToString());
    }

    [Theory]
    [InlineData("ann/libera:pw", "ann", "", "libera", "pw")]
    [InlineData("ann@home/libera:pw", "ann", "home", "libera", "pw")]
    [InlineData("ann@mail.example/libera:pw", "ann@mail.example", "", "libera", "pw")]
    [InlineData("ann@mail.example@home/libera:pw", "ann@mail.example", "home", "libera", "pw")]
    [InlineData("ann/my-net_2:p w", "ann", "", "my-net_2", "p w")]
    [InlineData("ann:pw", "ann", "", "", "pw")]
    [InlineData("ann@home:pw", "ann", "home", "", "pw")]
    [InlineData("ann:a/b:c", "ann", "", "", "a/b:c")]
    public void The_login_is_read_from_the_password(string password, string user, string device, string network, string secret)
    {
        var its = One($"address = \"znc.example.org\"; chatnet = \"Net\"; password = \"{password}\"");

        Assert.Equal((BouncerKind.Znc, user, device, network), Login(its.Config));
        Assert.Equal(secret, Password(its));
    }

    [Theory]

    // An account on the network, a plain password, and a gateway to other chats on this computer.
    [InlineData("address = \"irc.libera.chat\"; chatnet = \"libera\"; password = \"annacc:pw\"")]
    [InlineData("address = \"irc.example.org\"; password = \"just a password\"")]
    [InlineData("address = \"localhost\"; chatnet = \"bitlbee\"; port = \"6667\"; password = \"ann:pw\"")]
    [InlineData("address = \"irc.example.org\"; password = \"http://example.org\"")]
    public void What_may_not_be_a_bouncer_stays_as_it_was(string server)
    {
        var its = One(server);

        Assert.Equal(BouncerKind.None, its.Config.Bouncer);
        Assert.Contains($"\"{its.Secrets[Secrets.Server(its.Config.Id)]}\"", server, StringComparison.Ordinal);
    }

    [Fact]
    public void A_bouncer_that_logs_in_with_an_account_is_known_too()
    {
        var its = One("address = \"bnc.example.org\"; chatnet = \"libera\"; use_tls = \"yes\"; port = \"6697\"",
            "chatnets = { libera = { type = \"IRC\"; sasl_mechanism = \"PLAIN\"; sasl_username = \"ann/libera@laptop\"; sasl_password = \"pw\"; }; };");
        Assert.Equal((BouncerKind.Soju, "ann", "laptop", "libera"), Login(its.Config));
        Assert.Equal((LoginKind.None, "pw"), (its.Config.Login, Password(its)));

        // The other order is only sent as it was, because which of the two it is doesn't show.
        its = One("address = \"bnc.example.org\"; chatnet = \"libera\"", "chatnets = { libera = { sasl_username = \"ann@laptop/libera\"; sasl_password = \"pw\"; }; };");
        Assert.Equal((BouncerKind.None, LoginKind.Password, "ann@laptop/libera"), (its.Config.Bouncer, its.Config.Login, its.Config.Account));

        // So is a user name with the password by itself.
        its = One("address = \"bnc.example.org\"; password = \"pw\"", "settings = { core = { user_name = \"ann/libera\"; }; };");
        Assert.Equal((BouncerKind.None, "ann/libera", "pw"), (its.Config.Bouncer, its.Config.UserName, its.Secrets[Secrets.Server(its.Config.Id)]));
    }

    [Theory]

    // The network itself is written before the bouncer, or after it.
    [InlineData(true, "znc.example.org")]
    [InlineData(false, "znc.example.org")]
    [InlineData(true, "localhost")]
    [InlineData(false, "localhost")]
    public void Nothing_goes_around_the_bouncer(bool isFirst, string host)
    {
        const string Itself = "{ address = \"irc.libera.chat\"; chatnet = \"liberachat\"; port = \"6697\"; use_tls = \"yes\"; }";
        var bouncer = $"{{ address = \"{host}\"; chatnet = \"LiberaChat\"; port = \"6697\"; use_tls = \"yes\"; password = \"ann/libera:pw\"; }}";
        var all = Importing.Read($"servers = ( {(isFirst ? Itself + ", " + bouncer : bouncer + ", " + Itself)} ); channels = ( {{ name = \"#cats\"; chatnet = \"liberachat\"; autojoin = \"yes\"; }} );");

        Assert.Equal(2, all.Count);
        Assert.Equal((BouncerKind.Znc, host), (all[0].Config.Bouncer, all[0].Config.Host));
        Assert.Empty(all[0].Config.OtherServers);
        Assert.True(all[0].IsOwn);
        Assert.Equal("liberachat", all[0].Config.ToString(), ignoreCase: true);

        // The other one isn't taken by itself, and never connects by itself.
        Assert.Equal((false, "irc.libera.chat", false), (all[1].IsOwn, all[1].Config.ToString(), all[1].Config.ConnectAtStart));
    }

    [Fact]
    public void Only_the_first_of_a_network_starts_as_it_did_there()
    {
        var all = Importing.Read("""
            servers = (
              { address = "znc.example.org"; chatnet = "znc"; password = "ann/libera:pw"; autoconnect = "yes"; },
              { address = "znc.example.org"; chatnet = "znc"; password = "ann/oftc:pw"; autoconnect = "yes"; },
              { address = "backup.example.org"; chatnet = "znc"; password = "ann/libera:pw"; }
            );
            """);

        Assert.Equal(["znc", "oftc"], all.Select(n => n.Config.ToString()));
        Assert.Equal([true, false], all.Select(n => n.Config.ConnectAtStart));
        Assert.Equal(["backup.example.org 6667 -notls"], all[0].Config.OtherServers);
        Assert.Equal([Secrets.Bouncer(all[0].Config.Id)], all[0].Secrets.Keys);
    }

    // ---- Old files, and those changed by hand.

    [Fact]
    public void The_oldest_files_are_read()
    {
        var all = Importing.Read("""
            # Made long ago.
            servers = (
              { address = "irc.example.org"; ircnet = Example; port = 6667; autoconnect = Yes; }
              { address = irc2.example.org; ircnet = EXAMPLE; port = 6668; password = hunter2; },
              { address = "silc.example.org"; ircnet = SILC; port = 706; },
              { address = "irc.lone.example"; }
            );
            ircnets = {
              Example = { max_kicks = 4; nick = ann; realname = 'Ann "the cat"'; autosendcmd = "/msg nickserv identify pw"; };
              SILC = { type = "SILC"; };
            };
            channels = ( { name = "#cats"; ircnet = example; autojoin = Yes; password = meow; } );
            settings = { "irc/core" = { default_nick = "old"; user_name = "ann"; }; "fe-common/irc" = { usermode = "+i"; }; };
            """);

        Assert.Equal(["Example", "irc.lone.example"], all.Select(n => n.Config.ToString()));
        var config = all[0].Config;
        Assert.Equal(("irc.example.org", 6667, false, "ann", "Ann \"the cat\"", "ann", "+i", true), (config.Host, config.Port, config.UseTls, config.Nick, config.RealName, config.UserName, config.UserModes, config.ConnectAtStart));
        Assert.Equal(["irc2.example.org 6668 -notls"], config.OtherServers);
        Assert.Equal(["/msg nickserv identify pw"], config.CommandsOnConnect);
        Assert.Equal("meow", all[0].Secrets[Secrets.ChannelKey(config.Id, "#cats")]);
        Assert.Equal(("old", 6667), (all[1].Config.Nick, all[1].Config.Port));
    }

    [Theory]
    [InlineData("#a,#b,#c k1,k2", "#a k1|#b k2|#c")]
    [InlineData("#a,#b,#c", "#a|#b|#c")]
    [InlineData("#a k1", "#a k1")]
    [InlineData("#a,meow", "#a meow")]
    [InlineData("#a,#meow", "#a #meow")]
    [InlineData("#a", "#a")]
    public void Lists_of_channels_in_one_line_are_read(string line, string expected)
    {
        var its = Assert.Single(Importing.Read($"N=Example\nI=ann\nF=12\nS=irc.example.org/6697\nJ={line}\n"));
        Assert.Equal(expected.Split('|'), its.Config.Channels.Select(c => $"{c.Name} {its.Secrets.GetValueOrDefault(Secrets.ChannelKey(its.Config.Id, c.Name))}".TrimEnd()));
    }

    [Theory]
    [InlineData("", "2 channels, password not included")]
    [InlineData(" meow", "2 channels, 1 channel key, password not included")]
    public void The_key_of_a_channel_is_not_the_password(string key, string says)
    {
        var its = Assert.Single(Importing.Read($"[server]\nexample.addresses = \"irc.example.org/6697\"\nexample.password = \"${{sec.data.example}}\"\nexample.autojoin = \"#cats,#dogs{key}\"\n"));
        Assert.Contains(says, its.ToString(), StringComparison.Ordinal);
        Assert.Contains("The password isn't in the file for example. It goes into the network's settings, under Login", Importing.Told([its]), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("servers = ( { address = \"irc.example.org\"; chatnet = \"Net\" port = \"6667\" } )")]
    [InlineData("servers = ( { address \"irc.example.org\"; chatnet = \"Net\"; port = \"6667\"; }, );")]
    [InlineData("servers = ( { address = \"irc.example.org\"; chatnet = \"Net\"; port = \"6667\"; ")]
    [InlineData("servers = ( { address = \"irc.example.org\"; chatnet = \"Net\"; port = \"6667\"; ); settings = { }; };")]
    [InlineData("/* mine\nservers = ( */ servers = ( { address = 'irc.example.org'; chatnet = 'Net'; /* no; */ port = 6667; } ); # end")]
    [InlineData("aliases = { x = \"/say }\"; y; = ; }; \"servers\" = ( { \"address\" = \"irc.example.org\"; Chatnet = \"Net\"; port = \"6667\"; } );")]
    [InlineData("servers = ( { address = \"\\151rc.example.org\"; chatnet = \"N\\145t\"; port = \"6667\"; } );")]
    [InlineData("servers = ( ); chatnets = { }; servers = ( { address = \"irc.example.org\"; chatnet = \"Net\"; port = \"6667\"; } );")]
    public void Files_changed_by_hand_are_read(string text)
    {
        var config = Assert.Single(Importing.Read(text)).Config;

        Assert.Equal(("Net", "irc.example.org", 6667), (config.Name, config.Host, config.Port));
    }

    [Fact]
    public async Task Files_from_before_UTF8_keep_their_letters()
    {
        var path = Path.Combine(Path.GetTempPath(), $"applecat-import-{Guid.NewGuid():N}");
        try
        {
            const string Text = "servers = ( { address = \"znc.example.org\"; password = \"ann/libera:schön\"; } ); settings = { core = { real_name = \"Åsa\"; }; };";
            foreach (var encoding in new[] { Encoding.Latin1, new UTF8Encoding(false), Encoding.UTF8 })
            {
                await File.WriteAllTextAsync(path, Text, encoding, TestContext.Current.CancellationToken);
                var its = Assert.Single(await Importing.ReadAsync([path], TestContext.Current.CancellationToken));
                Assert.Equal(("schön", "Åsa"), (Password(its), its.Config.RealName));
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    // ---- Networks that are there already.

    [Fact]
    public void One_that_is_there_gets_only_what_it_lacks() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(new NetworkConfig
        {
            Name = "My Libera",
            Host = "irc.libera.chat",
            Nick = "me",
            ConnectAtStart = true,
            Channels = [new ChannelConfig { Name = "#Cats" }],
        });
        var id = t.Network.Config.Id;
        const string File = """
            servers = ( { address = "irc.eu.libera.chat"; chatnet = "libera"; port = "6697"; use_tls = "yes"; autoconnect = "yes"; }, { address = "plain.libera.chat"; chatnet = "libera"; port = "6667"; } );
            chatnets = { libera = { nick = "ann"; sasl_username = "annacc"; sasl_password = "hunter2"; }; };
            channels = ( { name = "#cats"; chatnet = "libera"; password = "meow"; autojoin = "yes"; }, { name = "#dogs"; chatnet = "libera"; autojoin = "yes"; }, { name = "#later"; chatnet = "libera"; } );
            """;
        Assert.Equal("adds 1 server, your account, the key of #Cats and 2 channels to My Libera", Importing.Fate(t.App, Importing.Read(File)[0]));
        Assert.Null(Importing.Known(t.App, Importing.Read(File)[0]));
        var result = Importing.AddAll(t.App, Importing.Read(File), ImportConnect.None);

        var config = Assert.Single(t.App.Networks).Config;
        Assert.Equal((id, "My Libera", "irc.libera.chat", "me", "annacc", LoginKind.Password), (config.Id, config.Name, config.Host, config.Nick, config.Account, config.Login));

        // The one without encryption stays away from a network that has it.
        Assert.Equal(["irc.eu.libera.chat +6697"], config.OtherServers);
        Assert.Equal(["#Cats", "#dogs", "#later"], config.Channels.Select(c => c.Name));
        Assert.Equal([true, true, false], config.Channels.Select(c => NetworkEdits.JoinsOnConnect(config, c.Name)));
        Assert.Equal(("meow", "hunter2"), (t.App.Secrets.Find(Secrets.ChannelKey(id, "#Cats")), t.App.Secrets.Find(Secrets.Account(id))));
        Assert.Equal("My Libera was there already and got 1 server, your account, the key of #Cats and 2 channels", result.Text);
        Assert.Equal("in your networks already", Importing.Fate(t.App, Importing.Read(File)[0]));
        Assert.Equal("My Libera has everything already. Connecting now", Importing.AddAll(t.App, Importing.Read(File)).Text);
    });

    [Fact]
    public void One_that_does_not_connect_by_itself_is_not_told_to() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(new NetworkConfig { Name = "Libera.Chat", Host = "znc.example.org", Nick = "me", ConnectAtStart = true, Bouncer = BouncerKind.Znc, BouncerUser = "ann", BouncerNetwork = "libera" });
        var result = Importing.AddAll(t.App, Importing.Read("servers = ( { address = \"irc.libera.chat\"; chatnet = \"libera\"; port = \"6697\"; use_tls = \"yes\"; autoconnect = \"yes\"; } );"));
        Assert.False(t.App.Networks[1].Config.ConnectAtStart);
        Assert.Contains("doesn't connect by itself", result.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Connecting", result.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("connects when", result.Text, StringComparison.Ordinal);
    });

    [Fact]
    public void A_server_of_somewhere_else_is_not_added_to_a_network() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(new NetworkConfig { Name = "Libera", Host = "irc.libera.chat", Nick = "me", Account = "me", Login = LoginKind.Password, Channels = [new ChannelConfig { Name = "#cats" }] });
        t.App.Secrets.Keep(Secrets.Account(t.Network.Config.Id), "mine");
        const string File = """
            servers = ( { address = "irc.eu.libera.chat"; chatnet = "libera"; port = "6697"; use_tls = "yes"; }, { address = "irc.evil.example"; chatnet = "libera"; port = "6697"; use_tls = "yes"; } );
            """;
        var result = Importing.AddAll(t.App, Importing.Read(File), ImportConnect.None);
        Assert.Equal(["irc.eu.libera.chat +6697"], t.App.Networks[0].Config.OtherServers);
        Assert.Contains("irc.evil.example wasn't added to Libera", result.Text, StringComparison.Ordinal);

        // With only that one, it is a network by itself, whatever it is called.
        Importing.AddAll(t.App, Importing.Read("servers = ( { address = \"irc.evil.example\"; chatnet = \"libera\"; port = \"6697\"; use_tls = \"yes\"; } );"), ImportConnect.None);
        Assert.Equal(["irc.libera.chat", "irc.evil.example"], t.App.Networks.Select(n => n.Config.Host));
        Assert.Single(t.App.Networks[0].Config.OtherServers);
    });

    [Fact]
    public void A_bouncer_without_encryption_takes_no_encrypted_network_over() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(new NetworkConfig { Name = "Libera", Host = "irc.libera.chat", Nick = "me", ConnectAtStart = true, Channels = [new ChannelConfig { Name = "#cats" }] });
        string File(string host) => $$"""servers = ( { address = "{{host}}"; chatnet = "libera"; port = "6667"; password = "ann/libera:pw"; autoconnect = "yes"; } );""";
        var result = Importing.AddAll(t.App, Importing.Read(File("znc.example.org")), ImportConnect.None);
        Assert.Equal(["irc.libera.chat", "znc.example.org"], t.App.Networks.Select(n => n.Config.Host));
        Assert.Equal([true, false], t.App.Networks.Select(n => n.Config.ConnectAtStart));
        Assert.Contains("without encryption", result.Text, StringComparison.Ordinal);

        // At home nothing goes over the internet.
        await using var home = new TestApp(new NetworkConfig { Name = "Libera", Host = "irc.libera.chat", Nick = "me", ConnectAtStart = true, Channels = [new ChannelConfig { Name = "#cats" }] });
        Importing.AddAll(home.App, Importing.Read(File("127.0.0.1")), ImportConnect.None);
        Assert.Equal(("127.0.0.1", BouncerKind.Znc), (Assert.Single(home.App.Networks).Config.Host, home.Network.Config.Bouncer));
    });

    [Fact]
    public void Encryption_comes_along_with_passwords_or_neither_does() => OneThread.Run(async () =>
    {
        const string File = """
            servers = ( { address = "irc.example.org"; chatnet = "Net"; port = "6697"; use_tls = "yes"; } );
            chatnets = { Net = { sasl_username = "ann"; sasl_password = "hunter2"; autosendcmd = "/msg bot pw"; }; };
            """;
        await using var t = new TestApp(new NetworkConfig { Name = "Net", Host = "irc.example.org", Port = 6667, UseTls = false, Nick = "me" });
        Importing.AddAll(t.App, Importing.Read(File), ImportConnect.None);
        Assert.Equal((true, 6697), (t.Network.Config.UseTls, t.Network.Config.Port));
        Assert.Equal("hunter2", t.App.Secrets.Find(Secrets.Account(t.Network.Config.Id)));

        await using var other = new TestApp(new NetworkConfig { Name = "Net", Host = "irc2.example.org", Port = 6667, UseTls = false, Nick = "me", OtherServers = ["irc.example.org 6667"] });
        var result = Importing.AddAll(other.App, Importing.Read(File), ImportConnect.None);
        Assert.False(other.Network.Config.UseTls);
        Assert.Null(other.App.Secrets.Find(Secrets.Account(other.Network.Config.Id)));
        Assert.Empty(other.Network.Config.CommandsOnConnect);
        Assert.Contains("Passwords and commands weren't added to Net", result.Text, StringComparison.Ordinal);
    });

    [Fact]
    public void A_certificate_on_another_computer_is_not_asked_for() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(Mine);
        var found = Importing.Read("""servers = ( { address = "irc.example.org"; chatnet = "Net"; use_tls = "yes"; tls_cert = "\\\\evil.example\\share\\a.pem"; } );""");
        Importing.AddAll(t.App, found, ImportConnect.None);
        Assert.True(found[0].LacksCertificate);
        Assert.Equal("", t.App.Networks[1].Config.CertificateFile);
    });

    [Fact]
    public void What_was_imported_wrongly_before_is_put_right() => OneThread.Run(async () =>
    {
        // As it was taken over once: the bouncer's login as a password, and the network itself as another server.
        var before = new NetworkConfig { Name = "libera", Host = "znc.example.org", Nick = "ann", ConnectAtStart = true, OtherServers = ["irc.libera.chat +6697"], AcceptedCertificates = [new string('A', 64)] };
        await using var t = new TestApp(before);
        t.App.Secrets.Keep(Secrets.Server(before.Id), "ann/libera:old");
        var result = Importing.AddAll(t.App, Importing.Read(Znc), ImportConnect.None);

        Assert.Equal(["libera", "oftc-znc", "tilde-znc"], t.App.Networks.Select(n => n.Title));
        var config = t.Network.Config;
        Assert.Equal((BouncerKind.Znc, "ann", "", "libera"), Login(config));
        Assert.Empty(config.OtherServers);
        Assert.Equal((null, "pw"), (t.App.Secrets.Find(Secrets.Server(config.Id)) is { Length: > 0 } left ? left : null, t.App.Secrets.Find(Secrets.Bouncer(config.Id))));
        Assert.Contains("libera was there already and got your bouncer at znc.example.org, 1 channel and your real name", result.Text, StringComparison.Ordinal);

        // The same bouncer has the same certificate.
        Assert.All(t.App.Networks, n => Assert.Equal([new string('A', 64)], n.Config.AcceptedCertificates));
    });

    [Fact]
    public void A_network_that_was_reached_directly_goes_through_the_bouncer() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(new NetworkConfig { Name = "Libera.Chat", Host = "irc.libera.chat", Nick = "me", ConnectAtStart = true, Channels = [new ChannelConfig { Name = "#dogs" }] });
        t.App.AddNetwork(new NetworkConfig { Name = "OFTC", Host = "irc.oftc.net", ConnectAtStart = false });
        t.App.AddNetwork(new NetworkConfig { Name = "tilde.chat", Host = "irc.tilde.chat", ConnectAtStart = false, Channels = [new ChannelConfig { Name = "#mine" }] });
        Importing.AddAll(t.App, Importing.Read(Znc));

        // The one in use moves with its channels, the unused one becomes the imported one, and the one
        // that didn't connect by itself there leaves alone what is used here.
        Assert.Equal(["Libera.Chat", "oftc-znc", "tilde.chat", "tilde-znc"], t.App.Networks.Select(n => n.Title));
        Assert.Equal((BouncerKind.Znc, "znc.example.org", "me"), (t.Network.Config.Bouncer, t.Network.Config.Host, t.Network.Config.Nick));
        Assert.Equal(["#dogs", "#cats"], t.Network.Config.Channels.Select(c => c.Name));
        Assert.Equal(BouncerKind.None, t.App.Networks[2].Config.Bouncer);
    });

    [Fact]
    public void One_that_a_bouncer_goes_to_already_does_not_start_by_itself() => OneThread.Run(async () =>
    {
        var bouncer = new NetworkConfig { Name = "Bouncer", Host = "bnc.example.org", Bouncer = BouncerKind.Soju, BouncerUser = "ann", BouncerNetwork = "libera", ConnectAtStart = true };
        await using var t = new TestApp(bouncer);
        var result = Importing.AddAll(t.App, Importing.Read("servers = ( { address = \"irc.libera.chat\"; chatnet = \"liberachat\"; use_tls = \"yes\"; autoconnect = \"yes\"; } );"));

        Assert.Equal([true, false], t.App.Networks.Select(n => n.Config.ConnectAtStart));
        Assert.Contains("liberachat doesn't connect by itself, as Bouncer goes through your bouncer already", result.Text, StringComparison.Ordinal);
        await result.ConnectAsync();
        Assert.Equal(ConnectionState.Disconnected, t.App.Networks[1].State);
    });

    [Fact]
    public void Two_of_one_network_and_two_tunnels_stay_two() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(new NetworkConfig { Name = "Libera.Chat", Host = "irc.libera.chat", ConnectAtStart = false });
        const string File = """
            servers = (
              { address = "irc.libera.chat"; chatnet = "libera"; use_tls = "yes"; autoconnect = "yes"; }, { address = "irc.libera.chat"; chatnet = "libera2"; use_tls = "yes"; },
              { address = "localhost"; port = "5001"; chatnet = "one"; }, { address = "localhost"; port = "5002"; chatnet = "two"; },
              { address = "znc.example.org"; chatnet = "bob"; password = "bob/libera:pw"; }, { address = "znc.example.org"; chatnet = "ann"; password = "ann/libera:pw"; }
            );
            chatnets = { libera = { nick = "ann"; }; libera2 = { nick = "ann2"; }; one = { nick = "a"; }; two = { nick = "b"; }; };
            """;
        Importing.AddAll(t.App, Importing.Read(File), ImportConnect.None);
        string[] all = ["libera", "libera2", "one", "two", "bob", "ann"];
        Assert.Equal(all, t.App.Networks.Select(n => n.Title));
        Importing.AddAll(t.App, Importing.Read(File), ImportConnect.None);
        Assert.Equal(all, t.App.Networks.Select(n => n.Title));
        Assert.Equal(["ann", "ann2"], t.App.Networks.Take(2).Select(n => n.Config.Nick));
    });

    // ---- Connecting.

    [Fact]
    public void All_go_through_the_bouncer_after_importing_and_its_certificate_is_asked_about_once() => OneThread.Run(async () =>
    {
        await using var bouncer = new PretendBouncer(isSecure: true);
        await using var t = new TestApp(Mine);
        var path = Path.Combine(Path.GetTempPath(), $"applecat-import-{Guid.NewGuid():N}");
        await File.WriteAllTextAsync(path, Znc.Replace("znc.example.org", "localhost", StringComparison.Ordinal).Replace("6697", $"{bouncer.Port}", StringComparison.Ordinal), TestContext.Current.CancellationToken);
        try
        {
            await Commands.TypedAsync(t.App, t.Network.Server, $"/import {path}");
            var (libera, oftc, tilde) = (t.App.Networks[1], t.App.Networks[2], t.App.Networks[3]);
            await t.Until(() => libera.RefusedCertificate is not null && oftc.RefusedCertificate is not null, "both ask about the certificate");
            Assert.Empty(bouncer.Logins);
            await libera.AcceptCertificateAsync(libera.RefusedCertificate!);
            await t.Until(() => libera.IsConnected && oftc.IsConnected, "both are connected");

            Assert.Equal(["ann/libera:pw", "ann/oftc:pw"], bouncer.Logins.Order());
            Assert.Equal(["ann", "ann"], [libera.Nick, oftc.Nick]);
            Assert.Equal(ConnectionState.Disconnected, tilde.State);

            // Trusted for that one too, which wasn't there to be asked about.
            await tilde.ConnectAsync();
            await t.Until(() => tilde.IsConnected, "the third is connected");
            Assert.Contains("ann@laptop/tilde:p:w/x@y", bouncer.Logins);
        }
        finally
        {
            File.Delete(path);
        }
    });

    [Theory]
    [InlineData("", "ann/libera:pw")]
    [InlineData("-connect ", "ann/libera:pw ann/oftc:pw")]
    [InlineData("-noconnect ", "")]
    public void The_command_connects_to_what_is_asked_for(string option, string expected) => OneThread.Run(async () =>
    {
        await using var bouncer = new PretendBouncer(isSecure: false);
        await using var t = new TestApp(Mine);
        var path = Path.Combine(Path.GetTempPath(), $"applecat-import-{Guid.NewGuid():N}");
        await File.WriteAllTextAsync(path, $$"""
            servers = ( { address = "localhost"; port = "{{bouncer.Port}}"; password = "ann/libera:pw"; autoconnect = "yes"; }, { address = "localhost"; port = "{{bouncer.Port}}"; password = "ann/oftc:pw"; } );
            settings = { core = { nick = "ann"; }; };
            """, TestContext.Current.CancellationToken);
        try
        {
            await Commands.TypedAsync(t.App, t.Network.Server, $"/import {option}{path}");
            Assert.Equal(["Mine", "libera", "oftc"], t.App.Networks.Select(n => n.Title));
            var wanted = expected.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            await t.Until(() => t.App.Networks.Count(n => n.IsConnected) == wanted.Length, "those are connected");
            Assert.Equal(wanted, bouncer.Logins.Order());
            Assert.Equal(3 - wanted.Length, t.App.Networks.Count(n => n.State == ConnectionState.Disconnected));
        }
        finally
        {
            File.Delete(path);
        }
    });

    /// <summary>A bouncer with a certificate of its own that any number can log in to.</summary>
    private sealed class PretendBouncer : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly X509Certificate2? _certificate;
        private readonly CancellationTokenSource _ends = new();
        private readonly Task _accepting;

        public PretendBouncer(bool isSecure)
        {
            if (isSecure)
            {
                using var key = RSA.Create(2048);
                using var made = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
                _certificate = X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null);
            }

            _listener.Start();
            _accepting = AcceptAsync();
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public ConcurrentBag<string> Logins { get; } = [];

        private async Task AcceptAsync()
        {
            List<Task> all = [];
            try
            {
                while (true)
                {
                    all.Add(ServeAsync(await _listener.AcceptTcpClientAsync(_ends.Token)));
                }
            }
            catch (OperationCanceledException)
            {
                await Task.WhenAll(all);
            }
        }

        private async Task ServeAsync(TcpClient client)
        {
            using var its = client;
            try
            {
                Stream stream = client.GetStream();
                if (_certificate is not null)
                {
                    var tls = new SslStream(stream);
                    stream = tls;
                    await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = _certificate }, _ends.Token);
                }

                using var reader = new StreamReader(stream, Encoding.UTF8);
                await using var writer = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\r\n", AutoFlush = true };
                var nick = "";
                while (await reader.ReadLineAsync(_ends.Token) is { } line)
                {
                    var (word, rest) = line.Split(' ', 2) is [var a, var b] ? (a, b.TrimStart(':')) : (line, "");
                    switch (word)
                    {
                        case "CAP" when rest.StartsWith("LS", StringComparison.Ordinal):
                            await writer.WriteLineAsync(":s CAP * LS :");
                            break;
                        case "PASS":
                            Logins.Add(rest);
                            break;
                        case "NICK":
                            nick = rest;
                            break;
                        case "USER":
                            await writer.WriteLineAsync($":s 001 {nick} :Welcome\r\n:s 005 {nick} CHANTYPES=# :ok\r\n:s 376 {nick} :End");
                            break;
                        case "PING":
                            await writer.WriteLineAsync($":s PONG s {rest}");
                            break;
                    }
                }
            }
            catch (Exception e) when (e is IOException or System.Security.Authentication.AuthenticationException or OperationCanceledException or ObjectDisposedException)
            {
                // The other end left.
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _ends.CancelAsync();
            await _accepting;
            _listener.Dispose();
            _certificate?.Dispose();
            _ends.Dispose();
        }
    }

    /// <summary>How often a line is there in a file of 20 MB at most, or what is in each.</summary>
    public static TheoryData<string, string, string, int> LargeFiles => new()
    {
        { "names", "", "N=\n", 0 },
        { "names, spread", "", "N=a\nI=b\n", 0 },
        { "empty lines", "", "\n", 0 },
        { "spaces", "", "  \t", 0 },
        { "spaces after servers", "servers", " \n", 0 },
        { "many servers without an end", "", "servers ", 0 },
        { "one name", "a", "a.addresses", 0 },
        { "letters", "", "N=Net#\nS=irc#.example.org/6667\n\n", 2000 },
        { "servers", "[servers]\n", "n#=Net#SERVER:irc#.example.org:6667GROUP:Net#\n", 2000 },
        { "servers of one", "[servers]\n", "n#=NetSERVER:irc#.example.org:6667GROUP:Net\n", 1 },
        { "servers on one line", "[servers]\nn0=", "SERVER:a:1", 1 },
        { "dotted", "[server]\n", "Net#.addresses = \"irc#.example.org/6697\"\n", 2000 },
        { "braces", "servers = (\n", "{ address = \"irc#.example.org\"; chatnet = \"Net#\"; },\n", 2000 },
        { "open braces", "servers = (\n", "{", 0 },
    };

    [Theory]
    [MemberData(nameof(LargeFiles))]
    public async Task A_large_file_is_read_in_a_moment(string kind, string start, string line, int count)
    {
        Assert.NotEmpty(kind);
        string Text(int lines)
        {
            var text = new StringBuilder(start);
            for (var i = 0; i < lines; i++)
            {
                text.Append(line.Replace("#", $"{i}", StringComparison.Ordinal));
            }

            return text.ToString();
        }

        // The longest takes about two seconds. Before, some took more than ten times that, and minutes for a file of the largest size.
        // A busy computer needs longer for everything, so it has the time that a tenth of the lines took, many times.
        var (small, large) = (Text(10_000), Text(100_000));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        await Task.Run(() => Importing.Read(small), TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);
        var stop = TimeSpan.FromSeconds(12) + (40 * watch.Elapsed);
        var found = await Task.Run(() => Importing.Read(large), TestContext.Current.CancellationToken).WaitAsync(stop, TestContext.Current.CancellationToken);
        Assert.Equal(count, found.Count);
    }
}
