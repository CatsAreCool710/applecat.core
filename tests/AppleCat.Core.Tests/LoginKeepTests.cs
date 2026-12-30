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
using Microsoft.Extensions.Time.Testing;

namespace AppleCat.Core.Tests;

/// <summary>A login that the user types or makes is kept once it worked, in the best way that the server has, and is used from then on.</summary>
public class LoginKeepTests
{
    /// <summary>A program whose user answers when the test says so.</summary>
    private sealed class Asked : IClientActions
    {
        public List<Question> Questions { get; } = [];

        public TaskCompletionSource<IReadOnlyList<string>?> Answer { get; private set; } = new();

        public IReadOnlyList<ClientAction> Actions => [];

        public string Input { get; set; } = "";

        public string? Bind(string action, string? keys) => null;

        public Task<IReadOnlyList<string>?> AskAsync(Question question)
        {
            Questions.Add(question);
            Answer = new();
            return Answer.Task;
        }
    }

    private const string Asks = ":NickServ!s@services NOTICE me :This nickname is registered. Please identify via /msg NickServ identify <password>";

    private static async Task<(TestApp App, Asked Client)> Connect(ScriptedServer server, NetworkConfig config, FakeTimeProvider? clock = null, string capabilities = "")
    {
        var client = new Asked();
        var t = new TestApp(config, clock: clock) { Server = server };
        t.App.Client = client;
        _ = t.Network.ConnectAsync();
        await server.Accept(capabilities);
        await t.Until(() => t.Listener.Said.Contains("Net: Connected"), "connected");
        return (t, client);
    }

    private static async Task Mark(ScriptedServer server, TestApp t, params string[] lines)
    {
        var mark = "mark" + Guid.NewGuid().ToString("N");
        await server.Send([.. lines, $":s NOTICE me :{mark}"]);
        await t.Until(() => t.Network.Server.Lines.Any(l => l.Text == mark), "all of it");
    }

    private static (LoginKind, string, string?) Kept(TestApp t) => (t.Network.Config.Login, t.Network.Config.Account, t.Secrets.Find(Secrets.Account(t.Network.Config.Id)));

