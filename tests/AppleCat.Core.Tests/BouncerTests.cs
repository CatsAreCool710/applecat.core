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
using AppleCat.Irc.Protocol;
using AppleCat.Irc.Session;

namespace AppleCat.Core.Tests;

/// <summary>Looking after soju and ZNC, and logging in with a certificate.</summary>
public sealed class BouncerTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("applecat-bouncer").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static BouncerNetworkEvent Told(string id, string name) => new(new BouncerNetwork(id,
        ImmutableSortedDictionary<string, string>.Empty.Add("name", name).Add("state", "connected")), IsRemoved: false);

    [Theory]
    [InlineData("libra", "")]
    [InlineData("", "12")]
    [InlineData("", "")]
    public void The_bouncer_says_when_it_did_not_find_the_network_we_asked_for(string name, string id) => OneThread.Run(async () =>
    {
        var config = new NetworkConfig
        {
            Name = "Bouncer",
            Nick = "me",
            Host = "bnc.test",
            ConnectAtStart = false,
            Bouncer = BouncerKind.Soju,
            BouncerNetwork = name,
            BouncerNetworkId = id,
        };
        await using var t = new TestApp(config);
        for (var i = 0; i < 2; i++)
        {
            t.Network.Handle(Told("1", "other"));
            t.Network.Handle(Told("2", "libera"));
            t.Network.Handle(new ReadyEvent(BouncerKind.Soju));
            var answers = t.Listener.Take().Where(s => s.Contains("nothing can be joined or said here", StringComparison.Ordinal));
            if (name.Length + id.Length == 0)
            {
                Assert.Empty(answers);
            }
            else
            {
                var answer = Assert.Single(answers);
                Assert.Contains(name.Length > 0 ? name : id, answer, StringComparison.Ordinal);
                Assert.Contains("/bouncer list", answer, StringComparison.Ordinal);
                if (name.Length > 0)
                {
                    Assert.Contains("libera", answer, StringComparison.Ordinal);
                }
            }

            t.Network.Handle(new Irc.Net.DisconnectedEvent(Irc.Net.DisconnectReason.Requested, "", null, null));
        }
    });

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void A_network_known_by_name_can_follow_a_rename_on_the_bouncer(bool taken, bool ambiguous) => OneThread.Run(async () =>
    {
        var config = new NetworkConfig
        {
            Name = "Bouncer",
            Nick = "me",
            Host = "bnc.test",
            ConnectAtStart = false,
            Bouncer = BouncerKind.Soju,
            BouncerUser = "ann",
        };
        await using var t = new TestApp(config);
        ChatNetwork Add(string name, string id, int port) => t.App.AddNetwork(new NetworkConfig
        {
            Name = name,
            Host = config.Host,
            Port = port,
            Nick = config.Nick,
            ConnectAtStart = false,
            Bouncer = config.Bouncer,
            BouncerUser = config.BouncerUser,
            BouncerNetwork = "Libera",
            BouncerNetworkId = id,
        });

        var here = Add("Here", "", 6697);
        var elsewhere = Add("Elsewhere", "", 6698);
        var known = taken ? Add("Already here", "7", 6697) : here;
        var duplicate = ambiguous ? Add("Duplicate", "", 6697) : null;
        t.Network.Handle(Told("7", "libera"));
        if (duplicate is not null)
        {
            t.Network.Handle(Told("7", "renamed"));
            Assert.Equal(("", "Libera"), (duplicate.Config.BouncerNetworkId, duplicate.Config.BouncerNetwork));
            Assert.Equal(("", "Libera"), (here.Config.BouncerNetworkId, here.Config.BouncerNetwork));
            return;
        }

        Assert.Equal("7", known.Config.BouncerNetworkId);
        t.Network.Handle(Told("7", "renamed"));
        Assert.Equal("renamed", known.Config.BouncerNetwork);
        Assert.Equal(("", "Libera"), (elsewhere.Config.BouncerNetworkId, elsewhere.Config.BouncerNetwork));
        if (taken)
        {
            Assert.Equal(("", "Libera"), (here.Config.BouncerNetworkId, here.Config.BouncerNetwork));
        }
    });

    [Fact]
    public void What_soju_is_told_is_quoted()
    {
        Assert.Equal("network update \"my \\\"net\\\"\" -enabled false", SojuCommands.Enable("my \"net\"", false));
        Assert.Equal("sasl set-plain -network \"n\" \"me\" \"a\\\\b c\"", SojuCommands.LogIn("n", "me", "a\\b c"));
        Assert.Equal("network update \"n\" -connect-command \"MODE me +i\" -connect-command \"JOIN #a\"", SojuCommands.ConnectCommands("n", ["MODE me +i", "JOIN #a"]));
        Assert.Equal("network update \"n\" -connect-command \"\"", SojuCommands.ConnectCommands("n", []));
        Assert.Equal("channel update \"#a\" -relay-detached highlight -detach-after 2h30m", SojuCommands.Channel("#a", "highlight", null, null, "2h30m"));
        Assert.Null(SojuCommands.Channel("#a", null, null, null, null));
        Assert.Equal("user delete \"soju\" 4664cd", SojuCommands.RemoveUser("soju"));
        Assert.All(["0", "30m", "1.5h", "1h2m3s"], t => Assert.Null(SojuCommands.WhyNotTime(t)));
        Assert.All(["", "30", "soon", "1h later"], t => Assert.NotNull(SojuCommands.WhyNotTime(t)));
    }

    [Fact]
    public void Passwords_told_to_soju_are_not_shown()
    {
        string[] told = [SojuCommands.LogIn("n", "me", "hunter2"), SojuCommands.AddUser("ann", "hunter2", isAdmin: true), SojuCommands.ConnectCommands("n", ["PRIVMSG NickServ :IDENTIFY hunter2"])];
        Assert.All(told, t => Assert.DoesNotContain("hunter2", LineRedactor.RedactMessage(SojuCommands.Service, t), StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("*controlpanel", "Added IRC Server irc.test +6697 hunter2 to network cat for user me.", "Added IRC Server irc.test +6697 (password) to network cat for user me.")]
    [InlineData("*controlpanel", "Added IRC Server irc.test 6667 to network cat for user me.", "Added IRC Server irc.test 6667 to network cat for user me.")]
    [InlineData("ann", "Added IRC Server irc.test +6697 hunter2 to network cat for user me.", "Added IRC Server irc.test +6697 hunter2 to network cat for user me.")]
    public void A_password_that_ZNC_repeats_is_hidden(string sender, string text, string shown) => Assert.Equal(shown, BouncerText.WithoutPassword(sender, text));

    [Theory]
    [InlineData("*status", "No such module controlpanel", "/znc LoadMod controlpanel loads it")]
    [InlineData("*status", "No such module certauth", "A ZNC administrator can load it")]
    [InlineData("*status", "No such module cats", null)]
    [InlineData("ann", "No such module controlpanel", null)]
    public void A_module_that_ZNC_does_not_have_comes_with_what_to_do(string sender, string text, string? hint) =>
        Assert.Equal(hint is not null, BouncerText.HowToLoad(sender, text)?.Contains(hint ?? "", StringComparison.Ordinal) ?? false);

    [Fact]
    public void What_to_do_about_a_missing_module_is_shown_and_spoken() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        await t.App.StartAsync();
        await server.Accept();
        await server.Send(":*status!znc@znc.in PRIVMSG me :No such module controlpanel");
        await t.Until(() => t.App.Networks[0].Server.Lines.Any(l => l.Text.StartsWith("That needs ZNC's controlpanel", StringComparison.Ordinal)), "the hint");
        Assert.Contains(t.Listener.Said, said => said.Contains("/znc LoadMod controlpanel loads it", StringComparison.Ordinal));
    });

    [Fact]
    public void Turns_a_network_of_ZNC_off_and_changes_its_login() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config();
        (config.Bouncer, config.BouncerUser, config.BouncerNetwork) = (BouncerKind.Znc, "me", "libera");
        await using var t = new TestApp(config) { Server = server };
        await t.App.StartAsync();
        await server.Accept();
        async Task Tell()
        {
            await server.Expect("PING applecat-networks");
            await server.Send(":*status!znc@znc.in PRIVMSG me :| libera | Yes | copper.libera.chat | me!u@h | 12 |",
                ":*status!znc@znc.in PRIVMSG me :| my net | No |  |  |  |", ":irc.znc.in PONG irc.znc.in applecat-networks");
        }

        await t.Until(() => t.Network.IsConnected, "connected");
        async Task Type(string text, params string[] sent)
        {
            var typing = Commands.TypedAsync(t.App, t.Network.Server, text);
            await Tell();
            Assert.True(sent.Length > 0 == await typing, t.App.Announcer.Last);
            foreach (var line in sent)
            {
                Assert.Equal(line, await server.Expect("ZNC"));
            }
        }

        // It asks by itself first, after connecting.
        await Tell();
        await t.Until(() => t.Network.BouncerNetworks.Count == 2, "the networks");
        await Type("/bouncer off my net", "ZNC *controlpanel :Disconnect $me my net");
        await Type("/bouncer login libera meow hunter2", "ZNC *status :LoadMod --type=network sasl", "ZNC *sasl :Set meow hunter2");
        var print = string.Concat(Enumerable.Repeat("AB", 32));
        await Type("/bouncer trust libera " + print, "ZNC *status :AddTrustedServerFingerprint " + string.Join(':', Enumerable.Repeat("AB", 32)));
        await Type("/bouncer trust libera " + print + print);
        await Type("/bouncer trust libera 12:34");
        Assert.Equal($"network update \"my net\" -certfp \"{print}\"", SojuCommands.TrustCertificate("my net", OwnCertificate.ReadFingerprint(string.Join(':', Enumerable.Repeat("AB", 32)))!));
        await Type("/bouncer login my net meow hunter2");
        Assert.Contains("only does that on my net", t.App.Announcer.Last, StringComparison.Ordinal);
        Assert.True(Commands.HasSecret(t.App, t.Network.Server, "/bouncer login libera meow hunter2"));
        Assert.DoesNotContain(t.App.Conversations.SelectMany(c => c.Lines), l => l.Text.Contains("hunter2", StringComparison.Ordinal));
    });

    [Theory]
    [InlineData("| 2  | MODE me | MODE me |", true)]
    [InlineData("| ?  | MODE me | MODE me |", false)]
    [InlineData("| 2", false)]
    public void Taking_away_ZNC_commands_counts_them_and_removes_the_last_one_first(string second, bool complete) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config();
        (config.Bouncer, config.BouncerUser, config.BouncerNetwork) = (BouncerKind.Znc, "me", "libera");
        await using var t = new TestApp(config) { Server = server };
        await t.App.StartAsync();
        await server.Accept();
        async Task Tell()
        {
            await server.Expect("PING applecat-networks");
            await server.Send(":*status!znc@znc.in PRIVMSG me :| libera | Yes | irc.test | me!u@h | 12 |", ":s PONG s applecat-networks");
        }

        await Tell();
        await t.Until(() => t.Network.BouncerNetworks.Count == 1, "the network");
        var clear = Commands.TypedAsync(t.App, t.Network.Server, "/bouncer commands libera none");
        await Tell();
        Assert.Equal("ZNC *perform List", await server.Expect("ZNC *perform "));
        foreach (var line in new[]
        {
            "+----+---------+----------+", "| Id | Perform | Expanded |", "+----+---------+----------+",
            "| 1  | WHOIS me | WHOIS me |", second, "+----+---------+----------+",
        })
        {
            await server.Send($":*perform!znc@znc.in PRIVMSG me :{line}");
        }

        Assert.Equal(complete, await clear.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken));
        var lines = await server.Rest(t);
        string[] expected = complete ? ["ZNC *perform List", "ZNC *perform :Del 2", "ZNC *perform :Del 1"] : ["ZNC *perform List"];
        Assert.Equal(expected, lines.Where(l => l.StartsWith("ZNC *perform ", StringComparison.Ordinal)));
        Assert.Contains(complete ? "2 commands" : "Nothing was changed", t.App.Announcer.Last, StringComparison.Ordinal);
    });

    [Theory]
    [InlineData("")]
    [InlineData("; ;")]
    public void An_empty_request_cannot_clear_soju_commands(string extra) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config();
        await using var t = new TestApp(config) { Server = server };
        await t.App.StartAsync();
        await server.Accept(Soju["sasl ".Length..]);
        await t.Until(() => t.Network.IsConnected, "connected");
        (config.Bouncer, config.BouncerNetwork) = (BouncerKind.Soju, "libera");
        t.Network.Handle(Told("7", "libera"));

        var listed = Commands.TypedAsync(t.App, t.Network.Server, $"/bouncer commands libera {extra}");
        await server.Expect("PING applecat-networks");
        await server.Send(":s PONG s applecat-networks");

        await listed.WaitAsync(TimeSpan.FromSeconds(25), TestContext.Current.CancellationToken);
        var lines = await server.Rest(t);
        Assert.DoesNotContain(lines, l => l.Contains("network update", StringComparison.Ordinal));
        Assert.Contains("libera", t.App.Announcer.Last, StringComparison.Ordinal);
    });

    [Fact]
    public void Asking_ZNC_for_the_commands_on_connect_leaves_them_alone() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config();
        (config.Bouncer, config.BouncerUser, config.BouncerNetwork) = (BouncerKind.Znc, "me", "libera");
        await using var t = new TestApp(config) { Server = server };
        await t.App.StartAsync();
        await server.Accept();
        async Task Tell()
        {
            await server.Expect("PING applecat-networks");
            await server.Send(":*status!znc@znc.in PRIVMSG me :| libera | Yes | irc.test | me!u@h | 12 |", ":s PONG s applecat-networks");
        }

        await Tell();
        await t.Until(() => t.Network.BouncerNetworks.Count == 1, "the network");
        var listed = Commands.TypedAsync(t.App, t.Network.Server, "/bouncer commands libera");
        await Tell();
        Assert.True(await listed.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        var lines = await server.Rest(t);
        Assert.Equal(["ZNC *perform List"], lines.Where(l => l.StartsWith("ZNC *perform ", StringComparison.Ordinal)));
        Assert.DoesNotContain(lines, l => l.Contains("LoadMod", StringComparison.Ordinal));
    });

    [Theory]
    [InlineData("gone", true)]
    [InlineData("still there", false)]
    [InlineData("refusal", false)]
    [InlineData("disconnected", false)]
    [InlineData("other network", false)]
    public void A_removal_on_ZNC_waits_for_a_new_list(string response, bool expected) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config();
        (config.Bouncer, config.BouncerUser) = (BouncerKind.Znc, "me");
        await using var t = new TestApp(config) { Server = server };
        await t.App.StartAsync();
        await server.Accept();
        const string From = ":*status!znc@znc.in PRIVMSG me :";
        const string End = ":s PONG s applecat-networks";
        const string Row = From + "| cats | Yes | irc.test | me!u@h | 12 |";
        await server.Expect("PING applecat-networks");
        await server.Send(Row, End);
        await t.Until(() => t.Network.BouncerNetworks.Count == 1, "first list");

        var removing = Commands.RemoveFromBouncerAsync(t.App, t.Network, "cats");
        await server.Expect("PING applecat-networks");
        await server.Send(Row, End);
        await server.Expect("ZNC *status :DelNetwork cats");
        var list = server.Expect("PING applecat-networks");
        if (await Task.WhenAny(removing, list) == removing)
        {
            server.Hang();
            await Record.ExceptionAsync(async () => await list);
            Assert.Fail("The removal finished before ZNC confirmed it");
        }

        await list;
        switch (response)
        {
            case "still there":
                const string Border = From + "+------+--------+------------+----------+----------+";
                await server.Send(Border, From + "| Name | On IRC | Server | User | Channels |", Border, Row, Border, End);
                break;
            case "disconnected":
                server.Hang();
                break;
            case "refusal":
                await server.Send(From + "Request refused.", End);
                break;
            case "other network":
                t.App.ChangeNetwork(t.Network, config.Copy());
                await server.Send(From + "No networks", End);
                break;
            default:
                await server.Send(From + "No networks", End);
                break;
        }

        Assert.Equal(expected, await removing.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.Equal(expected, t.App.Announcer.Last.Contains("Removed cats", StringComparison.Ordinal));
        if (response is "refusal" or "still there")
        {
            Assert.Contains("cats", t.Network.BouncerNetworks.Keys);
        }
    });

    [Theory]
    [InlineData("gone", true)]
    [InlineData("refused", false)]
    [InlineData("replaced", false)]
    [InlineData("ambiguous", false)]
    public void A_removal_on_soju_stays_with_the_same_number(string response, bool expected) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config();
        await using var t = new TestApp(config) { Server = server };
        await t.App.StartAsync();
        await server.Accept(Soju["sasl ".Length..]);
        await t.Until(() => t.Network.IsConnected, "connected");
        (config.Bouncer, config.BouncerNetwork) = (BouncerKind.Soju, "libera");
        t.Network.Handle(Told("7", "cats"));
        var removing = Commands.RemoveFromBouncerAsync(t.App, t.Network, "cats");
        await server.Expect("PING applecat-networks");
        if (response == "replaced")
        {
            t.Network.Handle(Told("7", "dogs"));
            t.Network.Handle(Told("8", "cats"));
        }
        else if (response == "ambiguous")
        {
            t.Network.Handle(Told("8", "cats"));
        }

        await server.Send(":s PONG s applecat-networks");
        async Task<bool> ToEnd()
        {
            var answer = await removing.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/raw END"));
            return answer;
        }

        var done = ToEnd();
        List<string> commands = [];
        while (await server.Expect("") is { } sent && sent != "END")
        {
            if (sent.StartsWith("BOUNCER DELNETWORK ", StringComparison.Ordinal))
            {
                commands.Add(sent);
                await server.Send(response == "refused" ? ":s FAIL BOUNCER DENIED DELNETWORK 7 :Not allowed" : ":s " + sent);
            }
        }

        Assert.Equal(response is "replaced" or "ambiguous" ? [] : ["BOUNCER DELNETWORK 7"], commands);
        Assert.Equal(expected, await done);
    });

    [Fact]
    public void A_command_typed_on_one_line_stays_one_command_on_soju() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config();
        await using var t = new TestApp(config) { Server = server };
        await t.App.StartAsync();
        await server.Accept(Soju["sasl ".Length..]);
        await t.Until(() => t.Network.IsConnected, "connected");
        (config.Bouncer, config.BouncerNetwork) = (BouncerKind.Soju, "libera");
        t.Network.Handle(Told("7", "libera"));

        var set = Commands.SetBouncerCommandsAsync(t.Network, "libera", ["/msg bot hello; there"]);
        var sent = await server.Expect("PRIVMSG BouncerServ :network update ");
        Assert.Equal("PRIVMSG BouncerServ :network update \"libera\" -connect-command \"PRIVMSG bot :hello; there\"", sent);
        await server.Expect("PING applecat-networks");
        await server.Send(":s PONG s applecat-networks");
        Assert.True(await set.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));

        var clear = Commands.TypedAsync(t.App, t.Network.Server, "/bouncer commands libera none");
        await server.Expect("PING applecat-networks");
        await server.Send(":s PONG s applecat-networks");
        Assert.Equal("PRIVMSG BouncerServ :network update \"libera\" -connect-command \"\"", await server.Expect("PRIVMSG BouncerServ :network update "));
        await server.Expect("PING applecat-networks");
        await server.Send(":s PONG s applecat-networks");
        Assert.True(await clear.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.Contains("libera", t.App.Announcer.Last, StringComparison.Ordinal);
    });

    [Fact]
    public void Tells_soju_about_users_and_channels() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config("#a");
        await using var t = new TestApp(config) { Server = server };
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");

        // Logging in to one needs more of a server than this. The commands are the same.
        (config.Bouncer, config.BouncerNetwork) = (BouncerKind.Soju, "net");
        async Task<string> Type(string text, bool isSent = true)
        {
            Assert.Equal(isSent, await Commands.TypedAsync(t.App, t.Network.Server, text));
            return isSent ? await server.Expect("PRIVMSG BouncerServ") : t.App.Announcer.Last;
        }

        Assert.Equal("PRIVMSG BouncerServ :user create -username \"ann\" -password \"pa55\" -admin", await Type("/bouncer user add -admin ann pa55"));
        Assert.Equal("PRIVMSG BouncerServ :channel update \"#a\" -relay-detached none -detach-after 2h", await Type("/bouncer channel modify -relay none -after 2h #a"));
        Assert.Contains("-relay takes one of", await Type("/bouncer channel modify -relay some #a", false), StringComparison.Ordinal);
        Assert.Equal("PRIVMSG BouncerServ :server notice \"Back soon\"", await Type("/bouncer notice Back soon"));
        Assert.DoesNotContain(t.App.Conversations.SelectMany(c => c.Lines), l => l.Text.Contains("pa55", StringComparison.Ordinal));
    });

    private const string Soju = "sasl batch labeled-response soju.im/bouncer-networks soju.im/bouncer-networks-notify";

    [Fact]
    public void Soju_without_a_network_says_what_it_has_and_takes_a_first_one() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.SecureConfig();
        (config.Name, config.Bouncer, config.BouncerUser) = ("soju", BouncerKind.Soju, "me");
        await using var t = new TestApp(config) { Server = server };
        t.Secrets.Keep(Secrets.Bouncer(config.Id), "pa55");
        await t.App.StartAsync();
        await server.Accept(Soju);
        Assert.Equal("me@applecat me@applecat pa55", server.Login);
        await TellStatus();
        await t.Until(() => t.Listener.Said.Exists(s => s.Contains("soju has no networks yet", StringComparison.Ordinal)), "told that there are none");

        var typing = Commands.TypedAsync(t.App, t.Network.Server, "/bouncer add -import -name libera irc.libera.chat");
        await TellStatus();
        var asked = await server.Expect("BOUNCER ADDNETWORK ");
        Assert.Contains("host=irc.libera.chat", asked, StringComparison.Ordinal);
        Assert.DoesNotContain("import", asked, StringComparison.Ordinal);
        await server.Send(":s BOUNCER ADDNETWORK 7");
        Assert.True(await typing, t.App.Announcer.Last);
        var added = Assert.Single(t.App.Networks, n => n != t.Network);
        Assert.Equal(("libera", "libera", "7", "me"), (added.Config.Name, added.Config.BouncerNetwork, added.Config.BouncerNetworkId, added.Config.BouncerUser));
        Assert.Equal("pa55", t.Secrets.Find(Secrets.Bouncer(added.Config.Id)));
        await added.DisconnectAsync();

        // Answers as a soju that doesn't tell more about its networks than their list does.
        async Task TellStatus()
        {
            await server.Expect("PRIVMSG BouncerServ :network status");
            await server.Send(":s PONG s " + (await server.Expect("PING applecat"))[5..]);
        }
    });

    [Fact]
    public void A_server_that_turns_out_to_be_soju_can_be_set_up_as_one() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config();
        await using var t = new TestApp(config) { Server = server };
        t.Secrets.Keep(Secrets.Server(config.Id), "me/libera@desk:pa55");
        await t.App.StartAsync();
        await server.Accept(Soju["sasl ".Length..]);
        await t.Until(() => t.Listener.Said.Exists(s => s.Contains("This is soju, a bouncer", StringComparison.Ordinal)), "told what it is");
        Assert.Null(t.Network.UseBouncer());
        var now = t.Network.Config;
        Assert.Equal((BouncerKind.Soju, "me", "libera", "desk"), (now.Bouncer, now.BouncerUser, now.BouncerNetwork, now.Device));
        Assert.Equal("pa55", t.Secrets.Find(Secrets.Bouncer(now.Id)));
        Assert.Null(t.Secrets.Find(Secrets.Server(now.Id)));
        Assert.Null(t.Network.WhyNotOnBouncer("#cats"));
        now.BouncerNetwork = "";
        Assert.Contains("#cats/", t.Network.WhyNotOnBouncer("#cats"), StringComparison.Ordinal);
    });

    [Fact]
    public void Makes_a_certificate_and_uses_it() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: _folder);
        var here = t.Network.Server;
        Assert.False(await Commands.TypedAsync(t.App, here, "/certificate"));
        Assert.True(await Commands.TypedAsync(t.App, here, "/certificate make"));
        Assert.False(await Commands.TypedAsync(t.App, here, "/certificate make"));
        var path = t.Network.CertificatePath!;
        Assert.StartsWith(_folder, path, StringComparison.Ordinal);
        Assert.False(Path.IsPathRooted(t.Network.Config.CertificateFile));
        var password = t.Secrets.Find(Secrets.Certificate(t.Network.Config.Id));
        Assert.Equal(48, password!.Length);
        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => OwnCertificate.Load(path, "wrong"));
        using var made = OwnCertificate.Load(path, password);
        Assert.Equal("CN=AppleCat", made.Subject);
        Assert.Equal((64, 128), (OwnCertificate.FingerprintsOf(made).Sha256.Length, OwnCertificate.FingerprintsOf(made).Sha512.Length));
        Assert.True(await Commands.TypedAsync(t.App, here, "/certificate"));
        Assert.DoesNotContain(here.Lines, l => l.Text.Contains(password, StringComparison.Ordinal));

        // Shown to the server though the login is another, so that the account can be told of it.
        Assert.NotNull(t.Network.BuildSettings(null).ClientCertificate);
        Assert.Null(t.Network.BuildSettings(null).Login?.Sign);

        Assert.True(await Commands.TypedAsync(t.App, here, "/network set login key"));
        var sign = t.Network.BuildSettings(null).Login!.Sign!;
        var challenge = new byte[32];
        using var key = System.Security.Cryptography.X509Certificates.ECDsaCertificateExtensions.GetECDsaPublicKey(made)!;
        Assert.True(key.VerifyHash(challenge, sign(challenge), System.Security.Cryptography.DSASignatureFormat.Rfc3279DerSequence));
        var point = Convert.FromBase64String(OwnCertificate.PublicKeyOf(made)!);
        Assert.Equal(33, point.Length);
        Assert.Equal(key.ExportParameters(false).Q.X, point[1..]);
    });

    [Fact]
    public void A_network_has_its_own_ways_to_connect_and_log_in() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: _folder);
        async Task<string> Set(string text, bool isDone = true)
        {
            Assert.Equal(isDone, await Commands.TypedAsync(t.App, t.Network.Server, "/network set " + text));
            return t.App.Announcer.Last;
        }

        await Set("other_servers irc2.test; irc3.test 7000; irc4.test +7001");
        Assert.Contains("isn't an address", await Set("other_servers irc2.test port", false), StringComparison.Ordinal);
        await Set("ip_version ipv6");
        await Set("local_address 192.0.2.1");
        await Set("local_address cats", false);
        await Set("reconnect off");
        await Set("join_delay 5");
        await Set("sasl_method plain");
        await Set("disabled_extensions echo-message away-notify");
        await Set("encoding windows-1252");
        await Set("encoding_out on");
        var made = t.Network.BuildSettings(null);
        Assert.Equal(["irc2.test:6697", "irc3.test:7000", "irc4.test:7001"], made.OtherServers.Select(s => $"{s.Host}:{s.Port}"));
        Assert.All(made.OtherServers, s => Assert.True(s.UseTls));
        Assert.Equal((false, 5.0, "192.0.2.1", Irc.Net.AddressKind.IPv6), (made.ReconnectsAutomatically, made.ArrivalDelay.TotalSeconds, made.LocalAddress?.ToString(), made.AddressKind));
        Assert.Equal(["echo-message", "away-notify"], made.UnwantedCapabilities);
        Assert.Equal(1252, made.SendEncoding.CodePage);

        await Set("nickserv_name Q@CServe.quakenet.org");
        await Set("nickserv_command AUTH $account $password");
        Assert.Equal("AUTH me hunter2", NetworkEdits.FillLogin(t.Network.Config.NickServCommand, "me", "hunter2", "nick"));
        Assert.Contains("couldn't hide", NetworkEdits.WhyNot(With("SING $password"), true)!.Text, StringComparison.Ordinal);
        Assert.Contains("needs $password", NetworkEdits.WhyNot(With("AUTH me"), true)!.Text, StringComparison.Ordinal);
        Assert.Null(NetworkEdits.WhyNot(With("AUTH $account $password"), true));
        NetworkConfig With(string command) => new() { Name = "n", Host = "irc.test", Nick = "me", NickServCommand = command };
    });
}
