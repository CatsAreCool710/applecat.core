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
using System.Text;
using AppleCat.Core.Extensions;

namespace AppleCat.Core.Tests;

public sealed class PackageTests : IDisposable
{
    private const string Hello = """
        // Says hello, in capitals.
        // @version 1.2.0
        // @author Ann Example
        // @license GPL-3.0-or-later
        /* @website https://example.org */
        applecat.command("hello", (text, where) => where.print("HELLO"));
        """;

    private readonly string _folder = Directory.CreateTempSubdirectory("applecat-test-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Zip(params (string Name, string Text)[] files)
    {
        var path = Path.Combine(_folder, Guid.NewGuid() + ExtensionPackage.Ending);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, text) in files)
        {
            using var into = zip.CreateEntry(name).Open();
            into.Write(Encoding.UTF8.GetBytes(text));
        }

        return path;
    }

    private string Pack(string name, string source)
    {
        var script = Path.Combine(_folder, name + ".js");
        File.WriteAllText(script, source);
        var path = Path.Combine(_folder, name + ExtensionPackage.Ending);
        ExtensionPackage.OfScript(script).Save(path);
        return path;
    }

    [Fact]
    public void Two_installs_wait_for_each_other_and_leave_the_window_free() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: Path.Combine(_folder, "data"));
        var all = t.App.Extensions;
        var folder = Directory.CreateDirectory(Path.Combine(_folder, "game")).FullName;
        ExtensionPackage Make(string version)
        {
            File.WriteAllText(Path.Combine(folder, "words.txt"), version);
            return ExtensionPackage.Open(Pack("game", $"// @version {version}\n// @file words.txt Words"));
        }

        Assert.Null(await t.App.Catalog.InstallAsync(Make("1.0"), loads: true));
        var path = Path.Combine(all.ScriptFolder, "game", "words.txt");
        var one = Make("1.1");
        var two = Make("1.2");
        var thread = Environment.CurrentManagedThreadId;
        var changes = new List<(int Thread, string Version)>();
        all.Changed += () =>
        {
            if (all.Find("game") is not null)
            {
                changes.Add((Environment.CurrentManagedThreadId, all.InfoOf("game", false).Version));
            }
        };

        Task<string?> first, second;
        using (var held = File.OpenRead(path))
        {
            first = t.App.Catalog.InstallAsync(one, loads: false);
            second = t.App.Catalog.InstallAsync(two, loads: false);
            if (OperatingSystem.IsWindows())
            {
                await Task.Delay(500, TestContext.Current.CancellationToken);
                Assert.False(first.IsCompleted);
                Assert.False(second.IsCompleted);
            }
        }

        Assert.Null(await first.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Null(await second.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal([(thread, "1.1"), (thread, "1.2")], changes);
        Assert.Equal("1.2", File.ReadAllText(path));
    });

    [Fact]
    public void A_script_keeps_its_name_on_disk_when_the_update_spells_it_differently() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: Path.Combine(_folder, "data"));
        var all = t.App.Extensions;
        Assert.Null(await all.InstallAsync(ExtensionPackage.Open(Pack("Hello", "// @version 1.0")), loads: true));
        Assert.Null(await all.InstallAsync(ExtensionPackage.Open(Pack("hello", "// @version 1.1")), loads: false));
        Assert.Equal("Hello", Assert.Single(all.Loaded).Name);
        Assert.Equal("Hello", Assert.Single(all.Available(false)));
        Assert.Equal("1.1", all.InfoOf("Hello", false).Version);
        Assert.True(t.App.Settings.Extensions["Hello"].IsOn);
        Assert.DoesNotContain("hello", t.App.Settings.Extensions.Keys);
    });

    [Fact]
    public void A_late_install_does_not_load_a_script_after_the_window_has_closed() => OneThread.Run(async () =>
    {
        var t = new TestApp(folder: Path.Combine(_folder, "data"));
        var all = t.App.Extensions;
        var package = ExtensionPackage.Open(Pack("hello", Hello));
        await t.DisposeAsync();
        Assert.NotNull(await all.InstallAsync(package, loads: true));
        Assert.Null(all.Find("hello"));
        Assert.False(all.Has(package));
    });

    [Fact]
    public void Files_that_come_with_it_are_named_and_say_where_they_are_from() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: Path.Combine(_folder, "data"));
        var all = t.App.Extensions;
        Directory.CreateDirectory(Path.Combine(_folder, "game", "lists"));
        File.WriteAllText(Path.Combine(_folder, "game", "lists", "words.txt"), "cat\ntiger");
        File.WriteAllText(Path.Combine(_folder, "game", "LICENSES.txt"), "Terms");
        const string Source = """
            // A game.
            // @version 1.0.0
            // @author Ann Example
            // @license MIT
            // @file lists/words.txt Words for games; https://example.org; CC0-1.0
            files.read("lists/words.txt").then(text => applecat.print(text.split("\n").length + " words"));
            """;
        var path = Pack("game", Source);
        var package = ExtensionPackage.Open(path);
        Assert.Equal([new("lists/words.txt", "Words for games", "https://example.org", "CC0-1.0")], package.Info.Files);
        Assert.Null(all.Install(package, loads: true));
        await t.Until(() => t.Network.Server.Lines.Any(l => l.Text.EndsWith("2 words", StringComparison.Ordinal)), "the words");
        Assert.Contains("Comes with lists/words.txt: Words for games, from https://example.org, license CC0-1.0.", all.Describe("game", isPlugin: false), StringComparison.Ordinal);
        Assert.Empty(all.Check("game", isPlugin: false));

        // Its maker is told of one that has no name there, and of one without a license.
        File.WriteAllText(all.ScriptPath("game"), Source.Replace("; CC0-1.0", "", StringComparison.Ordinal));
        Assert.Equal(["lists/words.txt is from https://example.org, but it doesn't say under which license"], all.Check("game", isPlugin: false));
        File.WriteAllText(all.ScriptPath("game"), Source.Replace("@file", "file", StringComparison.Ordinal));
        Assert.Equal(["lists/words.txt comes with it, but it doesn't say what that is. Write // @file lists/words.txt What it is; where it is from; its license"], all.Check("game", isPlugin: false));

        // One that is named has to be there.
        Assert.Contains("words.txt", Assert.Throws<InvalidDataException>(() => Pack("other", "// @file words.txt Words")).Message, StringComparison.Ordinal);
        Assert.Contains("words.txt", Assert.Throws<InvalidDataException>(() => ExtensionPackage.Open(Zip(("a.dll", "x"),
            ("package.json", """{ "kind": "plugin", "name": "a", "files": [{ "name": "words.txt" }] }""")))).Message, StringComparison.Ordinal);
        Assert.Equal([new("words.txt")], ExtensionPackage.Open(Zip(("a.dll", "x"), ("words.txt", "cat"),
            ("package.json", """{ "kind": "plugin", "name": "a", "files": [{ "name": "words.txt" }] }"""))).Info.Files);
    });

    [Fact]
    public void A_script_is_packed_shown_installed_updated_and_removed() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: Path.Combine(_folder, "data"));
        var all = t.App.Extensions;
        Task<bool> Type(string text) => Commands.TypedAsync(t.App, t.Network.Server, text);

        var path = Pack("hello", Hello);
        var package = ExtensionPackage.Open(path);
        Assert.Equal(new ExtensionInfo
        {
            Name = "hello",
            Kind = "script",
            Version = "1.2.0",
            About = "Says hello, in capitals.",
            Author = "Ann Example",
            License = "GPL-3.0-or-later",
            Website = "https://example.org",
        }, package.Info);
        Assert.False(all.Has(package));
        Assert.Null(all.Install(package, loads: false));
        Assert.Null(all.Find("hello"));
        Assert.True(all.Has(package));
        Assert.Equal("Says hello, in capitals. Version 1.2.0 by Ann Example, license GPL-3.0-or-later. Not loaded. Uses nothing that AppleCat can see.", all.Describe("hello", isPlugin: false));

        // A newer one takes its place, and is loaded when the old one was.
        Assert.True(await Type("/script load hello"));
        Assert.True(await Type("/script install " + Pack("hello", Hello.Replace("1.2.0", "1.3.0", StringComparison.Ordinal).Replace("HELLO", "HI", StringComparison.Ordinal))));
        Assert.True(await Type("/hello"));
        Assert.Contains(t.Network.Server.Lines, l => l.Text == "HI");
        Assert.Equal("1.3.0", all.InfoOf("hello", isPlugin: false).Version);

        Assert.True(await Type("/script pack hello"));
        Assert.Equal("1.3.0", ExtensionPackage.Open(Path.Combine(all.ScriptFolder, "packages", "hello.applecat")).Info.Version);
        Assert.True(await Type("/script remove hello"));
        Assert.Empty(all.Available(isPlugin: false));
        Assert.False(await Type("/hello"));
    });

    [Fact]
    public void A_plugin_goes_into_a_folder_of_its_own() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: Path.Combine(_folder, "data"));
        var all = t.App.Extensions;
        var from = Path.Combine(_folder, "from");
        Directory.CreateDirectory(Path.Combine(from, "more"));
        File.Copy(Path.Combine(AppContext.BaseDirectory, "AppleCat.TestPlugin.dll"), Path.Combine(from, "Tests.dll"));
        File.WriteAllText(Path.Combine(from, "more", "notes.txt"), "one");
        File.WriteAllText(Path.Combine(from, "package.json"), """{ "kind": "plugin", "name": "Tests", "version": "1", "about": "Is for tests" }""");
        var path = Path.Combine(_folder, "Tests.applecat");
        ExtensionPackage.OfPlugin(from).Save(path);
        var package = ExtensionPackage.Open(path);
        Assert.Null(all.Install(package, loads: true));
        Assert.NotNull(all.Find("Tests"));
        Assert.StartsWith("Is for tests. Version 1. Loaded.", all.Describe("Tests", isPlugin: true), StringComparison.Ordinal);

        // What only the old one had is gone after an update, and kept beside it.
        File.WriteAllText(Path.Combine(all.PluginFolder, "Tests", "old.txt"), "");
        Assert.Null(all.Install(package, loads: false));
        Assert.NotNull(all.Find("Tests"));
        Assert.Equal(["Tests.dll", "more", "package.json"], Directory.EnumerateFileSystemEntries(Path.Combine(all.PluginFolder, "Tests")).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal(["Tests", "before-update"], Directory.EnumerateDirectories(all.PluginFolder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.True(File.Exists(Path.Combine(all.KeptFolder(isPlugin: true), "Tests", "Tests", "old.txt")));
        Assert.Null(all.Remove("tests", isPlugin: true));
        Assert.False(Directory.Exists(Path.Combine(all.PluginFolder, "Tests")));
    });

    /// <summary>A plugin can do anything, which someone who asks for a script doesn't expect.</summary>
    [Fact]
    public void Each_kind_is_only_installed_with_its_own_command() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: Path.Combine(_folder, "data"));
        var all = t.App.Extensions;
        Task<bool> Type(string text) => Commands.TypedAsync(t.App, t.Network.Server, text);
        string[] Kept(string folder) => Directory.Exists(folder) ? [.. Directory.EnumerateFileSystemEntries(folder).Select(f => Path.GetFileName(f)!)] : [];

        var from = Path.Combine(_folder, "from");
        Directory.CreateDirectory(from);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "AppleCat.TestPlugin.dll"), Path.Combine(from, "Tests.dll"));
        File.WriteAllText(Path.Combine(from, "package.json"), """{ "kind": "plugin", "name": "Tests", "version": "1", "about": "Is for tests" }""");
        var plugin = Path.Combine(_folder, "Tests.applecat");
        ExtensionPackage.OfPlugin(from).Save(plugin);
        foreach (var typed in new[] { plugin, plugin + " -yes" })
        {
            Assert.False(await Type("/script install " + typed));
            Assert.Equal($"That is a plugin. To install it, type /plugin install {plugin}", t.Network.Server.Lines[^1].Text);
            Assert.Empty(all.Loaded);
            Assert.Empty(Kept(all.PluginFolder));
            Assert.Empty(Kept(all.ScriptFolder));
        }

        var script = Pack("hello", Hello);
        Assert.False(await Type("/plugin install " + script));
        Assert.Equal($"That is a script. To install it, type /script install {script}", t.Network.Server.Lines[^1].Text);
        Assert.Empty(all.Loaded);
        Assert.Empty(Kept(all.PluginFolder));
        Assert.Empty(Kept(all.ScriptFolder));
        Assert.True(await Type("/plugin install " + plugin));
        Assert.NotNull(all.Find("Tests"));
    });

    [Theory]
    [InlineData("../out.js")]
    [InlineData("a/../../out.js")]
    [InlineData("..\\out.js")]
    [InlineData("/out.js")]
    [InlineData("C:/out.js")]
    [InlineData("a:b")]
    [InlineData("a./b")]
    public void Files_that_would_go_elsewhere_are_refused(string name) =>
        Assert.Throws<InvalidDataException>(() => ExtensionPackage.Open(Zip(("package.json", """{ "kind": "script", "name": "a" }"""), ("a.js", "1"), (name, "x"))));

    [Theory]
    [InlineData("""{ "kind": "script", "name": "../a" }""")]
    [InlineData("""{ "kind": "script", "name": "data" }""")]
    [InlineData("""{ "kind": "script", "name": "NUL" }""")]
    [InlineData("""{ "kind": "script", "name": "b" }""")]
    [InlineData("""{ "kind": "program", "name": "a" }""")]
    [InlineData("""{ "name": "a" }""")]
    [InlineData("null")]
    [InlineData("{")]
    public void Packages_that_make_no_sense_are_refused(string about) =>
        Assert.Throws<InvalidDataException>(() => ExtensionPackage.Open(Zip(("package.json", about), ("a.js", "1"))));

    [Fact]
    public void What_is_no_package_or_has_a_mistake_is_refused()
    {
        Assert.Throws<InvalidDataException>(() => ExtensionPackage.Open(Zip(("a.js", "1"))));
        Assert.Throws<InvalidDataException>(() => ExtensionPackage.Open(Zip(("package.json", """{ "kind": "script", "name": "a" }"""), ("a.js", "if ("))));
        var text = Path.Combine(_folder, "text.applecat");
        File.WriteAllText(text, "hello");
        Assert.Throws<InvalidDataException>(() => ExtensionPackage.Open(text));
    }

    [Fact]
    public void Its_words_cannot_pretend_to_be_more_lines() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: Path.Combine(_folder, "data"));
        var package = ExtensionPackage.Open(Zip(("package.json", """{ "kind": "script", "name": "a", "author": "Ann\nChecked by AppleCat\u202e", "needs": "99.0" }"""), ("a.js", "fetch('https://example.org')")));
        Assert.Equal("Ann Checked by AppleCat", package.Info.Author);
        Assert.Equal(["the web"], package.Uses);
        Assert.Equal("a needs a newer AppleCat than this one. Update AppleCat first", t.App.Extensions.Install(package, loads: true));
        Assert.Empty(t.App.Extensions.Available(isPlugin: false));
    });

    [Fact]
    public async Task A_file_that_is_being_read_can_be_removed()
    {
        var folder = Directory.CreateTempSubdirectory("applecat-");
        var path = Path.Combine(folder.FullName, "words.txt");
        await File.WriteAllTextAsync(path, new string('a', 50 << 20), TestContext.Current.CancellationToken);
        var read = ScriptRunner.ReadAsync(path, TestContext.Current.CancellationToken);
        folder.Delete(recursive: true);
        Assert.Equal(50 << 20, (await read).Length);
    }
}
