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
using AppleCat.Irc.Session;

namespace AppleCat.Core.Tests;

/// <summary>Networks from the settings files of other programs. The files here are made up.</summary>
public sealed class ImportingTests
{
    private const string Braces = """
        # A comment with "quotes" and { braces
        servers = (
          { address = "irc.example.org"; chatnet = "Example"; port = "6697"; use_tls = "yes"; password = "serv\"er"; },
          { address = "irc2.example.org"; chatnet = "example"; port = "6667"; password = "second"; },
          { address = "irc.other.example"; chatnet = "Other"; port = "6667"; },
          { address = "silc.example"; chatnet = "Silc"; port = "706"; }
        );
        chatnets = {
          Example = { type = "IRC"; nick = "ann"; alternate_nick = "ann_"; sasl_mechanism = "PLAIN"; sasl_username = "annacc"; sasl_password = "hunter2"; autosendcmd = "/umode +x"; };
          Other = { type = "IRC"; max_kicks = "1"; };
          Silc = { type = "SILC"; };
        };
        channels = (
          { name = "#cats"; chatnet = "Example"; autojoin = "yes"; password = "meow"; },
          { name = "#dogs"; chatnet = "Example"; autojoin = "No"; }
        );
        settings = { core = { nick = "usual"; real_name = "Ann"; }; };
        """;

    private const string Letters = """
        v=2.0

        N=Example
        I=ann
        i=ann_
        P=hunter2
        L=6
        E=UTF-8 (Unicode)
        F=12
        D=1
        S=irc2.example.org/6697
        S=irc.example.org/+6697
        C=JOIN #trap
        J=#cats,meow
        J=#dogs

        N=Other
        L=7
        E=UTF-8 (Unicode)
        F=2
        D=0
        S=irc.other.example

        """;

    private const string Dotted = """
        [server_default]
        nicks = "usual,usual_"
        tls = on

        [server]
        example.addresses = "irc.example.org/6697,irc2.example.org/6697"
        example.sasl_username = "annacc"
        example.sasl_password = "${sec.data.example}"
        example.autojoin = "#cats,#dogs meow"
        example.tls
        example.command
        """;

    private const string Sections = """
        [me]
        nick=ann
        [servers]
        n0=Example: Random serverSERVER:irc.example.org:6667,+6697GROUP:Example
        n1=Example: SecondSERVER:irc2.example.org:6660-6669GROUP:Example
        """;

    [Fact]
    public void Braces_and_lists_are_read()
    {
        var all = Importing.Read(Braces);

        Assert.Equal(["Example", "Other"], all.Select(n => n.Config.Name));
        var config = all[0].Config;
        Assert.Equal(("irc.example.org", 6697, true, "ann", "annacc", LoginKind.Password), (config.Host, config.Port, config.UseTls, config.Nick, config.Account, config.Login));
        Assert.Equal(["irc2.example.org 6667 -notls"], config.OtherServers);
        Assert.Equal(["ann_"], config.OtherNicks);
        Assert.Equal(["#cats", "#dogs"], config.Channels.Select(c => c.Name));
        Assert.Equal([true, false], config.Channels.Select(c => NetworkEdits.JoinsOnConnect(config, c.Name)));
        Assert.Equal("serv\"er", all[0].Secrets[Secrets.Server(config.Id)]);
        Assert.Equal("second", all[0].Secrets[Secrets.OtherServer(config.Id, "irc2.example.org", 6667)]);
        Assert.Equal("hunter2", all[0].Secrets[Secrets.Account(config.Id)]);
        Assert.Equal("meow", all[0].Secrets[Secrets.ChannelKey(config.Id, "#cats")]);
        Assert.True(all[0] is { IsOwn: true, HasCommands: false });
        Assert.Equal(["/umode +x"], config.CommandsOnConnect);
        Assert.False(config.ConnectAtStart);
        Assert.False(all[1].IsOwn);
        Assert.Equal(("usual", "Ann"), (all[1].Config.Nick, all[1].Config.RealName));
    }

