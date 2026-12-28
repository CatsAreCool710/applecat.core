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

using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using AppleCat.Irc.Dcc;
using AppleCat.Irc.Protocol;
using AppleCat.Irc.Session;
using Microsoft.Extensions.Time.Testing;

namespace AppleCat.Core.Tests;

/// <summary>What the later audit of December 28, 2026 found, and the mixed clocks that came to light beside it.</summary>
public sealed class ThirdAuditTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("applecat-tests-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string In(params string[] parts) => Path.Combine([_folder, .. parts]);

    private static Task<bool> Type(TestApp t, string text) => Commands.TypedAsync(t.App, t.App.Current!, text);

    private static string At(DateTimeOffset time) => $"@time={time:yyyy-MM-dd'T'HH:mm:ss.fff'Z'}";

    private static async Task<(ScriptedServer Server, TestApp App)> Join(string capabilities = "", TimeProvider? clock = null, string? folder = null, NetworkConfig? config = null, ScriptedServer? server = null)
    {
        server ??= new ScriptedServer();
        var t = new TestApp(config ?? server.Config("#a"), clock: clock, folder: folder) { Server = server };
        await t.App.StartAsync();
        await server.Accept(capabilities);
        await server.Expect("JOIN #a");
        await server.Send(":me!u@h JOIN #a", ":s 353 me = #a :@me ann", ":s 366 me #a :End");
        await t.Until(() => t.Network.Find("#a") is { IsIn: true, IsOperator: true }, "in #a");
        t.App.Current = t.Conversation("#a");
        return (server, t);
    }

    [Theory]
    [InlineData("\uD83D")]
    [InlineData("\uFFFE")]
    [InlineData("smil\uDE00e")]
    public void Text_with_half_a_character_is_searched_for_without_failing(string text)
    {
        _ = Emoji.Find(text);
        Assert.Null(LinkGuard.CheckText("no link here " + text));
        _ = LinkGuard.CheckText($"see https://ex{text}ample.org/");
    }

    [Fact]
    public void On_a_mac_no_number_takes_a_picture_of_the_screen() =>
        Assert.Equal(OperatingSystem.IsMacOS() ? NumberKeys.AltShift : NumberKeys.CtrlShift, new Preferences().OtherMessageKeys);

    [Fact]
    public void Being_away_goes_by_the_servers_clock_and_never_says_too_much() => OneThread.Run(async () =>
    {
        // Ours is ten minutes behind.
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        DateTimeOffset Theirs() => clock.GetUtcNow().AddMinutes(10);
        var (server, t) = await Join("away-notify server-time", clock);
        using var one = server;
        await using var two = t;
        var ann = t.Conversation("#a").FindPerson("ann")!;
        await server.Send($"{At(Theirs())} :ann!u@h AWAY :lunch", $"{At(Theirs())} :ann!u@h PRIVMSG #a :marker");
        await t.Until(() => ann.IsAway && t.Conversation("#a").Lines.Any(l => l.Text == "marker"), "away");
        Assert.EndsWith(", away", ann.Spoken, StringComparison.Ordinal);
        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.EndsWith("away for 5 minutes", ann.Spoken, StringComparison.Ordinal);

        var now = clock.GetUtcNow();
        string Said(double minutes) => Wording.Away(new AwayInfo("x", now.AddMinutes(-minutes), IsExact: false), now);
        Assert.Contains("at least 9 minutes", Said(9.9), StringComparison.Ordinal);
        Assert.Contains("at least 119 minutes", Said(119.9), StringComparison.Ordinal);
        Assert.Contains("at least 2 hours", Said(179), StringComparison.Ordinal);
        Assert.Contains("at least 2 days", Said(60 * 71), StringComparison.Ordinal);
    });

    [Fact]
    public void Who_is_away_is_told_again_everywhere_as_time_goes_by() => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var (server, t) = await Join("away-notify", clock);
        using var one = server;
        await using var two = t;
        var ann = t.Conversation("#a").FindPerson("ann")!;
        await server.Send(":ann!u@h AWAY :lunch");
        await t.Until(() => ann.IsAway, "away");
        t.App.Current = t.Network.Server;
        List<string?> changed = [];
        ann.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        clock.Advance(TimeSpan.FromMinutes(2));
        t.App.Tick();
        Assert.NotEmpty(changed);
    });

    [Fact]
    public void How_long_someone_is_away_goes_on_when_the_program_starts_again() => OneThread.Run(async () =>
    {
        async Task<string> Run(string about)
        {
            var (server, t) = await Join("away-notify", folder: _folder);
            using var one = server;
            await using var two = t;
            t.Network.Config.Id = "same";
            var ann = t.Conversation("#a").FindPerson("ann")!;
            await server.Send(":ann!u@h AWAY :lunch");
            await t.Until(() => ann.IsAway, about);
            return ann.Spoken;
        }

        _ = await Run("away");
        var file = In("away.json");
        Assert.True(File.Exists(file));
        await using (var t = new TestApp(folder: _folder))
        {
            Assert.Equal("ann", Assert.Single(t.App.AwayKept.Of("same")!.People).Key);
        }

        Assert.False(File.Exists(file));
        File.WriteAllText(file, "{ broken");
        await using var broken = new TestApp(folder: _folder);
        Assert.Null(broken.App.AwayKept.Of("same"));
    });

    [Fact]
    public void Mentions_are_those_that_are_kept_too_and_say_which_network() => OneThread.Run(async () =>
    {
        var settings = new Settings
        {
            Networks = [new NetworkConfig { Name = "One", Host = "one.test", Nick = "me" }, new NetworkConfig { Name = "Two", Host = "two.test", Nick = "me" }],
        };
        await using var t = new TestApp(settings: settings, history: new HistoryStore(In("history.db")));
        foreach (var network in t.App.Networks)
        {
            network.Handle(ModelTests.Said("ann", "me: look", "#help", id: null) with { Time = DateTimeOffset.UtcNow });
        }

        t.App.Current = t.App.Networks[0].Find("#help");
        Assert.True(await Type(t, "/mentions"));
        var lines = t.App.Current!.Lines.Select(l => l.Text).ToList();
        Assert.Contains(lines, l => l.Contains("One #help", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("Two #help", StringComparison.Ordinal));
        Assert.Equal("2 mentions", lines[^1]);

        Assert.True(await Type(t, "/clear"));
        Assert.True(await Type(t, "/mentions"));
        Assert.Equal("2 mentions", t.App.Current!.Lines[^1].Text);
        Assert.True(await Type(t, "/mentions goto 2"));
        Assert.False(await Type(t, "/mentions goto 3"));
    });

    [Fact]
    public void The_folder_of_all_scripts_is_no_script() => OneThread.Run(async () =>
    {
        Directory.CreateDirectory(In("scripts", "data", "other"));
        File.WriteAllText(In("scripts", "data", "other", "store.json"), "{}");
        File.WriteAllText(In("scripts", "data.js"), "");
        await using var t = new TestApp(folder: _folder);
        t.App.Current = t.Network.Server;
        Assert.DoesNotContain("data", t.App.Extensions.Available(isPlugin: false));
        Assert.Contains("can't be called", t.App.Extensions.Load("data", isPlugin: false), StringComparison.Ordinal);
        Assert.False(await Type(t, "/script remove data"));
        Assert.False(await Type(t, "/script remove DATA.js"));
        Assert.True(File.Exists(In("scripts", "data", "other", "store.json")));
    });

    [Theory]
    [InlineData("/set proxy_password hunter2")]
    [InlineData("/set proxy_pass hunter2")]
    [InlineData("set paste_key hunter2")]
    [InlineData("/debug time /set paste_key hunter2")]
    [InlineData("/debug time /msg NickServ identify hunter2")]
    public void The_programs_own_keys_are_secrets_in_every_command(string command) => OneThread.Run(async () =>
    {
        Assert.True(Commands.HasSecret(command));
        await using var t = new TestApp(folder: _folder);
        t.App.Current = t.Network.Server;
        t.App.Settings.Aliases["mine"] = command;
        t.App.Preferences.CommandKeys["F9"] = command;
        var kept = t.App.WithoutSecrets();
        Assert.False(kept.Aliases.ContainsKey("mine"));
        Assert.Empty(kept.Preferences.CommandKeys);
        Assert.True(await Type(t, "/alias"));
        t.App.WasSent(t.Network.Server, "/" + command.TrimStart('/'));
        Assert.Empty(t.Network.Server.Sent);
        await Type(t, "/" + command.TrimStart('/'));
        Assert.DoesNotContain(t.Network.Server.Lines, l => l.Text.Contains("hunter2", StringComparison.Ordinal));
        Assert.DoesNotContain(t.Listener.Said, l => l.Contains("hunter2", StringComparison.Ordinal));
        Assert.False(Commands.HasSecret("/set proxy_password"));
        Assert.False(Commands.HasSecret("/debug time /set zoom 120"));
    });

    [Fact]
    public void A_second_offer_changes_nothing_about_an_encrypted_chat() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var chats = t.App.DirectChats;
        var ann = new IrcSource("ann", "u", "h");
        DccMessage Offer(bool isSecure) => new() { Kind = DccKind.Chat, Name = "chat", Port = 5000, Address = System.Net.IPAddress.Loopback, IsSecure = isSecure };
        _ = chats.Take(t.Network, ann, Offer(isSecure: true));
        chats.With(t.Network, "ann")!.State = DirectChatState.Open;
        Assert.True(chats.IsSecret(t.Network, "=ann"));
        _ = chats.Take(t.Network, ann, Offer(isSecure: false));
        Assert.Equal(2, chats.All.Count);
        Assert.True(chats.IsSecret(t.Network, "=ann"));
        Assert.Equal(DirectChatState.Open, chats.With(t.Network, "ann")!.State);
        Assert.Equal(DirectChatState.Offered, chats.Offered(t.Network, "ann")!.State);
        chats.With(t.Network, "ann")!.State = DirectChatState.Offered;
    });

    [Theory]
    [InlineData("wait 120", "/wait 120")]
    [InlineData("wait 120000", "/wait 120")]
    [InlineData("/wait 2000", "/wait 2")]
    [InlineData("wait 500", "/wait 0.5")]
    [InlineData("wait 9999999", "/wait 300")]
    public void A_wait_stays_the_same_however_often_it_is_saved(string typed, string kept)
    {
        var commands = NetworkDraft.ReadCommands(typed);
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal([kept], commands);
            commands = NetworkDraft.ReadCommands(NetworkDraft.JoinCommands(commands));
        }
    }

    [Fact]
    public void Restoring_leaves_folders_of_the_users_own_alone() => OneThread.Run(async () =>
    {
        Directory.CreateDirectory(In("one", "certificates"));
        string path;
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var certificate = new CertificateRequest("CN=me", key, HashAlgorithmName.SHA256).CreateSelfSigned(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(1));
        var pem = certificate.ExportCertificatePem() + "\n" + key.ExportPkcs8PrivateKeyPem();
        File.WriteAllText(In("one", "certificates", "open.pem"), pem);
        File.WriteAllBytes(In("one", "certificates", "open.pfx"), certificate.Export(X509ContentType.Pkcs12));
        File.WriteAllBytes(In("one", "certificates", "closed.pfx"), certificate.Export(X509ContentType.Pkcs12, "pw"));
        File.WriteAllText(In("one", "certificates", "public.pem"), certificate.ExportCertificatePem());
        await using (var t = new TestApp(folder: In("one")))
        {
            path = In("without.zip");
            Assert.Equal(2, await Backup.CreateAsync(t.App, path, hasHistory: false, null));
            using (var zip = ZipFile.OpenRead(path))
            {
                Assert.Equal(["certificates/closed.pfx", "certificates/public.pem"], zip.Entries.Select(e => e.FullName).Where(n => n.StartsWith("cert", StringComparison.Ordinal)).Order());
            }

            path = In("with.zip");
            Assert.Equal(0, await Backup.CreateAsync(t.App, path, hasHistory: false, "secret"));
            using (var zip = ZipFile.OpenRead(path))
            {
                Assert.Null(zip.GetEntry("certificates/open.pem"));
            }

            t.App.Current = t.Network.Server;
            Assert.True(await Type(t, $"/backup create {In("typed.zip")}"));
            Assert.Contains("without 2 certificates whose key isn't protected. Only a backup with a password can have them", t.App.Announcer.Last, StringComparison.Ordinal);
        }

        Directory.CreateDirectory(In("two", "restore.zip"));
        File.WriteAllText(In("two", "restore.zip", "mine.txt"), "mine");
        await Assert.ThrowsAsync<WrongPasswordException>(() => Backup.PrepareAsync(path, In("two"), "wrong", _ => new MemorySecretStore()));
        Assert.Equal("mine", File.ReadAllText(In("two", "restore.zip", "mine.txt")));

        Directory.CreateDirectory(In("two", "restore"));
        File.WriteAllText(In("two", "restore", "mine.txt"), "mine");
        await Assert.ThrowsAsync<IOException>(() => Backup.PrepareAsync(path, In("two"), "secret", _ => new MemorySecretStore()));
        Backup.Finish(In("two"));
        Assert.Equal("mine", File.ReadAllText(In("two", "restore", "mine.txt")));
        File.Delete(In("two", "restore", "mine.txt"));

        // Half of one that was broken off goes at the next start.
        var half = In("two", $"restore.{Guid.NewGuid():N}.new");
        Directory.CreateDirectory(half);
        Directory.CreateDirectory(In("two", "restore.mine.new"));
        Backup.Finish(In("two"));
        Assert.False(Directory.Exists(half));
        Directory.Delete(In("two", "restore.mine.new"));

        var secrets = new MemorySecretStore();
        await Backup.PrepareAsync(path, In("two"), "secret", _ => secrets);
        Backup.Finish(In("two"));
        Assert.Equal(pem, File.ReadAllText(In("two", "certificates", "open.pem")));
        Assert.DoesNotContain(secrets.Names, n => n.Contains("open", StringComparison.Ordinal));
        Assert.Equal("mine", File.ReadAllText(In("two", "restore.zip", "mine.txt")));
        Assert.Equal(["certificates", "restore.zip", "settings.json"], Directory.EnumerateFileSystemEntries(In("two")).Select(Path.GetFileName).Where(n => n != Backup.Replaced).Order());
    });

    [Fact]
    public void A_ban_that_someone_else_set_right_after_ours_stays() => OneThread.Run(async () =>
    {
        var (server, t) = await Join();
        using var one = server;
        await using var two = t;
        var now = t.App.Clock.GetUtcNow();
        t.Network.TakeBackLater("#a", 'b', "x!*@*", now);
        t.App.Tick();
        await server.Expect("MODE #a +b");
        await server.Send($":s 367 me #a x!*@* bob!u@h {now.AddSeconds(30).ToUnixTimeSeconds()}", ":s 368 me #a :End");
        await t.Until(() => t.Network.Config.TimedModes.Count == 0, "forgotten");
        Assert.Contains(t.Listener.Said, s => s.EndsWith("bob set it again since, so it stays", StringComparison.Ordinal));
        Assert.DoesNotContain(server.Received, r => r.Contains("-b", StringComparison.Ordinal));
    });

    [Fact]
    public void A_name_with_a_key_in_other_letters_gets_nothing_as_it_is() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.App.Current = t.Network.Server;
        Assert.True(await Type(t, "/setkey #\u00c4pfel sixteen-byte-key"));
        Assert.True(t.Network.Fish.Has("#\u00e4pfel"));
        Assert.True(t.Network.Fish.Has("#a\u0308pfel"));
        Assert.False(t.Network.Fish.Has("#\u00f6pfel"));
        Assert.False(t.Network.Fish.Has("#apfel"));
        var refused = Assert.Throws<InvalidOperationException>(() => ((AppleCat.Irc.Session.IMessageCipher)t.Network.Fish).RoomFor("#\u00e4pfel", 400));
        Assert.Contains("#\u00c4pfel has a key", refused.Message, StringComparison.Ordinal);
    });

    [Fact]
    public void Names_are_found_as_the_server_compares_them() => OneThread.Run(async () =>
    {
        var (server, t) = await Join();
        using var one = server;
        await using var two = t;
        await server.Send(":s 005 me CASEMAPPING=ascii UTF8MAPPING=rfc8265 :ok", ":ann!u@h PRIVMSG #\u00c4 :x", ":\u00c4nn!u@h PRIVMSG me :one", ":\u00e4nn!u@h PRIVMSG me :two", ":A\u0308nn!u@h PRIVMSG me :three");
        await t.Until(() => t.Network.Find("\u00c4nn")?.Lines.Any(l => l.Text == "three") == true, "all in one");
        Assert.Single(t.Network.Conversations, c => c.Kind == ConversationKind.Chat);
        var names = new HashSet<string>(t.Network.Names) { "\u00c4nn" };
        Assert.Contains("a\u0308nn", names);
        var again = new ChatNetwork(t.App, t.Network.Config);
        Assert.True(again.Names.Equals("\u00c4nn", "\u00e4nn"));
    });

    [Fact]
    public void The_login_of_any_service_stays_out_of_what_scripts_get() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: _folder);
        t.App.Current = t.Network.Server;
        t.Network.Config.NickServName = "Accounts";
        Directory.CreateDirectory(In("scripts"));
        File.WriteAllText(In("scripts", "own.js"), "applecat.on('rawLine', e => { store.set('line', e.line); });");
        Assert.Null(t.App.Extensions.Load("own", isPlugin: false));
        t.Network.Handle(new Irc.Net.RawLineEvent("PRIVMSG Accounts :IDENTIFY ann hunter2", IsFromServer: false));
        var kept = File.ReadAllText(In("scripts", "data", "own", "store.json"));
        Assert.Contains("Accounts", kept, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", kept, StringComparison.Ordinal);
    });

    [Fact]
    public void A_log_of_older_versions_is_only_ours_when_it_begins_like_one() => OneThread.Run(async () =>
    {
        File.WriteAllText(In("ours.log"), "--- Log opened Mon Dec 28 10:00:00 2026\nx\n");
        File.WriteAllText(In("notes.txt"), "My notes\n--- Log opened Mon Dec 28 10:00:00 2026\n");
        File.WriteAllLines(In("log-files.txt"), [In("ours.log"), In("notes.txt"), In("gone.log")]);
        foreach (var name in new[] { "ours.log", "notes.txt" })
        {
            File.SetLastWriteTimeUtc(In(name), DateTime.UtcNow.AddDays(-90));
        }

        await using (var log = new TextLog { ListPath = In("own-logs.txt") })
        {
            log.Forget(DateTimeOffset.UtcNow.AddDays(-30));
        }

        Assert.False(File.Exists(In("ours.log")));
        Assert.True(File.Exists(In("notes.txt")));
        Assert.False(File.Exists(In("log-files.txt")));
        Assert.Empty(File.ReadAllLines(In("own-logs.txt")));
    });

    [Fact]
    public void The_debug_report_has_no_names_of_digits() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.App.Current = t.Network.Server;
        Assert.True(await Type(t, "/set usual_nick 1234567"));
        Assert.True(await Type(t, "/set zoom 130"));
        var report = DebugReport.Of(t.App);
        Assert.DoesNotContain("1234567", report, StringComparison.Ordinal);
        Assert.Contains("usual_nick: changed", report, StringComparison.Ordinal);
    });

    [Fact]
    public void Scripts_ask_for_one_line_and_for_what_is_kept() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: _folder);
        t.Network.Handle(ModelTests.Said("ann", "hello", "#a", id: "m1"));
        t.App.Current = t.Network.Find("#a");
        Directory.CreateDirectory(In("scripts"));
        File.WriteAllText(In("scripts", "own.js"), """
            applecat.command("look", (text, where) => [where.line("m1")?.text, where.line("m2"), where.network.keepsHistory("#a"), where.network.keepsHistory("#b")].join(" "));
            """);
        Assert.Null(t.App.Extensions.Load("own", isPlugin: false));
        t.Network.ConfigOf("#b").KeepsHistory = false;
        await Type(t, "/look");
        Assert.Contains("hello  true false", t.App.Announcer.Last, StringComparison.Ordinal);
    });
}
