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

using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using AppleCat.Core;
using AppleCat.Irc.Protocol;
using AppleCat.Irc.Session;
using Microsoft.Extensions.Time.Testing;

namespace AppleCat.Core.Tests;

/// <summary>Passwords, certificates and memory: what stays private, and what a server can't do.</summary>
public sealed class CarefulTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "applecat-tests-" + Guid.NewGuid().ToString("N"));

    public CarefulTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static Task<bool> Type(TestApp t, string text) => Commands.TypedAsync(t.App, t.App.Current ?? t.Network.Server, text);

    // ---- BitlBee.

    [Fact]
    public void What_BitlBee_is_told_is_kept_without_its_password() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using (var history = new HistoryStore(Path.Combine(_folder, "history.db")))
        {
            await using var t = new TestApp(server.Config("&bitlbee"), history) { Server = server };
            (t.App.Preferences.WritesLogs, t.App.Preferences.LogFolder) = (true, Path.Combine(_folder, "logs"));
            var raw = new StringBuilder();
            t.App.RawLine += (_, line) => raw.AppendLine(line.Line);
            t.App.ShowRawLines(true);
            await t.App.StartAsync();
            await server.Accept("echo-message", "NETWORK=BitlBee ");
            await server.Expect("JOIN");
            await server.Send(":s 005 me CHANTYPES=#& :ok", ":me!u@h JOIN &bitlbee", ":s 353 me = &bitlbee :me @root", ":s 366 me &bitlbee :End");
            await t.Until(() => t.Network.Find("&bitlbee")?.IsIn == true, "in the channel");
            foreach (var text in new[]
                {
                    "/msg root identify hunter2", "/bitlbee account add jabber me@example.org hunter2", "/bitlbee set password hunter2",
                    "/say root: identify hunter2", "/quote PRIVMSG root :acc 0 set pass hunter2", "/quote privmsg root :register hunter2",
                })
            {
                t.App.Current = t.Conversation("&bitlbee");
                Assert.True(await Type(t, text), text);
                await server.Send(":me!u@h " + await server.Expect(text.StartsWith("/quote privmsg", StringComparison.Ordinal) ? "privmsg" : "PRIVMSG"));
            }

            // Another program of the user's said it.
            await server.Send(":me!u@h PRIVMSG &bitlbee :identify hunter2", ":ann!u@h PRIVMSG &bitlbee :hello there");
            await t.Until(() => t.Conversation("&bitlbee").Lines.Any(l => l.Text == "hello there"), "the last");
            Assert.Contains(t.Conversation("&bitlbee").Lines, l => l.Text == "root: identify [hidden]" || l.Text.Contains("identify [hidden]", StringComparison.Ordinal));
            Assert.DoesNotContain(t.App.Conversations.SelectMany(c => c.Lines), l => l.ToString().Contains("hunter2", StringComparison.Ordinal));
            Assert.DoesNotContain("hunter2", raw.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain(t.Listener.Said, s => s.Contains("hunter2", StringComparison.Ordinal));
        }

        foreach (var file in Directory.EnumerateFiles(_folder, "*", SearchOption.AllDirectories))
        {
            Assert.DoesNotContain("hunter2", Encoding.UTF8.GetString(await File.ReadAllBytesAsync(file)), StringComparison.Ordinal);
        }

        Assert.NotEmpty(Directory.EnumerateFiles(Path.Combine(_folder, "logs"), "*", SearchOption.AllDirectories));
    });

    [Theory]
    [InlineData("/bitlbee set password hunter2", true)]
    [InlineData("/msg root identify hunter2", true)]
    [InlineData("/msg &bitlbee account 0 set password hunter2", true)]
    [InlineData("/bitlbee blist", false)]
    [InlineData("/msg root hello", false)]
    [InlineData("/bitlbee set charset utf-8", false)]
    public void Saved_commands_for_BitlBee_count_as_secret(string command, bool isSecret) => Assert.Equal(isSecret, Commands.HasSecret(command));

    [Fact]
    public void Elsewhere_root_is_a_nick_like_others() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        await t.App.StartAsync();
        await server.Accept(tokens: "NETWORK=Test ");
        await t.Until(() => t.Network.IsConnected, "connected");
        Assert.False(Commands.HasSecret(t.App, t.Network.Server, "/msg root identify yourself"));
        Assert.True(Commands.HasSecret(t.App, t.Network.Server, "/msg NickServ,root identify hunter2"));
    });

    // ---- Logging in without showing the password.

    [Fact]
    public void A_server_that_took_the_better_way_does_not_get_the_password_itself() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.SecureConfig();
        (config.Login, config.Account) = (LoginKind.Password, "ann");
        await using var t = new TestApp(config) { Server = server };
        t.Secrets.Keep(Secrets.Account(config.Id), "hunter2");
        t.Network.Handle(new LoginSucceededEvent("ann", "SCRAM-SHA-256"));
        Assert.Equal("SCRAM-SHA-256", config.KnownLoginMethod);

        await t.App.StartAsync();
        await Assert.ThrowsAnyAsync<Exception>(() => server.Accept("sasl message-tags"));
        await t.Until(() => t.Network.Server.Lines.Any(l => l.Text.Contains("used to take your password without seeing it", StringComparison.Ordinal)), "why");
        Assert.DoesNotContain(server.Received, l => l.StartsWith("AUTHENTICATE", StringComparison.Ordinal));

        // The user can allow it.
        Assert.True(await Type(t, "/network set sasl_method plain"));
        _ = t.Network.ConnectAsync();
        await server.Accept("sasl message-tags");
        Assert.EndsWith("ann hunter2", server.Login, StringComparison.Ordinal);
        await t.Until(() => t.Network.Config.KnownLogin.Length == 0, "forgotten");
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Without_that_login_NickServ_does_not_get_the_password_either(bool isKnown) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.SecureConfig();
        (config.Login, config.Account, config.ConnectsWithoutLogin) = (LoginKind.Password, "ann", true);
        config.KnownLogin = isKnown ? $"SCRAM-SHA-512 {config.Host} ann" : "";
        await using var t = new TestApp(config) { Server = server };
        t.Secrets.Keep(Secrets.Account(config.Id), "hunter2");
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");
        Assert.Equal(!isKnown, await Type(t, "/login"));
        await Type(t, "/quote END");
        await server.Expect("END");
        Assert.Equal(!isKnown, server.Received.Exists(l => l.Contains("hunter2", StringComparison.Ordinal)));
    });

    [Fact]
    public void The_user_hears_once_that_the_server_got_the_password_itself() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(new NetworkConfig { Name = "Net", Host = "irc.test", Nick = "me", Login = LoginKind.Password, Account = "ann" });
        int Told() => t.Network.Server.Lines.Count(l => l.Text.Contains("AppleCat sent the password itself", StringComparison.Ordinal));
        t.Listener.Take();
        t.Network.Handle(new LoginFellBackEvent("ann", "SCRAM-SHA-512"));
        Assert.Contains(t.Listener.Take(), s => s.Contains("/network set sasl_method scram_sha512", StringComparison.Ordinal));
        t.Network.Handle(new LoginFellBackEvent("Ann", "SCRAM-SHA-256"));
        Assert.Equal(1, Told());

        // Another account is something new, and so is another server.
        t.Network.Handle(new LoginFellBackEvent("bob", "SCRAM-SHA-256"));
        Assert.Equal(2, Told());
        Assert.EndsWith("type /network set sasl_method scram_sha256", t.Network.Server.Lines[^1].Text, StringComparison.Ordinal);

        // What it says to type works.
        Assert.True(await Type(t, "/network set sasl_method scram_sha256"));
        Assert.True(t.Network.Config.NeverSendsPassword);
        Assert.Equal("irc.test bob", t.Network.Config.ToldOfPassword);
    });

    [Theory]
    [InlineData("/login")]
    [InlineData("/login ann hunter2")]
    public void Whoever_never_sends_the_password_does_not_tell_NickServ_either(string typed) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.SecureConfig();
        (config.Login, config.Account, config.ConnectsWithoutLogin, config.SaslMethod) = (LoginKind.Password, "ann", true, SaslMethod.ScramSha256);
        await using var t = new TestApp(config) { Server = server };
        t.Secrets.Keep(Secrets.Account(config.Id), "hunter2");
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");
        Assert.False(await Type(t, typed));
        await Type(t, "/quote END");
        await server.Expect("END");
        Assert.DoesNotContain(server.Received, l => l.Contains("hunter2", StringComparison.Ordinal));
        Assert.Contains(t.Network.Server.Lines, l => l.Text.Contains("you chose not to send it", StringComparison.Ordinal));
    });

    [Fact]
    public void How_a_login_worked_counts_for_that_server_account_and_password() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(new NetworkConfig { Name = "Net", Host = "irc.test", Nick = "me", Login = LoginKind.Password, Account = "ann" });
        var name = Secrets.Account(t.Network.Config.Id);
        t.Secrets.Keep(name, "hunter2");

        // Another account, as with /login, and one that only took the password itself.
        t.Network.Handle(new LoginSucceededEvent("bob", "SCRAM-SHA-512"));
        t.Network.Handle(new LoginSucceededEvent("ann", "PLAIN"));
        Assert.Null(t.Network.Config.KnownLoginMethod);
        t.Network.Handle(new LoginSucceededEvent("Ann", "SCRAM-SHA-512"));
        string? After(Action<NetworkConfig> change, string password = "hunter2")
        {
            var config = t.Network.Config.Copy();
            change(config);
            NetworkEdits.Change(t.Network, config, new Dictionary<string, string> { [name] = password });
            return t.Network.Config.KnownLoginMethod;
        }

        Assert.Equal("SCRAM-SHA-512", After(c => c.Name = "Other"));
        Assert.Null(After(c => c.Account = "bob"));
        Assert.Null(After(c => (c.Account, c.Host) = ("ann", "irc2.test")));
        Assert.Null(After(c => (c.Host, c.SaslMethod) = ("irc.test", SaslMethod.Plain)));
        Assert.Equal("SCRAM-SHA-512", After(c => c.SaslMethod = SaslMethod.Automatic));
        Assert.Null(After(_ => { }, "new"));
    });

    // ---- Files, and the certificate that is trusted.

    [Fact]
    public void Another_certificate_for_files_needs_the_user() => OneThread.Run(async () =>
    {
        using var key = RSA.Create(2048);
        using var made = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        using var certificate = X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null);
        var print = OwnCertificate.FingerprintsOf(certificate).Sha256.ToUpperInvariant();
        using var web = new TcpListener(IPAddress.Loopback, 0);
        web.Start();
        var heard = new StringBuilder();
        var serving = Serve(web, certificate, heard);
        using var server = new ScriptedServer();
        var config = server.SecureConfig();
        var trusted = config.AcceptedCertificates.Single();
        await using var t = new TestApp(config) { Server = server };
        await t.App.StartAsync();
        await server.Accept();
        await server.Send($":s 005 me soju.im/FILEHOST=https://127.0.0.1:{((IPEndPoint)web.LocalEndpoint).Port}/upload :ok");
        await t.Until(() => t.Network.CanUpload, "taking files");
        t.App.Uploads.Finished += (_, _) => { };
        t.App.Preferences.UploadSite = "";
        var file = Path.Combine(_folder, "a.txt");
        await File.WriteAllTextAsync(file, "the file");

        Assert.False(await Type(t, "/upload " + file));
        Assert.Contains("has another certificate for files", t.App.Announcer.Last, StringComparison.Ordinal);
        Assert.Contains(t.Network.Server.Lines, l => l.Text.Contains("/certificate trust " + print, StringComparison.Ordinal));
        Assert.Equal("", heard.ToString());
        Assert.Equal([trusted], t.Network.Config.AcceptedCertificates);

        // The one for the connection stays, and the file goes at once.
        Assert.True(await Type(t, "/certificate trust " + print));
        Assert.Equal([trusted, print], t.Network.Config.AcceptedCertificates);
        Assert.True(await Type(t, "/upload " + file));
        Assert.Contains("the file", heard.ToString(), StringComparison.Ordinal);

        // One for anything else takes the place of the others, as before.
        Assert.True(await Type(t, "/certificate trust " + new string('A', 64)));
        Assert.Equal([new string('A', 64)], t.Network.Config.AcceptedCertificates);
        web.Stop();
        await serving;
    });

    // ---- What a server can open and fill.

    [Fact]
    public void A_server_can_open_only_so_many_buffers() => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero));
        await using var t = new TestApp(new NetworkConfig { Name = "Net", Host = "irc.test", Nick = "me", Channels = [new ChannelConfig { Name = "#mine" }] }, clock: clock);
        void Say(string who, string? where, string text = "hi") => t.Network.Handle(new MessageEvent
        {
            Sender = IrcSource.Parse($"{who}!u@{who}.test"),
            Kind = MessageKind.Message,
            Conversation = where ?? who,
            Text = text,
            Time = clock.GetUtcNow(),
        });
        int Count(ConversationKind kind) => t.Network.Conversations.Count(c => c.Kind == kind && c.Name != "#mine");
        for (var i = 0; i < 100; i++)
        {
            Say("ann", $"#x{i}", $"to #x{i}");
            Say($"n{i}", null, $"from n{i}");
        }

        Assert.Equal((ChatNetwork.MostStrayChannels, ChatNetwork.MostNewChats), (Count(ConversationKind.Channel), Count(ConversationKind.Chat)));
        Assert.Contains(t.Network.Server.Lines, l => l.Text.Contains("to #x99", StringComparison.Ordinal));
        Assert.Contains(t.Network.Server.Lines, l => l.Text.Contains("from n99", StringComparison.Ordinal));

        Assert.Single(t.Network.Server.Lines, l => l.Text == "Many people write at once. Further ones are in the server's buffer");
        Assert.Single(t.Network.Server.Lines, l => l.Text.Contains("many channels that you aren't in", StringComparison.Ordinal));

        // Those that are there go on, as do the user's own channels, and later there is room again.
        Say("n1", null, "again");
        Assert.Equal("again", t.Conversation("n1").Lines[^1].Text);
        Say("ann", "#mine", "here");
        Assert.Equal("here", t.Conversation("#mine").Lines[^1].Text);
        clock.Advance(TimeSpan.FromMinutes(6));
        Say("late", null);
        Assert.NotNull(t.Network.Find("late"));
    });

    [Theory]
    [InlineData(BouncerKind.None, false, ChatNetwork.MostClaimed)]
    [InlineData(BouncerKind.Znc, false, ChatNetwork.MostFromBouncer)]
    [InlineData(BouncerKind.None, true, ChatNetwork.MostFromBouncer)]
    public void A_server_can_join_us_to_only_so_many_channels(BouncerKind bouncer, bool offers, int most) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config("#mine");
        config.Bouncer = bouncer;
        await using var t = new TestApp(config) { Server = server };
        await t.App.StartAsync();
        await server.Accept(capabilities: offers ? "znc.in/self-message" : "");
        await t.Until(() => t.Network.IsConnected, "connected");
        int Count() => t.Network.Conversations.Count(c => c.Kind == ConversationKind.Channel);
        async Task Claim(string name, int count)
        {
            await server.Send([.. Enumerable.Range(0, count).Select(i => $":me!u@h JOIN {name}{i}"), $":s NOTICE me :after {name}"]);
            await t.Until(() => t.Network.Server.Lines.Any(l => l.Text == $"after {name}"), "all came");
        }

        // As a bouncer does with hundreds right after connecting.
        await Claim("#x", 250);
        Assert.Equal(250, Count() - (t.Network.Find("#mine") is null ? 0 : 1));
        await Claim("#y", 1000);
        Assert.Equal(most, Count());
        Assert.Equal(most, t.Network.Config.Channels.Count);
        Assert.Single(t.Network.Server.Lines, l => l.Text.Contains("/join and the name opens one", StringComparison.Ordinal));

        // The user's own channels and those that they join always open.
        await server.Send(":me!u@h JOIN #mine");
        await t.Until(() => t.Network.Find("#mine") is { IsIn: true }, "own");
        await Commands.TypedAsync(t.App, t.Network.Server, "/join #new");
        await server.Expect("JOIN #new");
        await server.Send(":me!u@h JOIN #new");
        await t.Until(() => t.Network.Find("#new") is { IsIn: true }, "asked for");

        // One of the others, which the server says nothing more about.
        Assert.Null(t.Network.Find("#y999"));
        await Commands.TypedAsync(t.App, t.Network.Server, "/join #Y999");
        await server.Expect("NAMES");
        await server.Send(":s 353 me = #y999 :@me ann", ":s 366 me #y999 :End");
        await t.Until(() => t.Network.Find("#y999") is { IsIn: true, KnowsPeople: true }, "opened");
        Assert.Equal("#y999", t.App.Current?.Name);

        // One that we are out of again is joined as always.
        await server.Send(":me!u@h PART #y998", ":s NOTICE me :out");
        await t.Until(() => t.Network.Server.Lines.Any(l => l.Text == "out"), "out");
        await Commands.TypedAsync(t.App, t.Network.Server, "/join #y998");
        await server.Expect("JOIN #y998");
    });

    [Fact]
    public void A_list_that_is_too_long_ends_and_says_so() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var topic = new string('x', 50_000);
        for (var i = 0; i < 1000; i++)
        {
            t.Network.Handle(new ListedChannelEvent($"#c{i}", 1, topic));
        }

        t.Network.Handle(new ListEndedEvent());
        Assert.InRange(t.Network.Channels.Count, 300, 330);
        Assert.Contains(t.Network.Server.Lines, l => l.Text.StartsWith("The list of channels was too long", StringComparison.Ordinal));
        t.Network.Handle(new ChannelListEvent("#a", 'b', [new ChannelListEntry("*!*@bad.test", null, null)]) { IsWhole = false });
        Assert.Contains(t.App.Conversations.SelectMany(c => c.Lines), l => l.Text == "The list of bans is too long. Only the first 1 are there");
    });

    /// <summary>Takes files from everyone who connects, one after the other.</summary>
    private static async Task Serve(TcpListener web, X509Certificate2 certificate, StringBuilder heard)
    {
        while (true)
        {
            try
            {
                using var client = await web.AcceptTcpClientAsync();
                await using var tls = new SslStream(client.GetStream());
                await tls.AuthenticateAsServerAsync(certificate);
                var buffer = new byte[8192];
                var text = "";
                while (!text.StartsWith("OPTIONS", StringComparison.Ordinal) && !text.Contains("the file", StringComparison.Ordinal) && await tls.ReadAsync(buffer) is > 0 and var count)
                {
                    text += Encoding.UTF8.GetString(buffer, 0, count);
                }

                heard.Append(text);
                await tls.WriteAsync(Encoding.ASCII.GetBytes(text.StartsWith("OPTIONS", StringComparison.Ordinal)
                    ? "HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n" : "HTTP/1.1 201 Created\r\nLocation: /1\r\nContent-Length: 0\r\n\r\n"));
            }
            catch (Exception e) when (e is IOException or System.Security.Authentication.AuthenticationException)
            {
                // It was refused.
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException or InvalidOperationException)
            {
                return;
            }
        }
    }
}
