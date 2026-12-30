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

namespace AppleCat.Core.Tests;

/// <summary>A script that can't be read doesn't stand in the way of the others.</summary>
public sealed class DeepScriptTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("applecat-deep-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static string Repeat(string text, int count) => string.Concat(Enumerable.Repeat(text, count));

    public static TheoryData<string> Deep => new(
        "const a = 1" + Repeat(" + 1", 20_000) + ";",
        "applecat.run('/exec '" + Repeat(" + 'a'", 20_000) + ");",
        "const a = " + Repeat("(", 20_000) + "1" + Repeat(")", 20_000) + ";",
        "const a = " + Repeat("[", 20_000) + Repeat("]", 20_000) + ";",
        Repeat("{", 20_000) + Repeat("}", 20_000),
        "a" + Repeat(".b", 20_000) + ";",
        "a" + Repeat("()", 20_000) + ";");

    [Theory]
    [MemberData(nameof(Deep), DisableDiscoveryEnumeration = true)]
    public void It_is_told_in_words_and_the_others_are_there(string source) => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: _folder);
        var all = t.App.Extensions;
        Directory.CreateDirectory(all.ScriptFolder);
        File.WriteAllText(all.ScriptPath("deep"), source);
        File.WriteAllText(all.ScriptPath("good"), "// Is good.");
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/script list"));
        Assert.Contains(t.Network.Server.Lines, l => l.Text.StartsWith("good: Is good. Not loaded.", StringComparison.Ordinal));
        Assert.Contains(t.Network.Server.Lines, l => l.Text.StartsWith("deep: ", StringComparison.Ordinal));

        // Whether there is room depends on the system, but what is wrong is always told in words.
        var path = Path.Combine(_folder, "deep.applecat");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            using (var about = new StreamWriter(zip.CreateEntry("package.json").Open()))
            {
                about.Write("""{ "kind": "script", "name": "deep" }""");
            }

            using var script = new StreamWriter(zip.CreateEntry("deep.js").Open());
            script.Write(source);
        }

        var isRead = ScriptFacts.Of(source).Problem is null;
        if (!isRead)
        {
            Assert.Equal("deep is nested too deeply to be read", Assert.Throws<InvalidDataException>(() => ExtensionPackage.Open(path)).Message);
            Assert.False(await Commands.TypedAsync(t.App, t.Network.Server, "/script install " + path));
            Assert.Equal("deep is nested too deeply to be read", t.Network.Server.Lines[^1].Text);
        }

        _ = ExtensionList.FindMistake(source);
        Assert.True(all.Load("deep", isPlugin: false) is null or { Length: > 0 });
        await Commands.TypedAsync(t.App, t.Network.Server, "/script check deep");
        Assert.Equal(["deep", "good"], all.Available(isPlugin: false));
        t.Failures.Clear();
    });

    [Fact]
    public void Loading_it_says_what_is_wrong() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: _folder);
        Directory.CreateDirectory(t.App.Extensions.ScriptFolder);
        File.WriteAllText(t.App.Extensions.ScriptPath("deep"), "const a = " + Repeat("(", 20_000) + "1" + Repeat(")", 20_000) + ";");
        Assert.Contains("nested too deeply", t.App.Extensions.Load("deep", isPlugin: false), StringComparison.Ordinal);
        t.Failures.Clear();
    });

    [Fact]
    public void One_that_names_itself_as_its_library_is_in_the_list() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: _folder);
        Directory.CreateDirectory(t.App.Extensions.ScriptFolder);
        File.WriteAllText(t.App.Extensions.ScriptPath("round"), "// Goes round.\n// @uses round\n// @uses other");
        File.WriteAllText(t.App.Extensions.ScriptPath("other"), "// Goes round too.\n// @uses round");
        Assert.StartsWith("Goes round.", t.App.Extensions.Describe("round", isPlugin: false), StringComparison.Ordinal);
    });
}
