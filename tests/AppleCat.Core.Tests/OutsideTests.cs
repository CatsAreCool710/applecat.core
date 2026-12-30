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
    public void The_first_letter_in_an_English_description_stays_English()
    {
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("tr-TR");
        Assert.Equal("Image", Wording.Capital("image"));
    }

    [Theory]
    [InlineData(1800)]
    [InlineData(2100)]
    public void An_unusual_date_can_still_be_told(int year)
    {
        // This calendar has neither year. Newer systems no longer use it by themselves there.
        var culture = (System.Globalization.CultureInfo)System.Globalization.CultureInfo.GetCultureInfo("ar-SA").Clone();
        culture.DateTimeFormat.Calendar = new System.Globalization.UmAlQuraCalendar();
        System.Globalization.CultureInfo.CurrentCulture = culture;
        var time = new DateTimeOffset(year, 3, 3, 15, 0, 0, TimeSpan.Zero);
        var now = DateTimeOffset.UnixEpoch;
        var local = time.ToLocalTime();
        var expected = local.ToString("f", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(expected, Wording.Moment(time));
        Assert.Equal(expected, Wording.Until(time, now));
        Assert.Equal(expected, Wording.Coming(time, now));
        Assert.Equal(local.ToString("D", System.Globalization.CultureInfo.InvariantCulture), Wording.Day(time));
        Assert.Equal(local.ToString("yyyy", System.Globalization.CultureInfo.InvariantCulture), Wording.Time(time, TimeFormat.Custom, false, "yyyy"));
    }

    [Fact]
    public void The_hour_alone_can_be_chosen_as_the_time() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Assert.Null(Wording.WhyNotTimePattern("H"));
        Assert.NotNull(Wording.WhyNotTimePattern("%"));
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/set timestamp_format H"));
        var time = DateTimeOffset.UnixEpoch;
        Assert.Equal(time.ToLocalTime().ToString("%H", System.Globalization.CultureInfo.CurrentCulture), new Wording(() => t.App.Preferences).Time(time));
    });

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

    /// <summary>What a bouncer has of a private chat that was closed here half an hour ago.</summary>
    [Theory]
    [InlineData("nothing new", "", false)]
    [InlineData("written down later than it was said", "", false, 20)]
    [InlineData("a new message", "ann PRIVMSG 10", true)]
    [InlineData("only what the user sent from another device", "me PRIVMSG 10", false)]
    [InlineData("only a notice", "ann NOTICE 10", false)]
    [InlineData("read on another device", "ann PRIVMSG 10", false, 0, 5)]
    [InlineData("one read on another device, and one after that", "ann PRIVMSG 10", true, 0, 15)]
    public void A_closed_chat_opens_only_for_something_new(string what, string newer, bool isOpened, int listedAt = 0, int readAt = 0) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config();
        var now = DateTimeOffset.UtcNow;
        string At(int minutes) => now.AddMinutes(-minutes).ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture);

        // It was closed before everything that was missed had come, so that is known only until long ago.
        config.Conversations.Add(new() { Name = "ann", CaughtUpTo = now.AddHours(-3), ClosedAt = now.AddMinutes(-30) });
        await using var t = new TestApp(config) { Server = server };
        await t.App.StartAsync();
        await server.Accept("batch message-tags server-time draft/chathistory draft/read-marker");
        await server.Expect("CHATHISTORY TARGETS");
        var words = newer.Split(' ');
        var last = newer.Length > 0 ? At(int.Parse(words[2], System.Globalization.CultureInfo.InvariantCulture)) : At(listedAt > 0 ? listedAt : 30);
        await server.Send(":s BATCH +t draft/chathistory-targets", $"@batch=t :s CHATHISTORY TARGETS ann {last}", ":s BATCH -t");
        if (newer.Length > 0 || listedAt > 0)
        {
            await server.Expect("MARKREAD ann");
            await server.Send($":s MARKREAD ann {(readAt > 0 ? "timestamp=" + At(readAt) : "*")}");
            if (readAt != 5)
            {
                var asked = DateTimeOffset.Parse((await server.Expect("CHATHISTORY AFTER ann")).Split('=', ' ')[4], System.Globalization.CultureInfo.InvariantCulture);
                Assert.InRange((now.AddMinutes(readAt > 0 ? -readAt : -30) - asked).TotalSeconds, 0, 1.01);
                await server.Send(":s BATCH +h chathistory ann", $"@batch=h;time={At(readAt > 0 ? readAt : 30)};msgid=n0 :ann!u@h PRIVMSG me :the last before");
                if (newer.Length > 0)
                {
                    await server.Send($"@batch=h;time={last};msgid=n1 :{words[0]}!u@h {words[1]} {(words[0] == "me" ? "ann" : "me")} :hello again");
                }

                await server.Send(":s BATCH -h");
                if (newer.Length == 0)
                {
                    // Nothing in it was new, so it is asked whether there is more.
                    await server.Expect("CHATHISTORY AFTER ann");
                    await server.Send(":s BATCH +i chathistory ann", ":s BATCH -i");
                }
            }
        }

        if (isOpened)
        {
            await t.Until(() => t.Network.Find("ann") is not null, "opened for " + what);
            Assert.Null(t.Network.Find("ann")!.Config!.ClosedAt);
        }
        else
        {
            await t.Until(() => config.ChatsSeenUpTo is not null, "looked at for " + what);
            Assert.True(t.Network.Find("ann") is null, what);
        }

        Assert.Empty(t.Failures);
    });

    [Fact]
    public void Closing_a_chat_goes_by_what_was_said_last() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var noon = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        MessageEvent Said(string text, int minute, bool isHistory = false) => ModelTests.Said("ann", text, "ann", id: text) with { Time = noon.AddMinutes(minute), IsHistory = isHistory };
        t.Network.Handle(Said("one", 0));
        await t.Network.CloseAsync(t.Network.Find("ann")!);
        var its = t.Network.Config.Conversations.Single(c => c.Name == "ann");
        Assert.Equal(noon, its.ClosedAt);
        t.Network.Handle(Said("one", 0, isHistory: true));
        t.Network.Handle(Said("before", -5, isHistory: true));
        Assert.Null(t.Network.Find("ann"));

        // Live it opens, even with a time from a little before.
        t.Network.Handle(Said("two", -1));
        Assert.NotNull(t.Network.Find("ann"));
        Assert.Null(its.ClosedAt);
        await t.Network.CloseAsync(t.Network.Find("ann")!);
        t.Network.Handle(Said("three", 5, isHistory: true));
        Assert.NotNull(t.Network.Find("ann"));

        // With nothing in it, it is closed now.
        await t.Network.CloseAsync(t.Network.OpenChat("bob"));
        Assert.InRange(t.Network.Config.Conversations.Single(c => c.Name == "bob").ClosedAt!.Value, t.App.Clock.GetUtcNow().AddMinutes(-1), t.App.Clock.GetUtcNow());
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
        Assert.DoesNotContain(await server.Rest(t), r => r.Contains("-b", StringComparison.Ordinal));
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
