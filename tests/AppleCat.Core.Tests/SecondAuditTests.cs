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
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using AppleCat.Core;
using AppleCat.Core.Extensions;
using AppleCat.Irc;
using AppleCat.Irc.Session;
using Microsoft.Extensions.Time.Testing;

namespace AppleCat.Core.Tests;

/// <summary>What a second look at everything found, each as it went wrong.</summary>
public sealed class SecondAuditTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "applecat-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private static Task<bool> Type(TestApp t, string text) => Commands.TypedAsync(t.App, t.App.Current ?? t.Network.Server, text);

    private static string Last(TestApp t) => (t.App.Current ?? t.Network.Server).Lines[^1].Text;

    private static ChatNetwork Named(TestApp t, string name) => t.App.Networks.Single(n => n.Title == name);

    // ---- Networks and settings.

    [Fact]
    public void A_network_with_a_name_like_an_address_is_found_by_it() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Assert.True(await Type(t, "/server add irc.example.org"));
        Assert.True(await Type(t, "/network modify -nick bob irc.example.org"));
        Assert.Equal("bob", Named(t, "irc.example.org").Config.Nick);
        Assert.Equal(2, t.App.Networks.Count);
    });

    [Fact]
    public void What_is_said_about_a_server_without_naming_it_is_about_the_first() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Assert.True(await Type(t, "/network add Example irc.example.org"));
        Assert.True(await Type(t, "/network modify -notls Example"));
        var config = Named(t, "Example").Config;
        Assert.Equal((1, false, "irc.example.org"), (config.Servers.Length, config.UseTls, config.Host));

        Assert.True(await Type(t, "/network add Empty"));
        Assert.False(await Type(t, "/network modify -4 Empty"));
        Assert.Empty(Named(t, "Empty").Config.Servers);
    });

    [Fact]
    public void Settings_of_a_network_are_checked_like_in_its_window() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.App.Current = t.Network.Server;
        var fingerprint = string.Concat(Enumerable.Repeat("ab", 32));
        Assert.True(await Type(t, "/network set trusted_certificates " + fingerprint));
        Assert.Equal(fingerprint, Assert.Single(t.Network.Config.AcceptedCertificates).Replace(":", "", StringComparison.Ordinal), ignoreCase: true);
    });

    [Fact]
    public void A_semicolon_in_a_command_stays_in_it()
    {
        string[] commands = ["/msg bot one; two", "/join #cats"];
        Assert.Equal("/msg bot one;; two; /join #cats", NetworkDraft.JoinCommands(commands));
        Assert.Equal(commands, NetworkDraft.ReadCommands(NetworkDraft.JoinCommands(commands)));
    }

    [Fact]
    public void An_empty_channel_is_no_channel() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        foreach (var what in new[] { "add", "modify", "remove" })
        {
            Assert.False(await Type(t, $"/channel {what} \"\""));
        }

        Assert.Empty(t.Network.Config.Channels);
    });

    [Fact]
    public void Sounds_of_people_go_along_with_a_network_that_is_renamed()
    {
        var p = new Preferences { SoundsOfPeople = [new() { Who = "ann", Network = "Net" }, new() { Who = "bob", Network = "Other" }, new() { Who = "eve" }] };
        PersonSounds.Renamed(p, "net", "New");
        Assert.Equal(["New", "Other", ""], p.SoundsOfPeople.Select(s => s.Network));
    }

    [Theory]
    [InlineData("/msg ann go home", false)]
    [InlineData("/msg ann up late", false)]
    [InlineData("/msg ann key lime", false)]
    [InlineData("/msg bot op hunter2", true)]
    [InlineData("/msg bot invite #cats hunter2", true)]
    [InlineData("/msg bot invite hunter2 #cats", true)]
    public void Only_what_a_bot_would_take_counts_as_a_password(string text, bool isSecret) => Assert.Equal(isSecret, Commands.HasSecret(text));

    // ---- Programs.

    [Fact]
    public void What_a_hushed_command_runs_is_hushed_too() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: _folder);
        var before = t.Network.Server.Lines.Count;
        t.Listener.Take();
        Assert.True(await Type(t, "/^exec echo one&& exit 3"));
        await t.Until(() => t.App.Programs.Running.IsEmpty, "the end");
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal(before, t.Network.Server.Lines.Count);
        Assert.Empty(t.Listener.Take());
    });

    [Fact]
    public void Showing_a_program_elsewhere_changes_nothing_about_where_it_sends() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config(), folder: _folder) { Server = server };
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");
        t.App.Current = t.Network.OpenChat("ann");
        Assert.True(await Type(t, "/exec -out " + (OperatingSystem.IsWindows() ? "set /p x=& call echo got %x%" : "read x; echo got $x")));
        t.App.Current = t.Network.OpenChat("bob");
        Assert.True(await Type(t, "/exec -window %0"));
        Assert.True(await Type(t, "/exec -in %0 -5"));
        Assert.Equal("PRIVMSG ann :got -5", (await server.Expect("PRIVMSG")).TrimEnd());
    });

    // ---- What must stay private.

    [Theory]
    [InlineData("applecat.run('/exec whoami')")]
    [InlineData("applecat.run('/^exec whoami')")]
    [InlineData("applecat.run(`/exec ${1}`)")]
    [InlineData("applecat.run('/ex' + 'ec whoami')")]
    public void A_script_that_starts_programs_says_so(string script) => Assert.Contains(ScriptFacts.Programs, ScriptFacts.Of(script).Uses);

    [Fact]
    public void A_script_that_goes_to_the_web_says_so()
    {
        Assert.Contains(ScriptFacts.Web, ScriptFacts.Of("applecat.browse('https://example.org');").Uses);
        Assert.Contains(ScriptFacts.Web, ScriptFacts.Of("applecat.picture(`https://example.org/${1}`);").Uses);
        Assert.DoesNotContain(ScriptFacts.Web, ScriptFacts.Of("applecat.picture('data:image/png;base64,AAAA');").Uses);
    }

    [Theory]
    [InlineData("scripts/../settings.json")]
    [InlineData("scripts\\..\\secrets.json")]
    [InlineData("./settings.json")]
    public async Task A_backup_with_names_that_lead_elsewhere_is_refused(string name)
    {
        Directory.CreateDirectory(_folder);
        var path = Path.Combine(_folder, "backup.zip");
        await using (var zip = await ZipFile.OpenAsync(path, ZipArchiveMode.Create, TestContext.Current.CancellationToken))
        {
            foreach (var entry in new[] { "settings.json", name })
            {
                await using var writer = new StreamWriter(await zip.CreateEntry(entry).OpenAsync(TestContext.Current.CancellationToken));
                await writer.WriteAsync("{}");
            }
        }

        await Assert.ThrowsAsync<InvalidDataException>(() => Backup.PrepareAsync(path, Path.Combine(_folder, "to"), null, _ => new MemorySecretStore()));
    }

    [Fact]
    public void A_password_is_not_sent_to_another_server_without_encryption() => OneThread.Run(async () =>
    {
        using var first = new ScriptedServer();
        using var second = new ScriptedServer();
        var config = first.SecureConfig();
        config.Login = LoginKind.NickServ;
        config.Account = "ann";
        config.CommandsOnConnect = ["/msg NickServ IDENTIFY hunter2", "/msg bot hello"];
        config.OtherServers.Add($"127.0.0.1 {second.Config().Port} -notls");
        await using var t = new TestApp(config) { Server = second };
        t.Secrets.Keep(Secrets.Account(config.Id), "hunter3");
        _ = Type(t, $"/server 127.0.0.1 {second.Config().Port}");
        await second.Accept();
        Assert.EndsWith("hello", await second.Expect("PRIVMSG bot"), StringComparison.Ordinal);
        Assert.DoesNotContain(second.Received, l => l.Contains("hunter", StringComparison.Ordinal));
        await t.Until(() => t.Network.Server.Lines.Any(l => l.Text.StartsWith("Not logged in, because", StringComparison.Ordinal)), "told");
    });

    [Fact(Skip = "libotr isn't installed", SkipUnless = nameof(OtrTests.CanRun), SkipType = typeof(OtrTests))]
    public void What_was_written_for_an_encrypted_chat_that_did_not_start_waits_once() => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config(), clock: clock) { Server = server };
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");
        t.App.Current = t.Network.OpenChat("ann");
        Assert.True(await Type(t, "/otr init"));
        await server.Expect("PRIVMSG ann");
        clock.Advance(TimeSpan.FromMinutes(5));
        t.App.Tick();
        Assert.False(await Type(t, "a secret"));
        Assert.False(await Type(t, "and its second line"));
        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.True(await Type(t, "nothing secret"));
        await server.Expect("PRIVMSG ann :nothing secret");
        Assert.DoesNotContain(server.Received, l => l.Contains("a secret", StringComparison.Ordinal) || l.Contains("second line", StringComparison.Ordinal));
    });

    // ---- Being away and coming back.

    [Fact]
    public void A_message_that_did_arrive_is_there_once() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var ann = t.Network.OpenChat("ann");
        await ann.Loading;
        var line = new ChatLine(t.App.Wording) { Kind = LineKind.Message, Sender = "me", Text = "are you there?", IsOwn = true, Time = ModelTests.Noon };
        line.SetSendState(SendState.Unknown);
        ann.Add(line);
        t.Network.Handle(ModelTests.Said("me", "are you there?", "ann", id: "m1", second: 3, isHistory: true, isOwn: true));
        Assert.Same(line, Assert.Single(ann.Lines, l => l.IsChat));
        Assert.Equal((SendState.Done, "m1"), (line.SendState, line.MessageId));

        // The same again is another message.
        t.Network.Handle(ModelTests.Said("me", "are you there?", "ann", id: "m2", second: 9, isHistory: true, isOwn: true));
        Assert.Equal(2, ann.Lines.Count(l => l.IsChat));
    });

    [Fact]
    public void A_stranger_who_wrote_meanwhile_waits_too() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config();
        var at = DateTimeOffset.UtcNow.AddMinutes(-30).ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture);
        config.ChatsSeenUpTo = DateTimeOffset.UtcNow.AddHours(-3);
        await using var t = new TestApp(config) { Server = server };
        t.App.Preferences.HoldsStrangers = true;
        await t.App.StartAsync();
        await server.Accept("batch message-tags server-time draft/chathistory");
        await server.Expect("CHATHISTORY TARGETS");
        await server.Send(":s BATCH +t draft/chathistory-targets", $"@batch=t :s CHATHISTORY TARGETS eve {at}", ":s BATCH -t");
        await server.Expect("CHATHISTORY AFTER eve");
        await server.Send(":s BATCH +h chathistory eve", $"@batch=h;time={at};msgid=n1 :eve!u@h PRIVMSG me :buy this", ":s BATCH -h");
        await t.Until(() => t.Network.Strangers.Waiting.Count > 0, "waits");
        Assert.Null(t.Network.Find("eve"));
        Assert.Equal("eve", Assert.Single(t.Network.Strangers.Waiting).Nick);
    });

    [Fact]
    public void That_someone_is_away_is_told_again_after_they_were_back() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.App.Preferences.ShowsAwayReplyOnce = true;
        var ann = t.Network.OpenChat("ann");
        t.Network.Handle(new AwayReplyEvent("ann", "lunch"));
        t.Network.Handle(new AwayReplyEvent("ann", "lunch"));
        Assert.Single(ann.Lines, l => l.Text.Contains("lunch", StringComparison.Ordinal));
        var before = new UserInfo("ann", null, null, null, null, true);
        t.Network.Handle(new UserChangedEvent(before, before with { IsAway = false }, null));
        t.Network.Handle(new AwayReplyEvent("ann", "lunch"));
        Assert.Equal(2, ann.Lines.Count(l => l.Text.Contains("lunch", StringComparison.Ordinal)));
    });

    [Fact]
    public void A_message_from_the_future_does_not_count_the_rest_as_read() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(clock: new FakeTimeProvider(ModelTests.Noon));
        t.Network.Handle(ModelTests.Said("ann", "hi", "ann", second: 86400));
        t.Conversation("ann").MarkAllRead();
        Assert.Equal(ModelTests.Noon, t.Conversation("ann").Config!.ReadUpTo);
    });

    [Fact]
    public void A_timer_goes_with_its_network_and_not_with_a_closed_chat() => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(ModelTests.Noon);
        await using var t = new TestApp(clock: clock);
        var ann = t.Network.OpenChat("ann");
        t.App.StartTimer("tea", "/echo Tea", TimeSpan.FromMinutes(1), 0, ann);
        await t.Network.CloseAsync(ann);
        clock.Advance(TimeSpan.FromMinutes(2));
        t.App.Tick();
        Assert.Contains(t.Network.Server.Lines, l => l.Text == "Tea");

        var network = t.Network;
        await t.App.RemoveNetworkAsync(network, forgetsHistory: false);
        clock.Advance(TimeSpan.FromMinutes(2));
        t.App.Tick();
        Assert.Empty(t.App.Timers);
    });

    // ---- What is seen.

    private sealed class Flaky : HttpMessageHandler
    {
        public int Asked { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => ++Asked == 1
            ? throw new HttpRequestException("No connection")
            : Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Content = new StringContent("<title>Cats</title>", System.Text.Encoding.UTF8, "text/html") });
    }

    [Fact]
    public void A_page_that_could_not_be_reached_is_asked_again_later() => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(ModelTests.Noon);
        using var site = new Flaky();
        await using var t = new TestApp(clock: clock);
        var links = new LinkPreviews(t.App) { Handler = site };
        async Task<string?> Spoken() => (await links.LookAsync("https://example.org/", null, isWithPicture: false))?.Spoken;
        Assert.Null(await Spoken());
        Assert.Null(await Spoken());
        Assert.Equal(1, site.Asked);
        clock.Advance(TimeSpan.FromMinutes(6));
        Assert.Equal("title: Cats", await Spoken());
    });

    [Theory]
    [InlineData("mention_background", "#202020")]
    [InlineData("shade", "#1A1A1A")]
    public void Text_can_be_read_on_every_color_behind_it(string name, string color)
    {
        var p = new Preferences { Theme = ThemeChoice.Light };
        Assert.Null(ChatColors.Set(p, name, color));
        var c = WindowColors.Of(p, isSystemDark: false);
        Assert.All([c.Mention, c.Shade], behind => Assert.True(ReadableColors.Contrast(c.Text, behind) >= ReadableColors.Enough));
    }
}
