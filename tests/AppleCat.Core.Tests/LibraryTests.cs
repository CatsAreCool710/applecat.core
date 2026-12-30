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
using AppleCat.Irc.Protocol;
using AppleCat.Irc.Session;

namespace AppleCat.Core.Tests;

/// <summary>Libraries for scripts, and that none of them can get in the way of another.</summary>
public sealed class LibraryTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "applecat-" + Guid.NewGuid().ToString("N"));
    private readonly Site _site = new();

    public LibraryTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        _site.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private sealed class Site : HttpMessageHandler
    {
        public Dictionary<string, byte[]> Files { get; } = new() { ["plugins/index.json"] = """{ "items": [] }"""u8.ToArray() };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(Files.TryGetValue(Catalog.Site.MakeRelativeUri(request.RequestUri!).ToString(), out var file) ? new HttpResponseMessage { Content = new ByteArrayContent(file) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    private string Written(string name, string source)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_folder, "made")).FullName;
        var file = Path.Combine(folder, name + ".js");
        File.WriteAllText(file, source);
        return file;
    }

    /// <summary>What the site has. One with "gone" in its text is listed, but can't be had.</summary>
    private void Offer(params (string Name, string Source)[] scripts)
    {
        List<CatalogItem> items = [];
        _site.Files.Clear();
        _site.Files["plugins/index.json"] = """{ "items": [] }"""u8.ToArray();
        foreach (var (name, source) in scripts)
        {
            var package = ExtensionPackage.OfScript(Written(name, source));
            var file = Path.Combine(_folder, name + ".zip");
            package.Save(file);
            var bytes = File.ReadAllBytes(file);
            if (!source.Contains("gone", StringComparison.Ordinal))
            {
                _site.Files[$"scripts/packages/{name}.applecat"] = bytes;
            }

            items.Add(new(package.Info, [.. package.Uses], bytes.Length, Convert.ToHexString(SHA256.HashData(bytes))));
        }

        _site.Files["scripts/index.json"] = Encoding.UTF8.GetBytes(new CatalogIndex([.. items]).Write());
    }

    private static string Library(string version, string functions, string more = "") => $$"""
        // Counts things.
        // @kind library
        // @version {{version}}
        // @author Ann
        // @license MIT
        // @needs 0.1.0, API 11
        {{more}}
        const secret = "{{version}}";
        applecat.provide({ {{functions}} });
        """;

    private static string User(string name, string version, string needs, string run = "tally.one()") => $$"""
        // Uses it.
        // @version {{version}}
        // @author Ann
        // @license MIT
        // @needs 0.1.0, API 11
        // @uses tally {{needs}}
        const tally = applecat.use("tally");
        const secret = "mine";
        applecat.command("{{name}}", (text, where) => where.print(String({{run}})));
        """;

    private TestApp App() => new(folder: Path.Combine(_folder, "data"), web: _site, checksForUpdates: false);

    private static Task<bool> Type(TestApp t, string text) => Commands.TypedAsync(t.App, t.Network.Server, text);

    private static string Last(TestApp t) => t.Network.Server.Lines[^1].Text;

    private static string Said(TestApp t) => t.Listener.Said[^1];

    private static string? Load(TestApp t, string name, string source)
    {
        Directory.CreateDirectory(t.App.Extensions.ScriptFolder);
        File.WriteAllText(t.App.Extensions.ScriptPath(name), source);
        return t.App.Extensions.Load(name, isPlugin: false);
    }

    [Fact]
    public void A_script_gets_its_facts_only_from_libraries() => OneThread.Run(async () =>
    {
        await using var t = App();
        Assert.Null(Load(t, "other", "const read = () => files;"));
        Assert.Contains("another script", Load(t, "ann", "// @uses other"), StringComparison.Ordinal);
        Assert.Contains("Uses nothing that AppleCat can see", t.App.Extensions.Describe("ann", false), StringComparison.Ordinal);
    });

    [Fact]
    public void A_script_that_names_itself_can_be_described() => OneThread.Run(async () =>
    {
        await using var t = App();
        Assert.Contains("another script", Load(t, "ann", "// @uses ann"), StringComparison.Ordinal);
        Assert.Contains("Uses nothing that AppleCat can see", t.App.Extensions.Describe("ann", false), StringComparison.Ordinal);
    });

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void Each_library_in_a_circle_is_told_of_once(int count) => OneThread.Run(async () =>
    {
        await using var t = App();
        var all = t.App.Extensions;
        Directory.CreateDirectory(all.ScriptFolder);
        File.WriteAllText(all.ScriptPath("one"), "// @kind library\n// @uses two\nconst read = () => files;");
        File.WriteAllText(all.ScriptPath("two"), $"// @kind library\n// @uses {(count == 2 ? "one" : "three")}\nconst get = () => fetch;");
        if (count == 3)
        {
            File.WriteAllText(all.ScriptPath("three"), "// @kind library\n// @uses one\nconst read = () => files;");
        }

        Assert.Contains("Uses files and the web", all.Describe("two", false), StringComparison.Ordinal);
        Assert.Contains("is a library that needs another one", all.Load("one", false), StringComparison.Ordinal);
    });

    [Fact]
    public void The_library_is_opened_by_its_own_name_also_in_a_trial() => OneThread.Run(async () =>
    {
        await using var t = App();
        const string Script = """
            // Counts.
            // @version 1.0.0
            // @author Ann
            // @license MIT
            // @needs 0.1.0, API 11
            // @uses Tally 1.0.0
            const tally = applecat.use("Tally");
            tally.one();
            """;
        Assert.Null(Load(t, "tally", Library("1.0.0", "one: oops")));
        var problem = Load(t, "ann", Script);
        t.Failures.Clear();
        Assert.Contains("in the library tally,", problem, StringComparison.Ordinal);
        Assert.Null(Load(t, "tally", Library("1.0.0", "one: () => 1")));
        Assert.Null(Load(t, "ann", Script));
        Assert.Empty((await ScriptTrial.RunAsync(t.App, "ann")).Problems);
    });

    [Theory]
    [InlineData("", false)]
    [InlineData("1.0.0", false)]
    [InlineData("2.0", true)]
    [InlineData("2.0.1", true)]
    public void A_needed_version_has_to_be_known_here_and_on_the_site(string version, bool works) => OneThread.Run(async () =>
    {
        await using var t = App();
        var library = Library(version, "one: () => 1");
        var script = User("ann", "1.0.0", "2.0.0");
        Offer(("tally", library), ("ann", script));
        Assert.Equal(works, await Type(t, "/script install ann"));
        if (!works)
        {
            Assert.Contains(version.Length == 0 ? "without a version" : "has only " + version, Said(t), StringComparison.Ordinal);
        }

        Assert.Null(Load(t, "tally", library));
        var problem = Load(t, "ann", script);
        if (works)
        {
            Assert.Null(problem);
        }
        else
        {
            Assert.Contains("/script update tally", problem, StringComparison.Ordinal);
        }
    });

    [Fact]
    public void A_script_brings_its_library_along_and_the_last_one_lets_it_go() => OneThread.Run(async () =>
    {
        await using var t = App();
        Offer(("tally", Library("1.0.0", "one: () => `one ${secret}`")), ("ann", User("ann", "1.0.0", "1.0.0")), ("bob", User("bob", "1.0.0", "1.0")));
        Assert.True(await Type(t, "/script install ann"));
        Assert.True(await Type(t, "/ann"));

        // A name in the library and the same one in the script are two things.
        Assert.Equal("one 1.0.0", Last(t));
        Assert.True(await Type(t, "/script install bob"));
        Assert.False(await Type(t, "/script remove tally"));
        Assert.Contains("ann and bob need it", Said(t), StringComparison.Ordinal);
        Assert.Contains("A library for ann and bob", t.App.Extensions.Describe("tally", false), StringComparison.Ordinal);
        Assert.Contains("Needs the library tally 1.0.0 or later", t.App.Extensions.Describe("ann", false), StringComparison.Ordinal);
        Assert.True(await Type(t, "/script remove ann"));
        Assert.DoesNotContain("tally", Said(t), StringComparison.Ordinal);
        Assert.True(await Type(t, "/script remove bob"));
        Assert.Contains("/script remove tally", Said(t), StringComparison.Ordinal);
        Assert.True(await Type(t, "/script remove tally"));
        Assert.Empty(t.App.Extensions.Available(isPlugin: false));
    });

    [Fact]
    public void When_a_new_script_fails_its_previous_library_comes_back_too() => OneThread.Run(async () =>
    {
        await using var t = App();
        Offer(("tally", Library("1.0.0", "one: () => 1")), ("ann", User("ann", "1.0.0", "1.0.0")));
        Assert.True(await Type(t, "/script install ann"));
        Offer(("tally", Library("1.1.0", "one: () => 2")), ("ann", User("ann", "1.1.0", "1.1.0") + "\nmissing();"));
        Assert.False(await Type(t, "/script update ann"));
        Assert.Single(t.Failures);
        t.Failures.Clear();
        Assert.Equal("1.0.0", t.App.Extensions.InfoOf("tally", false).Version);
        Assert.Equal("1.0.0", t.App.Extensions.InfoOf("ann", false).Version);
        Assert.True(await Type(t, "/ann"));
        Assert.Equal("1", Last(t));
    });

    [Fact]
    public void A_newer_script_gets_the_newer_library_first() => OneThread.Run(async () =>
    {
        await using var t = App();
        Offer(("tally", Library("1.0.0", "one: () => 1")), ("ann", User("ann", "1.0.0", "1.0.0")), ("bob", User("bob", "1.0.0", "1.0.0")));
        Assert.True(await Type(t, "/script install ann"));
        Assert.True(await Type(t, "/script install bob"));
        Offer(("tally", Library("1.1.0", "one: () => 1, two: () => 2")), ("ann", User("ann", "1.1.0", "1.1.0", "tally.two()")), ("bob", User("bob", "1.0.0", "1.0.0")));
        Assert.True(await Type(t, "/script update ann"));
        Assert.True(await Type(t, "/ann"));
        Assert.Equal("2", Last(t));

        // The other one has the new library too, which still has all that it needs.
        Assert.True(await Type(t, "/bob"));
        Assert.Equal("1", Last(t));
        Assert.Equal("1.1.0", t.App.Extensions.InfoOf("tally", false).Version);
        Assert.Empty(t.App.Catalog.Updates);
    });

    [Fact]
    public void Nothing_changes_when_a_part_of_it_cannot_be_had() => OneThread.Run(async () =>
    {
        await using var t = App();
        Offer(("tally", Library("1.0.0", "one: () => 1", "// gone")), ("ann", User("ann", "1.0.0", "1.0.0")));
        Assert.False(await Type(t, "/script install ann"));
        Assert.StartsWith("! ann needs the library tally 1.0.0 or later, which can't be had", Said(t), StringComparison.Ordinal);
        Assert.Empty(t.App.Extensions.Available(isPlugin: false));

        Offer(("tally", Library("1.0.0", "one: () => 1")), ("ann", User("ann", "1.0.0", "1.2.0")), ("bob", User("bob", "1.0.0", "1.0.0", "1") + "// gone"));
        Assert.False(await Type(t, "/script install ann"));
        Assert.Contains("has only 1.0.0", Said(t), StringComparison.Ordinal);
        Assert.False(await Type(t, "/script install bob"));
        Offer(("ann", User("ann", "1.0.0", "1.0.0")));
        Assert.False(await Type(t, "/script install ann"));
        Assert.Contains("isn't on AppleCat's site", Said(t), StringComparison.Ordinal);
        Offer(("tally", Library("1.0.0", "one: () => 1").Replace("API 11", "API 9999", StringComparison.Ordinal)), ("ann", User("ann", "1.0.0", "1.0.0")));
        Assert.False(await Type(t, "/script install ann"));
        Assert.Contains("needs a newer AppleCat", Said(t), StringComparison.Ordinal);
        Assert.Empty(t.App.Extensions.Available(isPlugin: false));
    });

    [Theory]
    [InlineData("two: () => 2")]
    [InlineData("one: oops")]
    public void A_library_that_breaks_a_script_does_not_stay(string functions) => OneThread.Run(async () =>
    {
        await using var t = App();
        Offer(("tally", Library("1.0.0", "one: () => 1")), ("ann", User("ann", "1.0.0", "1.0.0") + "\ntally.one();"));
        Assert.True(await Type(t, "/script install ann"));
        Offer(("tally", Library("1.1.0", functions)), ("ann", User("ann", "1.0.0", "1.0.0") + "\ntally.one();"));
        Assert.False(await Type(t, "/script update"));
        Assert.Contains("So the tally from before is still there", Said(t), StringComparison.Ordinal);
        Assert.Equal("1.0.0", t.App.Extensions.InfoOf("tally", false).Version);
        Assert.True(await Type(t, "/ann"));
        Assert.Equal("1", Last(t));
        t.Failures.Clear();
    });

    [Fact]
    public void A_file_of_the_user_with_the_same_name_is_left_alone() => OneThread.Run(async () =>
    {
        await using var t = App();
        Assert.Null(Load(t, "tally", "// Mine.\napplecat.command('tally', () => {});"));
        Offer(("tally", Library("1.0.0", "one: () => 1")), ("ann", User("ann", "1.0.0", "1.0.0")));
        Assert.False(await Type(t, "/script install ann"));
        Assert.Contains("You have a script that is called tally already", Said(t), StringComparison.Ordinal);
        Assert.False(await Type(t, "/script install tally"));
        Assert.StartsWith("// Mine.", File.ReadAllText(t.App.Extensions.ScriptPath("tally")), StringComparison.Ordinal);
    });

    [Fact]
    public void A_script_says_what_it_lacks_and_libraries_only_provide() => OneThread.Run(async () =>
    {
        await using var t = App();
        Assert.Contains("/script install tally", Load(t, "ann", User("ann", "1.0.0", "1.0.0")), StringComparison.Ordinal);
        Assert.Null(Load(t, "tally", Library("1.0.0", "one: () => 1")));
        Assert.Contains("/script update tally", Load(t, "ann", User("ann", "1.0.0", "2.0.0")), StringComparison.Ordinal);
        Assert.Contains("@uses tally", Load(t, "ann", "applecat.use('tally');"), StringComparison.Ordinal);
        Assert.Null(Load(t, "ann", User("ann", "1.0.0", "1.0.0")));

        // Loading a library loads its users again, and one with a mistake is told by its own line.
        Assert.Contains("ReferenceError: oops is not defined in the library tally, line 9", Load(t, "tally", Library("1.0.0", "one: oops")), StringComparison.Ordinal);
        foreach (var act in new[] { "applecat.command('x', () => {})", "store.set('a', 1)", "applecat.after(1, () => {})", "applecat.on('line', () => {})", "applecat.setting('a', {})" })
        {
            Load(t, "tally", Library("1.0.0", "one: () => 1", act + ";"));
            Assert.Contains("so it does nothing by itself", Load(t, "ann", User("ann", "1.0.0", "1.0.0")), StringComparison.Ordinal);
        }

        Load(t, "tally", Library("1.0.0", "one: () => 1", "applecat.use('other');"));
        Assert.Contains("A library can't use another one", Load(t, "ann", User("ann", "1.0.0", "1.0.0")), StringComparison.Ordinal);
        Load(t, "tally", "// @kind library\n// @version 1.0.0");
        Assert.Contains("provides nothing", Load(t, "ann", User("ann", "1.0.0", "1.0.0")), StringComparison.Ordinal);
        Load(t, "tally", Library("1.0.0", "one: () => 1"));
        Assert.Contains("Only a library provides", Load(t, "bob", "applecat.provide({});"), StringComparison.Ordinal);
        t.Failures.Clear();
    });

    [Fact]
    public void What_a_library_uses_is_told_for_the_script() => OneThread.Run(async () =>
    {
        await using var t = App();
        Offer(("tally", Library("1.0.0", "one: () => fetch('https://example.org')")), ("ann", User("ann", "1.0.0", "1.0.0")));
        Assert.True(await Type(t, "/script install ann"));
        Assert.Contains("It uses the web", Said(t), StringComparison.Ordinal);
        Assert.Contains("the web", t.App.Catalog.Find("ann", false)!.Uses);
    });

    [Fact]
    public void Libraries_are_checked()
    {
        List<string> Found(string name, string source) => ExtensionCheck.Script(Written(name, source));
        Assert.Empty(Found("tally", Library("1.0.0", "one: () => 1")));
        Assert.Empty(Found("ann", User("ann", "1.0.0", "1.0.0")));
        Assert.Contains(Found("tally", Library("1.0.0", "one: () => applecat.use('other')")), f => f.Contains("uses another one", StringComparison.Ordinal));
        Assert.Contains(Found("tally", Library("1.0.0", "one: 1").Replace("applecat.provide", "String", StringComparison.Ordinal)), f => f.Contains("provides nothing", StringComparison.Ordinal));
        Assert.Contains(Found("ann", User("ann", "1.0.0", "")), f => f.Contains("Say from which version", StringComparison.Ordinal));
        Assert.Contains(Found("ann", User("ann", "1.0.0", "1.0.0").Replace("applecat.use(\"tally\")", "{}", StringComparison.Ordinal)), f => f.Contains("but doesn't", StringComparison.Ordinal));
        Assert.Contains(Found("ann", "// A.\napplecat.use('tally');"), f => f.Contains("without saying so", StringComparison.Ordinal));
        Assert.Contains(Found("ann", "// A.\napplecat.limit(1, 2);"), f => f.Contains("API 11", StringComparison.Ordinal));
        Assert.Contains(Found("ann", "// A.\napplecat.leadsTo('/tell ann hi');"), f => f.Contains("API 12", StringComparison.Ordinal));
        Assert.Contains(Found("ann", "// A.\napplecat.run('/roll', { own: true });"), f => f.Contains("API 12", StringComparison.Ordinal));
    }

    // ---- What every script has for its commands and for others in the channel.

    private const string Quiz = """
        const show = what => (given, where) => where.print(`${what} ${JSON.stringify(given)}`);
        applecat.command("quiz", {
          about: "Asks questions",
          forms: {
            "[NUMBER] [time SECONDS] [about SUBJECT]": { about: "starts a quiz", run: show("start") },
            "stop": { about: "ends it", run: show("stop") },
            "add QUESTION = ANSWER": show("add"),
            "level LEVEL [-quiet]": show("level"),
            "in TIME WHAT": show("in"),
          },
          words: {
            NUMBER: { least: 1, most: 50, usual: () => 10 }, SECONDS: { least: 5, most: 60, usual: 20 }, TIME: { time: "m", least: 60 },
            LEVEL: { choices: ["Easy", "Hard"] }, SUBJECT: { usual: "" },
          },
        });
        applecat.command("here", { about: "Is for channels", place: "channel", forms: { "": show("here") } });
        """;

    [Theory]
    [InlineData("", """start {"number":10,"seconds":20,"subject":""}""")]
    [InlineData("5 time 30", """start {"number":5,"seconds":30,"subject":""}""")]
    [InlineData("about big cats  and time time 30 7", """start {"subject":"big cats  and time","seconds":30,"number":7}""")]
    [InlineData("STOP", "stop {}")]
    [InlineData("add 1 + 1 = 2 ?  = 3", """add {"question":"1 + 1","answer":"2 ?  = 3"}""")]
    [InlineData("level hard", """level {"level":"Hard"}""")]
    [InlineData("level easy -quiet", """level {"level":"Easy","quiet":true}""")]
    [InlineData("in 1h30m feed the cat", """in {"time":5400,"what":"feed the cat"}""")]
    public void What_is_typed_is_read_by_the_forms(string typed, string expected) => OneThread.Run(async () =>
    {
        await using var t = App();
        Assert.Null(Load(t, "quiz", Quiz));
        Assert.True(await Type(t, $"/quiz {typed}"), Said(t));
        Assert.Equal(expected, Last(t));
    });

    [Theory]
    [InlineData("/quiz 51", "The number can be from 1 to 50")]
    [InlineData("/quiz 1.5", "The number can only be a whole number")]
    [InlineData("/quiz in 5s eat", "The time can be 1 minute or more")]
    [InlineData("/quiz add what", "Usage: /quiz add QUESTION = ANSWER. /help quiz tells more")]
    [InlineData("/quiz level odd", "Usage: /quiz level LEVEL [-quiet]. /help quiz tells more")]
    [InlineData("/quiz what", "Usage: /quiz [NUMBER] [time SECONDS] [about SUBJECT], stop, add QUESTION = ANSWER, level LEVEL [-quiet] or in TIME WHAT. /help quiz tells more")]
    [InlineData("/here", "/here is for channels")]
    [InlineData("/here now", "Usage: /here. /help here tells more")]
    public void What_does_not_fit_is_answered(string typed, string expected) => OneThread.Run(async () =>
    {
        await using var t = App();
        Assert.Null(Load(t, "quiz", Quiz));
        Assert.False(await Type(t, typed));
        Assert.Equal("! " + expected, Said(t));
    });

    [Fact]
    public void Tab_and_help_know_the_forms() => OneThread.Run(async () =>
    {
        await using var t = App();
        Assert.Null(Load(t, "quiz", Quiz));
        string[] Offered(string text) => [.. Completion.Start(t.Network.Server, text, text.Length)?.Choices ?? []];
        Assert.Equal(["time", "about", "stop", "add", "level", "in"], Offered("/quiz "));
        Assert.Equal(["Easy", "Hard"], Offered("/quiz level "));
        Assert.Equal(["-quiet"], Offered("/quiz level easy "));
        Assert.Equal(["about"], Offered("/quiz 5 time 20 "));
        string[] Suggested(string text) => [.. Completion.Suggest(t.Network.Server, text, text.Length)?.Choices ?? []];
        Assert.Equal(["level"], Suggested("/quiz le"));
        Assert.Equal(["Hard"], Suggested("/quiz level h"));
        Assert.Equal(["-quiet"], Suggested("/quiz level hard -q"));
        Assert.True(await Type(t, "/help quiz"));
        Assert.Contains(t.Network.Server.Lines, l => l.Text.Contains("/quiz stop: ends it", StringComparison.Ordinal));
        Assert.Contains("Two of the capitals", Load(t, "bad", "applecat.command('a', { forms: { 'A [A]': () => {} } });"), StringComparison.Ordinal);
        Assert.Contains("has no ]", Load(t, "bad", "applecat.command('a', { forms: { 'A [B': () => {} } });"), StringComparison.Ordinal);
        t.Failures.Clear();
    });

    [Theory]
    [InlineData("10", 600)]
    [InlineData("90s", 90)]
    [InlineData("1h30", 5400)]
    [InlineData("1h 30m", 5400)]
    [InlineData("2 days and 3 hours", 183600)]
    [InlineData("1.5 hours, 2 min", 5520)]
    [InlineData("1 week", 604800)]
    [InlineData("", null)]
    [InlineData("soon", null)]
    [InlineData("5 mice", null)]
    [InlineData("10 20", null)]
    [InlineData("99999999 weeks", null)]
    public void Times_are_read(string text, int? seconds) => Assert.Equal(seconds, Phrases.ReadDuration(text)?.TotalSeconds);

    [Theory]
    [InlineData("3")]
    [InlineData("15")]
    [InlineData("NaN")]
    [InlineData("16.5")]
    public void A_message_needs_room_for_a_whole_letter(string room) => OneThread.Run(async () =>
    {
        await using var t = App();
        Assert.Contains("at least 16 bytes", Load(t, "pack", $"applecat.messages('🐈', {room});"), StringComparison.Ordinal);
        t.Failures.Clear();
    });

    [Fact]
    public void A_letter_too_long_for_one_message_is_reported_whole() => OneThread.Run(async () =>
    {
        await using var t = App();
        Assert.Contains("one letter", Load(t, "pack", "applecat.messages('👩‍👩‍👧‍👦', 16);"), StringComparison.Ordinal);
        t.Failures.Clear();
    });

    [Fact]
    public void Sentences_go_into_messages_that_fit() => OneThread.Run(async () =>
    {
        await using var t = App();
        Assert.Null(Load(t, "says", """
            applecat.command("pack", (text, where) => where.print(JSON.stringify(applecat.messages(text.split("|"), 16))));
            """));
        async Task<string> Packed(string text) => await Type(t, "/pack " + text) ? Last(t) : "";
        Assert.Equal("""["one. two.","three four."]""", await Packed("one.|two.||three four."));
        Assert.Equal("""["one two three","four five"]""", await Packed("one two three four five"));
        Assert.Equal("""["abcdefghijklmnop","q p"]""", await Packed("abcdefghijklmnopq p"));

        // Servers count bytes, and letters with more of them are never cut in two.
        Assert.Equal("""["äöüäöüäö","äö"]""", await Packed("äöüäöüäöäö"));
        Assert.Equal("""["🐈🐈🐈🐈","🐈"]""", await Packed("🐈🐈🐈🐈🐈"));
    });

    private static MessageEvent In(string channel, string nick, string text) => new()
    {
        Conversation = channel,
        Time = DateTimeOffset.UtcNow,
        Sender = new IrcSource(nick, "u", "example.org"),
        Text = text,
        Kind = MessageKind.Message,
    };

    [Fact]
    public void A_script_waiting_for_an_answer_ignores_old_nick_changes() => OneThread.Run(async () =>
    {
        await using var t = App();
        t.Network.Handle(new JoinedEvent("#cats", new UserInfo("me"), IsSelf: true));
        Assert.Null(Load(t, "asks", """
            applecat.command("ask", async (nick, where) => {
              const answer = await applecat.waitFor(applecat.networks[0].find("#cats"), { from: nick });
              where.print(answer.text);
            });
            """));
        var asked = Type(t, "/ask ann");
        t.Network.Handle(new NickChangedEvent("ann", "anna", ["#cats"], false) { IsHistory = true });
        t.Network.Handle(In("#cats", "anna", "from another person"));
        t.Network.Handle(In("#cats", "ann", "from ann"));
        Assert.True(await asked.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        Assert.Equal("from ann", Last(t));
    });

    [Fact]
    public void Scripts_limit_themselves_and_wait_for_answers() => OneThread.Run(async () =>
    {
        await using var t = App();
        t.Network.Handle(new JoinedEvent("#cats", new UserInfo("me"), IsSelf: true));
        Assert.Null(Load(t, "asks", """
            const twice = applecat.limit(2, 60);
            applecat.command("ask", async (nick, where) => {
              const cats = applecat.networks[0].find("#cats");
              const answer = await applecat.waitFor(cats, { from: nick || null, seconds: 0.05, test: m => m.isTalk });
              where.print(answer ? `got ${answer.sender.name} ${answer.text}` : "nobody");
            });
            applecat.command("often", (key, where) => where.print(`${twice.allows(key)} ${twice.left(key) > 0}`));
            """));
        var asked = Type(t, "/ask ann");
        t.Network.Handle(In("#cats", "bob", "me"));
        t.Network.Handle(In("#cats", "ann", "old") with { IsHistory = true });
        t.Network.Handle(In("#cats", "ann", "waves") with { Kind = MessageKind.Action });
        t.Network.Handle(new NickChangedEvent("ann", "anna", ["#cats"], false));
        t.Network.Handle(In("#cats", "Anna", "yes"));
        t.Network.Handle(In("#cats", "Anna", "again"));
        Assert.True(await asked);
        Assert.Equal("got Anna yes", Last(t));
        asked = Type(t, "/ask");
        for (var i = 0; i < 100 && !asked.IsCompleted; i++)
        {
            await Task.Delay(20);
            t.App.Tick();
        }

        Assert.True(await asked);
        Assert.Equal("nobody", Last(t));
        foreach (var expected in new[] { "true false", "true true", "false true" })
        {
            Assert.True(await Type(t, "/often a"));
            Assert.Equal(expected, Last(t));
        }

        Assert.True(await Type(t, "/often b"));
        Assert.Equal("true false", Last(t));
    });

    [Fact]
    public void Scripts_are_found_by_category_and_libraries_only_when_asked_for() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: Path.Combine(_folder, "data"), web: _site);
        string Of(string group, string more = "") => $"// Does something\n// @version 1.0.0\n// @group {group}\n{more}";
        Offer(("quiz", Of("Channel games")), ("dice", Of("Games for yourself")), ("hug", Of("Fun")), ("old", Of("Useful")), ("game_tools", Of("For script writers", "// @kind library\napplecat.provide({});")));
        async Task<string[]> Find(string typed, bool works = true)
        {
            t.Network.Server.Clear();
            Assert.Equal(works, await Type(t, "/script find " + typed));
            return [.. t.Network.Server.Lines.Select(l => l.Text.Split([' ', ':'])[0]).Where(w => w.Length > 0 && char.IsLower(w[0]))];
        }

        Assert.Equal(["dice", "hug", "old", "quiz"], (await Find("")).Order());
        Assert.Equal(["quiz", "dice"], await Find("-category games"));
        Assert.Equal(["quiz"], await Find("-category channel_games"));
        Assert.Equal(["dice"], await Find("-category Games for yourself"));
        Assert.Equal(["game_tools"], await Find("-category for_script_writers"));
        Assert.Equal(["game_tools"], await Find("game_tools"));
        await Find("-category");
        Assert.Contains(t.Network.Server.Lines, l => l.Text == "Channel games: 1 script, /script find -category channel_games");
        Assert.DoesNotContain(t.Network.Server.Lines, l => l.Text.StartsWith("People", StringComparison.Ordinal));
        await Find("-category cooking", works: false);
        Assert.Equal("There is no category cooking with scripts. /script find -category lists them", Last(t));
    });

    [Fact]
    public void Addresses_come_apart_as_in_a_browser_and_can_be_opened() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: Path.Combine(_folder, "data"));
        var opened = new List<string>();
        t.App.WindowAsked += (what, _, address) => opened.Add($"{what} {address}");
        Assert.Null(Load(t, "links", """
            applecat.command("parts", (text, where) => {
              const u = new URL(text);
              where.print([u.href, u.protocol, u.hostname, u.port, u.host, u.pathname, u.search, u.hash, u.username, u.searchParams.get("q"), u.origin, `${u}`].join(" "));
            });
            applecat.command("can", (text, where) => where.print([URL.canParse(text), new URL("../b?c", "https://x.org/a/d/e").href, URL.canParse("b", "nothing")].join(" ")));
            applecat.command("go", text => { applecat.openLink(text); });
            """));
        Assert.True(await Type(t, "/parts https://ann@Example.org:8080/a%20b?q=two+words%21&x=1#end"));
        Assert.Equal("https://ann@example.org:8080/a%20b?q=two+words%21&x=1#end https: example.org 8080 example.org:8080 /a%20b ?q=two+words%21&x=1 #end ann two words! https://example.org:8080 https://ann@example.org:8080/a%20b?q=two+words%21&x=1#end", Last(t));
        Assert.True(await Type(t, "/can hello"));
        Assert.Equal("false https://x.org/a/b?c false", Last(t));
        Assert.True(await Type(t, "/can javascript:alert(1)"));
        Assert.StartsWith("true", Last(t), StringComparison.Ordinal);
        Assert.True(await Type(t, "/go https://example.org/x"));
        Assert.Equal(["Browse https://example.org/x"], opened);
        Assert.Empty(t.Failures);

        // Nothing but a page: no file, and no program.
        foreach (var other in new[] { "file:///C:/Windows/notepad.exe", @"\\server\share", "calculator:", "hello" })
        {
            await Type(t, "/go " + other);
        }

        Assert.Single(opened);
        t.Failures.Clear();
    });

    /// <summary>The cards of a player are for them alone, so the user doesn't see them, also where the server sends them back.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("echo-message")]
    public void Whispers_are_sent_and_not_shown(string capabilities) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config("#cats"), folder: Path.Combine(_folder, "data")) { Server = server };
        _ = t.Network.ConnectAsync();
        await server.Accept(capabilities);
        await t.Until(() => t.Network.IsConnected, "connected");
        Assert.Null(Load(t, "cards", "applecat.command('deal', (text, where) => where.network.whisper('ann', text));"));
        var typed = Commands.TypedAsync(t.App, t.Network.Server, "/deal king of hearts");
        Assert.Contains("NOTICE ann :king of hearts", await server.Expect("NOTICE"), StringComparison.Ordinal);
        if (capabilities.Length > 0)
        {
            await server.Send(":me!u@h NOTICE ann :king of hearts");
        }

        await server.Send(":ann!u@h PRIVMSG me :thanks");
        await t.Until(() => t.Network.Find("ann")?.Lines.Any(l => l.Text == "thanks") == true, "the answer");
        Assert.True(await typed);
        Assert.DoesNotContain(t.Network.Conversations.Append(t.Network.Server).SelectMany(c => c.Lines), l => l.Text.Contains("king", StringComparison.Ordinal));
    });
}
