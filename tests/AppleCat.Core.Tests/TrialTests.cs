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

using AppleCat.Core.Extensions;

namespace AppleCat.Core.Tests;

/// <summary>/script test, which finds what goes wrong in most scripts before others have it.</summary>
public sealed class TrialTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "applecat-" + Guid.NewGuid().ToString("N"));

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private async Task<TrialResult> Try(string source, bool isCommand = false)
    {
        await using var t = new TestApp(folder: _folder);
        Directory.CreateDirectory(t.App.Extensions.ScriptFolder);
        await File.WriteAllTextAsync(t.App.Extensions.ScriptPath("guess"), "// Guess a number\n// @version 1.0.0\n// @author A\n// @license MIT\n// @needs 0.1.0, API 11\n" + source);
        var before = t.App.Conversations.Count();
        var result = isCommand && await Commands.TypedAsync(t.App, t.Network.Server, "/script test guess")
            ? new TrialResult(0, [], [.. t.Network.Server.Lines.Select(l => l.Text)], []) : await ScriptTrial.RunAsync(t.App, "guess");

        // The user's own AppleCat has nothing of it.
        Assert.Equal(before, t.App.Conversations.Count());
        Assert.Null(t.App.Extensions.Find("guess"));
        Assert.Empty(t.Failures);
        return result;
    }

    private const string Good = """
        applecat.help(`
        ## /guess
        - \`/guess\`: starts a game
        - \`/guess stop\`: ends it
        `);
        const games = new Map();
        const end = key => { applecat.stop(games.get(key)?.timer ?? 0); games.delete(key); };
        applecat.on("message", ({ where, isTalk, text }) => {
          const game = isTalk && games.get(where.key);
          if (game && text === "7") { end(where.key); where.say("Yes!"); }
        });
        applecat.on("parted", ({ network, channel, isSelf }) => { if (isSelf) for (const key of games.keys()) if (games.get(key).channel === channel) end(key); });
        applecat.command("guess", { about: "Starts a game here", async run(text, where) {
          if (where.kind !== "channel") return "This is for channels";
          if (text === "stop") { if (!games.has(where.key)) return "There is no game here"; end(where.key); return where.say("Stopped"); }
          if (games.has(where.key)) return "There is a game already";
          games.set(where.key, { channel: where.name, timer: applecat.after(60, () => { end(where.key); if (where.network.isConnected) where.say("Nobody found it"); }) });
          return where.say("Which number is it?");
        } });
        """;

    [Fact]
    public void Three_timers_are_not_answers_to_a_bot() => OneThread.Run(async () =>
    {
        var result = await Try("""
            applecat.command("guess", (_, where) => {
              for (const seconds of [3, 6, 9]) applecat.after(seconds, () => where.say("Time " + seconds));
              where.print("Started");
            });
            """);
        Assert.Contains(result.Said, l => l.Contains("a bot talks", StringComparison.Ordinal) && l.EndsWith("Time 9", StringComparison.Ordinal));
        Assert.DoesNotContain(result.Problems, p => p.Contains("answers a bot", StringComparison.Ordinal));
    });

    [Theory]
    [InlineData("if (;", false)]
    [InlineData("applecat.command('guess', (_, where) => where.print('Hello'));", true)]
    public void The_trial_names_only_what_it_tried(string source, bool loaded) => OneThread.Run(async () =>
    {
        var result = await Try(source, isCommand: true);
        var lines = string.Join('\n', result.Problems);
        Assert.DoesNotContain("a bot", lines, StringComparison.Ordinal);
        Assert.DoesNotContain("a new nick", lines, StringComparison.Ordinal);
        Assert.DoesNotContain("leaving", lines, StringComparison.Ordinal);
        Assert.Equal(loaded, lines.Contains("people who talk", StringComparison.Ordinal));
        Assert.Equal(loaded, lines.Contains("a lost connection", StringComparison.Ordinal));
        Assert.Equal(loaded, lines.Contains("unloading", StringComparison.Ordinal));
        Assert.Contains(loaded ? "1 example" : "couldn't be loaded", lines, StringComparison.Ordinal);
    });

    [Fact]
    public void A_repeating_timer_does_not_hide_a_game() => OneThread.Run(async () =>
    {
        var result = await Try("""
            applecat.every(600, () => {});
            applecat.command("guess", (text, where) => {
              if (!text) applecat.after(10, () => where.say("Time to play"));
              where.print("OK");
            });
            """);
        Assert.Contains(result.Said, l => l.Contains("a bot talks after /guess", StringComparison.Ordinal));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_trial_stops_when_a_script_takes_too_long(bool afterCommand) => OneThread.Run(async () =>
    {
        var source = afterCommand
            ? Good.Replace("const game = isTalk", "if (games.size) { while (true) {} } const game = isTalk", StringComparison.Ordinal)
            : "applecat.on('message', () => { while (true) {} });";
        var result = await Try(source).WaitAsync(TimeSpan.FromSeconds(45), TestContext.Current.CancellationToken);
        var problem = Assert.Single(result.Problems, p => p.Contains("too long", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(afterCommand ? "/guess" : "others talk", problem, StringComparison.Ordinal);
        Assert.Equal(afterCommand ? 1 : 0, result.Examples);
        Assert.DoesNotContain(result.Problems, p => p.Contains("/guess stop", StringComparison.Ordinal));
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_word_list_is_copied_once_or_named_as_missing(bool present) => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: _folder);
        var folder = Directory.CreateDirectory(Path.Combine(t.App.Extensions.ScriptFolder, "guess"));
        if (present)
        {
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "words.txt"), "cat", TestContext.Current.CancellationToken);
        }

        const string Source = """
            // Guess a number
            // @version 1.0.0
            // @author A
            // @license MIT
            // @needs 0.1.0, API 11
            // @file words.txt Words
            // @file words.txt Words again
            applecat.command("guess", async (_, where) => where.print(await files.read("words.txt")));
            """;
        await File.WriteAllTextAsync(t.App.Extensions.ScriptPath("guess"), Source, TestContext.Current.CancellationToken);
        Assert.Equal("Words", Assert.Single(ExtensionInfo.OfScript("guess", Source).Files).About);
        var result = await ScriptTrial.RunAsync(t.App, "guess").WaitAsync(TimeSpan.FromSeconds(45), TestContext.Current.CancellationToken);
        Assert.Equal(!present, result.Problems.Any(p => p.Contains("words.txt", StringComparison.Ordinal)));
        if (present)
        {
            Assert.Empty(result.Problems);
            Assert.Equal(1, result.Examples);
        }
    });

    [Fact]
    public async Task The_trial_server_remembers_who_is_still_in_the_channel()
    {
        Directory.CreateDirectory(_folder);
        using var server = new TrialServer();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        using var client = new System.Net.Sockets.TcpClient();
        await client.ConnectAsync(System.Net.IPAddress.Loopback, server.Port, limit.Token);
        var stream = client.GetStream();
        using var reader = new StreamReader(stream);
        await using var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(false)) { AutoFlush = true, NewLine = "\r\n" };
        async Task<string?> Next() => await reader.ReadLineAsync(limit.Token);
        async Task Check(string here, string gone)
        {
            await writer.WriteLineAsync("WHOIS " + here);
            Assert.Contains($"311 me {here} ", await Next(), StringComparison.Ordinal);
            Assert.Contains("318 me ", await Next(), StringComparison.Ordinal);
            await writer.WriteLineAsync("WHOIS " + gone);
            Assert.Contains($"401 me {gone} ", await Next(), StringComparison.Ordinal);
            Assert.Contains("318 me ", await Next(), StringComparison.Ordinal);
            await writer.WriteLineAsync("NAMES #test");
            var names = (await Next())!.Split(' ');
            Assert.Contains(here, names);
            Assert.DoesNotContain(gone, names);
            Assert.Contains("366 me #test", await Next(), StringComparison.Ordinal);
        }

        await writer.WriteLineAsync("PING :ready");
        Assert.Contains("PONG", await Next(), StringComparison.Ordinal);
        await server.RenameAsync("ann", "anna");
        Assert.Contains("NICK :anna", await Next(), StringComparison.Ordinal);
        await Check("anna", "ann");
        await server.QuitAsync("carol");
        Assert.Contains("QUIT", await Next(), StringComparison.Ordinal);
        await Check("anna", "carol");
        await server.JoinAsync("carol");
        Assert.Contains("JOIN", await Next(), StringComparison.Ordinal);
        await Check("carol", "ann");
        await server.RenameAsync("anna", "ann");
        Assert.Contains("NICK :ann", await Next(), StringComparison.Ordinal);
        await Check("ann", "anna");
    }

    [Fact]
    public void An_unload_on_a_join_ends_the_trial_before_the_disconnect() => OneThread.Run(async () =>
    {
        var result = await Try(Good + """

            applecat.on("joined", ({ user }) => { if (user.nick === "carol") { while (true) {} } });
            """).WaitAsync(TimeSpan.FromSeconds(45), TestContext.Current.CancellationToken);
        Assert.Contains(result.Problems, p => p.Contains("too long", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("a new nick", result.Tried);
        Assert.DoesNotContain("a lost connection", result.Tried);
    });

    [Fact]
    public void A_good_one_has_nothing_to_mend() => OneThread.Run(async () =>
    {
        var result = await Try(Good);
        Assert.Empty(result.Problems);
        Assert.Empty(result.Notes);
        Assert.Equal(2, result.Examples);
        Assert.True(result.Said.Count > 3);
    });

    [Fact]
    public void The_command_tells_what_was_found() => OneThread.Run(async () =>
    {
        var result = await Try(Good.Replace("return \"This is for channels\"", "return false", StringComparison.Ordinal), isCommand: true);
        Assert.Contains("guess: 2 things to mend", result.Problems);
        Assert.Contains(result.Problems, l => l.StartsWith("/guess does nothing in ann, and doesn't say why", StringComparison.Ordinal) || l.StartsWith("/guess stop does nothing in ann", StringComparison.Ordinal));
        Assert.Contains(result.Problems, l => l.StartsWith("It was tried with 2 examples", StringComparison.Ordinal)
            && l.Contains("a bot", StringComparison.Ordinal) && l.Contains("a new nick", StringComparison.Ordinal) && l.Contains("leaving", StringComparison.Ordinal));
    });

    [Theory]
    [InlineData("isTalk && games", "games", "It answers a bot after /guess")]
    [InlineData("if (isSelf) for", "if (false) for", "It goes on in a channel that you left after /guess")]
    [InlineData("text === \"7\"", "text.split(\" \")[1].length > 40", "While others answer /guess")]
    [InlineData("if (game && text === \"7\") { end(where.key); where.say(\"Yes!\"); }", "where.say(text)", "It sends ")]
    [InlineData("applecat.help(", "applecat.on(\"joined\", () => { nothing.at.all(); });\napplecat.help(", "nothing is not defined")]
    [InlineData("applecat.help(", "fetch(\"https://example.org\");\napplecat.help(", "There are no websites in a trial")]
    [InlineData("applecat.help(", "programs.run(\"calc\");\napplecat.help(", "There are no programs in a trial")]
    [InlineData("applecat.help(", "files.write(\"../../../outside.txt\", \"x\");\napplecat.help(", "A trial has only the script's own files")]
    [InlineData("applecat.help(", "if (;\napplecat.help(", "Unexpected token")]
    public void What_goes_wrong_is_found(string good, string bad, string expected) => OneThread.Run(async () =>
    {
        // A bot that gets an answer to each thing it says.
        var source = Good.Replace(good, bad, StringComparison.Ordinal);
        source = bad == "games" ? source.Replace("text === \"7\") { end(where.key); where.say(\"Yes!\"); }", "text) { where.say(`Not ${text}`); }", StringComparison.Ordinal) : source;
        Assert.NotEqual(Good, source);
        var result = await Try(source);
        Assert.True(result.Problems.Any(p => p.Contains(expected, StringComparison.Ordinal)), string.Join('\n', result.Problems.Concat(result.Notes)));
    });

    [Fact]
    public void What_it_says_by_itself_is_a_note() => OneThread.Run(async () =>
    {
        var result = await Try(Good + "\napplecat.after(5, () => applecat.conversation(\"#test\")?.say(\"I am here\"));");
        Assert.Contains(result.Notes, n => n.Contains("such as \"I am here\"", StringComparison.Ordinal));
    });

    [Fact]
    public void Only_the_pretend_network_can_be_reached() => OneThread.Run(async () =>
    {
        var result = await Try("""
            applecat.help(`
            ## /guess
            - \`/guess\`: tries to get out
            `);
            applecat.command("guess", { about: "Tries", async run(_, where) {
              for (const command of ["/exec echo hi", "/connect irc.example.org", "/server irc.example.org"]) where.run(command);
              return where.say("still here");
            } });
            """);
        Assert.Empty(result.Problems);
        Assert.True(result.Said.Count > 0);
    });
}
