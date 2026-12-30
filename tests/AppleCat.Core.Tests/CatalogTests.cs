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
using Microsoft.Extensions.Time.Testing;

namespace AppleCat.Core.Tests;

public sealed class CatalogTests : IDisposable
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
        public Dictionary<string, byte[]> Files { get; } = new() { ["plugins/index.json"] = """{ "items": [] }"""u8.ToArray() };

        public int Asked { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked++;
            var path = Catalog.Site.MakeRelativeUri(request.RequestUri!).ToString();
            return Task.FromResult(Files.TryGetValue(path, out var file) ? new HttpResponseMessage { Content = new ByteArrayContent(file) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private void Offer(params (string Name, string Version, string Says)[] scripts)
    {
        List<CatalogItem> items = [];
        foreach (var (name, version, says) in scripts)
        {
            var file = Path.Combine(_folder, name + ".js");
            File.WriteAllText(file, $"// Says {says}.\n// @version {version}\n// @author Ann\n// @license MIT\n// @group Games\n// @change 1.1.0 Purrs <louder>\n// @change 1.1.0 Stops at night\n// @change 1.0.0 The first one\napplecat.command(\"{name}\", (text, where) => where.print(\"{says}\"));");
            var package = ExtensionPackage.OfScript(file);
            package.Save(file + ".zip");
            var bytes = File.ReadAllBytes(file + ".zip");
            _site.Files[$"scripts/packages/{name}.applecat"] = bytes;
            items.Add(new(package.Info, [.. package.Uses], bytes.Length, Convert.ToHexString(SHA256.HashData(bytes))));
        }

        _site.Files["scripts/index.json"] = Encoding.UTF8.GetBytes(new CatalogIndex([.. items]).Write());
    }

    private TestApp App(TimeProvider? clock = null, bool checks = false) => new(folder: Path.Combine(_folder, "data"), clock: clock, web: _site, checksForUpdates: checks);

    [Fact]
    public void The_page_of_a_script_is_opened() => OneThread.Run(async () =>
    {
        await using var t = App();
        Offer(("purr", "1.0.0", "purr"));
        string? opened = null;
        t.App.WindowAsked += (request, _, text) => opened = request == WindowRequest.Browse ? text : null;
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/script page purr"));
        Assert.EndsWith("/scripts/purr/", opened, StringComparison.Ordinal);
        Assert.False(await Commands.TypedAsync(t.App, t.Network.Server, "/script page hiss"));
    });

    [Fact]
    public void Scripts_are_found_installed_and_updated_from_the_site() => OneThread.Run(async () =>
    {
        await using var t = App();
        Task<bool> Type(string text) => Commands.TypedAsync(t.App, t.Network.Server, text);
        Offer(("purr", "1.0.0", "purr"), ("meow", "1.0.0", "meow"));

        Assert.True(await Type("/script find pur"));
        Assert.Contains(t.Network.Server.Lines, l => l.Text == "purr 1.0.0: Says purr.");
        Assert.DoesNotContain(t.Network.Server.Lines, l => l.Text.StartsWith("meow", StringComparison.Ordinal));
        // The site of the test has both in the old category Games, which can be looked for too.
        Assert.True(await Type("/script find games"));
        Assert.StartsWith("! 2 scripts. ", t.Listener.Said[^1], StringComparison.Ordinal);

        Assert.True(await Type("/script install purr"));
        Assert.Equal("! Installed. purr loaded", t.Listener.Said[^1]);
        Assert.True(await Type("/purr"));
        Assert.True(await Type("/script update"));
        Assert.Equal("! No updates for scripts", t.Listener.Said[^1]);
        Assert.False(await Type("/script install hiss"));

        // An update takes the place of the old one, and stays loaded.
        Assert.True(await Type("/script refresh"));
        Assert.Equal("! 2 scripts on AppleCat's site. Yours are up to date", t.Listener.Said[^1]);
        Offer(("purr", "1.10.0", "PURR"), ("meow", "2.0.0", "meow"), ("hiss", "1.0.0", "hiss"));
        Assert.True(await Type("/script refresh"));
        Assert.Equal("! 3 scripts on AppleCat's site, new: hiss. Update for yours: purr 1.10.0. /script update installs it", t.Listener.Said[^1]);
        Assert.True(await Type("/script update"));
        Assert.Equal("! Updated purr 1.10.0", t.Listener.Said[^1]);
        Assert.True(await Type("/purr"));
        Assert.Contains(t.Network.Server.Lines, l => l.Text == "PURR");
        Assert.Empty(t.App.Catalog.Updates);

        // Never back to an older one.
        Offer(("purr", "1.9.0", "purr"));
        Assert.True(await Type("/script update purr"));
        Assert.Equal("1.10.0", t.App.Extensions.InfoOf("purr", isPlugin: false).Version);
    });

    [Fact]
    public void Another_file_than_the_list_says_is_refused() => OneThread.Run(async () =>
    {
        await using var t = App();
        Offer(("purr", "1.0.0", "purr"));
        var good = _site.Files["scripts/packages/purr.applecat"];
        Assert.Null(await t.App.Catalog.RefreshAsync());
        var item = t.App.Catalog.Items.Single();
        foreach (var bad in new[] { good[..^1], [.. good, 0], [.. good.Select((b, i) => i == 40 ? (byte)(b ^ 1) : b)] })
        {
            _site.Files["scripts/packages/purr.applecat"] = bad;
            Assert.StartsWith("purr can't be had: The download", await t.App.Catalog.InstallAsync(item, loads: true), StringComparison.Ordinal);
        }

        _site.Files.Remove("scripts/packages/purr.applecat");
        Assert.Equal("purr can't be had: the site answered 404", await t.App.Catalog.InstallAsync(item, loads: true));
        Assert.Empty(t.App.Extensions.Available(isPlugin: false));

        _site.Files["scripts/index.json"] = "nonsense"u8.ToArray();
        Assert.Equal("The list of scripts and plugins can't be had: the site's answer can't be read", await t.App.Catalog.RefreshAsync());
    });

    [Fact]
    public void Only_what_works_on_this_system_is_offered() => OneThread.Run(async () =>
    {
        await using var t = App();
        Offer(("purr", "1.0.0", "purr"), ("meow", "1.0.0", "meow"), ("hiss", "1.0.0", "hiss"));
        var all = CatalogIndex.Read(Encoding.UTF8.GetString(_site.Files["scripts/index.json"])).Items;
        CatalogItem On(int i, params string[] systems) => all[i] with { Info = all[i].Info with { Systems = [.. systems] } };
        var here = OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsLinux() ? "linux" : "macos";
        var other = here == "linux" ? "windows" : "linux";
        _site.Files["scripts/index.json"] = Encoding.UTF8.GetBytes(new CatalogIndex([On(0, here, other), On(1, other), all[2]]).Write());
        Assert.Null(await t.App.Catalog.RefreshAsync());
        Assert.Equal(["hiss", "purr"], t.App.Catalog.Items.Select(i => i.Info.Name));

        // A package that came some other way says why it can't be used.
        var file = Path.Combine(_folder, "claw.js");
        File.WriteAllText(file, $"// Claws.\n// @systems {other}\napplecat.print(\"claws\");");
        var package = ExtensionPackage.OfScript(file);
        Assert.Equal($"claw works only on {(other == "linux" ? "Linux" : "Windows")}", t.App.Extensions.Install(package, loads: true));
        Assert.Equal(("", "Windows and Linux"), ((package.Info with { Systems = ["windows", "linux", "macos"] }).SystemNames, (package.Info with { Systems = ["windows", "linux"] }).SystemNames));
    });

    [Fact]
    public void A_plugin_can_have_a_library_for_each_system()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_folder, "Two")).FullName;
        File.WriteAllText(Path.Combine(folder, "package.json"), """{ "kind": "plugin", "name": "Two", "systems": ["windows", "linux"] }""");
        Directory.CreateDirectory(Path.Combine(folder, "windows"));
        File.WriteAllText(Path.Combine(folder, "windows", "Two.dll"), "");
        Assert.Equal("The package has no Two.dll. It may be made for a newer AppleCat: look for updates, and try again.", Assert.Throws<InvalidDataException>(() => ExtensionPackage.OfPlugin(folder)).Message);
        Directory.CreateDirectory(Path.Combine(folder, "linux"));
        File.WriteAllText(Path.Combine(folder, "linux", "Two.dll"), "");
        Assert.Equal(["windows", "linux"], ExtensionPackage.OfPlugin(folder).Info.Systems);
    }

    [Fact]
    public void What_is_new_is_told_before_an_update() => OneThread.Run(async () =>
    {
        await using var t = App();
        Task<bool> Type(string text) => Commands.TypedAsync(t.App, t.Network.Server, text);
        Offer(("purr", "1.0.0", "purr"));
        Assert.True(await Type("/script install purr"));
        Assert.Empty(t.App.Catalog.News(t.App.Catalog.Items.Single()));
        Assert.True(await Type("/script news"));
        Assert.EndsWith("No updates for scripts", t.Listener.Said[^1], StringComparison.Ordinal);

        Offer(("purr", "1.1.0", "purr"));
        Assert.True(await Type("/script news"));
        Assert.EndsWith("1 update. purr 1.1.0. Purrs <louder>. Stops at night.", t.Listener.Said[^1], StringComparison.Ordinal);
        var news = t.App.Catalog.News(t.App.Catalog.Items.Single());
        Assert.Equal("New in 1.1.0:\n- Purrs <louder>\n- Stops at night", ExtensionChange.TextOf(news));
        Assert.Equal("<h2>purr 1.1.0</h2>\n<ul>\n<li>Purrs &lt;louder&gt;</li>\n<li>Stops at night</li>\n</ul>\n", ExtensionChange.PageOf([("purr", news)]));

        // Once it is here, all that changed can still be read.
        Assert.True(await Type("/script update purr"));
        Assert.True(await Type("/script news purr"));
        Assert.EndsWith("No update for purr. 1.1.0: Purrs <louder>. 1.1.0: Stops at night. 1.0.0: The first one.", t.Listener.Said[^1], StringComparison.Ordinal);
        Assert.False(await Type("/script news woof"));
    });

    [Fact]
    public void Names_that_are_paths_are_left_out() => OneThread.Run(async () =>
    {
        await using var t = App();
        _site.Files["scripts/index.json"] = """{ "items": [ { "info": { "name": "../../evil", "kind": "script", "version": "1" }, "size": 5, "sha256": "00" }, { "info": null }, { "info": { "name": "a", "kind": "plugin" }, "size": 5, "sha256": "00" } ] }"""u8.ToArray();
        Assert.Null(await t.App.Catalog.RefreshAsync());
        Assert.Empty(t.App.Catalog.Items);
    });

    [Fact]
    public void The_site_is_asked_once_a_day_when_something_is_installed() => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 5, 1, 12, 0, 0, TimeSpan.Zero));
        await using var t = App(clock, checks: true);
        Offer(("purr", "1.0.0", "purr"));

        // With nothing installed there is nothing to ask.
        t.App.Tick();
        Assert.Equal(0, _site.Asked);

        await t.App.Catalog.RefreshAsync();
        Assert.Null(await t.App.Catalog.InstallAsync(t.App.Catalog.Items.Single(), loads: true));
        var asked = _site.Asked;
        t.App.Tick();
        Assert.Equal(asked, _site.Asked);

        Offer(("purr", "1.1.0", "purr"));
        clock.Advance(TimeSpan.FromHours(25));
        t.App.Tick();
        await t.Until(() => t.Listener.Said.Contains("1 script or plugin has an update: purr 1.1.0. What's new: /script news. To install: /script update"), "the update is told");

        // Told once, and not at all when it is off. How often AppleCat itself is looked for is another matter.
        t.App.Preferences.UpdateCheck = UpdateCheck.Never;
        t.Listener.Said.Clear();
        clock.Advance(TimeSpan.FromHours(25));
        asked = _site.Asked;
        t.App.Tick();
        await t.Until(() => _site.Asked == asked + 2, "the site is asked again");
        await Task.Delay(50);
        t.App.Preferences.ExtensionCheck = UpdateCheck.Weekly;
        clock.Advance(TimeSpan.FromHours(25));
        t.App.Tick();
        Assert.Equal(asked + 2, _site.Asked);
        t.App.Preferences.ExtensionCheck = UpdateCheck.AtStart;
        t.App.Tick();
        t.App.Preferences.ExtensionCheck = UpdateCheck.Never;
        clock.Advance(TimeSpan.FromDays(25));
        t.App.Tick();
        Assert.Equal(asked + 2, _site.Asked);
        Assert.DoesNotContain(t.Listener.Said, s => s.Contains("update", StringComparison.Ordinal));
    });

    [Fact]
    public void When_looking_for_updates_fails_for_weeks_it_is_told_once() => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 5, 1, 12, 0, 0, TimeSpan.Zero));
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config(), folder: Path.Combine(_folder, "data"), clock: clock, web: _site, checksForUpdates: true) { Server = server };
        Offer(("purr", "1.0.0", "purr"));
        await t.App.Catalog.RefreshAsync();
        Assert.Null(await t.App.Catalog.InstallAsync(t.App.Catalog.Items.Single(), loads: true));
        var list = _site.Files["scripts/index.json"];
        string[] Told() => [.. t.Listener.Said.Where(s => s.StartsWith("Looking for updates", StringComparison.Ordinal))];

        async Task PassAsync(int days)
        {
            for (var day = 0; day < days; day++)
            {
                clock.Advance(TimeSpan.FromHours(25));
                var asked = _site.Asked;
                t.App.Tick();
                await t.Until(() => _site.Asked == asked + 2, "the site is asked");
                await Task.Delay(20);
            }
        }

        // Without a connection it is no wonder.
        _site.Files.Remove("scripts/index.json");
        await PassAsync(20);
        Assert.Empty(Told());
        var accepting = server.Accept();
        await t.Network.ConnectAsync();
        await accepting;
        await t.Until(() => t.Network.IsConnected, "it is connected");
        var first = Wording.Day(clock.GetUtcNow().AddHours(25));
        await PassAsync(13);
        Assert.Empty(Told());
        await PassAsync(3);
        Assert.Equal([$"Looking for updates of scripts and plugins hasn't worked since {first}: the site answered 404. /script update tries it again"], Told());
        await PassAsync(40);
        Assert.Single(Told());

        // It has to work before it is told again.
        _site.Files["scripts/index.json"] = list;
        await PassAsync(1);
        Assert.Null(t.App.Settings.CatalogTrouble.Since);
        _site.Files.Remove("scripts/index.json");
        await PassAsync(12);
        Assert.Single(Told());
        await PassAsync(5);
        Assert.Equal(2, Told().Length);
    });

    [Fact]
    public void A_break_or_a_changed_clock_does_not_count_as_weeks()
    {
        var trouble = new UpdateTrouble();
        var now = new DateTimeOffset(2026, 5, 1, 12, 0, 0, TimeSpan.Zero);
        Assert.Null(trouble.Failed(now));
        Assert.Null(trouble.Failed(now.AddDays(20)));
        Assert.Null(trouble.Failed(now.AddDays(20).AddHours(1)));
        Assert.Null(trouble.Failed(now.AddDays(80)));
        Assert.Equal(1, trouble.Days);
        Assert.Null(trouble.Failed(now));
        Assert.Equal(now, trouble.Since);
        Assert.Null(trouble.Failed(now.AddDays(7)));
        Assert.Equal(now, trouble.Failed(now.AddDays(14)));
        Assert.Null(trouble.Failed(now.AddDays(100)));
        Assert.Null(trouble.Failed(now.AddDays(107)));
        Assert.Null(trouble.Failed(now.AddDays(115)));
    }

    [Theory]
    [InlineData("1.10.0", "1.9.0", true)]
    [InlineData("1.0.0", "1.0.0", false)]
    [InlineData("1.0", "1.0.0", false)]
    [InlineData("0.2.0", "0.2.0-dev.9", true)]
    [InlineData("0.2.0-dev.10", "0.2.0-dev.9", true)]
    [InlineData("0.2.0-dev.1", "0.1.0", true)]
    [InlineData("0.2.0-dev.1", "0.2.0", false)]
    [InlineData("newest", "1.0.0", false)]
    public void Versions_are_compared_by_number(string version, string than, bool isNewer) => Assert.Equal(isNewer, ProgramVersion.IsNewer(version, than));

    [Theory]
    [InlineData("0.1.0", "0.1.0-dev.5", true)]
    [InlineData("0.2.0", "0.1.0", false)]
    [InlineData("0.1.0, API 2", "0.1.0-dev.5", true)]
    [InlineData("0.1.0, API 3", "0.1.0-dev.5", true)]
    [InlineData("0.1.0, API 9999", "0.1.0", false)]
    [InlineData("0.2.0, API 2", "0.1.0", false)]
    [InlineData("0.1.0, API x", "0.1.0", false)]
    public void What_a_package_needs_is_compared(string needs, string has, bool isMet)
    {
        Assert.Equal(isMet, ProgramVersion.Meets(needs, has));

        // Builds from before the number only try to read it as a version, and refuse it.
        Assert.Equal(needs.Contains("API", StringComparison.Ordinal), !NuGet.Versioning.NuGetVersion.TryParse(needs, out _));
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("0.1.0", "0.1.0 or later")]
    [InlineData("0.1.0, API 2", "0.1.0 or later, with API 2")]
    public void What_it_needs_is_told_in_words(string needs, string words) =>
        Assert.Equal(words, new ExtensionInfo { Name = "x", Needs = needs }.NeedsInWords);

    [Theory]
    [InlineData("", "2.0.0", false)]
    [InlineData("1.0.0", "2.0.0", false)]
    [InlineData("2.0.0", "2.0", true)]
    [InlineData("2.0.1", "2.0.0", true)]
    [InlineData("2.0.1", "unknown", false)]
    public void A_library_meets_a_known_minimum(string version, string least, bool works) =>
        Assert.Equal(works, ProgramVersion.IsAtLeast(version, least));

    [Fact]
    public void What_works_elsewhere_says_so() => OneThread.Run(async () =>
    {
        Offer(("roll", "1.0.0", "a number"));
        var index = Encoding.UTF8.GetString(_site.Files["scripts/index.json"]);
        _site.Files["scripts/index.json"] = Encoding.UTF8.GetBytes(index.Replace("\"apps\": []", "\"apps\": [\"gui\"]", StringComparison.Ordinal));
        await using var t = App();
        t.App.Kind = ClientKind.Cli;
        Task<bool> Type(string text) => Commands.TypedAsync(t.App, t.Network.Server, text);
        Assert.False(await Type("/script install roll"));
        Assert.Contains(t.Network.Server.Lines, l => l.Text == "roll works only in the desktop version of AppleCat");
        t.Network.Server.Clear();
        await Type("/script find ROL");
        Assert.Contains(t.Network.Server.Lines, l => l.Text == "roll works only in the desktop version of AppleCat");
        t.Network.Server.Clear();
        await Type("/script find");
        Assert.DoesNotContain(t.Network.Server.Lines, l => l.Text.Contains("roll", StringComparison.Ordinal));
        t.App.Kind = ClientKind.Gui;
        await Type("/script find");
        Assert.Contains(t.Network.Server.Lines, l => l.Text.StartsWith("roll 1.0.0", StringComparison.Ordinal));
    });

    [Theory]
    [InlineData("windows linux", "gui cli", "Works on Windows and Linux, in the desktop and terminal versions")]
    [InlineData("windows", "", "Works on Windows")]
    [InlineData("windows linux macos", "gui", "Works in only the desktop version")]
    [InlineData("", "cli", "Works in only the terminal version")]
    [InlineData("", "", "")]
    public void Where_one_works_is_told_in_words(string systems, string apps, string words) =>
        Assert.Equal(words, new ExtensionInfo { Name = "x", Systems = [.. systems.Split(' ', StringSplitOptions.RemoveEmptyEntries)], Apps = [.. apps.Split(' ', StringSplitOptions.RemoveEmptyEntries)] }.Places);

    [Fact]
    public void News_is_only_for_the_version_it_concerns()
    {
        ExtensionChange[] all = [new("1.1.0", ["For all", "Desktop: In a menu", "Terminal: By a command"]), new("1.0.0", ["Desktop: A window"])];
        Assert.Equal(["For all", "In a menu", "A window"], ExtensionChange.For(all, ClientKind.Gui).SelectMany(c => c.What));
        Assert.Equal(["For all", "By a command"], Assert.Single(ExtensionChange.For(all, ClientKind.Cli)).What);
    }

    [Fact]
    public void What_is_for_another_kind_of_AppleCat_waits_for_that() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: _folder);
        t.App.Current = t.Network.Server;
        var its = t.App.Extensions;
        Assert.Null(its.Save("drawn", "// Draws\n// @apps gui\napplecat.command('drawn', { run() {} });"));
        Assert.Null(its.Save("both", "// Does both\n// @apps gui, cli"));
        Assert.Null(its.Load("drawn", isPlugin: false));
        its.Unload(its.Find("drawn")!);
        t.App.Settings.Extensions["drawn"].IsOn = true;
        t.App.Kind = ClientKind.Cli;
        Assert.Equal("drawn works only in the desktop version of AppleCat", its.Load("drawn", isPlugin: false));
        Assert.Null(its.Load("both", isPlugin: false));

        // It stays on for the other one, which has the same folder, and nobody is told of it here.
        var lines = t.Network.Server.Lines.Count;
        its.Start();
        Assert.Null(its.Find("drawn"));
        Assert.True(t.App.Settings.Extensions["drawn"].IsOn);
        Assert.Equal(lines, t.Network.Server.Lines.Count);
        Assert.Empty(t.Failures);

        Assert.Null(its.Save("odd", "// Is odd\n// @apps web\napplecat.can('pictures');"));
        var found = ExtensionCheck.Script(its.ScriptPath("odd"));
        Assert.Contains("There is no kind of AppleCat called web. @apps can have gui and cli", found);
        Assert.Contains(found, f => f.Contains("API 5", StringComparison.Ordinal));
        Assert.Null(its.Save("ids", "// Has ids\napplecat.uuid();"));
        Assert.Contains(ExtensionCheck.Script(its.ScriptPath("ids")), f => f.Contains("API 8", StringComparison.Ordinal));
    });
}
