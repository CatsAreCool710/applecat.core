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

/// <summary>What commands and scripts get to outside AppleCat, and that a trial gets to none of it.</summary>
public sealed class CommandReachTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("applecat-reach-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Somebody_has_decided_about_every_command() =>
        Assert.Equal("", string.Join(" ", Commands.All.Select(c => c.Name).Where(n => Commands.ReachOf(n) is null)));

    [Theory]
    [InlineData("applecat.openLink('https://example.org')", ScriptFacts.Web)]
    [InlineData("applecat.run('/dcc send ann cat.txt')", ScriptFacts.Files)]
    [InlineData("applecat.run('/XDCC ann send 1')", ScriptFacts.Files)]
    [InlineData("applecat.run('/^url')", ScriptFacts.Web)]
    [InlineData("applecat.run('/import all.zip')", ScriptFacts.Files)]
    [InlineData("applecat.run('/dns example.org')", ScriptFacts.Web)]
    [InlineData("applecat.run('/timer a 1 1 rawlog open x')", ScriptFacts.Files)]
    [InlineData("applecat.run('/alias a /echo x;/dns example.org')", ScriptFacts.Web)]
    [InlineData("applecat.run('/connect irc.example.org')", ScriptFacts.Servers)]
    [InlineData("applecat.run('/script install x')", ScriptFacts.Hidden)]
    [InlineData("applecat.run('/plugin install ' + x)", ScriptFacts.Hidden)]
    [InlineData("const { run } = applecat.current; run('/exec x')", ScriptFacts.Hidden)]
    [InlineData("const { 'run': go } = applecat.current; go('/exec x')", ScriptFacts.Hidden)]
    [InlineData("const go = 'run'; applecat.current[go]('/exec x')", ScriptFacts.Hidden)]
    [InlineData("applecat.current.print('a cat', { picture: 'https://example.org/cat.png' })", ScriptFacts.Web)]
    [InlineData("applecat.current.print('a cat', { picture: where })", ScriptFacts.Web)]
    [InlineData("applecat.current.print('a cat', { picture: 'cat.png' })", ScriptFacts.Files)]
    [InlineData("applecat.play('meow.wav')", ScriptFacts.Files)]
    [InlineData("applecat.play('Mention'); applecat.current.print('hi'); applecat.run('/echo /dns'); [1, 2][0](3); applecat.current.print('', { picture: 'data:image/png;base64,AA' })", "")]
    public void It_is_said_what_a_script_uses(string script, string uses) => Assert.Equal(uses, string.Join(' ', ScriptFacts.Of(script).Uses));

    [Fact]
    public void Both_are_said_of_a_command_that_sends_files_to_a_site() =>
        Assert.Equal([ScriptFacts.Files, ScriptFacts.Web], ScriptFacts.Of("applecat.run('/upload cat.txt')").Uses);

    [Fact]
    public void A_trial_gets_to_nothing_real() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: _folder);
        var outside = Directory.CreateDirectory(Path.Combine(_folder, "outside")).FullName;
        string[] lines =
        [
            $"/rawlog open {Path.Combine(outside, "raw.txt")}", $"/soundtheme new {Path.Combine(outside, "theme")}", $"/soundtheme save mine {Path.Combine(outside, "theme.zip")}",
            $"/colortheme save mine", $"/colortheme export mine {Path.Combine(outside, "colors.json")}", $"/export -all {Path.Combine(outside, "all.txt")}", "/dns localhost", "/cat x",
        ];
        Directory.CreateDirectory(t.App.Extensions.ScriptFolder);
        File.WriteAllText(t.App.Extensions.ScriptPath("own"), $$"""
            // Tries much
            // @version 1.0.0
            // @author Ann
            // @license MIT
            applecat.set("log_folder", {{System.Text.Json.JsonSerializer.Serialize(outside)}});
            applecat.set("log", true);
            for (const line of {{System.Text.Json.JsonSerializer.Serialize(lines)}}) applecat.current.run(line);
            applecat.command("own", { about: "Says hi", run: (text, where) => where.say("hi") });
            """);
        await ScriptTrial.RunAsync(t.App, "own").WaitAsync(TimeSpan.FromSeconds(120));
        Assert.Empty(Directory.EnumerateFileSystemEntries(outside));
        Assert.All(lines, l => Assert.False(Commands.IsForTrial(CommandCall.Split(l[1..]).First)));
        Assert.True(Commands.IsForTrial("echo"));
        Assert.False(Commands.IsForTrial("quit"));
    });

    [Theory]
    [InlineData("../x.txt")]
    [InlineData("a/../../x.txt")]
    [InlineData("..\\x.txt")]
    [InlineData("/etc/x.txt")]
    [InlineData("\\\\pc\\x.txt")]
    [InlineData("C:/x.txt")]
    [InlineData("C:x.txt")]
    [InlineData("a/.. /x.txt")]
    public void A_file_that_comes_with_a_script_is_below_its_folder(string name)
    {
        Assert.Equal(["words/a.txt"], ExtensionInfo.OfScript("own", $"// Does it\n// @file {name} Words\n// @file words/a.txt Words\n").Files.Select(f => f.Name));
        var file = Path.Combine(_folder, "own.js");
        File.WriteAllText(file, $"// Does it\n// @file {name} Words\n");
        var said = ExtensionCheck.Script(file);
        Assert.Contains(said, s => s.StartsWith(CommandCall.Split(name).First + " isn't below", StringComparison.Ordinal));
    }
}
