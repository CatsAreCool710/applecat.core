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

using AppleCat.Irc.Sasl;

namespace AppleCat.Core.Tests;

public class LoginOfferTests
{
    /// <summary>A program whose user gives these answers.</summary>
    private sealed class Asked(params string[]? answers) : IClientActions
    {
        public List<Question> Questions { get; } = [];

        public IReadOnlyList<ClientAction> Actions => [];

        public string Input { get; set; } = "";

        public string? Bind(string action, string? keys) => null;

        public Task<IReadOnlyList<string>?> AskAsync(Question question)
        {
            Questions.Add(question);
            return Task.FromResult<IReadOnlyList<string>?>(answers);
        }
    }

    private const string Asks = ":NickServ!s@services NOTICE me :This nickname is registered. Please identify via /msg NickServ identify <password>";

    [Theory]
    [InlineData("on")]
    [InlineData("off")]
    public void NickServ_asks_and_so_does_AppleCat_once(string keeps) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        var client = new Asked("hunter2", keeps);
        t.App.Client = client;
        _ = t.Network.ConnectAsync();
        await server.Accept();
        await server.Send(Asks);
        Assert.Equal("PRIVMSG NickServ :IDENTIFY hunter2", await server.Expect("PRIVMSG"));

        // Only what worked is kept.
        Assert.Equal((LoginKind.None, null), (t.Network.Config.Login, t.Secrets.Find(Secrets.Account(t.Network.Config.Id))));
        await server.Send(Asks, ":NickServ!s@services NOTICE me :You are now identified for me.", ":s NOTICE me :end");
        await t.Until(() => t.Network.Server.Lines.Any(l => l.PlainText.EndsWith("end", StringComparison.Ordinal)), "the end");
        var question = Assert.Single(client.Questions);
        Assert.Contains("s@services", question.Text, StringComparison.Ordinal);
        Assert.Equal(keeps == "on" ? LoginKind.NickServ : LoginKind.None, t.Network.Config.Login);
        Assert.Equal(keeps == "on" ? "hunter2" : null, t.Secrets.Find(Secrets.Account(t.Network.Config.Id)));
    });

    [Fact]
    public void Nothing_is_asked_when_it_is_turned_off() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        var client = new Asked("hunter2", "on");
        t.App.Client = client;
        t.App.Preferences.OffersLogin = false;
        _ = t.Network.ConnectAsync();
        await server.Accept();
        await server.Send(Asks, ":s NOTICE me :end");
        await t.Until(() => t.Network.Server.Lines.Any(l => l.PlainText.EndsWith("end", StringComparison.Ordinal)), "the end");
        Assert.Empty(client.Questions);
    });

    [Fact]
    public void QuakeNet_gets_a_proof_and_not_the_password() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config();
        (config.Login, config.Account) = (LoginKind.NickServ, "fishking");
        await using var t = new TestApp(config) { Server = server };
        t.Secrets.Keep(Secrets.Account(config.Id), "iLOVEfish12345");
        _ = t.Network.ConnectAsync();
        await server.Accept();
        await server.Expect("PRIVMSG NickServ :IDENTIFY");
        await server.Send(":s 005 me NETWORK=QuakeNet :ok");
        await t.Until(() => t.Network.Rules.NetworkName == "QuakeNet", "its name");
        _ = t.Network.LogInAsync();
        await server.Expect("PRIVMSG Q@CServe.quakenet.org CHALLENGE");
        const string Challenge = "3afabede5c2859fd821e315f889d9a6c";
        await server.Send($":Q!TheQBot@elsewhere NOTICE me :CHALLENGE {Challenge} HMAC-SHA-256", $":Q!TheQBot@CServe.quakenet.org NOTICE me :CHALLENGE {Challenge} HMAC-MD5 HMAC-SHA-256 LEGACY-MD5");
        var answer = await server.Expect("PRIVMSG Q@CServe.quakenet.org :CHALLENGEAUTH");
        await server.Rest(t);
        Assert.EndsWith($"CHALLENGEAUTH fishking {ChallengeAuth.Answer("fishking", "iLOVEfish12345", Challenge)} HMAC-SHA-256", answer, StringComparison.Ordinal);
        Assert.Single(server.Received, l => l.Contains("CHALLENGEAUTH", StringComparison.Ordinal));
    });

    [Fact]
    public void The_server_holds_back_those_who_are_ignored() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        t.App.Preferences.IgnoresOnServer = true;
        t.Network.SetIgnored("bob", true);
        _ = t.Network.ConnectAsync();
        await server.Accept();
        await server.Send(":s 005 me SILENCE=3 :ok");
        await t.Until(() => t.Network.Rules.Tokens.ContainsKey("SILENCE"), "SILENCE");
        t.Network.SetIgnored("*!*@spam.example", true);
        t.Network.SetIgnored("ann", true, "JOINS");
        t.Network.SetIgnored("#cats", true);
        Assert.Equal("SILENCE +bob!*@*", await server.Expect("SILENCE"));
        Assert.Equal("SILENCE +*!*@spam.example", await server.Expect("SILENCE"));
        t.Network.SetIgnored("bob", false);
        Assert.Equal("SILENCE -bob!*@*", await server.Expect("SILENCE"));
        t.App.Preferences.IgnoresOnServer = false;
        t.App.ApplyPreferences();
        Assert.Equal("SILENCE -*!*@spam.example", await server.Expect("SILENCE"));
    });

    [Fact]
    public void They_are_held_back_again_when_the_bouncer_comes_back_to_its_network() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var t = new TestApp(server.Config(), clock: clock) { Server = server };
        t.App.Preferences.IgnoresOnServer = true;
        t.Network.SetIgnored("bob", true);
        _ = t.Network.ConnectAsync();
        await server.Accept();
        await server.Send(":s 005 me SILENCE=3 :ok");
        await t.Until(() => t.Network.Rules.Tokens.ContainsKey("SILENCE"), "SILENCE");
        t.Network.SetIgnored("eve", true);
        await server.Expect("SILENCE +eve");
        await server.Send(":other 001 me :Welcome", ":other 005 me SILENCE=3 :ok", ":other 376 me :End", ":other NOTICE me :here again");
        await t.Until(() => t.Network.Server.Lines.Any(l => l.Text.Contains("here again", StringComparison.Ordinal)), "back");
        clock.Advance(TimeSpan.FromSeconds(6));
        t.App.Tick();
        await server.Expect("SILENCE +bob!*@*");
        await server.Expect("SILENCE +eve!*@*");
    });

    [Theory]
    [InlineData(":s 718 me ann a@h.example :is messaging you, and you are umode +g.")]
    [InlineData(":s 718 me ann[a@h.example] :is messaging you, and you are umode +g.")]
    public void Someone_who_has_to_be_accepted_is_told(string line) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        _ = t.Network.ConnectAsync();
        await server.Accept();
        await server.Send(line);
        const string Told = "ann wants to write to you, but you only get messages from people you accept. To let them: /accept ann";
        await t.Until(() => t.Network.Server.Lines.Any(l => l.Text == Told), "told");
        Assert.Contains(t.Listener.Said, s => s.EndsWith(Told, StringComparison.Ordinal));
        t.Network.SetIgnored("*!*@h.example", true);
        await server.Send(line.Replace("ann", "eve", StringComparison.Ordinal), ":s NOTICE me :after");
        await t.Until(() => t.Network.Server.Lines.Any(l => l.Text.Contains("after", StringComparison.Ordinal)), "after");
        Assert.DoesNotContain(t.Network.Server.Lines, l => l.Text.Contains("eve", StringComparison.Ordinal));
    });

    [Fact]
    public void People_who_want_it_see_what_was_read() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        t.App.Preferences.SendsReadReceipts = true;
        _ = t.Network.ConnectAsync();
        await server.Accept("message-tags echo-message");
        await server.Send("@msgid=m1 :bob!b@h PRIVMSG me :hello");
        await t.Until(() => t.Network.Find("bob")?.Lines.Any(l => l.MessageId == "m1") == true, "hello");
        t.App.Tick();
        t.App.Current = t.Conversation("bob");
        t.App.Tick();
        t.App.Tick();
        Assert.Equal("@+hexdroid.org/read=m1 TAGMSG bob", await server.Expect("@+hexdroid"));
        await server.Send("@msgid=m2 :me!u@h PRIVMSG bob :hi", "@msgid=m3 :me!u@h PRIVMSG bob :there");
        await t.Until(() => t.Conversation("bob").Find("m3") is not null, "there");
        await server.Send("@+hexdroid.org/read=m2 :bob!b@h TAGMSG me");
        await t.Until(() => t.Conversation("bob").Find("m2")!.IsRead, "read");
        Assert.EndsWith(", read", t.Conversation("bob").Find("m2")!.Listed, StringComparison.Ordinal);
        await server.Send("@+hexdroid.org/read=m3 :bob!b@h TAGMSG me");
        await t.Until(() => t.Conversation("bob").Find("m3")!.IsRead, "read");
        Assert.False(t.Conversation("bob").Find("m2")!.IsRead);
        Assert.Single(await server.Rest(t), l => l.Contains("/read", StringComparison.Ordinal));
    });

    [Fact]
    public void People_say_things_about_themselves() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        _ = t.Network.ConnectAsync();
        await server.Accept("batch draft/metadata-2");
        await server.Expect("METADATA * SUB");
        await server.Send(":s 761 me bob pronouns * :he/him", ":s 761 me bob strange * :x", ":s 761 me me status * :Fishing");
        await t.Until(() => t.Network.Profiles.Of("me").Count == 1, "mine");
        Assert.Equal(["Pronouns: he/him"], t.Network.Profiles.Of("BOB").Select(p => $"{p.Detail.Title}: {p.Value}"));
        await Commands.TypedAsync(t.App, t.Network.Server, "/profile pronouns they/them");
        Assert.Equal("METADATA * SET pronouns they/them", await server.Expect("METADATA"));
        await Commands.TypedAsync(t.App, t.Network.Server, "/profile -clear status");
        Assert.Equal("METADATA * SET status", await server.Expect("METADATA"));
        t.Listener.Take();
        await Commands.TypedAsync(t.App, t.Network.Server, "/profile color red");
        Assert.Contains("A color is six characters", string.Join(" ", t.Listener.Said), StringComparison.Ordinal);

        // All at once: only what changed is sent.
        t.App.Client = new Asked("", "", "Fishing", "", "https://ann.example", "", "");
        await Commands.TypedAsync(t.App, t.Network.Server, "/profile");
        Assert.Equal("METADATA * SET homepage https://ann.example", await server.Expect("METADATA"));
        Assert.Contains(t.Network.Server.Lines, l => l.Text == "Profile sent");
        await server.Send(":bob!b@h NICK robert");
        await t.Until(() => t.Network.Profiles.Of("robert").Count == 1, "his new nick");
    });
}
