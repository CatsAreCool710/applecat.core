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

public class NetworkCommandTests
{
    private static Task<bool> Type(TestApp t, string text) => Commands.TypedAsync(t.App, t.Network.Server, text);

    private static string Last(TestApp t) => t.App.Networks[0].Server.Lines[^1].Text;

    private static ChatNetwork Named(TestApp t, string name) => t.App.Networks.Single(n => n.Title == name);

    [Theory]
    [InlineData("server")]
    [InlineData("connect")]
    public void A_mistyped_name_does_not_add_a_server(string command) => OneThread.Run(async () =>
    {
        await using var app = ForAddresses();
        var where = app.Networks[0].Server;
        var run = Commands.Find(app, command)!.Run;
        Assert.False(await run(new CommandCall(app, where, "lbiera")));
        Assert.Single(app.Networks);
        Assert.Single(app.Settings.Networks);
        Assert.Contains("There is no network lbiera. For a server without a dot in its name, add its port", where.Lines[^1].Text, StringComparison.Ordinal);
        Assert.True(await run(new CommandCall(app, where, "Libera")));
        Assert.Single(app.Networks);
    });

    [Theory]
    [InlineData("server")]
    [InlineData("connect")]
    public void Both_commands_take_an_address_with_or_without_a_dot(string command) => OneThread.Run(async () =>
    {
        await using var app = ForAddresses();
        var where = app.Networks[0].Server;
        var run = Commands.Find(app, command)!.Run;
        foreach (var address in new[] { "localhost", "::1", "irc.example.org" })
        {
            Assert.True(await run(new CommandCall(app, where, address)));
            Assert.Equal(address, app.Networks[^1].Config.Host);
        }

        Assert.False(await run(new CommandCall(app, where, "box 6667")));
        Assert.Contains("-notls", where.Lines[^1].Text, StringComparison.Ordinal);
        Assert.True(await run(new CommandCall(app, where, "-notls box 6667")));
        Assert.Equal(("box", 6667), (app.Networks[^1].Config.Host, app.Networks[^1].Config.Port));
        Assert.True(await run(new CommandCall(app, where, "another 6697")));
        Assert.Equal("another", app.Networks[^1].Config.Host);
    });

    // Run the commands themselves. A trial stops every connection except to its own port on 127.0.0.1.
    private static ChatApp ForAddresses() => new(new Settings { Networks = [new NetworkConfig { Name = "Libera", Nick = "me", Host = "irc.test" }] },
        null, new MemorySecretStore(), new Irc.Net.MemorySecurePromiseStore(), new HistoryStore(null), new Listener())
    {
        TrialPort = 1,
        DataFolder = Path.Combine(Path.GetTempPath(), "applecat-tests-none"),
    };