    [Theory]
    [InlineData("/allserv exec calc.exe")]
    [InlineData("/foreach server exec calc.exe")]
    [InlineData("/timer 1 1 exec calc.exe")]
    [InlineData("/eval 1+1")]
    [InlineData("/alias x exec")]
    [InlineData("/dcc send mallory C:\\x")]
    [InlineData("/$N calc.exe")]
    [InlineData("/^/exec calc.exe")]
    [InlineData("/set exec_sent 0")]
    [InlineData("/unknown calc.exe")]
    public void A_file_brings_no_command_that_could_do_something_here(string command)
    {
        var brought = Assert.Single(Importing.Read($$"""
            servers = ( { address = "irc.example.org"; chatnet = "Net"; } );
            chatnets = { Net = { autosendcmd = "{{command.Replace("\\", "\\\\", StringComparison.Ordinal)}};/msg bot hi"; }; };
            channels = ( { name = "#cats"; chatnet = "Net"; autosendcmd = "{{command.Replace("\\", "\\\\", StringComparison.Ordinal)}}"; } );
            """));
        Assert.Equal(["/msg bot hi"], brought.Config.CommandsOnConnect);
        Assert.DoesNotContain(brought.Secrets.Values, s => s.Contains("calc", StringComparison.Ordinal));
        Assert.True(brought.HasCommands);
    }

    private const string Fuller = """
        servers = (
          { address = "spare.example.org"; chatnet = "Net"; port = "6667"; family = "inet"; },
          { address = "irc.example.org"; chatnet = "Net"; port = "6697"; use_tls = "yes"; autoconnect = "yes"; family = "inet6"; own_host = "2001:db8::5"; no_proxy = "yes"; password = "first"; tls_pinned_cert = "PINNED"; tls_cert = "CERT"; tls_pkey = "KEY"; },
          { address = "irc.lone.example"; port = "6697"; use_tls = "yes"; autoconnect = "yes"; },
          { address = "irc.unused.example"; chatnet = "Unused"; port = "6667"; }
        );
        chatnets = {
          Net = { type = "IRC"; host = "192.0.2.7"; usermode = "+ix"; cmdspeed = "2500"; cmdmax = "3"; sasl_mechanism = "EXTERNAL";
            autosendcmd = "/^msg nickserv identify ann pw1;wait 2000;mode $N +R;/exec rm -rf x;/eval /script load y"; };
          Unused = { type = "IRC"; };
        };
        channels = (
          { name = "#cats"; chatnet = "net"; autojoin = "yes"; botmasks = "@bot!*@* helper"; autosendcmd = "/msg bot op me\\; now;/say hi"; },
          { name = "#later"; chatnet = "Net"; password = "meow"; },
          { name = "#everywhere"; autojoin = "yes"; }
        );
        settings = { core = { nick = "ann"; hostname = "198.51.100.9"; }; "irc/core" = { usermode = "+iw"; }; };
        """;

