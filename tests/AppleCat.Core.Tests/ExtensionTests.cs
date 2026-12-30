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

using System.Reflection;
using System.Text;
using AppleCat.Core;
using AppleCat.Core.Extensions;
using AppleCat.Irc.Protocol;
using AppleCat.Irc.Session;
using Microsoft.Extensions.Time.Testing;

namespace AppleCat.Core.Tests;

public sealed class ExtensionTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "applecat-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private TestApp Start(string? script = null, TimeProvider? clock = null)
    {
        var t = new TestApp(clock: clock, folder: _folder);
        t.Network.OpenChat("ann");
        t.App.Current = t.Network.Find("ann");
        if (script is not null)
        {
            Assert.Null(Load(t, "own", script));
        }

        return t;
    }

    private static string? Load(TestApp t, string name, string script)
    {
        Directory.CreateDirectory(t.App.Extensions.ScriptFolder);
        File.WriteAllText(Path.Combine(t.App.Extensions.ScriptFolder, name + ".js"), script);
        return t.App.Extensions.Load(name, isPlugin: false);
    }

    private static MessageEvent From(string nick, string text) => new()
    {
        Sender = new IrcSource(nick, "u", "h"),
        Conversation = nick,
        Text = text,
        Kind = MessageKind.Message,
    };

    private static List<string> Said(TestApp t) => [.. t.Listener.Said.Select(s => s.StartsWith("! ", StringComparison.Ordinal) ? s[2..] : s)];

    private static Task<bool> Type(TestApp t, string text) => Commands.TypedAsync(t.App, t.App.Current!, text);

    private static List<string> Texts(TestApp t, string where = "ann") => [.. t.Conversation(where).Lines.Where(l => l.Kind != LineKind.Day).Select(l => l.PlainText)];

    [Fact]
    public void A_working_update_loads_an_enabled_script_even_after_a_failure() => OneThread.Run(async () =>
    {
        await using var t = Start();
        var all = t.App.Extensions;
        Directory.CreateDirectory(all.ScriptFolder);
        File.WriteAllText(all.ScriptPath("own"), "missing();");
        t.App.Settings.Extensions["own"] = new() { IsOn = true };
        all.Start();
        Assert.Single(t.Failures);
        t.Failures.Clear();
        Assert.Null(all.Find("own"));

        var file = Path.Combine(_folder, "own.js");
        File.WriteAllText(file, "applecat.command('hello', () => applecat.speak('fixed'));");
        Assert.Null(all.Install(ExtensionPackage.OfScript(file), loads: false));
        Assert.True(await Type(t, "/hello"));
        Assert.Equal("fixed", Said(t)[^1]);
    });

    [Fact]
    public void When_a_script_update_fails_the_old_script_and_its_files_come_back() => OneThread.Run(async () =>
    {
        await using var t = Start();
        var all = t.App.Extensions;
        var folder = Directory.CreateDirectory(Path.Combine(_folder, "own")).FullName;
        ExtensionPackage Make(string version, string start = "")
        {
            var file = Path.Combine(_folder, "own.js");
            File.WriteAllText(Path.Combine(folder, "words.txt"), version);
            File.WriteAllText(file, $"// @version {version}\n// @file words.txt Words\n{start}\napplecat.command('hello', () => applecat.speak('{version}'));");
            return ExtensionPackage.OfScript(file);
        }

        Assert.Null(all.Install(Make("1.0"), loads: true));
        var problem = all.Install(Make("1.1", "missing();"), loads: false);
        Assert.Single(t.Failures);
        t.Failures.Clear();
        Assert.Contains("from before is still there", problem, StringComparison.Ordinal);
        Assert.Equal("1.0", all.InfoOf("own", false).Version);
        Assert.Equal("1.0", File.ReadAllText(Path.Combine(all.ScriptFolder, "own", "words.txt")));
        Assert.True(await Type(t, "/hello"));
        Assert.Equal("1.0", Said(t)[^1]);
        Assert.Null(all.Install(Make("1.2"), loads: false));
        Assert.True(await Type(t, "/hello"));
        Assert.Equal("1.2", Said(t)[^1]);
    });

    [Fact]
    public void A_typing_mistake_keeps_the_previous_script_running() => OneThread.Run(async () =>
    {
        await using var t = Start("applecat.command('hello', () => applecat.speak('still here'));");
        Assert.Contains("line 1", Load(t, "own", "let = ;"), StringComparison.Ordinal);
        t.Failures.Clear();
        Assert.True(await Type(t, "/hello"));
        Assert.Equal("still here", Said(t)[^1]);
    });

    [Theory]
    [InlineData("needs 0.1.0, API 99", "needs a newer AppleCat")]
    [InlineData("systems Elsewhere", "works only on Elsewhere")]
    public void A_script_that_would_not_work_is_not_loaded(string need, string message) => OneThread.Run(async () =>
    {
        await using var t = Start();
        var all = t.App.Extensions;
        Directory.CreateDirectory(all.ScriptFolder);
        File.WriteAllText(all.ScriptPath("own"), "// @" + need);
        Assert.False(await Type(t, "/script load own"));
        Assert.Contains(message, Said(t)[^1], StringComparison.Ordinal);
        Assert.Null(all.Find("own"));
    });

    [Fact]
    public void An_unloaded_script_can_be_turned_off_after_it_failed_at_the_start() => OneThread.Run(async () =>
    {
        await using var t = Start();
        var all = t.App.Extensions;
        Directory.CreateDirectory(all.ScriptFolder);
        File.WriteAllText(all.ScriptPath("own"), "missing();");
        t.App.Settings.Extensions["own"] = new() { IsOn = true };
        all.Start();
        Assert.Single(t.Failures);
        t.Failures.Clear();
        Assert.False(await Type(t, "/plugin unload own"));
        Assert.True(await Type(t, "/script unload OWN"));
        Assert.Equal("own won't be loaded at the start any more", Said(t)[^1]);
        Assert.False(t.App.Settings.Extensions["own"].IsOn);
        all.Start();
        Assert.Empty(t.Failures);
    });

    [Fact]
    public void A_failed_script_leaves_no_capability_to_be_asked_for() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config(), folder: _folder) { Server = server };
        Assert.Contains("missing", Load(t, "own", "applecat.wantCapability('example.org/badges'); missing();"), StringComparison.Ordinal);
        t.Failures.Clear();
        await t.App.StartAsync();
        await server.Accept("message-tags example.org/badges");
        await t.Until(() => t.Network.IsConnected, "connected");
        Assert.DoesNotContain(await server.Rest(t), line => line.StartsWith("CAP REQ", StringComparison.Ordinal) && line.Contains("example.org/badges", StringComparison.Ordinal));
    });

    [Fact]
    public void Two_mistakes_that_take_turns_are_told_once_each() => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider();
        await using var t = Start("", clock);
        var all = t.App.Extensions;
        void Tell(string text) => all.Report(all.Find("own")!, new InvalidOperationException(text));
        for (var i = 0; i < 20; i++)
        {
            Tell("first");
            Tell("second");
        }

        var count = t.Failures.Count;
        t.Failures.Clear();
        Assert.Equal(2, count);
        Assert.Equal(["own: first", "own: second"], Said(t));
        Tell("third");
        Tell("fourth");
        Assert.Single(t.Failures);
        clock.Advance(TimeSpan.FromMinutes(10));
        Tell("first");
        Assert.Equal(2, t.Failures.Count);
        Assert.Null(all.Load("own", false));
        Tell("first");
        Assert.Equal(3, t.Failures.Count);
        t.Failures.Clear();
    });

    [Fact]
    public void A_draft_remembers_the_script_that_was_open_before_typing() => OneThread.Run(async () =>
    {
        await using var t = Start("1");
        var path = t.App.Extensions.ScriptPath("own");
        var draft = new ScriptDraft(path);
        Assert.Equal(DraftState.None, draft.State);
        draft.Keep("first");
        var kept = new ScriptDraft(path);
        Assert.Equal(DraftState.There, kept.State);
        Assert.Equal("first", kept.Text);

        var time = File.GetLastWriteTimeUtc(path);
        Assert.Null(t.App.Extensions.Save("own", "2"));
        File.SetLastWriteTimeUtc(path, time);
        draft.Keep("second");
        var changed = new ScriptDraft(path);
        Assert.Equal(DraftState.ScriptChanged, changed.State);
        Assert.Equal("second", changed.Text);
        changed.Keep("third");
        Assert.Equal(DraftState.ScriptChanged, new ScriptDraft(path).State);
        changed.Forget();
        Assert.Equal(DraftState.None, new ScriptDraft(path).State);
    });

    [Theory]
    [InlineData(-1, DraftState.ScriptChanged)]
    [InlineData(1, DraftState.There)]
    public void Older_drafts_are_compared_by_time(int days, DraftState expected) => OneThread.Run(async () =>
    {
        await using var t = Start("1");
        var path = t.App.Extensions.ScriptPath("own");
        File.WriteAllText(path + ".unsaved", "before");
        File.SetLastWriteTimeUtc(path + ".unsaved", File.GetLastWriteTimeUtc(path).AddDays(days));
        var draft = new ScriptDraft(path);
        Assert.Equal(expected, draft.State);
        Assert.Equal("before", draft.Text);
    });

    [Fact]
    public void An_unreadable_draft_stays_even_when_the_new_changes_are_forgotten() => OneThread.Run(async () =>
    {
        await using var t = Start("1");
        var path = t.App.Extensions.ScriptPath("own");
        var old = path + ".unsaved";
        File.WriteAllText(old, "unread");
        ScriptDraft draft;
        using (var held = File.Open(old, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            draft = new ScriptDraft(path);
            Assert.Equal(DraftState.Unreadable, draft.State);
            Assert.Equal(old, draft.FileName);
            Assert.False(string.IsNullOrWhiteSpace(draft.Problem));
        }

        draft.Forget();
        draft.Keep("new");
        Assert.NotEqual(old, draft.FileName);
        Assert.Empty(draft.Problem);
        Assert.Equal("new", new ScriptDraft(path).Text);
        draft.Forget();
        Assert.Equal("unread", File.ReadAllText(old));
        Assert.Equal("unread", new ScriptDraft(path).Text);
    });

    [Fact]
    public void Choosing_the_newer_script_keeps_its_next_changes_separate() => OneThread.Run(async () =>
    {
        await using var t = Start("1");
        var path = t.App.Extensions.ScriptPath("own");
        var old = new ScriptDraft(path);
        old.Keep("earlier");
        File.WriteAllText(path, "updated");
        var edit = new ScriptDraft(path);
        Assert.Equal(DraftState.ScriptChanged, edit.State);
        edit.StartFromCurrent();
        edit.Forget();
        Assert.Equal("earlier", File.ReadAllText(old.FileName));
        edit.Keep("latest");
        Assert.NotEqual(old.FileName, edit.FileName);
        Assert.Equal("earlier", File.ReadAllText(old.FileName));
        var reopened = new ScriptDraft(path);
        Assert.Equal(DraftState.There, reopened.State);
        Assert.Equal("latest", reopened.Text);
        reopened.Forget();
        Assert.Equal(DraftState.ScriptChanged, new ScriptDraft(path).State);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_draft_that_was_not_chosen_goes_once_the_newer_script_is_saved(bool isChanged) => OneThread.Run(async () =>
    {
        await using var t = Start("1");
        var path = t.App.Extensions.ScriptPath("own");
        var old = new ScriptDraft(path);
        old.Keep("earlier");
        File.WriteAllText(path, "updated");
        var edit = new ScriptDraft(path);
        edit.StartFromCurrent();
        edit.Keep("latest");
        if (isChanged)
        {
            old.Keep("another editor wrote on");
        }

        edit.ForgetDeclined();
        edit.ForgetDeclined();
        Assert.Equal(isChanged, File.Exists(old.FileName));
        Assert.Equal(isChanged, File.Exists(old.FileName + ".from"));
        Assert.Equal("latest", File.ReadAllText(edit.FileName));
        edit.Forget();
        Assert.Equal(isChanged ? DraftState.ScriptChanged : DraftState.None, new ScriptDraft(path).State);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_removed_script_can_be_got_back_where_the_system_keeps_it(bool hasPlace) => OneThread.Run(async () =>
    {
        await using var t = Start("1");
        var extensions = t.App.Extensions;
        var path = extensions.ScriptPath("own");
        var bin = path + ".kept";
        extensions.Trash = new("the bin", f =>
        {
            Assert.Equal(path, f);
            if (hasPlace)
            {
                File.Move(f, bin);
            }

            return hasPlace;
        });
        var gone = extensions.InfoOf("own", isPlugin: false);
        Assert.Null(extensions.Remove("own", isPlugin: false));
        Assert.False(File.Exists(path));
        Assert.Equal(hasPlace, File.Exists(bin));
        Assert.Equal("own removed" + (hasPlace ? ". You can get the script back from the bin" : ""), extensions.Farewell(gone));
    });

    [Fact]
    public void Starting_from_a_saved_script_leaves_another_editors_draft_alone() => OneThread.Run(async () =>
    {
        await using var t = Start("1");
        var path = t.App.Extensions.ScriptPath("own");
        var other = new ScriptDraft(path);
        other.Keep("another editor");
        var saved = new ScriptDraft(path);
        Assert.Equal(DraftState.There, saved.State);
        saved.StartFromCurrent();
        saved.Keep("my next changes");
        Assert.NotEqual(other.FileName, saved.FileName);
        Assert.Equal("another editor", File.ReadAllText(other.FileName));
        Assert.Equal("my next changes", new ScriptDraft(path).Text);
        saved.Forget();
        Assert.Equal("another editor", new ScriptDraft(path).Text);
    });

    [Fact]
    public void Two_editors_do_not_overwrite_each_others_drafts() => OneThread.Run(async () =>
    {
        await using var t = Start("1");
        var path = t.App.Extensions.ScriptPath("own");
        var original = new ScriptDraft(path);
        original.Keep("initial");
        var second = new ScriptDraft(path);
        original.Keep("first");
        second.Keep("second");
        Assert.NotEqual(original.FileName, second.FileName);
        Assert.Equal("first", File.ReadAllText(original.FileName));
        var third = new ScriptDraft(path);
        second.Keep("second again");
        third.Keep("third");
        second.Forget();
        Assert.Equal("third", new ScriptDraft(path).Text);
        third.Forget();
        Assert.Equal("first", new ScriptDraft(path).Text);
    });

    [Fact]
    public void An_unreadable_draft_marker_leaves_both_files_alone() => OneThread.Run(async () =>
    {
        await using var t = Start("1");
        var path = t.App.Extensions.ScriptPath("own");
        var original = new ScriptDraft(path);
        original.Keep("first");
        var mark = original.FileName + ".from";
        var before = File.ReadAllText(mark);
        using (var held = File.Open(mark, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var second = new ScriptDraft(path);
            Assert.Equal(DraftState.Unreadable, second.State);
            Assert.False(string.IsNullOrWhiteSpace(second.Problem));
            second.Keep("second");
            Assert.NotEqual(original.FileName, second.FileName);
            second.Forget();
        }

        Assert.Equal(before, File.ReadAllText(mark));
        Assert.Equal("first", new ScriptDraft(path).Text);
    });

    [Fact]
    public void A_script_sees_and_sets_what_is_in_the_message_box() => OneThread.Run(async () =>
    {
        await using var t = Start("""
            applecat.command("setdraft", (text, where) => { where.draft = text; });
            applecat.command("adddraft", (text, where) => { where.draft += ` ${text}`; });
            applecat.command("bobdraft", text => { applecat.conversation("bob").draft = text; });
            """);
        var ann = t.Conversation("ann");
        ann.Draft = "started";
        ann.Give("a reply");
        Assert.True(await Type(t, "/adddraft more"));
        Assert.Equal(("started a reply more", ""), (ann.Draft, ann.TakeWaiting()));
        Assert.True(await Type(t, "/setdraft other"));
        Assert.Equal("other", ann.Draft);
        Assert.True(await Type(t, "/setdraft"));
        Assert.Empty(ann.Draft);

        // With a window, it is the box itself.
        var client = new ExtensionWindowTests.Program { Input = "started" };
        t.App.Client = client;
        Assert.True(await Type(t, "/adddraft more"));
        Assert.Equal(("started more", ""), (client.Input, ann.TakeWaiting()));

        // Elsewhere it waits there, and beside this one it can't undo what is being written.
        var bob = t.Network.OpenChat("bob");
        Assert.True(await Type(t, "/bobdraft hello"));
        Assert.Equal(("hello", ""), (bob.Draft, bob.TakeWaiting()));
        Assert.Null(t.App.Splits.Open(bob, isBelow: false));
        t.App.Current = ann;
        Assert.True(await Type(t, "/bobdraft again"));
        Assert.Equal(("hello", "again"), (bob.Draft, bob.TakeWaiting()));
    });

    [Fact]
    public void What_a_plugin_needs_is_found_beside_it()
    {
        // No list of .NET says so in an app on a Mac.
        Directory.CreateDirectory(Path.Combine(_folder, "de"));
        var native = OperatingSystem.IsWindows() ? "purr.dll" : OperatingSystem.IsMacOS() ? "libpurr.dylib" : "libpurr.so";
        foreach (var file in new[] { "Tags.dll", Path.Combine("de", "Tags.resources.dll"), native })
        {
            File.WriteAllText(Path.Combine(_folder, file), "");
        }

        Assert.Equal(Path.Combine(_folder, "Tags.dll"), PluginRunner.LibraryIn(_folder, new("Tags, Version=1.2.3.0")));
        Assert.Equal(Path.Combine(_folder, "de", "Tags.resources.dll"), PluginRunner.LibraryIn(_folder, new("Tags.resources, Culture=de")));
        Assert.Null(PluginRunner.LibraryIn(_folder, new("Other")));
        Assert.Equal(Path.Combine(_folder, native), PluginRunner.NativeIn(_folder, "purr"));
        Assert.Null(PluginRunner.NativeIn(_folder, "other"));
    }

    [Theory]
    [InlineData(2, "where.fold('ann')", "e.isPublic", "where.keepsHistory", "fetch(url, { redirect: 'manual' })")]
    [InlineData(3, "net.traffic")]
    [InlineData(4, "net.host", "e.tags", "e.senderRoles", "e.note", "e.parameters", "applecat.on('serverReply', f)")]
    [InlineData(4, "applecat.on('message', ({ tags, note }) => {})")]
    [InlineData(5, "applecat.can('menus')")]
    [InlineData(6, "where.loadOlder()", "line.replyTo")]
    [InlineData(7, "where.line(id)", "net.keepsHistory(name)")]
    [InlineData(8, "applecat.uuid()")]
    [InlineData(10, "applecat.help('About')")]
    [InlineData(11, "applecat.use('one')", "applecat.provide({})", "applecat.limit(2, 1)", "applecat.waitFor(here)",
        "applecat.seconds('1h')", "applecat.messages(text)", "applecat.openLink(url)", "net.whisper(nick, text)",
        "e.isTalk", "new URL(text)", "URL.canParse(text)", "applecat.command('a', { forms:{} })", "applecat.command('b', { words: {} })")]
    [InlineData(11, "applecat.command('a', { forms })", "applecat.command('a', { words: choices, run })")]
    [InlineData(11, "applecat.command('a', { run() {}, words })", "applecat.command('b', { run() {}, forms: choices })",
        "applecat.command('c', { 'words': choices, run })", "applecat.command('d', { forms, run })")]
    [InlineData(11, "applecat['command']('a', { forms: {} })", "const opts = { words: {} }; applecat.command('a', opts)",
        "function start() { const opts = { forms }; applecat.command('a', opts); }")]
    public void The_script_check_knows_when_each_feature_came(int api, params string[] examples) =>
        CheckFeatures(api, examples);

    private void CheckFeatures(int api, params string[] examples)
    {
        Directory.CreateDirectory(_folder);
        var file = Path.Combine(_folder, "own.js");
        Assert.All(examples, example =>
        {
            List<string> Check(int needs)
            {
                File.WriteAllText(file, $"// A test.\n// @needs 0.1.0, API {needs}\n{example};");
                return ExtensionCheck.Script(file);
            }

            Assert.Contains(Check(api - 1), line => line.Contains($"came with API {api}.", StringComparison.Ordinal));
            Assert.DoesNotContain(Check(api), line => line.Contains("came with API", StringComparison.Ordinal));
        });
    }

    [Fact]
    public void The_check_covers_each_name_with_an_api_number_in_the_guide()
    {
        var guide = ScriptGuide();
        var features = System.Text.RegularExpressions.Regex.Matches(guide, @"(?m)^- `(?:applecat\.)?(?<name>new URL|\w+)\b.*?Needs API (?<api>\d+)\.");
        Assert.NotEmpty(features);
        foreach (System.Text.RegularExpressions.Match feature in features)
        {
            var name = feature.Groups["name"].Value;
            var api = int.Parse(feature.Groups["api"].Value, System.Globalization.CultureInfo.InvariantCulture);
            var example = name switch
            {
                "new URL" => "new URL(text)",
                "traffic" => "net.traffic",
                "whisper" or "keepsHistory" => $"net.{name}(text)",
                "loadOlder" or "line" => $"where.{name}(id)",
                _ => $"applecat.{name}(text)",
            };
            CheckFeatures(api, example);
        }
    }

    [Theory]
    [InlineData("complete: (words, where) => suggest(words, where)")]
    [InlineData("complete: function (forms, where) { return []; }")]
    [InlineData("complete: (one, words, where) => []")]
    [InlineData("complete: suggest(words, where)")]
    [InlineData("about: 'words, forms and examples'")]
    [InlineData("run() { const own = { words: {} }; }")]
    public void Names_inside_command_values_do_not_raise_the_api_number(string member)
    {
        Directory.CreateDirectory(_folder);
        var file = Path.Combine(_folder, "own.js");
        File.WriteAllText(file, $"// A test.\n// @needs 0.1.0, API 10\napplecat.command('a', {{ {member} }});");
        var problems = ExtensionCheck.Script(file);
        Assert.DoesNotContain(problems, line => line.Contains("came with API", StringComparison.Ordinal));
        Assert.DoesNotContain(problems, line => line.StartsWith("It has a mistake", StringComparison.Ordinal));
    }

    [Fact]
    public void Another_variable_with_the_same_name_is_unrelated_to_the_command()
    {
        Directory.CreateDirectory(_folder);
        var file = Path.Combine(_folder, "own.js");
        File.WriteAllText(file, "// A test.\n// @needs 0.1.0, API 10\nconst opts = { words: {} }; function start(opts) { applecat.command('a', opts); }");
        Assert.DoesNotContain(ExtensionCheck.Script(file), line => line.Contains("came with API", StringComparison.Ordinal));
    }

    [Fact]
    public void An_unfinished_command_still_reports_the_parse_error()
    {
        Directory.CreateDirectory(_folder);
        var file = Path.Combine(_folder, "own.js");
        File.WriteAllText(file, "// A test.\n// @needs 0.1.0, API 10\napplecat.command('a', { forms: {");
        var problem = Assert.Throws<InvalidDataException>(() => ExtensionCheck.Script(file));
        Assert.Contains("The script has a mistake", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Words_and_host_can_also_be_names_of_the_scripts_own()
    {
        Directory.CreateDirectory(_folder);
        var file = Path.Combine(_folder, "own.js");
        File.WriteAllText(file, "// A test.\nconst words = [], host = 'localhost', forms = {}, note = 'later';");
        Assert.DoesNotContain(ExtensionCheck.Script(file), line => line.Contains("came with API", StringComparison.Ordinal));
    }

    [Fact]
    public void Scripts_can_be_begun_saved_and_checked() => OneThread.Run(async () =>
    {
        await using var t = Start();
        var all = t.App.Extensions;
        Assert.Null(all.Make("two-times"));
        Assert.Null(all.Load("two-times", isPlugin: false));
        Assert.Contains(all.Commands, c => c.Command.Name == "two_times");
        Assert.StartsWith("There is already a script called two-times", all.Make("TWO-times"), StringComparison.Ordinal);
        Assert.NotNull(all.Make("../two"));
        Assert.NotNull(all.Save("a/b", ""));

        Assert.Null(ExtensionList.FindMistake(File.ReadAllText(all.ScriptPath("two-times"))));
        Assert.Equal((2, 7), ExtensionList.FindMistake("let a = 1;\nlet b ! 2;") is { } wrong ? (wrong.Line, wrong.Column) : default);

        // What is loaded goes on until it is loaded again.
        Assert.Null(all.Save("two-times", "applecat.command(\"thrice\", { about: \"Three\", run() {} });"));
        Assert.Contains(all.Commands, c => c.Command.Name == "two_times");
        Assert.Null(all.Load("two-times", isPlugin: false));
        Assert.Contains(all.Commands, c => c.Command.Name == "thrice");

        // Without an editor, the command tells where the file is.
        t.App.Current = t.Network.Server;
        t.Listener.Take();
        await Commands.TypedAsync(t.App, t.Network.Server, "/script edit nothing");
        await Commands.TypedAsync(t.App, t.Network.Server, "/script new hello");
        Assert.True(File.Exists(all.ScriptPath("hello")));
        Assert.Contains(t.Listener.Said, s => s.Contains("hello.js", StringComparison.Ordinal));
        t.Failures.Clear();
    });

    [Fact]
    public void A_closed_channel_is_known_by_name_also_when_nothing_is_left_of_it() => OneThread.Run(async () =>
    {
        await using var t = Start("""
            let kept;
            applecat.command("keep", (text, where) => { kept = where.network.find(text); return `kept ${kept.title}`; });
            applecat.command("tell", () => {
              kept.print("nobody sees this");
              return [kept.name, kept.kind, kept.network.name, kept.people.length, kept.lines().length, kept.unread, kept.isCurrent, kept.key.endsWith("/#cats")].join(" ");
            });
            """);

        // Kept by nothing but the script, and by a method of its own so that not even this test has it.
        var cats = Open(t);
        _ = await Type(t, "/keep #Cats");
        Assert.Contains("kept #Cats", Texts(t));
        await Close(t);
        for (var i = 0; i < 40 && cats.TryGetTarget(out _); i++)
        {
            await Task.Delay(5);
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(cats.TryGetTarget(out _), "The channel is kept by something");
        _ = await Type(t, "/tell");
        Assert.Contains($"#Cats channel {t.Network.Title} 0 0 0 false true", Texts(t));

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static WeakReference<Conversation> Open(TestApp t) => new(t.Network.Open("#Cats", ConversationKind.Channel));

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static async Task Close(TestApp t) => await t.Network.CloseAsync(t.Network.Find("#Cats")!);
    });

    [Fact]
    public void Scripts_see_the_same_sender_and_text_as_the_channel_behind_a_bridge() => OneThread.Run(async () =>
    {
        await using var t = Start("""
            let heard;
            applecat.on("message", e => {
              heard = [e.sender.name, e.relayedBy, e.text, e.isTalk, e.account ?? "none", e.senderRoles.length].join(" ");
            });
            applecat.command("heard", (_, where) => {
              const line = applecat.networks[0].find("#cats").lines(1)[0];
              where.print(heard + " / " + [line.sender, line.relayedBy, line.text].join(" "));
            });
            """);
        t.Network.Handle(new JoinedEvent("#cats", new UserInfo("me"), IsSelf: true));
        Assert.True(await Type(t, "/bridge relay"));
        t.Network.Handle(From("relay", "<zed> paris") with
        {
            Conversation = "#cats",
            IsFromBot = true,
            Account = "thebridge",
            SenderRoles = ["bot"],
        });
        Assert.True(await Type(t, "/heard"));
        Assert.Equal("zed relay paris true none 0 / zed relay paris", Texts(t)[^1]);

        t.Network.SetIgnored("relay", true);
        t.Network.Handle(From("relay", "<zed> hidden") with { Conversation = "#cats" });
        Assert.DoesNotContain("hidden", Texts(t, "#cats"));
        Assert.True(await Type(t, "/heard"));
        Assert.Equal("zed relay paris true none 0 / zed relay paris", Texts(t)[^1]);
    });

    [Fact]
    public void A_script_changes_and_stops_messages() => OneThread.Run(async () =>
    {
        await using var t = Start("""
            applecat.on("message", e => {
              if (e.text.includes("spam")) return false;
              e.text = e.text.toUpperCase() + " " + e.sender.name + " " + e.where.name + " " + e.network.name;
            });
            """);
        t.Network.Handle(From("ann", "hello"));
        t.Network.Handle(From("ann", "buy spam"));
        Assert.Equal(["HELLO ann ann Net"], Texts(t));
    });

    [Fact]
    public void Scripts_fill_in_variables_and_have_their_own() => OneThread.Run(async () =>
    {
        await using var t = Start("""
            applecat.variable("$song", "Cats", "what is playing");
            applecat.command("filled", { run: (text, where) => where.print(applecat.fill("$song for $Q", where)) });
            """);
        Assert.True(await Type(t, "/filled"));
        Assert.Equal("Cats for ann", Texts(t)[^1]);
        Assert.Equal("Cats, $song, NET. and Net.Bye", Variables.Fill("$own.song, $song, ${network:upper}. and $network.Bye", t.Network));
        Assert.Equal(["$own.song"], Completion.Start(t.App.Current!, "/say $OWN.", 10)!.Choices);
        t.App.Extensions.Unload(t.App.Extensions.Loaded.Single());
        Assert.Equal("$own.song", Variables.Fill("$own.song", t.Network));
    });

    [Fact]
    public void Priorities_order_scripts_and_everything_can_be_heard() => OneThread.Run(async () =>
    {
        await using var t = Start("""
            applecat.on("message", e => { e.text += "1"; });
            applecat.on("message", e => { e.text += "2"; }, 5);
            const seen = [];
            applecat.on("any", e => { seen.push(e.type); });
            applecat.command("seen", { run: (text, where) => where.print(seen.join()) });
            """);
        t.Network.Handle(From("ann", ""));
        t.Network.Handle(new AwayReplyEvent("ann", "out"));
        Assert.True(await Type(t, "/seen"));
        var lines = Texts(t);
        Assert.Equal("21", lines[0]);
        Assert.Equal("message,awayReply", lines[^1]);
    });

    [Fact]
    public void Stopping_what_someone_did_only_keeps_it_from_being_told() => OneThread.Run(async () =>
    {
        await using var t = Start("""applecat.on("quit", () => false); applecat.on("joined", () => false);""");
        t.Network.Handle(new JoinedEvent("#a", new UserInfo("me"), IsSelf: true));
        t.Network.Handle(new MembersEvent("#a", [new ChannelMember(new UserInfo("me"), ""), new ChannelMember(new UserInfo("bob"), "")]));
        t.Network.Handle(new QuitEvent(new UserInfo("bob"), "bye", ["#a"], IsNetsplit: false));
        Assert.Equal(["me"], t.Conversation("#a").People.Select(p => p.Nick));
        Assert.DoesNotContain(Texts(t, "#a"), l => l.Contains("bob", StringComparison.Ordinal));
        Assert.False(t.App.IsQuiet);
    });

    [Fact]
    public void Each_conversation_has_a_setting_of_its_own() => OneThread.Run(async () =>
    {
        await using var t = Start("""
            const greets = applecat.conversationSetting("greets", { about: "Greet here", default: false });
            const size = applecat.conversationSetting("size", { default: 3, least: 1, most: 9 });
            applecat.variable("two", "one\r\ntwo");
            applecat.command("look", (text, where) => { where.print(greets.get(where) + " " + size.get()); });
            applecat.command("change", (text, where) => {
              greets.set(where, true);
              try { size.set(where, Number(text)); } catch { return false; }
            });
            """);
        var own = t.App.Extensions.Find("own")!;
        var ann = t.App.Current!;
        var bob = t.Network.OpenChat("bob");
        t.App.Current = ann;
        Assert.True(await Type(t, "/set own.greets on"));
        Assert.True(await Type(t, "/look"));
        t.App.Current = bob;
        Assert.True(await Type(t, "/look"));
        Assert.True(await Type(t, "/change 7"));
        Assert.True(await Type(t, "/look"));
        Assert.False(await Type(t, "/change 12"));
        Assert.Equal("true 3", ann.Lines[^1].Text);
        Assert.Contains("true 7", bob.Lines.Select(l => l.Text));
        Assert.Contains("false 3", bob.Lines.Select(l => l.Text));

        // The server's window has none, and what is as usual isn't kept.
        var greets = Assert.Single(own.SettingsOf(ann), s => s.Name == "greets");
        Assert.Empty(own.SettingsOf(t.Network.Server));
        Assert.NotNull(own.Change(greets, t.Network.Server, "on"));
        Assert.NotNull(own.Change(greets, ann, "perhaps"));
        Assert.Null(own.Change(greets, ann, "off"));
        Assert.DoesNotContain("own.greets", ann.Config!.Added.Keys);
        Assert.Equal("7", bob.Config!.Added["own.size"]);
        Assert.Equal("one two", Variables.Fill("$own.two", t.Network));
    });

    [Fact]
    public void A_command_comes_before_the_script_of_the_same_name() => OneThread.Run(async () =>
    {
        await using var t = Start("""
            applecat.help(`
            It is only a test.

            ## /own
            - \`/own up\`: tells the truth
            `);
            applecat.command("own", { usage: "[up]", about: "Tells something", run() {} });
            applecat.command("other", { about: "Tells something else", run() {} });
            """);
        t.App.Current!.Clear();
        Assert.True(await Type(t, "/help own"));
        Assert.Equal(["/own [up]. Tells something", "For example, /own up: tells the truth", "It is from the script own. /help script own tells about its settings and all else"], Texts(t));

        t.App.Current!.Clear();
        Assert.True(await Type(t, "/help script own"));
        var told = Texts(t).ToList();
        Assert.Contains("It is only a test.", told);
        Assert.Contains("/own [up]: Tells something", told);

        t.App.Current!.Clear();
        Assert.True(await Type(t, "/script help own"));
        Assert.Equal(told, Texts(t));
        Assert.False(await Type(t, "/help plugin own"));
        Assert.False(await Type(t, "/plugin help own"));
    });

    [Fact]
    public void Examples_in_script_help_are_plain_and_name_the_scripts_settings() => OneThread.Run(async () =>
    {
        await using var t = Start("""
            applecat.help(`
            - \`/set own.show off\`: \`/set own.show on\` turns it on again
            - \`/set own.size 3\`: changes it here
            - \`/set own.\`: lists this script's settings
            - \`/set other.show off\`: turns it off elsewhere

            ## show
            - \`/set OWN.sho on\`: turns it on
            - \`/set own.SHOW off\`: turns it off
            `);
            applecat.conversationSetting("size", { about: "Size", default: 2, least: 1, most: 4 });
            applecat.setting("show", { about: "Show it", default: true });
            """);
        Assert.True(await Type(t, "/help script own"));
        var examples = t.App.Extensions.Check("own", isPlugin: false).Where(s => s.Contains("/set ", StringComparison.Ordinal));
        Assert.Contains("OWN.sho", Assert.Single(examples), StringComparison.Ordinal);
        Assert.Contains("For example, /set own.show off: /set own.show on turns it on again", Texts(t));
    });

    [Fact]
    public void Its_help_has_its_commands_settings_texts_and_variables() => OneThread.Run(async () =>
    {
        await using var t = Start("""
            applecat.help(`
            It tells others how you are.
            - \`/mood\`: tells this channel
            - \`/alias m /say I'm $own.word\`: uses its variable in an alias
            See: alias

            ## /mood
            {windows linux mac:Nobody hears it from you by itself.}
            - \`/mood great\`: tells that you are great

            ## says
            - \`/set own.says /me feels $word\`: as an action
            `);
            applecat.setting("says", { about: "What /mood says", default: "I am $word", variables: true, presets: { "Short": "$word", "Long": "I am $word", "Longest": "I am so $word" } });
            applecat.setting("shape", { about: "Which face", choices: ["smile", "frown"], default: "smile" });
            applecat.setting("words", { about: "Words, such as fine", lines: true });
            applecat.conversationSetting("here", { about: "Words here, such as fine", lines: true });
            applecat.setting("times", { about: "How often", default: 2, least: 1, most: 9 });
            applecat.variable("word", "fine", "how you are");
            applecat.command("mood", { usage: "[WORD]", about: "Tells how you are", run() {} });
            """);
        async Task<List<string>> Ask(string text)
        {
            t.App.Current!.Clear();
            Assert.True(await Type(t, text), text);
            return [.. Texts(t)];
        }

        var all = await Ask("/help own");
        Assert.Equal(["own, a script", "It tells others how you are.", "For example, /mood: tells this channel"], all.Take(3));
        Assert.Contains("/mood [WORD]: Tells how you are", all);
        Assert.Contains("own.says: What /mood says", all);
        Assert.Contains(all, l => l.StartsWith("Its variables are $word. ", StringComparison.Ordinal));
        Assert.Equal("See also /help alias", all[^1]);
        Assert.Equal(all, await Ask("/help script own"));

        var page = HelpPage.Of(t.App.Extensions.Find("own")!, t.App.Current);
        Assert.Contains("<h2 id=\"mood\">/mood [WORD]</h2>", page, StringComparison.Ordinal);
        Assert.Contains("<h2>own.says</h2>", page, StringComparison.Ordinal);

        var command = await Ask("/help mood");
        Assert.Equal(["/mood [WORD]. Tells how you are", "Nobody hears it from you by itself.", "For example, /mood great: tells that you are great"], command.Take(3));
        Assert.StartsWith("It is from the script own", command[3], StringComparison.Ordinal);

        var setting = await Ask("/help own.says");
        Assert.Contains("For example, /set own.says /me feels $word: as an action", setting);
        Assert.Contains("See also /help own", setting);
        Assert.Contains("One of smile or frown", await Ask("/help own.shape"));
        Assert.Contains("A number from 1 to 9", await Ask("/help own.times"));

        Assert.Equal(["own.says: What /mood says", "1 setting"], await Ask("/set -preset"));
        Assert.Equal(["1. Short: fine", "2. Long, in use: I am fine", "3. Longest: I am so fine", "3 texts"], await Ask("/set -preset own.says"));
        Assert.Equal(["own.says is Short now: $word"], await Ask("/set -preset own.says 1"));
        Assert.Equal(["own.says is Long now: I am $word"], await Ask("/set -preset own.says long"));
        Assert.False(await Type(t, "/set -preset own.says lo"));
        Assert.False(await Type(t, "/set -preset own.says 4"));
        Assert.False(await Type(t, "/set -preset own.times 1"));
        Assert.Equal(["Short", "Long", "Longest"], CommandCompletion.After(t.App.Current!, ["set", "-preset", "own.says"], "")!);

        // Lines, one by one or all at once.
        Assert.True(await Type(t, "/set own.words one; two\\; three"));
        Assert.Equal("one\ntwo; three", t.App.Extensions.Find("own")!.Config.Values["words"]);
        Assert.Equal(["own.words: one; two\\; three"], (await Ask("/set own.words")).TakeLast(1));
        Assert.True(await Type(t, "/set -add own.words four"));
        Assert.True(await Type(t, "/set -remove own.words one"));
        Assert.Equal("two; three\nfour", t.App.Extensions.Find("own")!.Config.Values["words"]);
        Assert.True(await Type(t, "/chanset -add own.here five"));
        Assert.Equal("five", t.App.Current!.Config!.Added["own.here"]);

        // Those two faces have no words for what they are.
        Assert.Equal(2, ExtensionHelp.Missing(t.App.Extensions.Find("own")!).Count);
    });

    [Fact]
    public void A_script_can_change_its_settings_and_gets_a_reason_when_it_cannot() => OneThread.Run(async () =>
    {
        await using var t = Start("""
            const loud = applecat.setting("loud", { default: false });
            const size = applecat.setting("size", { about: "How big", default: 2, least: 1, most: 5 });
            const shape = applecat.setting("shape", { default: "round", choices: ["round", "square"] });
            applecat.command("change", (_, where) => {
              loud.value = true;
              size.value = 4;
              shape.value = "square";
              try { size.value = 6; } catch (error) { where.print(error.message); }
              where.print([loud.value, size.value, shape.value].join(" "));
            });
            """);
        Assert.True(await Type(t, "/change"));
        Assert.Equal("true 4 square", Texts(t)[^1]);
        Assert.Contains(Texts(t), line => line.Contains("How big", StringComparison.Ordinal) && line.Contains('5'));

        var settings = new SettingsStore(_folder);
        settings.Save(t.App.Settings);
        var kept = settings.Load().Extensions["own"].Values;
        Assert.Equal("on", kept["loud"]);
        Assert.Equal("4", kept["size"]);
        Assert.Equal("square", kept["shape"]);
    });

    [Fact]
    public void Commands_settings_and_actions_come_and_go_with_the_script() => OneThread.Run(async () =>
    {
        await using var t = Start("""
            const loud = applecat.setting("loud", { about: "Shouts", default: false });
            applecat.variable("mood", "fine", "how it is");
            applecat.setting("says", { default: "$mood", variables: true, presets: { "Short": "$mood", "Long": "I am $mood" } });
            const size = applecat.setting("size", { about: "How big", default: 3 });
            applecat.command("greet", {
              usage: "NICK", about: "Greets someone",
              complete: (words, where) => words.length === 1 ? ["ann", where.name + "2"] : null,
              run(text, where) {
                if (!text) return false;
                where.print((loud.value ? "HI " : "hi ") + text + " " + (size.value + 1));
              },
            });
            applecat.command("clear", (text, where) => { where.print("mine"); where.run("/clear"); where.print("after"); });
            applecat.action("wave", { title: "Wave", keys: "Ctrl+Alt+W", run: () => applecat.speak("waved") });
            applecat.action("hug", { title: "Greet", menu: "nick", run: ({ conversation, nick, message }) => applecat.speak(`greeted ${nick} in ${conversation?.name}, ${message?.text ?? "no message"}`) });
            """);
        Assert.False(await Type(t, "/greet"));
        Assert.True(await Type(t, "/greet bob"));
        Assert.True(await Type(t, "/set own.loud on"));
        Assert.True(await Type(t, "/toggle own.loud"));
        Assert.True(await Type(t, "/toggle own.loud"));
        Assert.True(await Type(t, "/greet bob"));
        Assert.Equal(["hi bob 4", "HI bob 4"], Texts(t).Where(x => x.Contains("bob", StringComparison.Ordinal)));
        Assert.Equal(["ann", "ann2"], CommandCompletion.After(t.App.Current!, ["greet"], ""));
        Assert.Contains("own.loud", CommandCompletion.After(t.App.Current!, ["set"], "")!);
        Assert.Contains("greet", Commands.Names(t.App));

        // Inside a command, its own name means AppleCat's.
        Assert.True(await Type(t, "/clear"));
        Assert.Equal(["after"], Texts(t));

        // Its own variables and presets, for its page in the settings.
        var own = t.App.Extensions.Find("own")!;
        Assert.Equal(["mood"], own.Variables.Select(v => v.Name));
        Assert.Equal([("Short", "$mood"), ("Long", "I am $mood")], own.OwnSettings.Single(s => s.Name == "says").Presets);

        var bob = new ActionTarget(t.App.Current, "bob");
        var hug = Assert.Single(t.App.Extensions.ActionsFor(ActionPlace.Nick, bob));
        Assert.True(hug.RunOn!(bob));
        Assert.Contains($"greeted bob in {t.App.Current!.Name}, no message", Said(t));
        Assert.Empty(t.App.Extensions.ActionsFor(ActionPlace.Message, new ActionTarget(t.App.Current)));
        var wave = Assert.Single(t.App.Extensions.ActionsFor(ActionPlace.Tools, new ActionTarget(t.App.Current)));
        Assert.Equal("Ctrl+Alt+W", wave.Keys);
        Assert.True(wave.Run());
        Assert.Contains("waved", Said(t));

        Assert.True(await Type(t, "/script unload own"));
        Assert.False(await Type(t, "/greet bob"));
        Assert.Empty(t.App.Extensions.Actions);
        Assert.False(t.App.Settings.Extensions["own"].IsOn);
        Assert.Equal("on", t.App.Settings.Extensions["own"].Values["loud"]);
    });

    [Fact]
    public void Typed_text_speech_sounds_and_lines_can_be_worked_on() => OneThread.Run(async () =>
    {
        await using var t = Start("""
            applecat.on("typed", e => { if (e.text === "/nothing") return false; e.text = e.text.replace("/e ", "/echo "); });
            applecat.on("spoken", e => { if (e.text === "secret") return false; e.text = e.text.replace("colour", "color"); });
            applecat.on("sound", e => e.sound !== "private");
            const lines = [];
            applecat.on("line", e => { lines.push(e.where.name + ": " + e.line.text); });
            applecat.command("lines", (text, where) => { applecat.speak(lines.join("|")); });
            """);
        Assert.True(await Type(t, "/nothing"));
        Assert.True(await Type(t, "/e hello"));
        Assert.Contains("hello", Texts(t));
        t.App.Announcer.Say("secret");
        t.App.Announcer.Say("a colour");
        t.App.Sound(SoundEvent.Private, null);
        Assert.DoesNotContain(SoundEvent.Private, t.Sounds);
        t.Network.Handle(From("ann", "one"));
        Assert.True(await Type(t, "/lines"));
        Assert.DoesNotContain("secret", Said(t));
        Assert.Contains("a color", Said(t));
        Assert.Contains(Said(t), s => s.Contains("ann: one", StringComparison.Ordinal));
    });

    [Fact]
    public void Messages_are_worked_on_before_they_leave() => OneThread.Run(async () =>
    {
        await using var t = Start("""applecat.on("sending", e => e.text === "no" ? false : undefined);""");

        // Stopped, it is done with. Let through, there is no connection to send it on.
        Assert.True(await Type(t, "no"));
        Assert.False(await Type(t, "yes"));
    });

    [Theory]
    [InlineData("where.print('between')")]
    [InlineData("where.network.server.loadOlder()")]
    public void A_wait_in_a_script_goes_on_only_after_the_whole_call(string between) => OneThread.Run(async () =>
    {
        await using var t = Start($$"""
            applecat.on("line", () => {});
            applecat.command("order", (text, where) => {
                let words = "first";
                const done = (async () => { await Promise.resolve(); words += " third"; })();
                {{between}};
                words += " second";
                return done.then(() => { applecat.speak(words); });
            });
            """);
        Assert.True(await Type(t, "/order").WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.Contains("first second third", Said(t));
    });

    [Fact]
    public void Waiting_parts_of_a_starting_script_see_all_of_its_work() => OneThread.Run(async () =>
    {
        await using var t = Start("""
            applecat.on("line", () => {});
            let words = "first";
            Promise.resolve().then(() => applecat.speak(words));
            applecat.print("between");
            words += " second";
            """);
        Assert.Contains("first second", Said(t));
    });

    private sealed class AdjustedClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;

        public TimeSpan Passed { get; set; }

        public override DateTimeOffset GetUtcNow() => Now;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Passed.Ticks;
    }

    [Fact]
    public void Setting_the_clock_back_does_not_extend_a_scripts_wait() => OneThread.Run(async () =>
    {
        var clock = new AdjustedClock();
        await using var t = Start("""
            const limit = applecat.limit(1, 10);
            applecat.command("allowed", () => {
                applecat.speak(limit.left() + " " + limit.allows());
            });
            """, clock);
        Assert.True(await Type(t, "/allowed"));
        clock.Now = clock.Now.AddHours(-2);
        clock.Passed = TimeSpan.FromSeconds(3);
        Assert.True(await Type(t, "/allowed"));
        clock.Passed = TimeSpan.FromSeconds(10);
        Assert.True(await Type(t, "/allowed"));
        Assert.Equal(["0 true", "7 false", "0 true"], Said(t));
    });

    [Fact]
    public void A_script_can_wait_thirty_days_and_repeat_after_thirty_more() => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var t = Start("""
            applecat.after(30 * 86400, () => applecat.print("once"));
            applecat.every(30 * 86400, () => applecat.print("again"));
            """, clock);
        void Days(int count)
        {
            clock.Advance(TimeSpan.FromDays(count));
            t.App.Extensions.Tick();
        }

        Days(25);
        Assert.Empty(Texts(t));
        Days(5);
        Assert.Equal(["once", "again"], Texts(t));
        Days(25);
        Assert.Equal(["once", "again"], Texts(t));
        Days(5);
        Assert.Equal(["once", "again", "again"], Texts(t));
    });

    [Theory]
    [InlineData("after", "NaN")]
    [InlineData("every", "NaN")]
    [InlineData("after", "Infinity")]
    [InlineData("every", "1e50")]
    public void An_impossible_time_names_the_timer(string timer, string value) => OneThread.Run(async () =>
    {
        await using var t = Start();
        var problem = Load(t, "late", $"applecat.{timer}({value}, () => {{}});");
        Assert.NotNull(problem);
        Assert.Contains(timer, problem, StringComparison.Ordinal);
        Assert.Contains(timer, Assert.Single(t.Failures).Message, StringComparison.Ordinal);
        t.Failures.Clear();
        Assert.Null(t.App.Extensions.Find("late"));
    });

    [Fact]
    public void An_unloaded_script_cannot_leave_a_variable_or_add_new_commands() => OneThread.Run(async () =>
    {
        await using var t = Start("""
            applecat.command("goneafter", (_, where) => {
                where.run("/script unload own");
                for (const add of [
                    () => applecat.variable("mood", "old"),
                    () => applecat.command("stale", () => {}),
                    () => applecat.action("late", {title: "Late", run: () => {}}),
                ]) {
                    try { add(); } catch (e) { applecat.speak(e.message); }
                }
            });
            """);
        var old = Assert.Single(t.App.Extensions.Loaded);
        _ = await Type(t, "/goneafter").WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.True(old.IsUnloaded);
        Assert.False(t.App.HasVariable("own.mood"));
        Assert.Empty(old.Actions);
        Assert.Empty(old.Commands);
        Assert.Equal(3, Said(t).Count(s => s.Contains("unloaded", StringComparison.Ordinal) && s != "own unloaded"));
        Assert.Null(Load(t, "own", "applecat.variable('mood', 'new');"));
        Assert.Equal("new", Variables.Fill("$own.mood", t.Network, t.App.Current!));
    });

    [Fact]
    public void A_callback_cannot_add_things_to_an_unloaded_extension() => OneThread.Run(async () =>
    {
        await using var t = Start("");
        var old = Assert.Single(t.App.Extensions.Loaded);
        t.App.Extensions.Unload(old);
        Assert.Throws<InvalidOperationException>(() => old.AddVariable("color", "a color", () => "red"));
        Assert.Throws<InvalidOperationException>(() => old.AddSetting(new ExtensionSetting("color", "a color", "red")));
        Assert.Throws<InvalidOperationException>(() => old.AddConversationSetting(new ExtensionSetting("color", "a color", "red")));
        Assert.Throws<InvalidOperationException>(() => old.AddTimer(TimeSpan.Zero, () => { }, false));
        Assert.Throws<InvalidOperationException>(() => old.OnTyped((_, s) => s));
        Assert.Throws<InvalidOperationException>(() => old.OnFile(_ => { }));
        Assert.Throws<InvalidOperationException>(() => old.SetStatus("test", "old"));
    });

    [Theory]
    [InlineData("{broken")]
    [InlineData(null)]
    [InlineData("null")]
    public void A_damaged_store_keeps_the_original_and_uses_the_last_good_copy(string? damaged) => OneThread.Run(async () =>
    {
        await using var t = Start();
        var folder = Directory.CreateDirectory(Path.Combine(t.App.Extensions.ScriptFolder, "data", "own"));
        var file = Path.Combine(folder.FullName, "store.json");
        if (damaged is not null)
        {
            File.WriteAllText(file, damaged);
        }

        File.WriteAllText(file + ".old", """{"count":"7"}""");
        const string Source = """
            applecat.variable("count", String(store.get("count")));
            store.set("count", store.get("count") + 1);
            """;
        Assert.Null(Load(t, "own", Source));
        Assert.Equal("7", Variables.Fill("$own.count", t.Network, t.App.Current!));
        Assert.Single(Said(t), s => s.Contains("store.json.old", StringComparison.Ordinal));
        if (damaged is not null)
        {
            Assert.Equal(damaged, File.ReadAllText(file + ".broken"));
        }

        Assert.Equal("""{"count":"7"}""", File.ReadAllText(file + ".old"));
        Assert.Null(Load(t, "own", Source));
        Assert.Equal("8", Variables.Fill("$own.count", t.Network, t.App.Current!));
        Assert.Single(Said(t), s => s.Contains("store.json.old", StringComparison.Ordinal));
    });

    [Fact]
    public void Two_damaged_stores_are_left_alone_and_the_script_is_told() => OneThread.Run(async () =>
    {
        await using var t = Start();
        var folder = Directory.CreateDirectory(Path.Combine(t.App.Extensions.ScriptFolder, "data", "own"));
        var file = Path.Combine(folder.FullName, "store.json");
        File.WriteAllText(file, "{broken");
        File.WriteAllText(file + ".old", "{also broken");
        var problem = Load(t, "own", "store.set('key', 1);");
        Assert.NotNull(problem);
        Assert.Single(t.Failures);
        t.Failures.Clear();
        Assert.Contains("store.json.old", problem, StringComparison.Ordinal);
        Assert.Equal("{broken", File.ReadAllText(file));
        Assert.Equal("{also broken", File.ReadAllText(file + ".old"));
    });

    [Fact]
    public void Only_the_script_keeps_names_of_old_channels_it_still_knows() => OneThread.Run(async () =>
    {
        await using var t = Start();
        var extension = new Extension(t.App.Extensions, "test", isPlugin: false, _folder);
        using var runner = new ScriptRunner(extension, "let first;");
        runner.Start();
        var things = (Dictionary<int, WeakReference<object>>)typeof(ScriptRunner).GetField("_things", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(runner)!;
        for (var i = 0; i < 300; i++)
        {
            var channel = t.Network.Open("#channel" + i, ConversationKind.Channel);
            runner.Evaluate((i == 0 ? "first = " : "") + $"applecat.conversation('{channel.Name}')");
            await t.Network.CloseAsync(channel);
            if (i is 90 or 190 or 290)
            {
                // A busy computer needs a while until nothing holds the closed ones anymore.
                for (var tries = 0; tries < 200 && things.Values.Count(w => w.TryGetTarget(out _)) > 20; tries++)
                {
                    await Task.Delay(5 + tries);
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                }
            }
        }

        var field = typeof(ScriptRunner).GetField("_known", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var names = (System.Collections.IDictionary)field.GetValue(runner)!;
        Assert.True(names.Count < 100, $"{names.Count} names kept");
        Assert.Equal($"#channel0 channel {t.Network.Title} 0 0 false", runner.Evaluate("""
            first.print("gone");
            [first.title, first.kind, first.network.name, first.people.length, first.lines().length, first.isCurrent].join(" ")
            """));
    });

    [Fact]
    public void Timers_run_with_the_clock_of_the_app() => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var t = Start("""
            let count = 0;
            const id = applecat.every(10, () => { applecat.print("tick " + ++count); if (count === 2) applecat.stop(id); });
            setTimeout((a, b) => applecat.print(a + b), 5000, "la", "ter");
            """, clock);
        for (var i = 0; i < 40; i++)
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            t.App.Tick();
        }

        Assert.Equal(["later", "tick 1", "tick 2"], Texts(t));
    });

    [Fact]
    public void Mistakes_are_told_with_their_line_and_change_nothing() => OneThread.Run(async () =>
    {
        await using var t = Start("""

            applecat.on("message", e => { e.text = "broken"; missing(); });
            """);
        t.Network.Handle(From("ann", "whole"));
        Assert.Equal(["whole"], Texts(t));
        Assert.Contains(Said(t), s => s.Contains("own", StringComparison.Ordinal) && s.Contains("missing", StringComparison.Ordinal) && s.Contains("line 2", StringComparison.Ordinal));
        Assert.Contains("line 1", Load(t, "bad", "let = ;"), StringComparison.Ordinal);
        Assert.Contains("no event", Load(t, "worse", "applecat.on('nonsense', () => {});"), StringComparison.Ordinal);
        Assert.Null(t.App.Extensions.Find("bad"));
        t.Failures.Clear();
    });

    [Fact]
    public void Forgotten_promises_that_fail_are_told_too() => OneThread.Run(async () =>
    {
        await using var t = Start("""
            applecat.command("late", async () => { await null; throw new Error("too late"); });
            Promise.reject(new Error("nobody listens"));
            """);
        Assert.False(await Type(t, "/late"));
        t.App.Tick();
        Assert.Contains(Said(t), s => s.Contains("too late", StringComparison.Ordinal));
        Assert.Contains(Said(t), s => s.Contains("nobody listens", StringComparison.Ordinal));
        t.Failures.Clear();
    });

    [Theory]
    [InlineData("while (true) {}")]
    [InlineData("while (true) applecat.current.run('/inner');")]
    [InlineData("const all = []; while (true) all.push('x'.repeat(100000) + all.length);")]
    [InlineData("const deeper = () => deeper() + 1; deeper();")]
    [InlineData("const f = []; for (let i = 0; i < 400; i++) f.push(n => f[(i + 1) % 400](n + 1) + 1); f[0](0);")]
    public void An_endless_script_is_stopped_and_unloaded(string body) => OneThread.Run(async () =>
    {
        await using var t = Start("applecat.command('inner', () => {}); applecat.on('message', () => { " + body + " });");
        t.Network.Handle(From("ann", "one"));
        t.Network.Handle(From("ann", "two"));
        Assert.Equal(["one", "two"], Texts(t));
        Assert.Null(t.App.Extensions.Find("own"));
        Assert.False(t.App.Settings.Extensions["own"].IsOn);
        t.Failures.Clear();
    });

    [Fact]
    public void An_endless_script_is_stopped_after_waiting_too() => OneThread.Run(async () =>
    {
        await using var t = Start("applecat.command('own', async () => { await files.write('a.txt', 'x'); while (true) {} });");
        Assert.False(await Type(t, "/own").WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.Null(t.App.Extensions.Find("own"));
        t.Failures.Clear();
    });

    [Fact]
    public void A_command_that_waits_ends_with_its_script() => OneThread.Run(async () =>
    {
        await using var t = Start("applecat.command('own', () => new Promise(() => {}));");
        var command = Type(t, "/own");
        Assert.False(command.IsCompleted);
        t.App.Extensions.Unload(t.App.Extensions.Find("own")!);
        Assert.False(await command.WaitAsync(TimeSpan.FromSeconds(20)));
    });

    [Fact]
    public void Nothing_of_dotnet_can_be_reached() => OneThread.Run(async () =>
    {
        await using var t = Start();
        foreach (var way in new[] { "System", "importNamespace", "clr", "applecat.current.GetType", "applecat.on.GetType", "applecat.networks[0].Config", "require" })
        {
            await Type(t, $"/eval typeof ({way.Split('.')[0]} === undefined ? undefined : {way})");
            Assert.DoesNotContain(Said(t), s => s is "function" or "object");
        }

        t.Failures.Clear();
    });

    [Fact]
    public void Files_are_there_and_what_a_script_does_can_be_read() => OneThread.Run(async () =>
    {
        const string Script = """
            // Notes things down, for the test.
            const other = { files: 1 }; other.files++;
            applecat.command("own", async text => { await files.write("a/b.txt", text); await files.append("a/b.txt", "!"); applecat.speak(await files.read("a/b.txt")); });
            applecat.command("sly", () => globalThis[["fet", "ch"].join("")]("http://127.0.0.1:9/").catch(() => {}));
            applecat.command("secret", () => { secrets.set("key", "s3cret"); applecat.speak(secrets.get("key")); });
            applecat.action("wave", { title: "Wave", keys: "Ctrl+Alt+W", run() {} });
            applecat.setting("size", { default: 3 });
            applecat.on("quit", () => {});
            """;
        await using var t = Start();
        Assert.Null(Load(t, "own", Script));
        Assert.True(await Type(t, "/own kept"));
        Assert.Contains("kept!", Said(t));
        Assert.True(File.Exists(Path.Combine(t.App.Extensions.ScriptFolder, "data", "own", "a", "b.txt")));

        Assert.True(await Type(t, "/script reload own"));
        Assert.Contains("own loaded. It uses files, secrets of its own and things that can't be told beforehand", Said(t));
        Assert.True(await Type(t, "/secret"));
        Assert.Contains("s3cret", Said(t));
        Assert.Equal("s3cret", t.Secrets.Find("script/own/key"));

        // What its text didn't show counts once it did it.
        Assert.True(await Type(t, "/sly"));
        Assert.Equal(
            "Notes things down, for the test. Loaded. Uses files, secrets of its own, the web and things that can't be told beforehand. Commands: /own, /sly, /secret. In the Tools menu: Wave (Ctrl+Alt+W). "
            + "Settings: own.size. Listens to: quit.",
            t.App.Extensions.Describe("own", isPlugin: false));
        Assert.True(await Type(t, "/script unload own"));
        Assert.Equal("Notes things down, for the test. Not loaded. Uses files, secrets of its own and things that can't be told beforehand.", t.App.Extensions.Describe("own", isPlugin: false));
    });

    [Theory]
    [InlineData("/msg NickServ identify pa55")]
    [InlineData("/ns identify me pa55")]
    [InlineData("/raw PRIVMSG NickServ :IDENTIFY pa55")]
    [InlineData("/oper me pa55")]
    [InlineData("/quote PASS pa55")]
    [InlineData("/join #a pa55")]
    [InlineData("/login pa55")]
    [InlineData("/bot")]
    [InlineData("/msg NickServ@services.dal.net identify pa55")]
    [InlineData("/bouncerserv user create -username ann -password pa55")]
    [InlineData("/controlpanel AddUser ann pa55")]
    [InlineData("/bouncer add -password pa55 irc.test")]
    [InlineData("/alias in msg NickServ identify pa55")]
    [InlineData("/timer in 1 9999 /msg NickServ identify pa55")]
    [InlineData("/allserv ns identify pa55")]
    public void Scripts_do_not_see_passwords(string text) => OneThread.Run(async () =>
    {
        await using var t = Start("""
            const seen = [];
            applecat.on("typed", e => { seen.push(e.text); });
            applecat.on("sending", e => { seen.push(e.text); });
            applecat.on("any", e => { seen.push(JSON.stringify(e)); });
            applecat.command("msg", text => { seen.push(text); });
            applecat.command("seen", () => applecat.speak("seen " + seen.join()));
            """);
        t.App.Settings.Aliases["login"] = "msg NickServ identify $0";
        t.App.Settings.Aliases["bot"] = "msg Q auth me pa55";
        await Type(t, text);
        t.Network.Handle(new MessageQueuedEvent(1, "NickServ", "identify me pa55", MessageKind.Message));
        t.Network.Handle(From("NickServ", "identify me pa55") with { IsOwn = true });
        Assert.True(Commands.HasSecret(t.App, t.App.Current!, text));
        await Type(t, "/seen");
        var seen = Said(t).Single(s => s.StartsWith("seen ", StringComparison.Ordinal));
        Assert.DoesNotContain("pa55", seen, StringComparison.Ordinal);
        Assert.Contains("[hidden]", seen, StringComparison.Ordinal);
        Assert.DoesNotContain(t.App.Conversations.SelectMany(c => c.Lines), l => l.PlainText.Contains("pa55", StringComparison.Ordinal));
        Assert.DoesNotContain(Said(t), s => s.Contains("pa55", StringComparison.Ordinal));
    });

    [Theory]
    [InlineData("hello pa55")]
    [InlineData("/msg ann identify pa55")]
    [InlineData("/cs op #a ann")]
    [InlineData("/join #a")]
    public void What_has_no_password_is_not_taken_for_one(string text) => OneThread.Run(async () =>
    {
        await using var t = Start();
        Assert.False(Commands.HasSecret(t.App, t.App.Current!, text));
    });

    [Fact]
    public void Passwords_in_commands_are_not_in_the_settings_file() => OneThread.Run(async () =>
    {
        Directory.CreateDirectory(_folder);
        var secrets = new MemorySecretStore();
        ChatApp Open() => new(new SettingsStore(_folder).Load(), new SettingsStore(_folder), secrets, new Irc.Net.MemorySecurePromiseStore(), new HistoryStore(null), new Listener());
        string[] commands = ["/msg Q auth me pa55", "/away busy"];
        await using (var app = Open())
        {
            app.Networks[0].Config.CommandsOnConnect = [.. commands];
            app.Networks[1].Config.CommandsOnConnect = ["/away busy"];
            app.Settings.Aliases["id"] = "msg NickServ identify pa55";
            app.Settings.Aliases["id2"] = "msg NickServ identify $0 pa55";
            app.Settings.Aliases["ask"] = "msg NickServ identify $0";
            app.Settings.Aliases["hi"] = "me waves";
            app.SaveNow();
            Assert.Equal(commands, app.Networks[0].Config.CommandsOnConnect);
        }

        var saved = await File.ReadAllTextAsync(Path.Combine(_folder, "settings.json"), TestContext.Current.CancellationToken);
        Assert.DoesNotContain("pa55", saved, StringComparison.Ordinal);
        Assert.Contains("identify $0", saved, StringComparison.Ordinal);
        Assert.Contains("me waves", saved, StringComparison.Ordinal);
        await using var again = Open();
        Assert.Equal(commands, again.Networks[0].Config.CommandsOnConnect);
        Assert.Equal(["/away busy"], again.Networks[1].Config.CommandsOnConnect);
        Assert.Equal("msg NickServ identify pa55", again.Settings.Aliases["id"]);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Scripts_only_see_encrypted_conversations_when_allowed(bool mayRead) => OneThread.Run(async () =>
    {
        await using var t = Start("""
            const seen = [];
            for (const event of ["typed", "sending", "spoken"]) applecat.on(event, e => { seen.push(e.text); });
            applecat.on("line", e => { seen.push(e.line.text); });
            applecat.on("any", e => { seen.push(JSON.stringify(e)); });
            applecat.on("complete", e => { seen.push(e.before + e.word); });
            applecat.command("look", async (text, where) => { seen.push(where.draft); seen.push((await applecat.search("private")).map(f => f.text).join()); });
            applecat.command("seen", (text, where) => applecat.speak("seen " + seen.join() + where.lines(50).map(l => l.text).join()));
            """);
        t.App.Preferences.ScriptsReadEncrypted = mayRead;
        Assert.True(Commands.SetKey(t.Network, "ann", "correct-horse"));
        t.Network.Handle(From("ann", "private one") with { IsEncrypted = true });
        t.Network.Handle(From("ann", "private two"));
        await Type(t, "private three");
        await Type(t, "/msg ann private four");
        t.Network.Handle(new MessageQueuedEvent(1, "ann", "private five", MessageKind.Message));
        t.Network.Handle(new SendFailedEvent(1, "ann", "private five", "No", false));
        t.App.Current!.Draft = "private six";
        Completion.Start(t.App.Current, "private an", 10);
        await Type(t, "/last");
        await Type(t, "/look");
        await t.App.History.ReadyAsync();
        await Task.Delay(100, TestContext.Current.CancellationToken);
        await Type(t, "/seen");
        Assert.Equal(mayRead, Said(t).Single(s => s.StartsWith("seen ", StringComparison.Ordinal)).Contains("private", StringComparison.Ordinal));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Menu_items_are_not_for_buffers_that_scripts_may_not_see(bool mayRead) => OneThread.Run(async () =>
    {
        await using var t = Start("""
            const run = name => ({ conversation, nick }) => applecat.print(`${name} for ${conversation?.name ?? "nobody"} ${nick || "-"}`);
            for (const menu of ["message", "nick", "conversation", "tools"]) {
              applecat.action(`on_${menu}`, { title: menu, menu, isOn: () => { applecat.print("asked"); return true; }, run: run(menu) });
            }
            """);
        t.Network.Handle(From("ann", "one"));
        t.App.Preferences.ScriptsReadEncrypted = mayRead;
        Assert.True(Commands.SetKey(t.Network, "ann", "correct-horse"));
        var ann = new ActionTarget(t.App.Current, "ann", t.App.Current!.Lines.Last(l => l.IsChat));
        foreach (var action in t.App.Extensions.Actions.ToList())
        {
            var works = mayRead || action.Place == ActionPlace.Tools;
            var before = Texts(t).Count;
            t.Listener.Said.Clear();
            Assert.Equal(works, action.IsFor?.Invoke(ann) != false);
            Assert.Equal(works, action.IsOn!(ann));
            Assert.Equal(works, action.Run());
            Assert.Equal(works, action.RunOn!(ann));
            Assert.Equal(works, await Type(t, "/" + action.Name));
            var printed = Texts(t).Skip(before).ToList();
            var said = printed.Where(s => s.Contains(" for ", StringComparison.Ordinal)).ToList();
            Assert.Equal(works ? 3 : 0, said.Count);
            Assert.All(said, s => Assert.EndsWith(mayRead ? " for ann ann" : " for nobody -", s, StringComparison.Ordinal));
            Assert.Equal(works, printed.Contains("asked"));
            Assert.Equal(!works, Said(t).Contains("Scripts can't see this buffer"));
        }

        // In the open again, everything is there.
        Assert.True(Commands.SetKey(t.Network, "ann", null));
        Assert.All(t.App.Extensions.Actions, a => Assert.True(a.RunOn!(ann)));
    });

    [Fact]
    public void A_script_can_change_what_Tab_offers_and_hears_of_another_conversation() => OneThread.Run(async () =>
    {
        await using var t = Start("""
            applecat.on("complete", e => { if (e.word.startsWith("a")) e.choices = ["apple", ...e.choices]; });
            applecat.on("switched", e => { applecat.speak("now " + e.where); });
            applecat.on("line", e => { applecat.print("again"); });
            """);
        var completion = Completion.Start(t.App.Current!, "an", 2);
        completion!.Move(1);
        Assert.Equal("apple: ", completion.Text);
        t.App.Current = t.Network.Server;
        Assert.Contains("now ", Said(t));
        t.App.Current = t.Network.Find("ann");
        t.Network.Handle(From("ann", "one"));
        Assert.Equal(["one", "again"], Texts(t));
    });

    [Fact]
    public void What_a_script_keeps_is_there_the_next_time() => OneThread.Run(async () =>
    {
        const string Script = """
            applecat.command("count", () => { const n = store.get("n", 0) + 1; store.set("n", n); applecat.speak("n is " + n); });
            """;
        await using (var t = Start(Script))
        {
            Assert.True(await Type(t, "/count"));
        }

        await using var again = Start(Script);
        Assert.True(await Type(again, "/count"));
        Assert.Contains("n is 2", again.Listener.Said);
    });

    [Fact]
    public void Eval_shows_what_comes_of_it_and_goes_on() => OneThread.Run(async () =>
    {
        await using var t = Start();
        Assert.True(await Type(t, "/eval let n = 20; n + 1"));
        Assert.True(await Type(t, "/eval n * 2"));
        Assert.True(await Type(t, "/eval ({ a: [1, applecat.current] })"));
        Assert.Equal(["21", "40", """{"a":[1,"ann"]}"""], Texts(t));
        Assert.False(await Type(t, "/eval nope"));
        t.Failures.Clear();
    });

    [Fact]
    public void Every_event_can_be_given_to_a_script_and_back() => OneThread.Run(async () =>
    {
        await using var t = Start("""applecat.on("any", e => { JSON.stringify(e); });""");
        foreach (var kind in EventKinds.All)
        {
            Assert.Null(Load(t, "each", $"applecat.on('{kind}', () => {{}});"));
        }

        var message = From("ann", "hi") with { IsHistory = true, MessageId = "7" };
        Assert.Same(message, t.App.Extensions.Filter(t.Network, message));
    });

    private static string ScriptGuide()
    {
        // These tests also run where there is no source.
        var at = new DirectoryInfo(AppContext.BaseDirectory);
        while (at is not null && !File.Exists(Path.Combine(at.FullName, "docs", "scripting.md")))
        {
            at = at.Parent;
        }

        Assert.SkipWhen(at is null, "The guide isn't beside these tests");
        return File.ReadAllText(Path.Combine(at!.FullName, "docs", "scripting.md"));
    }

    [Fact]
    public void Every_event_is_in_the_guide()
    {
        var guide = ScriptGuide();
        var events = guide[guide.IndexOf("### From networks", StringComparison.Ordinal)..guide.IndexOf("## Everything a script has", StringComparison.Ordinal)];
        var told = System.Text.RegularExpressions.Regex.Matches(events, @"(?m)^- `(\w+)`:.*").ToDictionary(m => m.Groups[1].Value, m => m.Value, StringComparer.Ordinal);
        Assert.Empty(told.Keys.Except(EventKinds.All));
        var missing = new List<string>();
        foreach (var kind in EventKinds.All)
        {
            Assert.True(told.TryGetValue(kind, out var line), kind);
            foreach (var property in EventKinds.Find(kind)!.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                var name = ScriptValues.Lower(property.Name);
                if (property.CanRead && !line.Contains($"`{name}`", StringComparison.Ordinal) && !events.Contains($"`e.{name}`", StringComparison.Ordinal))
                {
                    missing.Add($"{kind}.{name}");
                }
            }
        }

        Assert.True(missing.Count == 0, string.Join(", ", missing));
    }

    [Fact]
    public void The_names_a_script_sees_are_in_the_guide() => OneThread.Run(async () =>
    {
        var guide = ScriptGuide();
        await using var t = Start("""
            applecat.command("names", (text, where) => {
              const names = Object.getOwnPropertyNames;
              const all = value => [...names(value), ...names(Object.getPrototypeOf(value))].filter(n => n !== "constructor");
              const url = new URL("https://example.org/");
              const lists = [names(applecat), all(where.network), all(where), names(where.lines(1)[0]), [...all(url), "canParse"]];
              lists.forEach(list => where.print(list.join(" ")));
            });
            """);
        t.Network.Handle(From("ann", "one"));
        Assert.True(await Type(t, "/names"));
        var lines = Texts(t).TakeLast(5).ToArray();
        var missing = new List<string>();
        void Check(int index, string kind, string section)
        {
            foreach (var name in lines[index].Split(' '))
            {
                if (!System.Text.RegularExpressions.Regex.IsMatch(section, $@"`(?:applecat\.|URL\.)?{name}(?:`|\()"))
                {
                    missing.Add($"{kind}.{name}");
                }
            }
        }

        string Part(string start, string end) => guide[guide.IndexOf(start, StringComparison.Ordinal)..guide.IndexOf(end, StringComparison.Ordinal)];
        Check(0, "applecat", guide);
        Check(1, "network", Part("### A network", "### A buffer"));
        Check(2, "buffer", Part("### A buffer", "### Servers with more to them"));
        Check(3, "line", Part("- `lines(count)`", "- `line(id)`"));
        Check(4, "URL", Part("- `new URL(", "- `programs.run"));
        Assert.True(missing.Count == 0, string.Join(", ", missing));
    });

    [Fact]
    public void Scripts_leave_messages_whole_and_hear_nothing_of_the_ignored() => OneThread.Run(async () =>
    {
        await using var t = Start("""
            const seen = [];
            applecat.on("message", e => { seen.push(e.text); });
            applecat.on("channelModeChanged", e => { seen.push(JSON.stringify(e.changes)); });
            applecat.on("bouncerNetwork", e => { seen.push(e.bouncerNetwork.name); });
            applecat.command("seen", () => applecat.speak("seen " + seen.join()));
            applecat.command("keep", () => { try { store.set("a", () => 1); } catch (mistake) { applecat.speak(mistake.message); } });
            """);
        var lines = From("ann", "one\ntwo");
        Assert.Same(lines, t.App.Extensions.Filter(t.Network, lines));
        t.App.Preferences.Ignored.Add("bob");
        t.Network.Handle(From("bob", "never mind"));
        t.Network.Handle(new ChannelModeChangedEvent("#a", new IrcSource("ann", "u", "h"), [new ModeChange(true, 'k', ModeKind.Setting, "pa55")], []));
        t.Network.Handle(new BouncerNetworkEvent(new BouncerNetwork("7", System.Collections.Immutable.ImmutableSortedDictionary<string, string>.Empty.Add("name", "Cats")), false));
        await Type(t, "/seen");
        var seen = Said(t).Last(s => s.StartsWith("seen ", StringComparison.Ordinal));
        Assert.Contains("one\ntwo", seen, StringComparison.Ordinal);
        Assert.Contains("[hidden]", seen, StringComparison.Ordinal);
        Assert.EndsWith("Cats", seen, StringComparison.Ordinal);
        Assert.DoesNotContain("never mind", seen, StringComparison.Ordinal);
        Assert.DoesNotContain("pa55", seen, StringComparison.Ordinal);
        await Type(t, "/keep");
        Assert.Contains(Said(t), s => s.Contains("can't be kept", StringComparison.Ordinal));
    });

    [Fact]
    public void Scripts_say_things_as_people_do() => OneThread.Run(async () =>
    {
        await using var t = Start("""
            const p = applecat.phrases;
            applecat.command("say_all", (text, where) => where.print([
              p.count(2, "entry", "entries"), p.join(["a", "b", "c"]), p.number(2.345, 2), p.brief(12430), p.percent(51.2),
              p.size(1.8e12), p.size(1024 ** 3, "binary"), p.duration(93784), p.duration(83, "clock"), p.ago(new Date(Date.now() - 7200_000)), p.temperature(20, "both"),
              applecat.convert(5, "miles", "km").toFixed(1), applecat.convert(1, "miles", "kg"), applecat.unit("km").usual, applecat.unit("x"), applecat.unit("mile").say(1), JSON.stringify(where.network.traffic),
            ].join("|")));
            """);
        Assert.True(await Commands.TypedAsync(t.App, t.App.Current!, "/say_all"));
        Assert.Equal("2 entries|a, b and c|2.35|12.4K|51%|1.8 TB|1 GiB|1 day and 2 hours|1:23|2 hours ago|20°C (68°F)|8.0||miles||1 mile|{\"linesReceived\":0,\"bytesReceived\":0,\"linesSent\":0,\"bytesSent\":0}", t.App.Current!.Lines[^1].Text);
        Assert.Empty(t.Failures);
    });

    [Fact]
    public void Scripts_know_who_could_read_a_message_and_keep_things_by_key() => OneThread.Run(async () =>
    {
        await using var t = Start("""
            const heard = [];
            applecat.on("message", e => { heard.push(`${e.text} ${e.isPublic}`); });
            applecat.command("told", (text, where) => {
              const net = where.network;
              where.print([heard.join(), applecat.letters("ae\u0301x\u{1F468}\u200D\u{1F469}").length, net.fold("[Ann]"), where.key === `${net.key}/${net.fold(where.name)}`,
                applecat.network(net.key).name, Object.entries(applecat.rekey({ "net/[a]": 1, "NET/{A}": 2, "gone/b": 3 }, (a, b) => a + b)).map(([k, v]) => k.replace(net.key, "KEY") + v)].join("|"));
            });
            """);
        t.Network.Open("#a", ConversationKind.Channel);
        MessageEvent Said(string text) => new() { Sender = new IrcSource("ann", "u", "h"), Conversation = "#a", Text = text, Kind = MessageKind.Message };
        t.Network.Handle(Said("one"));
        t.Network.Handle(Said("two") with { IsPrivateInChannel = true });
        t.Network.Handle(Said("three") with { OnlyFor = "@" });
        t.Network.Handle(Said("four") with { Conversation = "ann" });
        Assert.True(await Type(t, "/told"));
        Assert.Equal("one true,two false,three false,four false|4|{ann}|true|Net|KEY/[a]1,KEY/{a}2,gone/b3", Texts(t)[^1]);
    });

    [Fact]
    public void Scripts_keep_their_variables_apart_and_a_broken_one_can_be_removed() => OneThread.Run(async () =>
    {
        await using var t = Start("applecat.variable('mood', 'happy', 'how it is');");
        Assert.Null(Load(t, "other", "applecat.variable('mood', 'sad'); applecat.variable('network', 'mine');"));
        Assert.Equal("happy sad mine Net", Variables.Fill("$own.mood $other.mood $other.network $network", t.Network));
        Assert.Contains("another", Load(t, "third", "applecat.variableSpace = 'own'; applecat.variable('mood', 'bad');"), StringComparison.Ordinal);
        Assert.Contains("can't be", Load(t, "fourth", "applecat.variableSpace = 'network';"), StringComparison.Ordinal);
        Assert.Contains("before", Load(t, "fifth", "applecat.variable('a', 'b'); applecat.variableSpace = 'six';"), StringComparison.Ordinal);
        Assert.Equal("happy", Variables.Fill("$own.mood", t.Network));
        Assert.NotNull(Load(t, "broken", "nothing.like.this();"));
        t.App.Settings.Extensions["broken"] = new() { IsOn = true };
        Assert.Null(t.App.Extensions.Remove("broken", isPlugin: false));
        Assert.False(t.App.Settings.Extensions["broken"].IsOn);
        Assert.Equal(4, t.Failures.Count);
        t.Failures.Clear();
    });

    [Fact]
    public void A_menu_can_run_its_own_command_despite_an_alias_and_another_extension() => OneThread.Run(async () =>
    {
        await using var t = Start("""
            applecat.command("clear", (_, where) => where.print("script"));
            applecat.command("mine", (_, where) => where.run("/clear", { own: true }));
            applecat.command("aliased", (_, where) => where.print("alias"));
            """);
        var folder = Path.Combine(t.App.Extensions.PluginFolder, "AppleCat.TestPlugin");
        Directory.CreateDirectory(folder);
        var built = Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)!, "AppleCat.TestPlugin.dll");
        File.Copy(built, Path.Combine(folder, "AppleCat.TestPlugin.dll"));
        Assert.True(await Type(t, "/plugin load applecat.testplugin"));
        var plugin = t.App.Extensions.Find("AppleCat.TestPlugin")!;
        var count = 0;
        plugin.AddCommand("clear", "", "Counts", _ =>
        {
            count++;
            return Task.FromResult(true);
        });
        t.App.Settings.Aliases["clear"] = "/aliased";
        Assert.True(await Type(t, "/clear"));
        Assert.Equal("alias", Texts(t)[^1]);
        Assert.True(await Type(t, "/mine"));
        Assert.Equal("script", Texts(t)[^1]);
        Assert.True(await plugin.RunOwnAsync(t.App.Current!, "clear", ""));
        Assert.Equal(1, count);
        Assert.True(await Commands.RunOwnAsync(t.App, t.App.Current!, "clear", ""));
        Assert.Empty(Texts(t));
    });

    [Fact]
    public void A_plugin_has_everything_and_can_be_let_go() => OneThread.Run(async () =>
    {
        await using var t = Start();
        var folder = Path.Combine(t.App.Extensions.PluginFolder, "AppleCat.TestPlugin");
        Directory.CreateDirectory(folder);
        var built = Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)!, "AppleCat.TestPlugin.dll");
        File.Copy(built, Path.Combine(folder, "AppleCat.TestPlugin.dll"));
        Assert.True(await Type(t, "/plugin load applecat.testplugin"));
        t.Network.Handle(From("ann", "hello"));
        Assert.Equal(["AppleCat.TestPlugin loaded", "hello, says a plugin"], Texts(t));
        Assert.True(await Type(t, "/plugged"));
        Assert.Contains("plugged in", Said(t));

        // Its variables are worked out each time, also for scripts.
        Assert.Equal("1 2", Variables.Fill("$test.asked ${TEST.asked}", t.Network));
        Assert.Equal("[]", Variables.Fill("[$test.broken]", t.Network));
        Assert.Null(Load(t, "asks", "applecat.command('ask', (text, where) => where.print(applecat.fill(\"$test.asked\")));"));
        Assert.True(await Type(t, "/ask"));
        Assert.Equal("3", Texts(t)[^1]);
        Assert.True(await Type(t, "/plugin unload AppleCat.TestPlugin"));
        Assert.False(await Type(t, "/plugged"));
        Assert.Equal("$test.asked", Variables.Fill("$test.asked", t.Network));
        File.Delete(Path.Combine(folder, "AppleCat.TestPlugin.dll"));
    });

    [Fact]
    public void Settings_of_every_kind_are_checked_and_kept() => OneThread.Run(async () =>
    {
        await using var t = Start();
        Assert.Null(Load(t, "many", """
            const on = applecat.setting("on", { about: "It is on", default: true });
            const count = applecat.setting("count", { about: "How many", default: 3, least: 1, most: 9 });
            const look = applecat.setting("look", { about: "Look", default: "a", choices: { a: "First", b: "Second" }, tab: "More" });
            applecat.setting("text", { about: "Text", lines: true });
            applecat.command("all", () => applecat.print(`${on.value} ${count.value + 1} ${look.value}`));
            """));
        var it = t.App.Extensions.Find("many")!;
        Assert.Equal(
            [ExtensionSettingKind.Switch, ExtensionSettingKind.Number, ExtensionSettingKind.Choice, ExtensionSettingKind.Lines], it.OwnSettings.Select(s => s.Kind));
        Assert.Equal(["First", "Second"], it.OwnSettings[2].ChoiceLabels);
        Assert.Equal("More", it.OwnSettings[2].Tab);
        Assert.Equal("How many: a number from 1 to 9", it.Change(it.OwnSettings[1], "10"));
        Assert.Equal("Look: one of a, b", it.WhyNot(it.OwnSettings[2], "c"));
        Assert.Null(it.Change(it.OwnSettings[1], "7"));
        Assert.True(await Type(t, "/set many.on toggle"));
        Assert.True(await Type(t, "/set many.look B"));
        Assert.True(await Type(t, "/all"));
        Assert.Contains(t.App.Conversations.SelectMany(c => c.Lines), l => l.Text == "false 8 b");

        // As usual again, so there is nothing to keep. What doesn't fit any more counts as usual too.
        Assert.Null(it.Change(it.OwnSettings[1], "3"));
        Assert.False(it.Config.Values.ContainsKey("count"));
        it.Config.Values["count"] = "many";
        Assert.Equal("3", it.Read(it.OwnSettings[1]));
    });

    [Fact]
    public void Empty_parts_of_a_text_are_left_out() => OneThread.Run(async () =>
    {
        await using var t = Start();
        t.App.AddVariable("song", "", () => "Meow [live]");
        t.App.AddVariable("album", "", () => "");
        string Filled(string text) => Variables.Fill(Variables.WithoutEmpty(text, t.Network, null), t.Network);
        Assert.Equal("Meow [live]", Filled("$song[ on $album]"));
        Assert.Equal("[now] Meow [live]!", Filled("[now] [$song!]"));
        Assert.Equal("[$nothing] $5", Filled("[$nothing] $5"));
    });

    [Fact]
    public void A_script_tells_things_wherever_it_is_and_says_what_went_wrong() => OneThread.Run(async () =>
    {
        await using var t = Start("""
            applecat.command("dance", (text, where) => text ? where.tell(`/me dances the ${text}`) : "Usage: /dance NAME");
            applecat.command("alarm", (text, where) => where.print("Wake up", { notify: true }));
            applecat.command("quietly", (text, where) => where.print("Shh", { speak: false }));
            """);
        t.App.Current = t.Network.Server;
        Assert.True(await Type(t, "/dance tango"));
        Assert.Equal("me dances the tango", t.Network.Server.Lines[^1].Text);
        Assert.Contains("me dances the tango", Said(t));
        Assert.False(await Type(t, "/dance"));
        Assert.Equal("Usage: /dance NAME", Said(t)[^1]);
        Assert.True(await Type(t, "/quietly"));
        Assert.DoesNotContain("Shh", Said(t));
        Assert.True(await Type(t, "/alarm"));
        Assert.Contains(t.Alerts, a => a.Kind == AlertKind.Script && a.Text == "Wake up");
    });

    [Fact]
    public void Scripts_use_the_apps_web_handler_for_both_kinds_of_fetch() => OneThread.Run(async () =>
    {
        using var site = new ScriptSite();
        await using var t = new TestApp(folder: _folder, web: site);
        t.Network.OpenChat("ann");
        t.App.Current = t.Network.Find("ann");
        Assert.Null(Load(t, "own", """
            async function read() {
              const first = await fetch("http://127.0.0.1:0/first");
              const second = await fetch("http://127.0.0.1:0/second", { redirect: "manual" });
              applecat.print("Read " + await first.text() + " and " + await second.text());
            }
            read().catch(() => applecat.print("Read failed"));
            """));
        await t.Until(() => Texts(t).Any(line => line.StartsWith("Read ", StringComparison.Ordinal)), "the two answers");
        Assert.Contains("Read /first and /second", Texts(t));
    });

    private sealed class ScriptSite : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage { Content = new StringContent(request.RequestUri!.AbsolutePath) });
    }

    [Theory]
    [InlineData("reply")]
    [InlineData("page")]
    [InlineData("question")]
    [InlineData("program")]
    public void Unloading_a_script_ends_its_waiting_command(string kind) => OneThread.Run(async () =>
    {
        using var site = new WaitingSite();
        var question = new TaskCompletionSource<IReadOnlyList<string>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var program = new ExtensionWindowTests.Program { Pending = question.Task };
        await using var t = new TestApp(folder: _folder, web: site);
        t.App.Client = program;
        t.App.Current = t.Network.Server;
        var work = kind switch
        {
            "reply" => "applecat.waitFor(where)",
            "page" => "fetch('http://127.0.0.1:0/wait')",
            "question" => "applecat.ask('Who?')",
            _ => OperatingSystem.IsWindows()
                ? $"programs.run({System.Text.Json.JsonSerializer.Serialize(Path.Combine(Environment.SystemDirectory, "cmd.exe"))}, '/d', '/c', 'for /l %i in (1,1,5000) do @echo %i')"
                : "programs.run('/bin/sleep', '5')",
        };
        Assert.Null(Load(t, "own", $$"""
            applecat.command("waiting", async (_, where) => {
              const answer = {{work}};
              where.print("Waiting");
              await answer;
              where.print("Done");
            });
            """));
        try
        {
            var pending = Type(t, "/waiting");
            Assert.Contains(t.Network.Server.Lines, line => line.PlainText == "Waiting");
            Assert.False(pending.IsCompleted);
            t.App.Extensions.Unload(t.App.Extensions.Loaded.Single());
            Assert.False(await pending.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            Assert.DoesNotContain(t.Network.Server.Lines, line => line.PlainText == "Done");
        }
        finally
        {
            question.TrySetResult(null);
        }
    });

    private sealed class WaitingSite : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new HttpResponseMessage();
        }
    }

    [Fact]
    public void A_script_sends_a_form_with_a_file() => OneThread.Run(async () =>
    {
        using var server = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        server.Start();
        var got = Task.Run(async () =>
        {
            using var client = await server.AcceptTcpClientAsync();
            var stream = client.GetStream();
            var all = new StringBuilder();
            var buffer = new byte[4096];
            while (!all.ToString().Contains("CAT!", StringComparison.Ordinal) || !all.ToString().EndsWith("--\r\n", StringComparison.Ordinal))
            {
                all.Append(Encoding.UTF8.GetString(buffer, 0, await stream.ReadAsync(buffer)));
            }

            await stream.WriteAsync("HTTP/1.1 201 Created\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok"u8.ToArray());
            return all.ToString();
        });
        Directory.CreateDirectory(_folder);
        var file = Path.Combine(_folder, "cat.png");
        await File.WriteAllTextAsync(file, "CAT!");
        await using var t = Start($$"""
            fetch("http://127.0.0.1:{{((System.Net.IPEndPoint)server.LocalEndpoint).Port}}/", { method: "POST", form: { title: "My cat", file: { path: {{System.Text.Json.JsonSerializer.Serialize(file)}} } } })
              .then(answer => applecat.print(String(answer.status)));
            """);
        await t.Until(() => Texts(t).Contains("201"), "the answer");
        var sent = await got;
        Assert.Contains("My cat", sent, StringComparison.Ordinal);
        Assert.Contains("image/png", sent, StringComparison.Ordinal);
        Assert.Contains("filename=cat.png", sent, StringComparison.Ordinal);
        Assert.Contains("files", t.App.Extensions.Describe("own", isPlugin: false), StringComparison.Ordinal);
    });

    [Fact]
    public void Scripts_go_through_the_proxy_of_the_network() => OneThread.Run(async () =>
    {
        using var proxy = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        proxy.Start();
        var got = Task.Run(async () =>
        {
            using var client = await proxy.AcceptTcpClientAsync();
            var buffer = new byte[4096];
            var asked = Encoding.UTF8.GetString(buffer, 0, await client.GetStream().ReadAsync(buffer));
            await client.GetStream().WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok"u8.ToArray());
            return asked;
        });
        await using var t = Start("""applecat.command("look", () => { fetch("http://example.invalid/cat").then(async a => applecat.print(await a.text())); });""");
        t.App.Current = t.Network.Server;
        var c = t.Network.Config;
        (c.ProxyUse, c.ProxyKind, c.ProxyHost, c.ProxyPort) = (ProxyUse.On, Irc.Net.ProxyKind.Http, "127.0.0.1", ((System.Net.IPEndPoint)proxy.LocalEndpoint).Port);
        Assert.True(await Type(t, "/look"));
        await t.Until(() => t.Network.Server.Lines.Any(l => l.PlainText == "ok"), "the answer");
        Assert.StartsWith("GET http://example.invalid/cat", await got, StringComparison.Ordinal);
    });

    [Fact]
    public void A_secret_setting_is_kept_as_passwords_are() => OneThread.Run(async () =>
    {
        await using var t = Start("""
            const key = applecat.setting("api_key", { about: "API key", secret: true });
            applecat.command("length", () => String(key.value.length));
            """);
        t.App.Current = t.Network.Server;
        Assert.True(await Type(t, "/set own.api_key abc123"));
        Assert.Equal("abc123", t.Secrets.Find("script/own/api_key"));
        Assert.DoesNotContain(Said(t), s => s.Contains("abc123", StringComparison.Ordinal));
        Assert.False(await Type(t, "/length"));
        Assert.Equal("6", Said(t)[^1]);
        await Type(t, "/set own.api_key");
        Assert.Contains("(hidden)", Said(t)[^1], StringComparison.Ordinal);
        Assert.DoesNotContain("abc123", System.Text.Json.JsonSerializer.Serialize(t.App.Settings.Extensions), StringComparison.Ordinal);
        await Type(t, "/set -default own.api_key");
        Assert.Null(t.Secrets.Find("script/own/api_key"));
    });

    [Fact]
    public void A_script_changes_lists_and_takes_times_away()
    {
        using var engine = new Jint.Engine();
        var before = new Irc.Session.WhoisEvent
        {
            User = new Irc.Session.UserInfo("alice"),
            Server = "irc.test",
            Idle = TimeSpan.FromMinutes(1),
            SignedOn = DateTimeOffset.UnixEpoch,
            Other = ["one", "two"],
        };
        var seen = (Jint.Native.JsObject)ScriptValues.ToScript(engine, before);
        Assert.Same(before, ScriptValues.Changed(before, seen));
        engine.SetValue("e", seen);
        engine.Execute("e.server = null; e.idle = null; e.signedOn = 5; e.other = e.other.filter(o => o === 'two');");
        var after = ScriptValues.Changed(before, seen);
        Assert.Null(after.Server);
        Assert.Null(after.Idle);
        Assert.Equal(before.SignedOn, after.SignedOn);
        Assert.Equal(["two"], after.Other);
    }
}
