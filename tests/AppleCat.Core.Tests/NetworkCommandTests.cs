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

    [Fact]
    public void A_network_is_added_with_everything_and_changed_later() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Assert.True(await Type(t, "/NETWORK ADD -nick ann -alternate_nick ann_ -user cat -realname 'Ann Cat' -usermode +ix -cmdspeed 2 -cmdmax 4 -autosendcmd \"^msg bot hi there; wait 2000; join #cats\" -whois 4 -auto Example"));
        var config = Named(t, "Example").Config;
        Assert.Equal(("ann", "ann_", "cat", "Ann Cat", "+ix", true), (config.Nick, config.OtherNicks.Single(), config.UserName, config.RealName, config.UserModes, config.ConnectAtStart));
        Assert.Equal(["/msg bot hi there", "/wait 2", "/join #cats"], config.CommandsOnConnect);
        Assert.Equal(("2", "4"), (config.Own["send_delay"], config.Own["send_at_once"]));
        Assert.Empty(config.Servers);
        Assert.Contains("-whois isn't needed", Last(t), StringComparison.Ordinal);

        Assert.True(await Type(t, "/network connect Example"));
        Assert.Contains(t.Listener.Take(), s => s.Contains("no server yet", StringComparison.Ordinal));

        Assert.False(await Type(t, "/network add Example"));
        Assert.True(await Type(t, "/network -modify -nick bob -noauto Example"));
        config = Named(t, "Example").Config;
        Assert.Equal(("bob", false, "cat"), (config.Nick, config.ConnectAtStart, config.UserName));
        Assert.True(await Type(t, "/network set -network Example quit_message Bye now"));
        Assert.Equal("Bye now", Named(t, "Example").Config.QuitMessage);
        Assert.False(await Type(t, "/network modify -nick bob Exampel"));
        Assert.False(await Type(t, "/network modify -nonsense Example"));
        Assert.True(await Type(t, "/network -delete Example"));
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
        Assert.True(await Type(t, "/server -add Example irc3.example.org 6667 -notls"));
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
        Assert.DoesNotContain(config.Channels, c => c.Name == "#cats");
        Assert.Null(t.App.Secrets.Find(Secrets.ChannelCommand(config.Id, "#cats")));
        Assert.False(await Type(t, "/channel remove #cats"));
        Assert.False(await Type(t, "/channel add #cats Nowhere"));
    });

    [Theory]
    [InlineData("/network add -sasl_password hunter2 Example")]
    [InlineData("/network -add -sasl_password hunter2 Example")]
    [InlineData("/network modify -autosendcmd 'msg NickServ identify hunter2' Example")]
    [InlineData("/network add Example irc.example.org 6697 hunter2")]
    [InlineData("/server add irc.example.org 6697 hunter2")]
    [InlineData("/server -add -network Example irc.example.org:6697 hunter2")]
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

    [Fact]
    public void Words_with_a_dash_work_in_every_command() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Assert.True(await Type(t, "/alias -add wave /me waves"));
        Assert.Equal("/me waves", t.App.Settings.Aliases["wave"]);
        Assert.True(await Type(t, "/alias -modify wave /me waves at $*"));
        Assert.Equal("/me waves at $*", t.App.Settings.Aliases["wave"]);
        Assert.True(await Type(t, "/alias -list"));
        Assert.True(await Type(t, "/alias -remove wave"));
        Assert.DoesNotContain("wave", t.App.Settings.Aliases.Keys);

        Assert.True(await Type(t, "/filter -add buy now"));
        Assert.Equal(["buy now"], t.App.Preferences.Filters);
        Assert.True(await Type(t, "/filter -remove buy now"));
        Assert.Empty(t.App.Preferences.Filters);
        Assert.True(await Type(t, "/timer -add tea 1 600 /echo tea"));
        Assert.Single(t.App.Timers);
        Assert.True(await Type(t, "/timer -del tea"));
        Assert.Empty(t.App.Timers);
        Assert.True(await Type(t, "/ignore -add spammer"));
        Assert.True(await Type(t, "/ignore -remove spammer"));
        Assert.Empty(t.App.Preferences.Ignored);
        Assert.Empty(t.Network.Config.Ignored);
        Assert.True(await Type(t, "/layout -save Work"));
        Assert.True(await Type(t, "/layout -delete Work"));
        Assert.Empty(t.App.Layouts.Names);
        Assert.True(Commands.HasSecret(t.App, t.Network.Server, "/alias -add in /msg NickServ identify hunter2"));
    });

    [Theory]
    [InlineData("/network -mod", "/network -modify ")]
    [InlineData("/alias -rem", "/alias -remove ")]
    [InlineData("/server modify irc.te", "/server modify irc.test ")]
    [InlineData("/network -modify -real", "/network -modify -realname ")]
    [InlineData("/layout -lo", "/layout -load ")]
    [InlineData("/network add -sasl_mechanism EXT", "/network add -sasl_mechanism EXTERNAL ")]
    public void Tab_knows_them(string typed, string filled) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var completed = Completion.Start(t.Network.Server, typed, typed.Length);
        completed?.Move(1);
        Assert.Equal(filled, completed?.Text);
    });

    [Fact]
    public void A_wizard_knows_what_was_said_already() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Assert.False(await Type(t, "/network add -wizard"));
        Assert.Contains("no wizard", Last(t), StringComparison.Ordinal);

        var draft = NetworkDraft.Read(t.App, "-wizard irc.example.org:+7000", isServer: true);
        Assert.True(draft.IsWizard);
        Assert.Null(draft.Problem);
        Assert.Equal([NetworkField.Address, NetworkField.Port, NetworkField.Encryption], draft.Given.Order());
        Assert.NotNull(draft.WhyNot(NetworkField.Nick, "two words"));
        Assert.Null(draft.WhyNot(NetworkField.Nick, "ann"));
        Assert.DoesNotContain(NetworkField.Nick, draft.Given);
        Assert.Null(draft.Set(NetworkField.Name, "Example"));
        Assert.Null(draft.Set(NetworkField.Nick, "ann"));
        Assert.Null(draft.Set(NetworkField.Channels, "cats, #dogs"));
        Assert.Null(draft.Set(NetworkField.Login, "nickserv"));
        Assert.Null(draft.Set(NetworkField.Password, "hunter2"));
        Assert.Null(draft.Set(NetworkField.ConnectAtStart, "yes"));
        var (filled, secrets) = draft.Filled();
        Assert.Equal(("irc.example.org", 7000, "hunter2"), (filled.Host, filled.Port, secrets[Secrets.Account(filled.Id)]));
        var done = draft.Apply();
        var config = done.Network!.Config;
        Assert.Equal(("Example", "irc.example.org", 7000, "ann", LoginKind.NickServ, true), (config.Name, config.Host, config.Port, config.Nick, config.Login, config.ConnectAtStart));
        Assert.Equal(["#cats", "#dogs"], config.Channels.Select(c => c.Name));
        Assert.Equal([], NetworkDraft.Read(t.App, "-wizard", isServer: false).Given);
    });
}
