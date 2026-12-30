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
using System.Security.Cryptography;
using System.Text;
using AppleCat.Core.Extensions;

namespace AppleCat.Core.Tests;

/// <summary>An update never takes away what the user made or changed.</summary>
public sealed class KeptScriptTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("applecat-test-").FullName;
    private readonly Site _site = new();

    public void Dispose()
    {
        _site.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    /// <summary>AppleCat's site, without a web server.</summary>
    private sealed class Site : HttpMessageHandler
    {
        public Dictionary<string, byte[]> Files { get; } = [];

        public List<string> Asked { get; } = [];

        /// <summary>What is held back until it is let go, or stopped.</summary>
        public (string Name, TaskCompletionSource Go)? Held { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = Catalog.Site.MakeRelativeUri(request.RequestUri!).ToString();
            Asked.Add(path);
            if (Held is { } held && path.Contains(held.Name, StringComparison.Ordinal))
            {
                await held.Go.Task.WaitAsync(cancellationToken);
            }

            return Files.TryGetValue(path, out var file) ? new HttpResponseMessage { Content = new ByteArrayContent(file) } : new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    private static string Script(string version, string says, string author = "Ann", string more = "") =>
        $"// Says something.\n// @version {version}\n// @author {author}\n// @license MIT\n{more}applecat.command(\"purr\", (text, where) => where.print(\"{says}\"));";

    private static string Library(string version, string one) =>
        $"// Counts.\n// @kind library\n// @version {version}\n// @author Ann\n// @license MIT\napplecat.provide({{ one: () => {one} }});";

    private static string User(string name, string version, string needs) =>
        $"// Uses it.\n// @version {version}\n// @author Ann\n// @license MIT\n// @uses tally {needs}\nconst tally = applecat.use(\"tally\");\napplecat.command(\"{name}\", (text, where) => where.print(String(tally.one())));";

    private string Packed(string name, string source, params (string Name, string Text)[] beside)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_folder, "made", Guid.NewGuid().ToString("N"))).FullName;
        File.WriteAllText(Path.Combine(folder, name + ".js"), source);
        foreach (var (file, text) in beside)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(folder, name, file))!);
            File.WriteAllText(Path.Combine(folder, name, file), text);
        }

        var path = Path.Combine(folder, name + ExtensionPackage.Ending);
        ExtensionPackage.OfScript(Path.Combine(folder, name + ".js")).Save(path);
        return path;
    }

    private string PackedPlugin(string version, string notes = "notes")
    {
        var folder = Directory.CreateDirectory(Path.Combine(_folder, "made", Guid.NewGuid().ToString("N"))).FullName;
        File.Copy(Path.Combine(AppContext.BaseDirectory, "AppleCat.TestPlugin.dll"), Path.Combine(folder, "Tests.dll"));
        File.WriteAllText(Path.Combine(folder, "notes.txt"), notes);
        File.WriteAllText(Path.Combine(folder, "package.json"), $$"""{ "kind": "plugin", "name": "Tests", "version": "{{version}}", "author": "Ann" }""");
        var path = Path.Combine(_folder, "made", Guid.NewGuid() + ExtensionPackage.Ending);
        ExtensionPackage.OfPlugin(folder).Save(path);
        return path;
    }

    private void Offer(params string[] packages)
    {
        _site.Files.Clear();
        var items = packages.Select(p =>
        {
            var (package, bytes) = (ExtensionPackage.Open(p), File.ReadAllBytes(p));
            _site.Files[$"{package.Info.Kind}s/packages/{package.Info.Name}.applecat"] = bytes;
            return new CatalogItem(package.Info, [.. package.Uses], bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)));
        }).ToLookup(i => i.Info.IsPlugin);
        _site.Files["scripts/index.json"] = Encoding.UTF8.GetBytes(new CatalogIndex([.. items[false]]).Write());
        _site.Files["plugins/index.json"] = Encoding.UTF8.GetBytes(new CatalogIndex([.. items[true]]).Write());
    }

    private string Data => Path.Combine(_folder, "data");

    private TestApp App(Settings? settings = null) => new(folder: Data, web: _site, settings: settings);

    private static Task<bool> Type(TestApp t, string text) => Commands.TypedAsync(t.App, t.Network.Server, text);

    private static string Last(TestApp t) => t.Network.Server.Lines[^1].Text;

    private static string Read(TestApp t, string name) => File.ReadAllText(t.App.Extensions.ScriptPath(name));

    private void Write(string name, string source) => File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(Data, "scripts")).FullName, name + ".js"), source);

    [Fact]
    public void A_script_of_your_own_with_a_name_of_the_site_has_no_update() => OneThread.Run(async () =>
    {
        await using var t = App();
        Assert.Null(t.App.Extensions.Make("purr"));
        var mine = Read(t, "purr");
        Offer(Packed("purr", Script("1.0.1", "theirs")));
        Assert.True(await Type(t, "/script update"));
        Assert.Equal("No updates for scripts", Last(t));
        Assert.False(t.App.Catalog.IsUpdate(t.App.Catalog.Items[0]));
        Assert.Empty(t.App.Catalog.UpdatesToAsk);
        Assert.True(await Type(t, "/script refresh"));
        Assert.DoesNotContain("purr", Last(t), StringComparison.Ordinal);

        // By name it isn't replaced either, in none of the ways.
        Assert.False(await Type(t, "/script update purr"));
        Assert.Contains("/script install purr -yes", Last(t), StringComparison.Ordinal);
        Assert.False(await Type(t, "/script update PURR -yes"));
        Assert.False(await Type(t, "/script install purr"));
        Assert.StartsWith("Your purr is one that you made or changed", Last(t), StringComparison.Ordinal);
        Assert.Contains("Your purr", await t.App.Catalog.InstallAsync(t.App.Catalog.Items[0], loads: true), StringComparison.Ordinal);
        Assert.Equal(mine, Read(t, "purr"));

        // Unless the user says so, and then what they had is kept.
        Assert.True(await Type(t, "/script install purr -yes"));
        var kept = Path.Combine(t.App.Extensions.KeptFolder(isPlugin: false), "purr");
        Assert.Contains(t.Network.Server.Lines, l => l.Text == $"The purr that you had is kept in {kept}");
        Assert.Equal(mine, File.ReadAllText(Path.Combine(kept, "purr.js")));
        Assert.Contains("theirs", Read(t, "purr"), StringComparison.Ordinal);
        Assert.Equal(["purr"], t.App.Extensions.Available(isPlugin: false));
    });

    [Fact]
    public void One_that_you_changed_is_only_updated_when_you_say_so() => OneThread.Run(async () =>
    {
        await using var t = App();
        Offer(Packed("purr", Script("1.0.0", "one"), ("words.txt", "cat")), Packed("meow", Script("1.0.0", "meow").Replace("purr", "meow", StringComparison.Ordinal)));
        Assert.True(await Type(t, "/script install purr"));
        Assert.True(await Type(t, "/script install meow"));
        var mine = Read(t, "purr").Replace("one", "mine", StringComparison.Ordinal);
        Assert.Null(t.App.Extensions.Save("purr", mine));
        Offer(Packed("purr", Script("1.1.0", "two")), Packed("meow", Script("1.1.0", "meow").Replace("purr", "meow", StringComparison.Ordinal)));
        Assert.True(await Type(t, "/script update"));
        Assert.Equal("1.1.0", t.App.Extensions.InfoOf("meow", isPlugin: false).Version);
        Assert.StartsWith("Updated meow 1.1.0. purr isn't as it came from AppleCat's site, so it stays as it is. To put version 1.1.0 of purr in place of yours, type /script update purr -yes", Last(t), StringComparison.Ordinal);
        Assert.False(await Type(t, "/script update -yes"));
        Assert.Equal(["purr"], t.App.Catalog.UpdatesToAsk.Select(i => i.Info.Name));
        Assert.Empty(t.App.Catalog.Updates);
        Assert.False(await Type(t, "/script update purr"));
        Assert.StartsWith("You changed purr since you got it", Last(t), StringComparison.Ordinal);
        Assert.Equal(mine, Read(t, "purr"));

        Assert.True(await Type(t, "/script update purr -yes"));
        Assert.Equal("Updated purr 1.1.0", Last(t));
        Assert.True(await Type(t, "/purr"));
        Assert.Equal("two", Last(t));
        var kept = Path.Combine(t.App.Extensions.KeptFolder(isPlugin: false), "purr");
        Assert.Equal(mine, File.ReadAllText(Path.Combine(kept, "purr.js")));
        Assert.Equal("cat", File.ReadAllText(Path.Combine(kept, "purr", "words.txt")));

        // From here on it is the site's again, and what was kept stays through more updates.
        Offer(Packed("purr", Script("1.2.0", "three")));
        Assert.True(await Type(t, "/script update"));
        Assert.Equal("Updated purr 1.2.0", Last(t));
        Assert.Equal(["purr"], Directory.EnumerateDirectories(t.App.Extensions.KeptFolder(isPlugin: false)).Select(Path.GetFileName));

        // A second one of the user's own doesn't push out the first.
        Write("purr", Script("1.2.0", "mine again"));
        Offer(Packed("purr", Script("1.3.0", "four")));
        Assert.True(await Type(t, "/script update purr -yes"));
        Assert.Equal(mine, File.ReadAllText(Path.Combine(kept, "purr.js")));
        Assert.Contains("mine again", File.ReadAllText(Path.Combine(kept + " 2", "purr.js")), StringComparison.Ordinal);
    });

    [Fact]
    public void A_changed_file_beside_a_script_counts_too() => OneThread.Run(async () =>
    {
        await using var t = App();
        Offer(Packed("purr", Script("1.0.0", "one"), ("lists/words.txt", "cat")));
        Assert.True(await Type(t, "/script install purr"));
        var words = Path.Combine(t.App.Extensions.ScriptFolder, "purr", "lists", "words.txt");
        Offer(Packed("purr", Script("1.1.0", "two"), ("lists/words.txt", "cat")));

        // What the system puts there is nobody's work.
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(words)!, ".DS_Store"), "x");
        Assert.Null(await t.App.Catalog.RefreshAsync());
        Assert.Single(t.App.Catalog.Updates);
        File.AppendAllText(words, "\ntiger");
        Assert.Empty(t.App.Catalog.Updates);
        File.WriteAllText(words, "cat");
        Assert.Single(t.App.Catalog.Updates);
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(words)!, "more.txt"), "lion");
        Assert.Empty(t.App.Catalog.Updates);
        Assert.True(await Type(t, "/script update"));
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(words)!, "more.txt")));
    });

    [Fact]
    public void Plugins_are_treated_the_same() => OneThread.Run(async () =>
    {
        await using var t = App();
        Offer(PackedPlugin("1.0.0"));
        Assert.True(await Type(t, "/plugin install Tests"));
        Offer(PackedPlugin("1.1.0"));
        Assert.True(await Type(t, "/plugin update"));
        Assert.Equal("Updated Tests 1.1.0", Last(t));
        var notes = Path.Combine(t.App.Extensions.PluginFolder, "Tests", "notes.txt");
        File.WriteAllText(notes, "mine");
        Offer(PackedPlugin("1.2.0"));
        Assert.True(await Type(t, "/plugin update"));
        Assert.Equal("mine", File.ReadAllText(notes));
        Assert.False(await Type(t, "/plugin update tests"));
        Assert.True(await Type(t, "/plugin update tests -yes"));
        Assert.Equal("notes", File.ReadAllText(notes));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(t.App.Extensions.KeptFolder(isPlugin: true), "Tests", "Tests", "notes.txt")));
        Assert.Equal(["Tests"], t.App.Extensions.Available(isPlugin: true));
        Assert.Equal("1.2.0", t.App.Extensions.InfoOf("Tests", isPlugin: true).Version);
    });

    [Fact]
    public void Those_from_before_are_compared_with_the_site_once() => OneThread.Run(async () =>
    {
        await using var t = App();
        Write("purr", Script("1.0.0", "one"));
        Write("meow", Script("1.0.0", "mine"));
        Write("hiss", Script("0.9.0", "old"));
        Write("roar", Script("0.9.0", "mine", author: "Bob"));
        string[] now = [Packed("purr", Script("1.0.0", "one")), Packed("meow", Script("1.0.0", "theirs")), Packed("hiss", Script("1.0.0", "new")), Packed("roar", Script("1.0.0", "theirs"))];
        Offer(now);
        Assert.Null(await t.App.Catalog.RefreshAsync());
        await t.Until(() => t.App.Settings.Extensions.GetValueOrDefault("purr")?.Origin?.IsFromSite == true && t.App.Settings.Extensions.GetValueOrDefault("meow")?.Origin is not null, "they are compared");
        Assert.Equal(["scripts/packages/meow.applecat", "scripts/packages/purr.applecat"], _site.Asked.Where(a => a.Contains("packages", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
        Assert.Null(await t.App.Catalog.RefreshAsync());
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal(2, _site.Asked.Count(a => a.Contains("packages", StringComparison.Ordinal)));

        // By the same author and never written to since, it is the site's. By another, it is another script.
        Assert.Equal(["hiss"], t.App.Catalog.Updates.Select(i => i.Info.Name));
        Assert.Empty(t.App.Catalog.UpdatesToAsk);
        Offer(Packed("purr", Script("1.1.0", "two")), Packed("meow", Script("1.1.0", "theirs")));
        Assert.Null(await t.App.Catalog.RefreshAsync());
        Assert.Equal(["purr"], t.App.Catalog.Updates.Select(i => i.Info.Name));
        Assert.Equal(["meow"], t.App.Catalog.UpdatesToAsk.Select(i => i.Info.Name));
    });

    [Fact]
    public void One_from_a_file_is_not_the_sites_and_a_changed_one_is_kept() => OneThread.Run(async () =>
    {
        await using var t = App();
        Offer(Packed("purr", Script("2.0.0", "theirs")));
        Assert.True(await Type(t, "/script install " + Packed("purr", Script("1.0.0", "Bob's", author: "Bob"))));
        Assert.True(await Type(t, "/script update"));
        Assert.Equal("No updates for scripts", Last(t));
        Assert.False(await Type(t, "/script install purr"));
        Assert.StartsWith("Your purr came from a file, and not from AppleCat's site", Last(t), StringComparison.Ordinal);

        // A newer file takes the place of an older one, and nothing is kept that nobody changed.
        Assert.True(await Type(t, "/script install " + Packed("purr", Script("1.1.0", "Bob's", author: "Bob"))));
        Assert.False(Directory.Exists(t.App.Extensions.KeptFolder(isPlugin: false)));
        Write("purr", Script("1.1.0", "mine", author: "Bob"));
        Assert.True(await Type(t, "/script install " + Packed("purr", Script("1.2.0", "Bob's", author: "Bob"))));
        Assert.Contains("mine", File.ReadAllText(Path.Combine(t.App.Extensions.KeptFolder(isPlugin: false), "purr", "purr.js")), StringComparison.Ordinal);
    });

    [Fact]
    public void A_library_that_you_changed_stays_when_a_script_wants_a_newer_one() => OneThread.Run(async () =>
    {
        await using var t = App();
        Offer(Packed("tally", Library("1.0.0", "1")), Packed("ann", User("ann", "1.0.0", "1.0.0")));
        Assert.True(await Type(t, "/script install ann"));
        var mine = Library("1.0.0", "100");
        Write("tally", mine);
        Assert.Null(t.App.Extensions.Load("tally", isPlugin: false));
        Offer(Packed("tally", Library("2.0.0", "2")), Packed("ann", User("ann", "2.0.0", "2.0.0")));

        // The yes is for the script, and not for the library.
        Assert.False(await Type(t, "/script update ann -yes"));
        Assert.Contains("ann needs the library tally 2.0.0 or later. You changed tally", Last(t), StringComparison.Ordinal);
        Assert.False(await Type(t, "/script update"));
        Assert.Equal((mine, "1.0.0"), (Read(t, "tally"), t.App.Extensions.InfoOf("ann", isPlugin: false).Version));
        Assert.True(await Type(t, "/ann"));
        Assert.Equal("100", Last(t));

        Assert.True(await Type(t, "/script update tally -yes"));
        Assert.True(await Type(t, "/script update"));
        Assert.True(await Type(t, "/ann"));
        Assert.Equal("2", Last(t));
        Assert.Equal(mine, File.ReadAllText(Path.Combine(t.App.Extensions.KeptFolder(isPlugin: false), "tally", "tally.js")));
    });

    [Fact]
    public void A_library_from_a_file_replaces_the_sites_only_when_you_say_so() => OneThread.Run(async () =>
    {
        await using var t = App();
        Offer(Packed("tally", Library("1.0.0", "1")), Packed("ann", User("ann", "1.0.0", "1.0.0")));
        Assert.True(await Type(t, "/script install ann"));
        var file = Packed("tally", Library("99.0.0", "99"));
        Assert.False(await Type(t, "/script install " + file));
        Assert.Equal($"The library tally 1.0.0 that you have didn't come from a file. 99.0.0 from this file takes its place for ann, and for every other script that needs it. To do that, type /script install {file} -yes", Last(t));
        var package = ExtensionPackage.Open(file);
        Assert.Contains("1.0.0", t.App.Catalog.WhyAsk(package), StringComparison.Ordinal);
        Assert.Contains("-yes", await t.App.Catalog.InstallAsync(package, loads: true), StringComparison.Ordinal);
        Assert.Contains("-yes", t.App.Extensions.Install(package, loads: true), StringComparison.Ordinal);
        Assert.True(await Type(t, "/ann"));
        Assert.Equal("1", Last(t));

        Assert.True(await Type(t, $"/script install {file} -yes"));
        Assert.StartsWith("Installed tally 99.0.0 in place of 1.0.0, for every script that needs it. ", Last(t), StringComparison.Ordinal);
        Assert.True(await Type(t, "/ann"));
        Assert.Equal("99", Last(t));

        // From a file to a file there is nothing to ask, and the site's comes back when it is asked for.
        Assert.True(await Type(t, "/script install " + Packed("tally", Library("99.1.0", "991"))));
        Assert.False(await Type(t, "/script install tally"));
        Assert.True(await Type(t, "/script install tally -yes"));
        Assert.True(await Type(t, "/ann"));
        Assert.Equal("1", Last(t));
    });

    [Fact]
    public void A_library_that_does_not_work_gives_way_to_all_that_was_there() => OneThread.Run(async () =>
    {
        await using var t = App();
        Offer(Packed("tally", Library("1.0.0", "1"), ("words.txt", "cat")), Packed("ann", User("ann", "1.0.0", "1.0.0")));
        Assert.True(await Type(t, "/script install ann"));
        Offer(Packed("tally", Library("1.1.0", "1").Replace("one: () => 1", "one: oops", StringComparison.Ordinal)), Packed("ann", User("ann", "1.0.0", "1.0.0")));
        Assert.False(await Type(t, "/script update"));
        Assert.Equal("cat", File.ReadAllText(Path.Combine(t.App.Extensions.ScriptFolder, "tally", "words.txt")));

        // It is known as the site's as before.
        Assert.Single(t.App.Catalog.Updates);
        t.Failures.Clear();
    });

    [Fact]
    public void An_update_that_fails_leaves_what_was_there() => OneThread.Run(async () =>
    {
        await using var t = App();
        Offer(Packed("purr", Script("1.0.0", "one"), ("words.txt", "cat")));
        Assert.True(await Type(t, "/script install purr"));
        var mine = Script("1.0.0", "mine");
        Write("purr", mine);
        Offer(Packed("purr", Script("1.1.0", "two"), ("words.txt", "tiger")));

        // Where the copy can't be made, nothing is replaced.
        var kept = t.App.Extensions.KeptFolder(isPlugin: false);
        File.WriteAllText(kept, "in the way");
        Assert.False(await Type(t, "/script update purr -yes"));
        Assert.Contains("so nothing was changed", Last(t), StringComparison.Ordinal);
        Assert.Equal(mine, Read(t, "purr"));
        File.Delete(kept);

        // A file with the name of the new folder stops it after the copy was made.
        var inTheWay = Path.Combine(t.App.Extensions.ScriptFolder, "purr.new");
        File.WriteAllText(inTheWay, "in the way");
        Assert.False(await Type(t, "/script update purr -yes"));
        Assert.Contains("couldn't be installed", Last(t), StringComparison.Ordinal);
        Assert.Equal((mine, "cat"), (Read(t, "purr"), File.ReadAllText(Path.Combine(t.App.Extensions.ScriptFolder, "purr", "words.txt"))));
        Assert.Equal(mine, File.ReadAllText(Path.Combine(kept, "purr", "purr.js")));
        Assert.Equal(["purr"], t.App.Catalog.UpdatesToAsk.Select(i => i.Info.Name));

        // The next time works, and the same files aren't kept twice.
        File.Delete(inTheWay);
        Assert.True(await Type(t, "/script update purr -yes"));
        Assert.Single(Directory.EnumerateDirectories(kept));
        t.Failures.Clear();
    });

    [Fact]
    public void One_that_was_cut_off_before_it_was_noted_is_known_again() => OneThread.Run(async () =>
    {
        await using var t = App();
        Offer(Packed("purr", Script("1.0.0", "one")));
        Assert.True(await Type(t, "/script install purr"));

        // The files are new, and the settings are from before.
        Write("purr", Script("1.1.0", "two"));
        Offer(Packed("purr", Script("1.1.0", "two")));
        Assert.Null(await t.App.Catalog.RefreshAsync());
        var item = t.App.Catalog.Items[0];
        await t.Until(() => t.App.Catalog.WhyAsk(item) is null, "it is known");
    });

    [Fact]
    public void What_you_change_while_a_package_is_on_its_way_stays() => OneThread.Run(async () =>
    {
        await using var t = App();
        Offer(Packed("purr", Script("1.0.0", "one")));
        Assert.True(await Type(t, "/script install purr"));
        Offer(Packed("purr", Script("1.1.0", "two")));
        Assert.Null(await t.App.Catalog.RefreshAsync());
        var go = new TaskCompletionSource();
        _site.Held = ("packages/purr", go);
        var installing = t.App.Catalog.InstallAsync(t.App.Catalog.Items[0], loads: false);
        Assert.Null(t.App.Extensions.Save("purr", Script("1.0.0", "mine")));
        go.SetResult();
        Assert.StartsWith("You changed purr", await installing, StringComparison.Ordinal);
        Assert.Contains("mine", Read(t, "purr"), StringComparison.Ordinal);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Older_ones_from_before_are_updated_unless_they_look_changed(bool isChanged) => OneThread.Run(async () =>
    {
        await using var t = App();
        Offer(PackedPlugin("1.0.0"), Packed("purr", Script("1.0.0", "one")));
        Assert.True(await Type(t, "/plugin install Tests"));
        Assert.True(await Type(t, "/script install purr"));
        t.App.Settings.Extensions["Tests"].Origin = t.App.Settings.Extensions["purr"].Origin = null;
        var notes = Path.Combine(t.App.Extensions.PluginFolder, "Tests", "notes.txt");
        if (isChanged)
        {
            File.WriteAllText(notes, "mine");
            File.SetLastWriteTimeUtc(notes, File.GetCreationTimeUtc(notes).AddHours(1));
            File.SetLastWriteTimeUtc(t.App.Extensions.ScriptPath("purr"), File.GetCreationTimeUtc(t.App.Extensions.ScriptPath("purr")).AddHours(1));
        }

        Offer(PackedPlugin("1.1.0"), Packed("purr", Script("1.1.0", "two")));
        Assert.True(await Type(t, "/plugin update"));
        Assert.True(await Type(t, "/script update"));
        Assert.Equal(isChanged ? "1.0.0" : "1.1.0", t.App.Extensions.InfoOf("Tests", isPlugin: true).Version);
        Assert.Equal(isChanged ? "1.0.0" : "1.1.0", t.App.Extensions.InfoOf("purr", isPlugin: false).Version);
        Assert.Equal(!isChanged, Directory.Exists(Path.Combine(t.App.Extensions.KeptFolder(isPlugin: true), "Tests")));
        Assert.Equal(!isChanged, Directory.Exists(Path.Combine(t.App.Extensions.KeptFolder(isPlugin: false), "purr")));

        // From now on it is known where they came from.
        Assert.Equal(!isChanged, t.App.Settings.Extensions["purr"].Origin?.IsFromSite == true);
    });

    [Fact]
    public void One_that_is_removed_and_made_anew_is_your_own() => OneThread.Run(async () =>
    {
        await using var t = App();
        Offer(Packed("purr", Script("1.0.0", "one")));
        Assert.True(await Type(t, "/script install purr"));
        Assert.True(await Type(t, "/script remove purr"));
        Assert.Null(t.App.Extensions.Make("purr"));
        Offer(Packed("purr", Script("1.1.0", "two")));
        Assert.Null(await t.App.Catalog.RefreshAsync());
        Assert.False(t.App.Catalog.IsUpdate(t.App.Catalog.Items[0]));
    });

    [Fact]
    public void An_install_can_be_canceled_until_everything_is_here() => OneThread.Run(async () =>
    {
        await using var t = App();
        Offer(Packed("tally", Library("1.0.0", "1")), Packed("ann", User("ann", "1.0.0", "1.0.0")));
        Assert.Null(await t.App.Catalog.RefreshAsync());
        foreach (var isStoppedLate in new[] { false, true })
        {
            var go = new TaskCompletionSource();
            _site.Held = ("packages/tally", go);
            using var stop = new CancellationTokenSource();
            var installing = t.App.Catalog.InstallAsync(ExtensionPackage.Open(Packed("ann", User("ann", "1.0.0", "1.0.0"))), loads: true, stop: stop.Token);
            await t.Until(() => _site.Asked.Contains("scripts/packages/tally.applecat"), "the library is asked for");
            if (isStoppedLate)
            {
                // All of it comes at the very moment when it is canceled.
                go.SetResult();
            }

            await stop.CancelAsync();
            Assert.Equal("Canceled. Nothing was installed", await installing);
            Assert.Empty(t.App.Extensions.Available(isPlugin: false));
            Assert.Null(t.App.Extensions.Find("ann"));
            _site.Asked.Clear();
        }

        // One from the site too, and it works when nobody stops it.
        using var already = new CancellationTokenSource();
        await already.CancelAsync();
        _site.Held = null;
        var item = t.App.Catalog.Find("ann", isPlugin: false)!;
        Assert.Equal("Canceled. Nothing was installed", await t.App.Catalog.InstallAsync(item, loads: true, stop: already.Token));
        Assert.Null(await t.App.Catalog.InstallAsync(item, loads: true));
        Assert.NotNull(t.App.Extensions.Find("ann"));
    });
}
