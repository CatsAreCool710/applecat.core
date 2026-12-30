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
}
