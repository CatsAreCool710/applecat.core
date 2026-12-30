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
using AppleCat.Irc.Protocol;
using AppleCat.Irc.Session;

namespace AppleCat.Core.Tests;

/// <summary>Commands for what the windows do: networks with their history, bouncers and proxies, accounts, files, exceptions and settings.</summary>
public sealed class WindowCommandTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("applecat-tests-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static Task<bool> Type(TestApp t, string text) => Commands.TypedAsync(t.App, t.App.Networks[0].Server, text);

    private static string Last(TestApp t) => t.App.Networks[0].Server.Lines[^1].Text;

    private static NetworkConfig Named(TestApp t, string name) => t.App.Networks.Single(n => n.Title == name).Config;

    private static string? Completed(Conversation here, string text)
    {
        var completion = Completion.Start(here, text, text.Length);
        completion?.Move(1);
        return completion?.Text.TrimEnd();
    }

    [Fact]
    public void A_layout_name_can_still_begin_with_yes() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Assert.True(await Type(t, "/layout save -- -yes Work"));
        Assert.Equal("-yes Work", Assert.Single(t.App.Layouts.Names));
        Assert.True(await Type(t, "/layout load -yes Work"));
        Assert.True(await Type(t, "/layout remove -yes -yes Work"));
        Assert.Empty(t.App.Layouts.Names);
    });

    [Theory]
    [InlineData("save", "Work")]
    [InlineData("remove", "Night -yes shift")]
    public void Replacing_or_removing_a_layout_takes_a_yes_before_the_name(string verb, string name) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Assert.True(await Type(t, "/layout save " + name));
        var saved = t.App.Settings.Layouts[name];
        var otherCase = name.ToUpperInvariant();
        Assert.False(await Type(t, $"/layout {verb} {otherCase}"));
        Assert.Same(saved, t.App.Settings.Layouts[name]);
        Assert.Contains($"/layout {verb} -yes {otherCase}", Last(t), StringComparison.Ordinal);
        Assert.True(await Type(t, $"/layout {verb} -yes {otherCase}"));
        if (verb == "save")
        {
            Assert.NotSame(saved, t.App.Settings.Layouts[name]);
            Assert.Single(t.App.Settings.Layouts);
        }
        else
        {
            Assert.Empty(t.App.Settings.Layouts);
        }
    });

    [Fact]
    public void A_network_goes_with_its_history_only_when_that_is_said_twice() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        foreach (var name in new[] { "One net", "Two" })
        {
            Assert.True(await Type(t, $"/network add '{name}'"));
            var network = t.App.Networks.Single(n => n.Title == name);
            network.Open("#a", ConversationKind.Channel);
            network.Handle(ModelTests.Said("ann", "hello", "#a", id: name));
        }

        Assert.True(await Type(t, "/network remove Two"));
        Assert.Equal("Removed Two. Its history stays", Last(t));
        Assert.Equal(2, (await t.App.History.ListAsync()).Length);

        Assert.True(await Type(t, "/network remove -history One net"));
        Assert.Contains("1 line from 1 conversation", Last(t), StringComparison.Ordinal);
        Assert.Contains("/network remove -history -yes \"One net\"", Last(t), StringComparison.Ordinal);
        Assert.Contains(t.App.Networks, n => n.Title == "One net");
        Assert.True(await Type(t, "/network remove -history -yes \"One net\""));
        Assert.Equal("Removed One net and its history", Last(t));
        Assert.Single(await t.App.History.ListAsync());
        Assert.False(await Type(t, "/network remove -nonsense One"));
    });

    [Fact]
    public void A_server_can_be_the_first_and_keeps_what_nobody_changed() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Assert.True(await Type(t, "/network add Example irc.example.org"));
        Assert.True(await Type(t, "/server add -network Example -notls irc2.example.org 6667 hunter2"));
        Assert.True(await Type(t, "/server modify -first irc2.example.org"));
        Assert.Contains("It is tried first", Last(t), StringComparison.Ordinal);
        var config = Named(t, "Example");
        Assert.Equal(["irc2.example.org 6667, without encryption", "irc.example.org 6697"], config.Servers.Select(s => s.Describe(config.UseTls)));
        Assert.Equal("hunter2", t.App.Secrets.Find(Secrets.Server(config.Id)));

        Assert.True(await Type(t, "/server add -network Example -first irc3.example.org +7000"));
        Assert.Equal(["irc3.example.org", "irc2.example.org", "irc.example.org"], Named(t, "Example").Servers.Select(s => s.Host));
        Assert.True(await Type(t, "/server modify -4 irc3.example.org"));
        config = Named(t, "Example");
        Assert.Equal("irc3.example.org 7000, only IPv4", config.Servers[0].Describe(config.UseTls));
    });

    [Fact]
    public void A_network_has_a_proxy_and_a_bouncer_with_their_passwords() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Assert.True(await Type(t, "/network add -proxy_address proxy.test -proxy_port 1081 -proxy_kind http -proxy_user ann -proxy_password hunter2 Example irc.example.org"));
        var config = Named(t, "Example");
        Assert.Equal((ProxyUse.On, "proxy.test", 1081, ProxyKind.Http, "ann"), (config.ProxyUse, config.ProxyHost, config.ProxyPort, config.ProxyKind, config.ProxyUser));
        Assert.Equal("hunter2", t.App.Secrets.Find(Secrets.Proxy(config.Id)));
        Assert.True(await Type(t, "/network modify -noproxy Example"));
        Assert.Equal(ProxyUse.Off, Named(t, "Example").ProxyUse);
        Assert.False(await Type(t, "/network add -proxy_password hunter2 Other irc.example.org"));
        Assert.Contains("-proxy_address takes it", Last(t), StringComparison.Ordinal);

        Assert.False(await Type(t, "/network add -bouncer soju -bouncer_user me Home bouncer.test"));
        Assert.Contains("-bouncer_password takes it", Last(t), StringComparison.Ordinal);
        Assert.False(await Type(t, "/network add -bouncer_user me -bouncer_password hunter2 Home bouncer.test"));
        Assert.True(await Type(t, "/network add -bouncer soju -bouncer_user me -bouncer_password hunter2 -bouncer_network libera -device desk Home bouncer.test"));
        config = Named(t, "Home");
        Assert.Equal((BouncerKind.Soju, "me", "libera", "desk"), (config.Bouncer, config.BouncerUser, config.BouncerNetwork, config.Device));
        Assert.Equal("hunter2", t.App.Secrets.Find(Secrets.Bouncer(config.Id)));
        Assert.True(await Type(t, "/network modify -nick bob Home"));
        Assert.True(await Type(t, "/network list Home"));
        Assert.Contains(t.App.Networks[0].Server.Lines, l => l.Text == "Bouncer: soju, user me, network libera, device desk");
        Assert.DoesNotContain(t.App.Networks[0].Server.Lines, l => l.Text.Contains("hunter2", StringComparison.Ordinal));
    });

    [Theory]
    [InlineData("/network add -proxy_password a Example", true)]
    [InlineData("/network modify -bouncer_pass a Example", true)]
    [InlineData("/network register -password a ann", true)]
    [InlineData("/server register -password a ann", true)]
    [InlineData("/network register ann", false)]
    [InlineData("/network verify 123", false)]
    [InlineData("/bouncer add -password a irc.test", true)]
    [InlineData("/bouncer add irc.test 6697 a", true)]
    [InlineData("/bouncer add -name N irc.test", false)]
    [InlineData("/bouncer modify -pass a libera", true)]
    [InlineData("/bouncer modify -nick a libera", false)]
    [InlineData("/bouncer modify -nonsense a libera", true)]
    [InlineData("/bouncer user add ann a", true)]
    public void Passwords_are_known(string text, bool isSecret) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Assert.Equal(isSecret, Commands.HasSecret(t.App, t.Network.Server, text));
    });

    [Fact]
    public void Networks_of_ZNC_are_changed_and_removed() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config();
        (config.Bouncer, config.BouncerUser) = (BouncerKind.Znc, "me");
        await using var t = new TestApp(config) { Server = server };
        await t.App.StartAsync();
        await server.Accept();
        async Task List()
        {
            await server.Expect("PING applecat-networks");
            await server.Send(":*status!znc@znc.in PRIVMSG me :| libera | Yes | copper.libera.chat | me!u@h | 12 |", ":irc.znc.in PONG irc.znc.in applecat-networks");
        }

        await List();
        await t.Until(() => t.Network.BouncerNetworks.Count == 1, "listed by itself");
        var changing = Type(t, "/bouncer modify -nick meow -alternate_nick meow_ -realname 'Ann Cat' -address irc.test -port 6667 -notls libera");
        await List();
        Assert.True(await changing);
        Assert.Equal("ZNC *controlpanel :AddServer $me libera irc.test 6667", await server.Expect("ZNC"));
        Assert.Equal("ZNC *controlpanel :SetNetwork Nick $me libera meow", await server.Expect("ZNC"));
        Assert.Equal("ZNC *controlpanel :SetNetwork AltNick $me libera meow_", await server.Expect("ZNC"));
        Assert.Equal("ZNC *controlpanel :SetNetwork RealName $me libera Ann Cat", await server.Expect("ZNC"));

        Assert.False(await Type(t, "/bouncer modify -name other libera"));
        Assert.False(await Type(t, "/bouncer modify libera"));
        Assert.False(await Type(t, "/bouncer add irc.test"));
        Assert.Contains("-name takes it", Last(t), StringComparison.Ordinal);
        Assert.False(await Type(t, "/bouncer add -name x irc.test 6667"));
        Assert.Contains("add -notls", Last(t), StringComparison.Ordinal);

        var asking = Type(t, "/bouncer remove LIBERA");
        await List();
        Assert.True(await asking);
        Assert.Contains("/bouncer remove -yes libera", Last(t), StringComparison.Ordinal);
        var removing = Type(t, "/bouncer remove -yes libera");
        await List();
        Assert.Equal("ZNC *status :DelNetwork libera", await server.Expect("ZNC"));
        await server.Expect("PING applecat-networks");
        Assert.False(removing.IsCompleted);
        await server.Send(":*status!znc@znc.in PRIVMSG me :No networks", ":irc.znc.in PONG irc.znc.in applecat-networks");
        Assert.True(await removing);
        Assert.Empty(t.Network.BouncerNetworks);

        Assert.True(await Type(t, "/bouncer user remove ann"));
        Assert.Contains("/bouncer user remove -yes ann", Last(t), StringComparison.Ordinal);
        Assert.True(await Type(t, "/bouncer user add -admin ann pa55"));
        Assert.Equal("ZNC *controlpanel :AddUser ann pa55", await server.Expect("ZNC"));
        Assert.Equal("ZNC *controlpanel :Set Admin ann true", await server.Expect("ZNC"));
        Assert.True(await Type(t, "/bouncer channel modify -buffer 200 #a"));
        Assert.Equal("ZNC *status :SetBuffer #a 200", await server.Expect("ZNC"));
        Assert.False(await Type(t, "/bouncer channel modify -relay none #a"));
    });

    [Fact]
    public void What_is_typed_for_soju_has_its_names()
    {
        var (draft, left, _, problem) = BouncerDraft.Read("-name New -address irc.test:7000 -nick meow -realname \"Ann Cat\" -password 'a b' My net", isNew: false);
        Assert.Null(problem);
        Assert.Equal("My net", left);
        Assert.Equal(
            ["host=irc.test", "name=New", "nickname=meow", "pass=a b", "port=7000", "realname=Ann Cat"],
            draft.ForSoju().Select(v => $"{v.Key}={v.Value}").Order(StringComparer.Ordinal));
        Assert.NotNull((draft with { OtherNick = "x" }).WhyNot(isZnc: false, isNew: false));
        Assert.Equal(new BouncerDraft(), BouncerDraft.Read("My net", isNew: false).Draft);
        Assert.Equal(("libera", "irc.libera.chat", true), BouncerDraft.Read("-import libera irc.libera.chat", isNew: true) is var added ? (added.Draft.Name, added.Draft.Address, added.IsWanted) : default);
    }

    [Fact]
    public void An_import_lists_and_takes_only_some() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var path = Path.Combine(_folder, "my settings.conf");
        await File.WriteAllTextAsync(path, """
            servers = (
                { address = "irc.one.example"; chatnet = "One"; port = "6697"; use_tls = "yes"; },
                { address = "irc.two.example"; chatnet = "Two"; port = "6697"; use_tls = "yes"; },
                { address = "irc.oftc.net"; chatnet = "OFTC"; port = "6697"; use_tls = "yes"; }
            );
            chatnets = { One = { type = "IRC"; nick = "ann"; }; Two = { type = "IRC"; nick = "bob"; }; OFTC = { type = "IRC"; }; };
            """, TestContext.Current.CancellationToken);
        Assert.True(await Type(t, "/import -network two " + path));
        Assert.Equal(["Net", "Two"], t.App.Networks.Select(n => n.Title));
        var two = Named(t, "Two");
        Assert.Equal("bob", two.Nick);
        Assert.Null(two.SeenUpTo);

        // A nick of its own already counts, even before the first connection.
        t.App.AddNetwork(CommonNetworks.AddTo(new Settings()).Networks.Single(n => n.Host == "irc.oftc.net"));
        async Task CheckList(string file)
        {
            var lines = t.Network.Server.Lines;
            var before = lines.Count;
            Assert.True(await Type(t, "/import -list " + file));
            var shown = lines.Skip(before).Select(l => l.Text).ToList();
            Assert.Contains(shown, l => l.StartsWith("One, irc.one.example", StringComparison.Ordinal) && !l.Contains("already", StringComparison.Ordinal));
            Assert.Contains(shown, l => l.StartsWith("Two, irc.two.example", StringComparison.Ordinal) && l.EndsWith("in your networks already", StringComparison.Ordinal));
            Assert.Contains(shown, l => l.StartsWith("OFTC, irc.oftc.net", StringComparison.Ordinal) && l.EndsWith("in your networks but not used yet", StringComparison.Ordinal));
            Assert.Equal(["Net", "Two", "OFTC"], t.App.Networks.Select(n => n.Title));
        }

        await CheckList($"\"{path}\"");
        two.SeenUpTo = DateTimeOffset.UtcNow;
        await CheckList(path);
        Assert.True(await Type(t, "/import -network Two " + path));
        Assert.Equal("Two is in your networks already", Last(t));
        Assert.False(await Type(t, "/import -network Three " + path));
        Assert.False(await Type(t, "/import -nonsense " + path));
        var read = Commands.ReadImport("-network \"a b\" -network c d e");
        Assert.Equal(["a b", "c"], read.Names);
        Assert.Equal("d e", read.Path);
    });

    [Fact]
    public void An_account_is_registered_and_verified() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        Assert.False(await Type(t, "/network register -password hunter2 ann"));
        _ = t.Network.ConnectAsync();
        await server.Accept("draft/account-registration");
        await t.Until(() => t.Network.MakesAccounts, "it");
        Assert.False(await Type(t, "/network register ann"));
        Assert.Contains("-password", Last(t), StringComparison.Ordinal);
        Assert.False(await Type(t, "/network verify 123"));

        var registering = Type(t, "/network register -email me@example.org -password hunter2 ann");
        Assert.Equal("REGISTER ann me@example.org hunter2", (await server.Expect("REGISTER")).Replace(" :", " ", StringComparison.Ordinal));
        await server.Send(":s REGISTER VERIFICATION_REQUIRED ann :Look at your mail.");
        Assert.True(await registering);
        Assert.Equal("Look at your mail. Type /network verify and the code you were sent", Last(t));
        Assert.Equal(LoginKind.None, t.Network.Config.Login);

        var verifying = Type(t, "/network verify 12");
        await server.Expect("VERIFY ann 12");
        await server.Send(":s FAIL VERIFY INVALID_CODE ann :Wrong code");
        Assert.False(await verifying);
        verifying = Type(t, "/network verify 123");
        await server.Expect("VERIFY ann 123");
        await server.Send(":s VERIFY SUCCESS ann :Done");
        Assert.True(await verifying);
        Assert.Equal("The account ann is yours, and AppleCat logs in to it from now on", Last(t));
        Assert.Equal(("ann", "hunter2"), (t.Network.Config.Account, t.App.Secrets.Find(Secrets.Account(t.Network.Config.Id))));
        Assert.Null(t.Network.Unverified);
        Assert.DoesNotContain(t.App.Conversations.SelectMany(c => c.Lines), l => l.Text.Contains("hunter2", StringComparison.Ordinal));
    });

    [Fact]
    public void NickServ_registers_only_the_own_nick() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        _ = t.Network.ConnectAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "the network");
        Assert.False(await Type(t, "/network register -password hunter2 ann"));
        Assert.True(await Type(t, "/network register -email me@example.org -password hunter2"));
        Assert.Equal("PRIVMSG NickServ :REGISTER hunter2 me@example.org", await server.Expect("PRIVMSG"));
        Assert.Contains("NickServ answers", Last(t), StringComparison.Ordinal);
    });

    [Fact]
    public void Senders_of_files_are_trusted_one_at_a_time() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Assert.True(await Type(t, "/dcc trust"));
        Assert.StartsWith("No accounts", Last(t), StringComparison.Ordinal);
        Assert.True(await Type(t, "/dcc trust ann"));
        Assert.True(await Type(t, "/dcc trust bob"));
        Assert.True(await Type(t, "/dcc trust ANN"));
        Assert.Equal(["bob", "ANN"], t.Network.Config.TrustedSenders);
        Assert.True(await Type(t, "/dcc trust"));
        Assert.EndsWith("from bob and ANN", Last(t), StringComparison.Ordinal);
        Assert.True(await Type(t, "/dcc trust -remove Bob"));
        Assert.Equal(["ANN"], t.Network.Config.TrustedSenders);
        Assert.False(await Type(t, "/dcc trust -remove bob"));
        Assert.False(await Type(t, "/dcc trust -remove"));
    });

    [Fact]
    public void Settings_of_scripts_are_among_those_of_a_conversation() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: _folder);
        Directory.CreateDirectory(t.App.Extensions.ScriptFolder);
        await File.WriteAllTextAsync(Path.Combine(t.App.Extensions.ScriptFolder, "tester.js"), """
            applecat.conversationSetting("greets", { about: "Greet here", default: false });
            applecat.conversationSetting("size", { about: "How big", default: 3, least: 1, most: 9 });
            """, TestContext.Current.CancellationToken);
        Assert.Null(t.App.Extensions.Load("tester", isPlugin: false));
        var its = t.App.Extensions.Loaded.Single();
        var here = t.Network.OpenChat("ann");
        string Now(string name) => its.Read(its.SettingsOf(here).Single(s => s.Name == name), here);

        Assert.True(await Commands.TypedAsync(t.App, here, "/chanset tester.size 5"));
        Assert.True(await Commands.TypedAsync(t.App, here, "/chanset tester.greets toggle"));
        Assert.Equal(("5", "on"), (Now("size"), Now("greets")));
        Assert.False(await Commands.TypedAsync(t.App, here, "/chanset tester.size 12"));
        Assert.True(await Commands.TypedAsync(t.App, here, "/chanset -default tester.size"));
        Assert.Equal("3", Now("size"));
        Assert.DoesNotContain("tester.size", here.Config!.Added.Keys);
        Assert.True(await Commands.TypedAsync(t.App, here, "/chanset -default log"));
        Assert.Null(here.Config.Logs);
        Assert.False(await Commands.TypedAsync(t.App, here, "/chanset -default filters"));
        Assert.True(await Commands.TypedAsync(t.App, here, "/chanset tester"));
        Assert.Contains(here.Lines, l => l.Text.Contains("tester.greets", StringComparison.Ordinal) && l.Text.Contains("on", StringComparison.Ordinal));
        Assert.Equal("/chanset tester.size", Completed(here, "/chanset tester.si"));
        Assert.Equal("/chanset -default tester.size", Completed(here, "/chanset -default tester.s"));
        Assert.Equal("/chanset tester.greets on", Completed(here, "/chanset tester.greets o"));
    });

    [Theory]
    [InlineData("/exceptions add ann", "MODE #a +e *!*@host.test")]
    [InlineData("/invites add -nick #a bob", "MODE #a +I bob!*@*")]
    [InlineData("/exceptions remove *!*@x", "MODE #a -e *!*@x")]
    [InlineData("/invites", "MODE #a +I")]
    [InlineData("/exceptions list #a", "MODE #a +e")]
    [InlineData("/kick ann,bob go now", "KICK #a ann :go now", "KICK #a bob :go now")]
    [InlineData("/kick ann, bob go", "KICK #a ann go", "KICK #a bob go")]
    [InlineData("/kickban -nick ann,bob go", "MODE #a +bb ann!*@* bob!*@*", "KICK #a ann go", "KICK #a bob go")]
    public void Exceptions_and_kicks_reach_the_server(string typed, params string[] sent) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config("#a")) { Server = server };
        await t.App.StartAsync();
        await server.Accept();
        await server.Send(":me!u@h JOIN #a", ":ann!u@host.test JOIN #a");
        await t.Until(() => t.Network.Find("#a")?.FindPerson("ann") is not null, "ann");
        var typing = Commands.TypedAsync(t.App, t.Conversation("#a"), typed);
        foreach (var line in sent)
        {
            Assert.Equal(line.Replace(" :", " ", StringComparison.Ordinal), (await server.Expect(line.Split(' ')[0] + " #a " + line.Split(' ')[2])).Replace(" :", " ", StringComparison.Ordinal));
        }

        if (!typed.Contains("list", StringComparison.Ordinal) && typed != "/invites")
        {
            Assert.True(await typing, string.Join('|', t.Listener.Said));
        }
    });

    [Theory]
    [InlineData("/network add -bouncer_p", "/network add -bouncer_password")]
    [InlineData("/network add -bouncer so", "/network add -bouncer soju")]
    [InlineData("/network modify -proxy_kind ht", "/network modify -proxy_kind http")]
    [InlineData("/network remove -h", "/network remove -history")]
    [InlineData("/network remove -history N", "/network remove -history Net")]
    [InlineData("/network reg", "/network register")]
    [InlineData("/network register -e", "/network register -email")]
    [InlineData("/server modify -fi", "/server modify -first")]
    [InlineData("/bouncer mod", "/bouncer modify")]
    [InlineData("/bouncer add -im", "/bouncer add -import")]
    [InlineData("/bouncer modify -alt", "/bouncer modify -alternate_nick")]
    [InlineData("/bouncer channel mod", "/bouncer channel modify")]
    [InlineData("/bouncer channel modify -rel", "/bouncer channel modify -relay")]
    [InlineData("/bouncer channel modify -relay high", "/bouncer channel modify -relay highlight")]
    [InlineData("/bouncer user add -a", "/bouncer user add -admin")]
    [InlineData("/import -l", "/import -list")]
    [InlineData("/dcc tr", "/dcc trust")]
    [InlineData("/dcc trust -r", "/dcc trust -remove")]
    [InlineData("/exceptions re", "/exceptions remove")]
    [InlineData("/invites add -ho", "/invites add -host")]
    public void Tab_knows_the_words(string typed, string completed) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Assert.Equal(completed, Completed(t.Network.Server, typed));
    });
}