    [Fact]
    public void An_extra_word_after_a_known_network_is_not_part_of_its_name() => OneThread.Run(async () =>
    {
        await using var app = ForAddresses();
        var where = app.Networks[0].Server;
        var run = Commands.Find(app, "connect")!.Run;
        Assert.False(await run(new CommandCall(app, where, "Libera foo")));
        Assert.Contains("port", where.Lines[^1].Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("There is no network", where.Lines[^1].Text, StringComparison.Ordinal);
        Assert.Single(app.Networks);
        var other = app.AddNetwork(new NetworkConfig { Name = "Libera foo", Host = "another.test", Nick = "me" });
        Assert.True(await run(new CommandCall(app, where, "Libera foo")));
        Assert.Same(other.Server, app.Current);
    });

    [Fact]
    public void An_address_and_a_short_network_name_are_kept_apart() => OneThread.Run(async () =>
    {
        await using var app = ForAddresses();
        app.AddNetwork(new NetworkConfig { Name = "localhost copy", Host = "elsewhere.test", Nick = "me" });
        var where = app.Networks[0].Server;
        var run = Commands.Find(app, "connect")!.Run;
        Assert.True(await run(new CommandCall(app, where, "localhost")));
        Assert.Equal("localhost", app.Networks[^1].Config.Host);
        Assert.True(await run(new CommandCall(app, where, "Lib")));
        Assert.Same(where, app.Current);
        Assert.True(await run(new CommandCall(app, where, "-network Lib")));
        Assert.Same(where, app.Current);
    });

    [Fact]
    public void An_explicit_network_name_can_have_a_dot() => OneThread.Run(async () =>
    {
        await using var app = ForAddresses();
        var named = app.AddNetwork(new NetworkConfig { Name = "Libera.Chat", Host = "another.test", Nick = "me" });
        var run = Commands.Find(app, "connect")!.Run;
        Assert.True(await run(new CommandCall(app, app.Networks[0].Server, "-network Libera.Chat")));
        Assert.Same(named.Server, app.Current);
        Assert.Equal(2, app.Networks.Count);
    });

    [Fact]
    public void A_network_is_added_with_everything_and_changed_later() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Assert.True(await Type(t, "/NETWORK ADD -nick ann -alternate_nick ann_ -user cat -realname 'Ann Cat' -usermode +ix -cmdspeed 2 -cmdmax 4 -autosendcmd \"^msg bot hi there; wait 2000; join #cats\" -whois 4 -auto Example"));
        var config = Named(t, "Example").Config;
        Assert.Equal(("ann", "ann_", "cat", "Ann Cat", "+ix", true), (config.Nick, config.OtherNicks.Single(), config.UserName, config.RealName, config.UserModes, config.ConnectAtStart));
        Assert.Equal(["/^msg bot hi there", "/wait 2", "/join #cats"], config.CommandsOnConnect);
        Assert.Equal(("2", "4"), (config.Own["send_delay"], config.Own["send_at_once"]));
        Assert.Empty(config.Servers);
        Assert.Contains("-whois isn't needed", Last(t), StringComparison.Ordinal);

        Assert.True(await Type(t, "/network connect Example"));
        Assert.Contains(t.Listener.Take(), s => s.Contains("no server yet", StringComparison.Ordinal));

        Assert.False(await Type(t, "/network add Example"));
        Assert.True(await Type(t, "/network modify -nick bob -noauto Example"));
        config = Named(t, "Example").Config;
        Assert.Equal(("bob", false, "cat"), (config.Nick, config.ConnectAtStart, config.UserName));
        Assert.True(await Type(t, "/network set -network Example quit_message Bye now"));
        Assert.Equal("Bye now", Named(t, "Example").Config.QuitMessage);
        Assert.False(await Type(t, "/network modify -nick bob Exampel"));
        Assert.False(await Type(t, "/network modify -nonsense Example"));
        Assert.True(await Type(t, "/network remove Example"));
        Assert.DoesNotContain(t.App.Networks, n => n.Title == "Example");
    });

    [Fact]
    public void A_login_needs_its_password_which_is_kept_safe() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Assert.False(await Type(t, "/network add -sasl_username ann -sasl_mechanism PLAIN Example irc.example.org"));
        Assert.True(await Type(t, "/network add -sasl_username ann -sasl_password hunter2 -sasl_mechanism SCRAM-SHA-256 Example irc.example.org"));
        var config = Named(t, "Example").Config;
        Assert.Equal((LoginKind.Password, SaslMethod.ScramSha256, "ann"), (config.Login, config.SaslMethod, config.Account));
        Assert.Equal("hunter2", t.App.Secrets.Find(Secrets.Account(config.Id)));
        Assert.False(await Type(t, "/network modify -sasl_mechanism EXTERNAL Example"));
        Assert.True(await Type(t, "/network modify -sasl_mechanism '' Example"));
        Assert.Equal(LoginKind.None, Named(t, "Example").Config.Login);
        Assert.DoesNotContain(t.App.Networks[0].Server.Lines, l => l.Text.Contains("hunter2", StringComparison.Ordinal));
    });

    [Fact]
    public void Servers_belong_to_a_network_in_their_order() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Assert.True(await Type(t, "/network add Example"));
        Assert.True(await Type(t, "/server add -network Example irc.example.org"));
        Assert.True(await Type(t, "/SERVER ADD -4 -network Example irc2.example.org/+7000 hunter2"));
        Assert.True(await Type(t, "/server add Example irc3.example.org 6667 -notls"));
        var config = Named(t, "Example").Config;
        Assert.Equal(["irc.example.org 6697", "irc2.example.org 7000, only IPv4", "irc3.example.org 6667, without encryption"], config.Servers.Select(s => s.Describe(config.UseTls)));
        string? Password(int at) => t.App.Secrets.Find(NetworkEdits.PasswordName(config, config.Servers[at]));
        Assert.Equal((null, "hunter2", null), (Password(0), Password(1), Password(2)));

        // Known by its address, and by its port where that is needed.
        Assert.True(await Type(t, "/server modify -port +7001 irc2.example.org"));
        config = Named(t, "Example").Config;
        Assert.Equal(("irc2.example.org 7001, only IPv4", "hunter2"), (config.Servers[1].Describe(true), Password(1)));
        Assert.False(await Type(t, "/server modify -6 irc9.example.org"));

        // The next one is the first then, with its password.
        Assert.True(await Type(t, "/server remove irc.example.org"));
        config = Named(t, "Example").Config;
        Assert.Equal(("irc2.example.org", 7001, true, 2), (config.Host, config.Port, config.UseTls, config.Servers.Length));
        Assert.Equal("hunter2", t.App.Secrets.Find(Secrets.Server(config.Id)));
        Assert.True(await Type(t, "/server modify irc2.example.org 7001 -"));
        Assert.Null(t.App.Secrets.Find(Secrets.Server(config.Id)));

        Assert.True(await Type(t, "/server list Example"));
        Assert.Contains(t.App.Networks[0].Server.Lines, l => l.Text == "irc3.example.org 6667, without encryption, Example");
        Assert.False(await Type(t, "/server remove Example"));
        Assert.Contains("/network remove", Last(t), StringComparison.Ordinal);
    });

    [Fact]
    public void A_server_alone_makes_a_network() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Assert.True(await Type(t, "/server add ircs://irc.example.org:7000/#cats"));
        var config = Named(t, "irc.example.org").Config;
        Assert.Equal((7000, true, "#cats", false), (config.Port, config.UseTls, config.Channels.Single().Name, config.ConnectAtStart));
        Assert.True(await Type(t, "/server add irc.example.org 7001"));
        Assert.Equal(7001, Named(t, "irc.example.org 7001").Config.Port);
        Assert.False(await Type(t, "/server add irc.example.org 6667"));
        Assert.Contains("-notls", Last(t), StringComparison.Ordinal);
        Assert.False(await Type(t, "/server add -notls_verify irc4.example.org"));
        Assert.False(await Type(t, "/server add -tls_pinned_cert abc irc4.example.org"));
        Assert.False(await Type(t, "/server add -network 'My net'"));
    });

    [Fact]
    public void Another_server_of_a_network_can_be_chosen() => OneThread.Run(async () =>
    {
        using var one = new ScriptedServer();
        using var two = new ScriptedServer();
        await using var t = new TestApp();
        Assert.True(await Type(t, "/network add Example"));
        Assert.True(await Type(t, $"/server add -notls -network Example 127.0.0.1 {one.Config().Port}"));
        Assert.True(await Type(t, $"/server add -notls -network Example 127.0.0.1 {two.Config().Port} hunter2"));
        var network = Named(t, "Example");
        var typing = Type(t, "/connect Example");
        await one.Accept();
        await typing;
        await t.Until(() => network.IsConnected, "connected");
        typing = Type(t, $"/server 127.0.0.1 {two.Config().Port}");
        await two.Accept();
        await typing;
        Assert.Contains("PASS hunter2", two.Received);
        Assert.Equal(1, network.ServerIndex);
    });

    [Fact]
    public void A_dash_after_two_words_still_needs_a_known_option_or_two_dashes()
    {
        var options = System.Collections.Immutable.ImmutableDictionary<string, bool>.Empty;
        var typo = CommandOptions.Read("first second -typo", options);
        Assert.Contains("There is no option -typo", typo.Problem, StringComparison.Ordinal);
        Assert.Contains("--", typo.Problem, StringComparison.Ordinal);
        var literal = CommandOptions.Read("first second -- -typo", options);
        Assert.Null(literal.Problem);
        Assert.Equal(["first", "second", "-typo"], literal.Words);
    }

    [Theory]
    [InlineData("/channel add #a -auto -noauto", "-auto and -noauto")]
    [InlineData("/network add -noauto -auto More irc.example", "-auto and -noauto")]
    [InlineData("/import -connect -noconnect", "-connect and -noconnect")]
    [InlineData("/import -noconnect -connect", "-connect and -noconnect")]
    public void Opposite_choices_leave_networks_and_channels_alone(string text, string options) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Assert.False(await Type(t, text));
        Assert.Contains(options + " can't go together", Last(t), StringComparison.Ordinal);
        Assert.Single(t.App.Networks);
        Assert.Empty(t.Network.Config.Channels);
    });

    [Fact]
    public void A_list_adds_separate_channels_to_the_named_network() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var other = t.App.AddNetwork(new NetworkConfig { Name = "Other", Host = "another.test", Nick = "me" });
        Assert.True(await Type(t, "/channel add #a,b,#c Other -noauto"));
        Assert.Empty(t.Network.Config.Channels);
        Assert.Equal(["#a", "#b", "#c"], other.Config.Channels.Select(c => c.Name));
        Assert.All(other.Config.Channels, c => Assert.False(other.JoinsOnConnect(c)));

        string? Key(string channel) => t.Secrets.Find(Secrets.ChannelKey(other.Config.Id, channel));
        Assert.True(await Type(t, "/channel add #a,#b,#d Other one,,three"));
        Assert.Equal(["#a", "#b", "#c", "#d"], other.Config.Channels.Select(c => c.Name));
        Assert.Equal([true, false, false, true], other.Config.Channels.Select(c => c.HasKey));
        Assert.Equal(("one", null, "three"), (Key("#a"), Key("#b"), Key("#d")));
        Assert.True(await Type(t, "/channel add #a,#d Other ,-"));
        Assert.Equal(("one", null), (Key("#a"), Key("#d")));
        Assert.False(await Type(t, "/channel add #a,#d Other one,two,three"));
        Assert.Contains("more keys than channels", Last(t), StringComparison.Ordinal);
    });

    [Fact]
    public void They_all_answer_in_the_same_way() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        async Task<string> Answer(string text)
        {
            await Type(t, text);
            return Last(t);
        }

        await Type(t, "/network add Example irc.example.org");
        await Type(t, "/channel add #cats Example");
        foreach (var what in new[] { "network", "server", "channel" })
        {
            Assert.True(await Type(t, $"/{what} list -network Example"), what);
            Assert.True(await Type(t, $"/{what} list Example"), what);
            Assert.Equal($"There is no network no-{what}", await Answer($"/{what} list -network no-{what}"));
            Assert.StartsWith($"There is no network not-{what}", await Answer(what == "network" ? "/network remove not-network" : $"/{what} remove -network not-{what} {(what == "server" ? "irc.example.org" : "#cats")}"), StringComparison.Ordinal);
        }

        // Nothing is changed when nothing is said to change.
        Assert.StartsWith("Say what to change", await Answer("/network modify Example"), StringComparison.Ordinal);
        Assert.StartsWith("Say what to change", await Answer("/server modify irc.example.org"), StringComparison.Ordinal);
        Assert.StartsWith("Say what to change", await Answer("/channel modify #cats Example"), StringComparison.Ordinal);
        Assert.Contains("already", await Answer("/network add Example"), StringComparison.Ordinal);
        Assert.Contains("already", await Answer("/server add irc.example.org"), StringComparison.Ordinal);
        Assert.Contains("already", await Answer("/channel add #cats Example"), StringComparison.Ordinal);

        // One that is kept without being joined is joined when it is added.
        await Type(t, "/channel modify -noauto #cats Example");
        Assert.Equal("Changed #cats in Example", await Answer("/channel add #cats Example"));
        Assert.True(Named(t, "Example").JoinsAlways(Named(t, "Example").Config.Channels.Single()));
    });

    [Fact]
    public void A_server_takes_its_password_as_an_option() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        const string Text = "/server add -password hunter2 -network Example irc.example.org";
        Assert.True(Commands.HasSecret(Text));
        Assert.True(await Type(t, Text));
        var id = Named(t, "Example").Config.Id;
        Assert.Equal("hunter2", t.App.Secrets.Find(Secrets.Server(id)));
        Assert.True(await Type(t, "/server modify -password '' irc.example.org"));
        Assert.Null(t.App.Secrets.Find(Secrets.Server(id)));
    });

    [Fact]
    public void What_was_chosen_for_channels_in_a_window_stays() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        await Type(t, "/channel add #cats");
        var changed = t.Network.Config.Copy();
        NetworkEdits.SetJoinsOnConnect(changed, "#cats", false);
        NetworkEdits.Change(t.Network, changed, new Dictionary<string, string>());
        Assert.False(NetworkEdits.JoinsOnConnect(t.Network.Config, "#cats"));

        changed = t.Network.Config.Copy();
        NetworkEdits.SetJoinsOnConnect(changed, "#cats", true);
        NetworkEdits.Change(t.Network, changed, new Dictionary<string, string>());
        Assert.True(NetworkEdits.JoinsOnConnect(t.Network.Config, "#cats"));
    });

    [Fact]
    public void Channels_have_commands_for_their_bots() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");
        Assert.True(await Type(t, $"/channel add -auto -bots '@nobody *!*@bots.test' -botcmd 'msg $0 op hunter2' #cats {t.Network.Title} key"));
        var config = t.Network.Config;
        var channel = config.Channels.Single(c => c.Name == "#cats");
        Assert.Equal((true, "@nobody *!*@bots.test"), (channel.HasKey, channel.Bots));
        Assert.DoesNotContain("hunter2", System.Text.Json.JsonSerializer.Serialize(channel), StringComparison.Ordinal);
        await server.Expect("JOIN #cats key");
        await server.Send(":me!me@here JOIN #cats", ":s 353 me = #cats :me!me@here nobody!n@here helper!h@bots.test", ":s 366 me #cats :End");
        Assert.Equal("PRIVMSG helper :op hunter2", await server.Expect("PRIVMSG"));
        Assert.True(await Type(t, "/channel list"));
        Assert.True(await Type(t, "/channel modify -noauto #cats"));
        Assert.True(config.Conversations.Single(c => c.Name == "#cats").SkipsJoin);
        Assert.True(await Type(t, $"/channel remove #cats {t.Network.Title}"));
        Assert.Equal((ChannelKeeping.ForNow, false, ""), config.Channels.Where(c => c.Name == "#cats").Select(c => (c.Keeping, c.HasKey, c.Bots)).Single());
        Assert.Null(t.App.Secrets.Find(Secrets.ChannelCommand(config.Id, "#cats")));
        Assert.False(await Type(t, "/channel remove #cats"));
        Assert.False(await Type(t, "/channel add #cats Nowhere"));
    });

    [Theory]
    [InlineData("/network add -sasl_password hunter2 Example")]
    [InlineData("/NETWORK ADD -sasl_password hunter2 Example")]
    [InlineData("/network modify -autosendcmd 'msg NickServ identify hunter2' Example")]
    [InlineData("/network add Example irc.example.org 6697 hunter2")]
    [InlineData("/server add irc.example.org 6697 hunter2")]
    [InlineData("/Server Add -network Example irc.example.org:6697 hunter2")]
    [InlineData("/server modify -tls_pass hunter2 irc.example.org")]
    [InlineData("/server connect irc.example.org 6697 hunter2")]
    [InlineData("/channel add #cats Test hunter2")]
    [InlineData("/channel add -botcmd 'msg NickServ identify hunter2' #cats")]
    public void Passwords_in_them_are_known_as_such(string text) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Assert.True(Commands.HasSecret(t.App, t.Network.Server, text));
    });

    [Theory]
    [InlineData("/network add -nick ann Example irc.example.org 6697")]
    [InlineData("/network list")]
    [InlineData("/server add -network Example irc.example.org +6697")]
    [InlineData("/server list")]
    [InlineData("/server next")]
    [InlineData("/channel add -auto #cats Test")]
    public void Nothing_else_is_taken_for_one(string text) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Assert.False(Commands.HasSecret(t.App, t.Network.Server, text));
    });

    [Theory]
    [InlineData("/network mod", "/network modify ")]
    [InlineData("/server modify irc.te", "/server modify irc.test ")]
    [InlineData("/network modify -real", "/network modify -realname ")]
    [InlineData("/server add -net", "/server add -network ")]
    [InlineData("/network add -sasl_mechanism EXT", "/network add -sasl_mechanism EXTERNAL ")]
    public void Tab_knows_words_and_options(string typed, string filled) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var completed = Completion.Start(t.Network.Server, typed, typed.Length);
        completed?.Move(1);
        Assert.Equal(filled, completed?.Text);
    });
}
