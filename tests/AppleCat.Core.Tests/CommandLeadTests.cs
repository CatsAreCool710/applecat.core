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


namespace AppleCat.Core.Tests;

/// <summary>Which of AppleCat's commands a line comes to in the end.</summary>
public sealed class CommandLeadTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("applecat-lead-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [InlineData("/msg ann hi", "msg")]
    [InlineData("/MSG ann hi", "msg")]
    [InlineData("/^msg ann hi", "msg")]
    [InlineData("/tell ann hi", "msg")]
    [InlineData("hello", "say")]
    [InlineData("//exec hello", "say")]
    [InlineData("/heard $text", "exec")]
    [InlineData("/HEARD $text", "exec")]
    [InlineData("/^heard $text", "exec")]
    [InlineData("/twice $text", "exec msg")]
    [InlineData("/hidden $text", "exec")]
    [InlineData("/semi $text", "echo")]
    [InlineData("/msg2 ann", "msg")]
    [InlineData("/kick ann", "echo kick")]
    [InlineData("/foreach server /exec x", "foreach")]
    [InlineData("/timer a 1 1 exec x", "timer")]
    [InlineData("/any exec x", null)]
    [InlineData("/$nick x", null)]
    [InlineData("/round x", null)]
    [InlineData("/wide x", null)]
    [InlineData("/nothing x", null)]
    [InlineData("/own x", null)]
    [InlineData("/part x", null)]
    [InlineData("/toown x", null)]
    [InlineData("/there_is_none x", null)]
    [InlineData("/^^exec x", null)]
    [InlineData("/ exec x", null)]
    [InlineData("/", null)]
    [InlineData("", null)]
    public void A_line_is_followed_through_aliases(string line, string? names) => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: _folder);
        foreach (var (name, body) in new[]
        {
            ("heard", "/exec echo $*"), ("twice", "/msg ann $*;/heard $*"), ("hidden", "^exec echo $*"), ("semi", "/echo a;;/exec b"), ("msg2", "msg $1 hi"),
            ("kick", "/kick $*;/echo done"), ("any", "/$1 $2-"), ("round", "/round2 $*"), ("round2", "/round $*"), ("nothing", ""), ("toown", "/own $*"),
            ("wide", string.Join(';', Enumerable.Repeat("/wide2", 50))), ("wide2", string.Join(';', Enumerable.Repeat("/wide3", 50))), ("wide3", string.Join(';', Enumerable.Repeat("/echo", 50))),
        })
        {
            t.App.Settings.Aliases[name] = body;
        }

        Directory.CreateDirectory(t.App.Extensions.ScriptFolder);
        await File.WriteAllTextAsync(Path.Combine(t.App.Extensions.ScriptFolder, "own.js"), """
            applecat.command("own", () => {});
            applecat.command("part", () => {});
            applecat.command("asked", (text, where) => where.print("leads to " + (applecat.leadsTo(text)?.join(" ") ?? "nobody knows")));
            """, TestContext.Current.CancellationToken);
        Assert.Null(t.App.Extensions.Load("own", isPlugin: false));

        Assert.Equal(names, t.App.Extensions.Find("own")!.LeadsTo(line) is { } found ? string.Join(' ', found) : null);
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/asked " + line));
        Assert.Equal("leads to " + (names ?? "nobody knows"), t.Network.Server.Lines[^1].Text);
    });

    [Fact]
    public void A_changed_alias_is_followed_anew() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: _folder);
        t.App.Settings.Aliases["heard"] = "/echo $*";
        Assert.Equal(["echo"], Commands.LeadsTo(t.App, "/heard x")!);
        t.App.Settings.Aliases["heard"] = "/exec $*";
        Assert.Equal(["exec"], Commands.LeadsTo(t.App, "/heard x")!);
    });
}