    [Fact]
    public void Everything_about_networks_servers_and_channels_comes_along()
    {
        var pin = string.Join(':', Enumerable.Repeat("AB", 32));
        var all = Importing.Read(Fuller.Replace("PINNED", pin, StringComparison.Ordinal));

        Assert.Equal(["Net", "irc.lone.example", "Unused"], all.Select(n => n.Config.ToString()));
        Assert.Equal([true, true, false], all.Select(n => n.Config.ConnectAtStart));
        Assert.Equal([true, true, false], all.Select(n => n.IsOwn));

        // The one that is connected to at the start is the first.
        var config = all[0].Config;
        Assert.Equal(("irc.example.org", 6697, true, "-6 -host 2001:db8::5"), (config.Host, config.Port, config.UseTls, config.ServerOptions));
        Assert.Equal(new ServerEntry("spare.example.org", 6667) { UsesTls = false, AddressKind = AppleCat.Irc.Net.AddressKind.IPv4, LocalAddress = "192.0.2.7" }, config.Servers[1]);
        Assert.Equal("first", all[0].Secrets[Secrets.Server(config.Id)]);
        Assert.Equal([new string([.. pin.Where(c => c != ':')])], config.AcceptedCertificates);
        Assert.Equal((ProxyUse.Off, "+ix"), (config.ProxyUse, config.UserModes));
        Assert.Equal("+iw", all[1].Config.UserModes);
        Assert.Equal(["2500", "3"], new[] { "send_delay", "send_at_once" }.Select(n => config.Own[n]));

        // A file from elsewhere starts no programs or scripts.
        Assert.Equal(["/^msg nickserv identify ann pw1", "/wait 2", "/mode $N +R"], config.CommandsOnConnect);
        Assert.True(all[0].HasCommands);
        Assert.False(all[1].HasCommands);

        Assert.Equal(["#cats", "#later", "#everywhere"], config.Channels.Select(c => c.Name));
        Assert.Equal([true, false, true], config.Channels.Select(c => NetworkEdits.JoinsOnConnect(config, c.Name)));
        Assert.Equal("@bot!*@* helper", config.Channels[0].Bots);
        Assert.Equal(["/msg bot op me; now", "/say hi"], NetworkDraft.ReadCommands(all[0].Secrets[Secrets.ChannelCommand(config.Id, "#cats")]));
        Assert.Equal("meow", all[0].Secrets[Secrets.ChannelKey(config.Id, "#later")]);
        Assert.Equal(["#everywhere"], all[1].Config.Channels.Select(c => c.Name));
        Assert.Empty(all[2].Config.Channels);
        Assert.DoesNotContain("pw1", all[0].ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_certificate_is_copied_with_the_key_from_its_own_file() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(new NetworkConfig { Name = "Mine", Host = "irc.mine.example", Nick = "me", ConnectAtStart = false });
        var folder = Directory.CreateTempSubdirectory("applecat-import-").FullName;
        try
        {
            using var key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
            using var made = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=ann", key, System.Security.Cryptography.HashAlgorithmName.SHA256)
                .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(9));
            var (its, its2) = (Path.Combine(folder, "ann.crt"), Path.Combine(folder, "ann.key"));
            await File.WriteAllTextAsync(its, made.ExportCertificatePem(), TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(its2, key.ExportPkcs8PrivateKeyPem(), TestContext.Current.CancellationToken);
            string Text(string file) => Fuller.Replace("CERT", its.Replace("\\", "\\\\", StringComparison.Ordinal), StringComparison.Ordinal).Replace("KEY", file.Replace("\\", "\\\\", StringComparison.Ordinal), StringComparison.Ordinal);

            var found = Importing.Read(Text(its2))[0];
            var config = Importing.Add(t.App, found).Config;
            Assert.Equal(LoginKind.Certificate, config.Login);
            Assert.False(found.LacksCertificate);
            using var copy = OwnCertificate.Load(Path.Combine(t.App.DataFolder, config.CertificateFile), t.App.Secrets.Find(Secrets.Certificate(config.Id)));
            Assert.Equal(made.Thumbprint, copy.Thumbprint);
            Assert.True(copy.HasPrivateKey);
            Assert.Equal("1 network imported. It connects when AppleCat starts. Commands on connecting came along for Net. Some commands to run on connecting weren't imported for Net", Importing.Told([found]));

            // Without its key it is of no use, and that is told.
            var lacking = Importing.Read(Text(Path.Combine(folder, "gone.key")).Replace("example.org", "other.example", StringComparison.Ordinal))[0];
            Assert.Equal(LoginKind.None, Importing.Add(t.App, lacking).Config.Login);
            Assert.Contains("The certificate couldn't be read for Net", Importing.Told([lacking]), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    });

    [Fact]
    public void Letters_are_read_with_the_chosen_server_first()
    {
        var all = Importing.Read(Letters);

        Assert.Equal(2, all.Count);
        var config = all[0].Config;
        Assert.Equal([true, false], all.Select(n => n.Config.ConnectAtStart));
        Assert.Equal(("irc.example.org", 6697, true, "ann", "ann", LoginKind.Password), (config.Host, config.Port, config.UseTls, config.Nick, config.Account, config.Login));
        Assert.Equal(["irc2.example.org +6697"], config.OtherServers);
        Assert.Equal(["#cats", "#dogs"], config.Channels.Select(c => c.Name));
        Assert.Equal("hunter2", all[0].Secrets[Secrets.Account(config.Id)]);
        Assert.True(all[0] is { IsOwn: true, HasCommands: true });
        Assert.False(all[1].IsOwn);
        Assert.Equal((6667, false), (all[1].Config.Port, all[1].Config.UseTls));
    }

    [Fact]
    public void Dotted_names_are_read_and_a_password_kept_elsewhere_is_said_to_lack()
    {
        var its = Assert.Single(Importing.Read(Dotted));

        Assert.Equal(("irc.example.org", 6697, true, "usual", "annacc", LoginKind.None), (its.Config.Host, its.Config.Port, its.Config.UseTls, its.Config.Nick, its.Config.Account, its.Config.Login));
        Assert.Equal(["irc2.example.org +6697"], its.Config.OtherServers);
        Assert.Equal(["#cats", "#dogs"], its.Config.Channels.Select(c => c.Name));
        Assert.Equal([Secrets.ChannelKey(its.Config.Id, "#cats")], its.Secrets.Keys);
        Assert.True(its.LacksPassword);
    }

    [Fact]
    public void Import_keeps_the_users_choices_before_the_first_connection() => OneThread.Run(async () =>
    {
        var config = new NetworkConfig
        {
            Name = "Mine",
            Host = "irc.example",
            Nick = "myself",
            ConnectAtStart = false,
            Color = "blue",
            Friends = ["ann"],
            MentionWords = ["hello"],
            OtherServers = ["more.example +6697"],
            Own = { ["beep"] = "off" },
        };
        await using var t = new TestApp(config);
        var there = new NetworkConfig { Name = "Theirs", Host = config.Host, Nick = "elsewhere", Channels = [new() { Name = "#cats" }] };
        var network = Importing.Add(t.App, new() { Config = there });
        Assert.Same(t.Network, network);
        var own = network.Config;
        Assert.Equal(("Mine", "myself", "blue"), (own.Name, own.Nick, own.Color));
        Assert.Equal(["ann"], own.Friends);
        Assert.Equal(["hello"], own.MentionWords);
        Assert.Equal(["more.example +6697"], own.OtherServers);
        Assert.Equal("off", own.Own["beep"]);
        Assert.Equal("#cats", Assert.Single(own.Channels).Name);
    });

    [Fact]
    public void Setup_filling_in_the_usual_nick_does_not_make_a_network_the_users_own() => OneThread.Run(async () =>
    {
        var config = CommonNetworks.AddTo(new Settings()).Networks.Single(n => n.Host == "irc.libera.chat");
        await using var t = new TestApp(config);
        t.Network.IsShown = false;
        t.App.UseNick("ann");
        Assert.Equal("ann", config.Nick);
        Assert.True(CommonNetworks.IsUnused(t.Network, "ann"));
        Assert.False(CommonNetworks.IsUnused(t.Network));

        t.Network.IsShown = true;
        Assert.False(CommonNetworks.IsUnused(t.Network, "ann"));
        t.Network.IsShown = false;
        config.Nick = "alice";
        Assert.False(CommonNetworks.IsUnused(t.Network, "ann"));
        config.Nick = "ann";
        config.Friends.Add("bob");
        Assert.False(CommonNetworks.IsUnused(t.Network, "ann"));
    });

    [Fact]
    public void Even_one_friend_counts_as_using_a_common_network() => OneThread.Run(async () =>
    {
        var config = CommonNetworks.AddTo(new Settings()).Networks.Single(n => n.Host == "irc.libera.chat");
        await using var t = new TestApp(config);
        t.Network.IsShown = false;
        Assert.True(CommonNetworks.IsUnused(t.Network));
        config.Friends.Add("ann");
        Assert.False(CommonNetworks.IsUnused(t.Network));
    });

    [Fact]
    public void Only_a_common_network_as_it_came_is_taken_over_whole() => OneThread.Run(async () =>
    {
        var config = CommonNetworks.AddTo(new Settings()).Networks.Single(n => n.Host == "irc.libera.chat");
        await using var t = new TestApp(config);
        var network = Importing.Add(t.App, new() { Config = new() { Name = "Mine", Host = config.Host, Nick = "ann" } });
        Assert.Same(t.Network, network);
        Assert.Equal(("Mine", "ann"), (network.Title, network.Config.Nick));
    });

    [Theory]
    [InlineData("localhost", BouncerKind.Soju, true, 2)]
    [InlineData("127.0.0.1", BouncerKind.Soju, true, 2)]
    [InlineData("bnc.example.org", BouncerKind.Znc, true, 2)]
    [InlineData("localhost", BouncerKind.Soju, false, 1)]
    public void Bouncers_on_the_same_computer_stay_apart(string host, BouncerKind kind, bool encrypted, int count) => OneThread.Run(async () =>
    {
        var first = new NetworkConfig
        {
            Name = "Cats",
            Host = host,
            Port = 7777,
            UseTls = true,
            Bouncer = BouncerKind.Soju,
            BouncerNetwork = "cats",
            BouncerUser = "ann",
            Nick = "me",
        };
        await using var t = new TestApp(first);
        var second = new ImportedNetwork
        {
            Config = new() { Name = "Cats", Host = host, Port = 8888, UseTls = encrypted, Bouncer = kind, BouncerNetwork = "cats", BouncerUser = "ann", Channels = [new() { Name = "#dogs" }] },
        };
        Importing.Add(t.App, second);
        Assert.Equal(count, t.App.Networks.Count);
        if (count > 1)
        {
            Assert.Empty(t.App.Networks[0].Config.Channels);
            Assert.Equal("#dogs", Assert.Single(t.App.Networks[1].Config.Channels).Name);
        }
    });

    [Fact]
    public void A_list_of_servers_is_read_once_for_each_network()
    {
        var its = Assert.Single(Importing.Read(Sections));

        Assert.Equal(("Example", "irc.example.org", 6697, true, "ann"), (its.Config.Name, its.Config.Host, its.Config.Port, its.Config.UseTls, its.Config.Nick));
        Assert.Equal(["irc2.example.org 6660 -notls"], its.Config.OtherServers);
        Assert.False(its.IsOwn);
    }

    [Fact]
    public void A_backup_of_a_phone_is_read()
    {
        var all = Importing.Read("""
            { "version": 3, "networks": [
              { "name": "Example", "host": "irc.example.org", "port": 6697, "useTls": true, "nick": "ann", "altNick": "ann_", "saslEnabled": true,
                "saslMechanism": "SCRAM_SHA_256", "saslAuthcid": "annacc", "autoJoin": ["#cats meow", "#dogs"], "hasConnected": true },
              { "name": "Bouncer", "host": "bnc.example.org", "port": 6697, "saslAuthcid": "ann/libera@phone", "bouncerKind": "SOJU", "bouncerNetworkName": "libera" },
              { "name": "Bad", "host": 5, "port": "x" }, 7 ] }
            """);

        Assert.Equal(["Example", "Bouncer"], all.Select(n => n.Config.Name));
        Assert.True(all[0] is { IsOwn: true, LacksPassword: true });
        Assert.Equal(["#cats", "#dogs"], all[0].Config.Channels.Select(c => c.Name));
        Assert.Equal((BouncerKind.Soju, "ann", "libera"), (all[1].Config.Bouncer, all[1].Config.BouncerUser, all[1].Config.BouncerNetwork));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Just some words")]
    [InlineData("{ \"networks\": 5 }")]
    [InlineData("{ not json")]
    [InlineData("servers = ( = = }")]
    [InlineData("servers = ( { address = \"bad host\"; } );")]
    [InlineData("N=Nothing\nS=\n")]
    public void Other_files_have_no_networks(string text) => Assert.Empty(Importing.Read(text));

    [Fact]
    public void Deep_nesting_is_refused() => Assert.Empty(Importing.Read("servers = (" + new string('(', 100_000)));

    [Fact]
    public void The_command_adds_what_is_the_users_own_and_only_once() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(new NetworkConfig { Name = "Mine", Host = "irc.mine.example", Nick = "me", ConnectAtStart = false });
        var path = Path.Combine(Path.GetTempPath(), $"applecat-import-{Guid.NewGuid():N}");
        await File.WriteAllTextAsync(path, Letters, TestContext.Current.CancellationToken);
        try
        {
            await Commands.TypedAsync(t.App, t.App.Networks[0].Server, $"/import {path}");
            Assert.Equal(["Mine", "Example"], t.App.Networks.Select(n => n.Title));
            var its = t.App.Networks[1].Config;
            Assert.Equal("hunter2", t.App.Secrets.Find(Secrets.Account(its.Id)));
            Assert.Equal("meow", t.App.Secrets.Find(Secrets.ChannelKey(its.Id, "#cats")));
            Assert.Contains(t.Listener.Said, s => s.Contains("1 network imported", StringComparison.Ordinal) && s.Contains("weren't imported for Example", StringComparison.Ordinal));
            Assert.DoesNotContain(t.Listener.Said, s => s.Contains("hunter2", StringComparison.Ordinal));

            await Commands.TypedAsync(t.App, t.App.Networks[0].Server, $"/import {path}");
            Assert.Equal(2, t.App.Networks.Count);
            await Commands.TypedAsync(t.App, t.App.Networks[0].Server, $"/import -all {path}");
            Assert.Equal(["Mine", "Example", "Other"], t.App.Networks.Select(n => n.Title));
            Assert.Equal("me", t.App.Networks[2].Config.Nick);
        }
        finally
        {
            File.Delete(path);
        }
    });
}
