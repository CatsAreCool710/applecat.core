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
using AppleCat.Core;

namespace AppleCat.Core.Tests;

/// <summary>Where programs are found, with made-up ones that are never started.</summary>
public sealed class ProgramTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("applecat-programs-").FullName;
    private readonly List<string> _made = [];

    public void Dispose()
    {
        _made.ForEach(File.Delete);
        Directory.Delete(_folder, recursive: true);
    }

    /// <summary>A name that no computer has.</summary>
    private readonly string _name = "applecat-" + Guid.NewGuid().ToString("N");

    private string Make(string folder, string? name = null, bool canRun = true)
    {
        var path = Path.Combine(Directory.CreateDirectory(folder).FullName, name ?? (OperatingSystem.IsWindows() ? _name + ".exe" : _name));
        File.WriteAllText(path, "");
        _made.Add(path);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, canRun ? UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute : UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        return path;
    }

    private string In(string name) => Path.Combine(_folder, name);

    private static string Joined(params string[] folders) => string.Join(Path.PathSeparator, folders);

    [Fact]
    public void Only_whole_folders_of_the_path_count()
    {
        // One lies in the folder that this program was started from, and one beside it.
        Make(Environment.CurrentDirectory);
        Make(AppContext.BaseDirectory);
        foreach (var path in new[] { null, "", ".", Joined("", "."), Joined(".", ""), "..", "bin", Joined(In("empty"), "") })
        {
            Assert.Null(Programs.Find(_name, null, path));
            Assert.Null(Programs.Find(_name, Environment.CurrentDirectory, path));
        }

        Assert.Null(Programs.Find(_name));

        var first = Make(In("first"));
        var second = Make(In("second"));
        Assert.Equal(first, Programs.Find(_name, null, Joined("", ".", In("gone"), In("first"), In("second"))));
        Assert.Equal(second, Programs.Find(_name, null, Joined(In("second"), In("first"))));
    }

    [Fact]
    public void A_folder_in_the_name_is_counted_from_the_one_that_was_given()
    {
        var own = Make(In("own"));
        var name = Path.GetFileName(own);
        Assert.Equal(own, Programs.Find(own));
        Assert.Equal(own, Programs.Find("./" + name, In("own")));
        Assert.Equal(own, Programs.Find("own/" + name, _folder));
        Assert.Equal(own, Programs.Find("../own/" + name, In("own")));
        Assert.Null(Programs.Find("./" + name));
        Assert.Null(Programs.Find("./" + name, "own"));
        Assert.Null(Programs.Find(name, In("own")));

        // Not even one that lies in the current folder.
        var here = Path.GetFileName(Make(Environment.CurrentDirectory));
        Assert.Null(Programs.Find("./" + here));
        Assert.Null(Programs.Find("./" + here, "."));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("/")]
    [InlineData("./")]
    [InlineData("a\0b")]
    public void What_is_no_name_finds_nothing(string name)
    {
        Assert.Null(Programs.Find(name, _folder, _folder));
        Assert.Null(Programs.Find(name));
    }

    [Fact]
    public void The_programs_of_the_system_are_found()
    {
        if (OperatingSystem.IsWindows())
        {
            // The system's own folder goes first, whatever the path says.
            Make(In("other"), "cmd.exe");
            foreach (var path in new[] { null, "", In("other") })
            {
                Assert.Equal(Path.Combine(Environment.SystemDirectory, "cmd.exe"), Programs.Find("cmd", null, path), ignoreCase: true);
                Assert.Equal(Path.Combine(Environment.SystemDirectory, "chcp.com"), Programs.Find("chcp", null, path), ignoreCase: true);
                Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), Programs.Find("explorer.exe", null, path), ignoreCase: true);
            }

            return;
        }

        Assert.StartsWith("/", Programs.Find("ls"), StringComparison.Ordinal);
        Assert.EndsWith("/ls", Programs.Find("ls", null, null), StringComparison.Ordinal);
        Assert.EndsWith("/ls", Programs.Find("ls", null, ":.:"), StringComparison.Ordinal);
    }

    [Fact]
    public void Endings_are_as_Windows_has_them()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows has endings");
        var folder = In("tools");
        Make(folder, "one.cmd");
        Make(folder, "two");
        Make(folder, "two.txt");
        Make(folder, "three.1.exe");
        Assert.Null(Programs.Find("one", null, folder));
        Assert.Equal(Path.Combine(folder, "one.cmd"), Programs.Find("one.cmd", null, folder));
        Assert.Equal(Path.Combine(folder, "one.CMD"), Programs.Find("one.CMD", null, $"\"{folder}\""));
        Assert.Null(Programs.Find("two", null, folder));
        Assert.Null(Programs.Find("two.txt", null, folder));
        Assert.Equal(Path.Combine(folder, "three.1.exe"), Programs.Find("three.1", null, folder));
        Assert.True(Programs.IsBatch(@"C:\tools\one.CMD") && Programs.IsBatch("one.bat. ") && !Programs.IsBatch("one.exe"));

        // The folder that is open on that drive.
        Assert.Null(Programs.Find(folder[..2] + "one.cmd"));
        Assert.Null(Programs.Find(folder[..2] + "one.cmd", null, folder));
    }

    [Fact]
    public void Files_that_cannot_be_run_are_passed_over()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows goes by the ending");
        Make(In("first"), canRun: false);
        Directory.CreateDirectory(Path.Combine(In("folder"), _name));
        var second = Make(In("second"));
        Assert.Equal(second, Programs.Find(_name, null, Joined(In("first"), In("folder"), In("second"))));
        Assert.Null(Programs.Find(_name, null, In("first")));

        // A link is as good as what it leads to.
        var links = Directory.CreateDirectory(In("links")).FullName;
        File.CreateSymbolicLink(Path.Combine(links, "good"), second);
        File.CreateSymbolicLink(Path.Combine(links, "bad"), Path.Combine(In("first"), _name));
        File.CreateSymbolicLink(Path.Combine(links, "gone"), In("nothing"));
        Assert.Equal(Path.Combine(links, "good"), Programs.Find("good", null, links));
        Assert.Null(Programs.Find("bad", null, links));
        Assert.Null(Programs.Find("gone", null, links));
    }

    [Fact]
    public void A_command_says_what_it_did_not_find() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        async Task<string> Typed(string text)
        {
            Assert.False(await Commands.TypedAsync(t.App, t.Network.Server, text));
            return t.Network.Server.Lines[^1].PlainText;
        }

        Make(Environment.CurrentDirectory);
        Assert.Equal($"It couldn't be started. {_name} isn't installed", await Typed("/exec -nosh " + _name));
        t.App.Preferences.ExecFolder = In("own");
        Make(In("own"));
        Assert.Equal($"It couldn't be started. {_name} isn't installed. To start the one in {In("own")}, type ./{_name}", await Typed("/exec -nosh " + _name));
        Assert.Equal($"It couldn't be started. There is no program ./other in {In("own")}", await Typed("/exec -nosh ./other"));
        Assert.Equal(Path.Combine(In("own"), Path.GetFileName(_made[^1])), t.App.Programs.Described(new ExecRequest { IsDirect = true, Command = "./" + _name }).How.FileName);

        // Whatever a shell runs, it is the system's own shell.
        var how = t.App.Programs.Described(new ExecRequest { Command = "echo hi" }).How;
        Assert.True(Path.IsPathFullyQualified(how.FileName));
        Assert.Equal(OperatingSystem.IsWindows(), how.Arguments.Contains($"\"{Path.Combine(Environment.SystemDirectory, "chcp.com")}\"", StringComparison.Ordinal));
        t.App.Preferences.ExecFolder = ".";
        Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), t.App.Programs.Described(new ExecRequest { Command = "echo hi" }).How.WorkingDirectory);
    });

    [Fact]
    public void A_script_runs_what_is_installed_and_what_is_its_own() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: In("app"));
        Make(Environment.CurrentDirectory);
        Directory.CreateDirectory(t.App.Extensions.ScriptFolder);
        await File.WriteAllTextAsync(Path.Combine(t.App.Extensions.ScriptFolder, "own.js"), $$"""
            applecat.command("go", async text => {
              try { applecat.print("it says " + (await programs.run(...text.split(" "))).output.trim()); }
              catch (e) { applecat.print("no: " + e.message); }
            });
            """, TestContext.Current.CancellationToken);
        Assert.Null(t.App.Extensions.Load("own", isPlugin: false));
        async Task Goes(string text, string said)
        {
            Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/go " + text));
            await t.Until(() => t.Network.Server.Lines.Any(l => l.PlainText.EndsWith(said, StringComparison.Ordinal)), said);
        }

        await Goes(OperatingSystem.IsWindows() ? "cmd /c echo hi" : "echo hi", "it says hi");
        await Goes(_name, $"no: {_name} isn't installed");
        await Goes("./" + _name, $"no: ./{_name} isn't installed");
    });

    [Fact]
    public void A_signal_reaches_a_program() => OneThread.Run(async () =>
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() || Programs.Find("kill") is null, "There are no signals here");
        await using var t = new TestApp();
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/exec read x"));
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/exec -term %0"));
        await t.Until(() => t.Network.Server.Lines.Any(l => l.PlainText.EndsWith("ended with code 143", StringComparison.Ordinal)), "the end");
    });
}
