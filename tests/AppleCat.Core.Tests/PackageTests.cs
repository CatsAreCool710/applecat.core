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
        Assert.Equal("Says hello, in capitals. Version 1.2.0 by Ann Example, license GPL-3.0-or-later. Not loaded. Uses nothing outside AppleCat.", all.Describe("hello", isPlugin: false));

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

        // What only the old one had is gone after an update.
        File.WriteAllText(Path.Combine(all.PluginFolder, "Tests", "old.txt"), "");
        Assert.Null(all.Install(package, loads: false));
        Assert.NotNull(all.Find("Tests"));
        Assert.Equal(["Tests.dll", "more", "package.json"], Directory.EnumerateFileSystemEntries(Path.Combine(all.PluginFolder, "Tests")).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal(["Tests"], Directory.EnumerateDirectories(all.PluginFolder).Select(Path.GetFileName));
        Assert.Null(all.Remove("tests", isPlugin: true));
        Assert.False(Directory.Exists(Path.Combine(all.PluginFolder, "Tests")));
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
}