    [Fact]
    public void The_nick_that_the_question_named_is_the_one() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var (t, client) = await Connect(server, server.Config());
        await using (t)
        {
            await Mark(server, t, Asks, ":me!u@h NICK Guest123");
            Assert.Contains("the nick me belongs", Assert.Single(client.Questions).Text, StringComparison.Ordinal);
            client.Answer.SetResult(["hunter2", "on"]);
            Assert.Equal("PRIVMSG NickServ :IDENTIFY me hunter2", await server.Expect("PRIVMSG"));
            await server.Send(":s 900 Guest123 Guest123!u@h me :You are now logged in as me");
            await t.Until(() => t.Network.HasLogin, "kept");
            Assert.Equal((LoginKind.NickServ, "me", "hunter2"), Kept(t));
        }
    });

    [Fact]
    public void A_refused_password_is_not_kept_and_the_question_comes_again() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var (t, client) = await Connect(server, server.Config());
        await using (t)
        {
            await Mark(server, t, Asks);
            client.Answer.SetResult(["wrong", "on"]);
            await server.Expect("PRIVMSG NickServ :IDENTIFY wrong");
            await Mark(server, t, Asks);
            Assert.Single(client.Questions);

            // Only the one that was asked can say so.
            await Mark(server, t, ":NickServ!x@elsewhere NOTICE me :Invalid password for me.", Asks);
            Assert.Single(client.Questions);
            await Mark(server, t, ":NickServ!s@services NOTICE me :Invalid password for me.");
            Assert.Contains(t.Listener.Said, s => s.Contains("NickServ didn't take the password, so it isn't kept", StringComparison.Ordinal));
            Assert.Equal((LoginKind.None, "", null), Kept(t));

            await Mark(server, t, Asks);
            Assert.Equal(2, client.Questions.Count);
            client.Answer.SetResult(["hunter2", "on"]);
            await server.Expect("PRIVMSG NickServ :IDENTIFY hunter2");
            await Mark(server, t, ":NickServ!s@services NOTICE me :You are now identified for me.");
            Assert.Equal((LoginKind.NickServ, "me", "hunter2"), Kept(t));
        }
    });

    [Fact]
    public void Another_login_meanwhile_is_not_taken_for_it() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var (t, client) = await Connect(server, server.Config());
        await using (t)
        {
            await Mark(server, t, Asks);
            client.Answer.SetResult(["wrong", "on"]);
            await server.Expect("PRIVMSG NickServ :IDENTIFY wrong");
            await Commands.TypedAsync(t.App, t.Network.Server, "/msg NickServ IDENTIFY hunter2");
            await server.Expect("PRIVMSG NickServ :IDENTIFY hunter2");
            await Mark(server, t, ":s 900 me me!u@h me :You are now logged in as me", ":NickServ!s@services NOTICE me :You are now identified for me.");
            Assert.Equal((LoginKind.None, "", null), Kept(t));
        }
    });

    [Fact]
    public void When_NickServ_says_nothing_that_is_told() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var (t, client) = await Connect(server, server.Config(), clock);
        await using (t)
        {
            await Mark(server, t, Asks);
            client.Answer.SetResult(["hunter2", "on"]);
            await server.Expect("PRIVMSG NickServ :IDENTIFY hunter2");
            await Mark(server, t, ":NickServ!s@services NOTICE me :Hm.");
            clock.Advance(TimeSpan.FromSeconds(31));
            await t.Until(() => t.Listener.Said.Exists(s => s.Contains("so it isn't kept", StringComparison.Ordinal)), "told");
            Assert.Equal((LoginKind.None, "", null), Kept(t));
        }
    });

    [Fact]
    public void What_was_kept_is_used_when_the_connection_comes_back() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var (t, client) = await Connect(server, server.Config());
        await using (t)
        {
            await Mark(server, t, Asks);
            client.Answer.SetResult(["hunter2", "on"]);
            await server.Expect("PRIVMSG NickServ :IDENTIFY hunter2");
            await Mark(server, t, ":NickServ!s@services NOTICE me :You are now identified for me.");
            server.Hang();
            await t.Until(() => t.Network.State == ConnectionState.WaitingToReconnect, "lost");
            t.Network.CheckNow();
            await server.Accept();
            Assert.Contains("hunter2", await server.Expect("PRIVMSG NickServ"), StringComparison.Ordinal);
        }
    });

    [Theory]
    [InlineData("sasl=PLAIN,EXTERNAL", LoginKind.Password)]
    [InlineData("sasl=SCRAM-SHA-256", LoginKind.Password)]
    [InlineData("sasl", LoginKind.Password)]
    [InlineData("sasl=EXTERNAL", LoginKind.NickServ)]
    [InlineData("sasl=EXTERNAL,XPLAIN", LoginKind.NickServ)]
    [InlineData("batch", LoginKind.NickServ)]
    public void Sasl_is_used_where_the_server_offers_it(string offered, LoginKind login) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var (t, client) = await Connect(server, server.SecureConfig());
        await using (t)
        {
            await Mark(server, t, ":s CAP me NEW :" + offered, Asks);
            Assert.DoesNotContain("isn't encrypted", Assert.Single(client.Questions).Text, StringComparison.Ordinal);
            client.Answer.SetResult(["hunter2", "on"]);
            await server.Expect("PRIVMSG NickServ :IDENTIFY hunter2");
            await Mark(server, t, ":s 900 me me!u@h me :You are now logged in as me");
            Assert.Equal((login, "me", "hunter2"), Kept(t));
        }
    });

    [Theory]
    [InlineData("sasl=PLAIN", LoginKind.Password)]
    [InlineData("sasl=EXTERNAL", LoginKind.NickServ)]
    public void An_account_that_was_just_made_logs_in_that_way_too(string offered, LoginKind login) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var (t, _) = await Connect(server, server.SecureConfig(), capabilities: "draft/account-registration");
        await using (t)
        {
            await Mark(server, t, ":s CAP me NEW :" + offered);
            var making = t.Network.RegisterAsync("me", "", "hunter2");
            await server.Expect("REGISTER");
            await server.Send(":s REGISTER SUCCESS me :Account made");
            Assert.True((await making).IsDone);
            Assert.Equal((login, "me", "hunter2"), Kept(t));
            server.Hang();
            await t.Until(() => t.Network.State == ConnectionState.WaitingToReconnect, "lost");
            t.Network.CheckNow();
            await server.Accept(login == LoginKind.Password ? "sasl draft/account-registration" : "draft/account-registration");
            if (login == LoginKind.Password)
            {
                Assert.Equal("me me hunter2", server.Login);
            }
            else
            {
                Assert.Contains("hunter2", await server.Expect("PRIVMSG NickServ"), StringComparison.Ordinal);
            }
        }
    });

    [Fact]
    public void Without_encryption_the_question_says_so() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var (t, client) = await Connect(server, server.Config());
        await using (t)
        {
            await Mark(server, t, ":s CAP me NEW :sasl=PLAIN", Asks);
            Assert.Contains("This connection isn't encrypted, so others can read the password on its way", Assert.Single(client.Questions).Text, StringComparison.Ordinal);
        }
    });

    [Fact]
    public void Nothing_is_asked_on_a_server_with_less_encryption_than_wanted() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config();
        (config.OtherServers, config.Port, config.UseTls) = ([$"127.0.0.1 {config.Port} -notls"], 1, true);
        var client = new Asked();
        await using var t = new TestApp(config) { Server = server };
        t.App.Client = client;
        _ = t.Network.ConnectAsync(1);
        await server.Accept();
        await Mark(server, t, Asks);
        Assert.Empty(client.Questions);
    });

    [Theory]
    [InlineData("me", "me", "IDENTIFY me hunter2")]
    [InlineData("ann", "me", "IDENTIFY ann hunter2")]
    [InlineData("me", "me_", "IDENTIFY me hunter2")]
    [InlineData("", "me", "IDENTIFY hunter2")]
    [InlineData("", "me_", "IDENTIFY me hunter2")]
    public void The_account_is_named_whatever_nick_the_server_gives(string account, string nick, string told) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config();
        (config.Login, config.Account) = (LoginKind.NickServ, account);
        await using var t = new TestApp(config) { Server = server };
        t.Secrets.Keep(Secrets.Account(config.Id), "hunter2");
        _ = t.Network.ConnectAsync();
        await server.Accept(nick: nick);
        Assert.Equal("PRIVMSG NickServ :" + told, account.Length == 0 && nick != "me" ? await server.Expect("PRIVMSG NickServ :IDENTIFY me") : await server.Expect("PRIVMSG"));
    });

    [Fact]
    public void Coming_back_with_another_nick_the_account_is_named_too() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config();
        (config.Login, config.Account) = (LoginKind.NickServ, "me");
        await using var t = new TestApp(config) { Server = server };
        t.Secrets.Keep(Secrets.Account(config.Id), "hunter2");
        _ = t.Network.ConnectAsync();
        await server.Accept();
        await server.Expect("PRIVMSG NickServ");
        await Mark(server, t, ":me!u@h NICK me|away");
        server.Hang();
        await t.Until(() => t.Network.State == ConnectionState.WaitingToReconnect, "lost");
        t.Network.CheckNow();
        await server.Accept(nick: "me|away");
        Assert.Equal("PRIVMSG NickServ :IDENTIFY me hunter2", await server.Expect("PRIVMSG"));
    });

    [Fact]
    public void A_NickServ_that_only_knows_the_password_gets_it_once_that_way() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config();
        (config.Login, config.Account) = (LoginKind.NickServ, "me");
        await using var t = new TestApp(config) { Server = server };
        t.Secrets.Keep(Secrets.Account(config.Id), "hunter2");
        _ = t.Network.ConnectAsync();
        await server.Accept();
        await server.Expect("PRIVMSG NickServ :IDENTIFY me hunter2");
        await server.Send(":NickServ!s@services NOTICE me :Password incorrect.");
        Assert.Equal("PRIVMSG NickServ :IDENTIFY hunter2", await server.Expect("PRIVMSG"));
        await Mark(server, t, ":NickServ!s@services NOTICE me :Password incorrect.");
        await Commands.TypedAsync(t.App, t.Network.Server, "/raw END");
        await server.Expect("END");
        Assert.Equal(2, server.Received.Count(l => l.StartsWith("PRIVMSG", StringComparison.Ordinal)));
    });

    [Theory]
    [InlineData("me", true)]
    [InlineData("me_", false)]
    public void Where_only_the_password_is_known_it_waits_for_the_nick(string nick, bool isSent) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config();
        await using var t = new TestApp(config) { Server = server };
        _ = t.Network.ConnectAsync();
        await server.Accept(nick: nick);
        await t.Until(() => t.Listener.Said.Contains("Net: Connected"), "connected");

        // The connection stays the one to this computer. Only what the core does once it is ready runs under that name, and nothing else in between.
        t.Secrets.Keep(Secrets.Account(config.Id), "hunter2");
        (config.Login, config.Account, config.Host) = (LoginKind.NickServ, "me", "irc.geekshed.net");
        var onConnect = t.Network.BuildSettings(null).CommandsOnConnect;
        t.Network.Handle(new Irc.Session.ReadyEvent());
        config.Host = "127.0.0.1";
        Assert.Empty(onConnect);
        await Commands.TypedAsync(t.App, t.Network.Server, "/raw END");
        await server.Expect("END");
        Assert.Equal(isSent, server.Received.Contains("PRIVMSG NickServ :IDENTIFY hunter2"));
        Assert.Equal(!isSent, t.Listener.Said.Exists(s => s.Contains("NickServ here only takes the password of the nick that you have, and that is me_", StringComparison.Ordinal)));
    });

    [Fact]
    public void A_command_of_ones_own_stays_as_it_is() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(new NetworkConfig { Name = "Net", Host = "irc.geekshed.net", Nick = "me", Login = LoginKind.NickServ, Account = "ann", NickServCommand = "AUTH $nick $account $password" });
        t.Secrets.Keep(Secrets.Account(t.Network.Config.Id), "hunter2");
        Assert.Equal(["PRIVMSG NickServ :AUTH me ann hunter2"], t.Network.BuildSettings(null).CommandsOnConnect);
    });

    [Theory]
    [InlineData("INVALID_PASSWORD me")]
    [InlineData("INVALID_PASSWORD")]
    [InlineData("invalid_username ME")]
    [InlineData("WEAK_PASSWORD *")]
    public void A_refused_account_is_answered_at_once(string problem) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var (t, _) = await Connect(server, server.Config(), capabilities: "draft/account-registration");
        await using (t)
        {
            var making = t.Network.RegisterAsync("me", "", "hunter2");
            await server.Expect("REGISTER");

            // About something else, with a word that is used for accounts too.
            await Mark(server, t, ":s FAIL JOIN TEMPORARILY_UNAVAILABLE #cats :Channel busy", ":s FAIL MONITOR INVALID_PARAMS bob :No");
            Assert.False(making.IsCompleted);
            await server.Send($":s FAIL REGISTER {problem} :Not this one");
            Assert.Equal(new AccountAnswer(false, false, "Not this one"), await making);

            making = t.Network.RegisterAsync("me", "me@example.org", "hunter2");
            await server.Expect("REGISTER");
            await server.Send(":s REGISTER VERIFICATION_REQUIRED me :Look at your mail");
            Assert.True((await making).NeedsCode);
            var finishing = t.Network.FinishAccountAsync("1");
            await server.Expect("VERIFY");
            await server.Send(":s FAIL VERIFY invalid_code me :Wrong code");
            Assert.Equal(new AccountAnswer(false, true, "Wrong code"), await finishing);
            finishing = t.Network.FinishAccountAsync("2");
            await server.Expect("VERIFY");
            await Mark(server, t, ":s FAIL JOIN TEMPORARILY_UNAVAILABLE #cats :Channel busy");
            await server.Send(":s VERIFY SUCCESS me :Done");
            Assert.True((await finishing).IsDone);
            Assert.Equal("hunter2", Kept(t).Item3);
        }
    });
}
