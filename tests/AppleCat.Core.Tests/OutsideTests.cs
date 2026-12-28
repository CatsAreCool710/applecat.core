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
using AppleCat.Core.Extensions;
using AppleCat.Irc.Protocol;
using AppleCat.Irc.Session;

namespace AppleCat.Core.Tests;

/// <summary>What a second reader of the whole project found.</summary>
public sealed class OutsideTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("applecat-outside-").FullName;

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    private static Task<bool> Type(TestApp t, string text) => Commands.TypedAsync(t.App, t.App.Current!, text);

    private static async Task<(ScriptedServer Server, TestApp App)> In(string capabilities = "", Action<NetworkConfig>? change = null)
    {
        var server = new ScriptedServer();
        var config = server.Config("#a");
        change?.Invoke(config);
        var t = new TestApp(config) { Server = server };
        await t.App.StartAsync();
        await server.Accept(capabilities);
        await server.Send(":me!u@h JOIN #a", ":s 353 me = #a :@me ann", ":s 366 me #a :End");
        await t.Until(() => t.Network.Find("#a") is { IsIn: true, KnowsPeople: true }, "in");
        t.App.Current = t.Network.Find("#a");
        return (server, t);
    }

    private static StoredLine Line(int minute, string text, LineKind kind = LineKind.Message) =>
        new(new DateTimeOffset(2026, 5, 1, 0, 0, 0, TimeSpan.Zero).AddMinutes(minute), kind, "ann", text);

    [Fact]
    public void Find_passes_pages_that_are_hidden_and_takes_in_only_what_it_needs() => OneThread.Run(async () =>
    {
        var history = new HistoryStore(null);
        await using var t = new TestApp(history: history);
        var id = t.Network.Config.Id;
        history.Add(id, "#a", Line(0, "the needle"));
        for (var i = 1; i < 3500; i++)
        {
            history.Add(id, "#a", Line(i, "hay"));
        }

        var where = t.Network.OpenLeft("#a");
        t.App.Current = where;
        await where.Loading;
        var before = where.Lines.Count;
        await Type(t, "/find nowhere");
        Assert.InRange(where.Lines.Count, before, before + 5);
        await Type(t, "/find needle");
        Assert.Contains(where.Lines, l => l.Text == "the needle");
    });

    [Fact]
    public void A_bookmark_goes_along_with_a_new_nick() => OneThread.Run(async () =>
    {
        var (server, t) = await In();
        using var one = server;
        await using var two = t;
        await server.Send(":bob!u@h PRIVMSG me :keep this");
        await t.Until(() => t.Network.Find("bob")?.Lines.Any(l => l.IsChat) == true, "bob");
        var chat = t.Conversation("bob");
        Assert.Null(t.App.Bookmarks.Add(chat, chat.Lines.Last(l => l.IsChat)));
        await server.Send(":bob!u@h JOIN #a", ":bob!u@h NICK rob");
        await t.Until(() => t.Network.Find("rob") is not null, "renamed");
        var kept = Assert.Single(await t.App.Bookmarks.ListAsync());
        Assert.Equal("rob", kept.Conversation);
        Assert.Equal("keep this", (await t.App.OpenAsync(kept.Found))?.Text);
    });

    [Fact]
    public void Drafts_are_kept_as_they_are_now_and_never_from_secret_chats() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var ann = t.Network.OpenChat("ann");
        ann.Draft = "hello";
        t.App.SaveNow();
        t.Network.Remember();
        Assert.Equal("hello", ann.Config!.Draft);
        ann.Draft = "";
        await t.Network.CloseAsync(ann);
        Assert.Equal("", t.Network.OpenChat("ann").Draft);

        // One whose chat is over could have been encrypted.
        var direct = t.Network.Open("=bob", ConversationKind.Direct);
        direct.Draft = "my secret";
        t.Network.Remember();
        Assert.True(direct.Config is null or { Draft: "" });
    });

    [Fact]
    public void Scripts_hear_nothing_of_encrypted_direct_chats() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: _folder);
        Directory.CreateDirectory(t.App.Extensions.ScriptFolder);
        File.WriteAllText(Path.Combine(t.App.Extensions.ScriptFolder, "own.js"), """
            const heard = [];
            for (const what of ["message", "typed", "sending", "line"]) {
              applecat.on(what, e => { heard.push(what + JSON.stringify(e)); });
            }
            applecat.command("heard", { run: () => String(heard.filter(h => h.includes("secret")).length) });
            """);
        Assert.Null(t.App.Extensions.Load("own", isPlugin: false));
        var chat = t.Network.Open("=ann", ConversationKind.Direct);
        t.Network.HearDirect(new MessageEvent { Sender = new IrcSource("ann", "u", "h"), Conversation = "=ann", Text = "a secret", Kind = MessageKind.Message, IsEncrypted = true });
        t.App.Current = chat;
        await Type(t, "my secret");
        await Type(t, "/msg =ann my secret");
        t.App.Current = t.Network.OpenChat("bob");
        t.Listener.Said.Clear();
        await Type(t, "/heard");
        Assert.Contains(t.Listener.Said, s => s.EndsWith('0'));
        Assert.Contains(chat.Lines, l => l.Text == "a secret");
    });

    [Fact]
    public void A_login_to_a_service_of_any_name_shows_no_password() => OneThread.Run(async () =>
    {
        var server = new ScriptedServer();
        using var one = server;
        var config = server.SecureConfig();
        (config.Login, config.NickServName, config.Account) = (LoginKind.NickServ, "Guard", "me");
        await using var t = new TestApp(config) { Server = server };
        t.Secrets.Keep(Secrets.Account(config.Id), "hunter2");
        t.App.Current = t.Network.Server;
        t.App.ShowRawLines(true);
        var raw = new List<string>();
        t.App.RawLine += (_, line) => raw.Add(line.Line);
        await t.App.StartAsync();
        await server.Accept();
        Assert.Contains("hunter2", await server.Expect("PRIVMSG Guard"), StringComparison.Ordinal);
        await t.Until(() => raw.Exists(r => r.Contains("Guard", StringComparison.Ordinal)), "raw");
        Assert.DoesNotContain(raw, r => r.Contains("hunter2", StringComparison.Ordinal));
        Assert.DoesNotContain(t.App.Conversations.SelectMany(c => c.Lines), l => l.Text.Contains("hunter2", StringComparison.Ordinal));
    });

    [Fact]
    public void Deleting_own_data_leaves_files_with_names_like_ours()
    {
        string[] ours = ["settings.json", "settings.json.old", "settings.json.new", "settings.json.old.broken", "history.db", "history.db-wal", "history.db.broken-shm", "errors.log.old"];
        string[] theirs = ["settings.json.txt", "history.db copy", "history.dbx", "words.lexicon.txt"];
        foreach (var name in ours.Concat(theirs))
        {
            File.WriteAllText(Path.Combine(_folder, name), "");
        }

        Assert.Empty(OwnData.Delete(_folder));
        Assert.Equal(theirs.Order(StringComparer.Ordinal), Directory.GetFiles(_folder).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_backup_touches_nothing_beside_it_and_takes_only_its_own() => OneThread.Run(async () =>
    {
        var (path, data, into) = (Path.Combine(_folder, "b.zip"), Path.Combine(_folder, "data"), Path.Combine(_folder, "into"));
        File.WriteAllText(path + ".new", "mine");
        File.WriteAllText(path + ".history", "mine");
        Directory.CreateDirectory(data);
        Directory.CreateDirectory(into);
        await using (var history = new HistoryStore(Path.Combine(data, "history.db")))
        {
            await using var t = new TestApp(history: history, folder: data);
            await history.ReadyAsync();
            await Backup.CreateAsync(t.App, path, hasHistory: true, password: null);
        }

        Assert.Equal("mine", File.ReadAllText(path + ".new"));
        Assert.Equal("mine", File.ReadAllText(path + ".history"));
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
        {
            foreach (var name in new[] { "huge.bin", "themes/a.txt", "scripts/../../../out.js" })
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write("x");
            }
        }

        // One that leads outside is refused, and leaves nothing behind.
        await Assert.ThrowsAsync<InvalidDataException>(() => Backup.PrepareAsync(path, into, null, _ => t0()));
        Assert.Empty(Directory.EnumerateFileSystemEntries(into));
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
        {
            zip.GetEntry("scripts/../../../out.js")!.Delete();
        }

        await Backup.PrepareAsync(path, into, null, _ => t0());
        Backup.Finish(into);
        Assert.False(File.Exists(Path.Combine(into, "huge.bin")));
        Assert.Equal("x", File.ReadAllText(Path.Combine(into, "themes", "a.txt")));
        static MemorySecretStore t0() => new();
    });

    [Fact]
    public void Every_private_chat_is_found_when_the_server_tells_few_at_once() => OneThread.Run(async () =>
    {
        const string History = "batch message-tags server-time draft/chathistory";
        using var server = new ScriptedServer();
        var config = server.Config();
        config.ChatsSeenUpTo = DateTimeOffset.UtcNow.AddDays(-1);
        await using var t = new TestApp(config) { Server = server };
        await t.App.StartAsync();
        await server.Accept(History);
        await server.Send(":s 005 me CHATHISTORY=2 :ok");
        string At(int minutes) => DateTimeOffset.UtcNow.AddMinutes(-minutes).ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture);
        string[] all = [$"#x {At(10)}", $"#y {At(20)}", $"#z {At(30)}", $"ann {At(40)}"];
        for (var i = 0; t.Network.Find("ann") is null; i++)
        {
            Assert.True(i < 12, "never");
            var line = await server.Expect("CHATHISTORY");
            var words = line.Split(' ');
            var batch = $"b{i}";
            string Time(string word) => word[(word.IndexOf('=', StringComparison.Ordinal) + 1)..];
            if (words[1] == "TARGETS")
            {
                var (one, other) = (Time(words[2]), Time(words[3]));
                var (from, to) = string.CompareOrdinal(one, other) < 0 ? (one, other) : (other, one);
                var within = all.Where(a => string.CompareOrdinal(a.Split(' ')[1], from) >= 0 && string.CompareOrdinal(a.Split(' ')[1], to) <= 0).Take(2);
                await server.Send([$":s BATCH +{batch} draft/chathistory-targets", .. within.Select(w => $"@batch={batch} :s CHATHISTORY TARGETS {w.Split(' ')[0]} {w.Split(' ')[1]}"), $":s BATCH -{batch}"]);
            }
            else
            {
                await server.Send($":s BATCH +{batch} chathistory {words[2]}", $"@batch={batch};time={At(40)};msgid=m1 :ann!u@h PRIVMSG me :are you there", $":s BATCH -{batch}");
                await Task.Delay(100, TestContext.Current.CancellationToken);
            }
        }
    });

    [Fact]
    public void A_ban_that_someone_else_set_again_stays() => OneThread.Run(async () =>
    {
        var (server, t) = await In();
        using var one = server;
        await using var two = t;
        var now = t.App.Clock.GetUtcNow();
        t.Network.Config.TimedModes.Add(new() { Channel = "#a", Mode = 'b', Mask = "x!*@*", At = now, Made = now.AddHours(-1) });
        t.App.Tick();
        await server.Expect("MODE #a +b");
        await server.Send($":s 367 me #a x!*@* bob!u@h {now.AddMinutes(-5).ToUnixTimeSeconds()}", ":s 368 me #a :End");
        await t.Until(() => t.Network.Config.TimedModes.Count == 0, "forgotten");
        Assert.Contains(t.Listener.Said, s => s.EndsWith("bob set it again since, so it stays", StringComparison.Ordinal));

        // Someone who takes a ban away ends its time too.
        t.Network.Config.TimedModes.Add(new() { Channel = "#a", Mode = 'b', Mask = "y!*@*", At = now.AddHours(1), Made = now });
        await server.Send(":bob!u@h MODE #a -b y!*@*");
        await t.Until(() => t.Network.Config.TimedModes.Count == 0, "gone");
        Assert.DoesNotContain(server.Received, r => r.Contains("-b", StringComparison.Ordinal));
    });

    [Fact]
    public void A_ban_is_lifted_again_when_the_server_did_not_do_it() => OneThread.Run(async () =>
    {
        var (server, t) = await In();
        using var one = server;
        await using var two = t;
        var now = t.App.Clock.GetUtcNow();
        var timed = new TimedMode { Channel = "#a", Mode = 'b', Mask = "x!*@*", At = now, Made = now.AddHours(-1) };
        t.Network.Config.TimedModes.Add(timed);
        t.App.Tick();
        await server.Expect("MODE #a +b");
        await server.Send($":s 367 me #a x!*@* me!u@h {now.AddHours(-1).ToUnixTimeSeconds()}", ":s 368 me #a :End");
        await server.Expect("MODE #a -b x!*@*");
        Assert.Single(t.Network.Config.TimedModes);
        await server.Send(":me!u@h MODE #a -b x!*@*");
        await t.Until(() => t.Network.Config.TimedModes.Count == 0, "done");
    });

    [Fact]
    public void An_update_that_fails_leaves_the_script_and_its_files_as_they_were()
    {
        static void Write(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }

        var (made, there) = (Path.Combine(_folder, "made"), Path.Combine(_folder, "there"));
        Write(Path.Combine(made, "a.js"), "// new");
        Write(Path.Combine(made, "a", "words.txt"), "new");
        Write(Path.Combine(there, "a", "words.txt"), "old");

        // A folder in the place of the script can't be replaced by a file.
        Directory.CreateDirectory(Path.Combine(there, "a.js"));
        Assert.ThrowsAny<Exception>(() => ExtensionPackage.OfScript(Path.Combine(made, "a.js")).PutIn(there));
        Assert.Equal("old", File.ReadAllText(Path.Combine(there, "a", "words.txt")));
        Directory.Delete(Path.Combine(there, "a.js"));
        ExtensionPackage.OfScript(Path.Combine(made, "a.js")).PutIn(there);
        Assert.Equal("new", File.ReadAllText(Path.Combine(there, "a", "words.txt")));
        Assert.Equal("// new", File.ReadAllText(Path.Combine(there, "a.js")));
    }

    [Fact]
    public async Task A_log_that_was_there_before_is_never_deleted()
    {
        var (mine, ours, list) = (Path.Combine(_folder, "mine.log"), Path.Combine(_folder, "ours.log"), Path.Combine(_folder, "log-files.txt"));
        File.WriteAllText(mine, "my own\n");
        await using (var log = new TextLog { ListPath = list })
        {
            foreach (var name in new[] { mine, ours })
            {
                log.Add(new LogStyle(_folder, name), "Net", "#a", Line(0, "hi"));
            }
        }

        foreach (var file in new[] { mine, ours })
        {
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddYears(-1));
        }

        await using (var log = new TextLog { ListPath = list })
        {
            log.Forget(DateTimeOffset.UtcNow.AddDays(-30));
        }

        Assert.True(File.Exists(mine));
        Assert.False(File.Exists(ours));
    }

    [Fact]
    public void Private_files_are_only_for_the_user()
    {
        var file = Path.Combine(_folder, "deep", "settings.json");
        SafeFile.Write(file, "{}");
        Assert.Equal("{}", File.ReadAllText(file));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
        }
    }

    [Fact]
    public void Those_who_wait_still_do_after_a_restart() => OneThread.Run(async () =>
    {
        var config = new NetworkConfig { Name = "Net", Host = "irc.test", Nick = "me" };
        var settings = new Settings { Networks = [config] };
        settings.Preferences.HoldsStrangers = true;
        await using (var t = new TestApp(settings: settings))
        {
            t.Network.Handle(new MessageEvent { Sender = new IrcSource("eve", "u", "h"), Conversation = "eve", Text = "hello there", Kind = MessageKind.Message, Time = DateTimeOffset.UtcNow });
            Assert.Equal("eve", Assert.Single(t.Network.Strangers.Waiting).Nick);
            t.Network.Remember();
        }

        await using var later = new TestApp(settings: settings);
        Assert.Equal("eve", Assert.Single(later.Network.Strangers.Waiting).Nick);
        Assert.True(later.Network.Strangers.Accept("eve"));
        Assert.Contains(later.Conversation("eve").Lines, l => l.Text == "hello there");
        later.Network.Remember();
        Assert.Empty(config.Requests);
    });

    [Fact]
    public void Scripts_know_what_was_sent_and_what_is_kept() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: _folder);
        t.App.Current = t.Network.OpenChat("ann");
        Directory.CreateDirectory(t.App.Extensions.ScriptFolder);
        File.WriteAllText(Path.Combine(t.App.Extensions.ScriptFolder, "own.js"), """
            applecat.command("try", { run: async (_, where) => `${where.network.key} ${where.keepsHistory} ${await where.notice("hi")}` });
            """);
        Assert.Null(t.App.Extensions.Load("own", isPlugin: false));
        await Type(t, "/try");
        await t.Until(() => t.Listener.Said.Exists(s => s.EndsWith($"{t.Network.Config.Id} true false", StringComparison.Ordinal)), "told", 5);
    });
}
