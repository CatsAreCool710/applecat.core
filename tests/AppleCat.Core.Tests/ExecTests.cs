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

using System.Text;
using AppleCat.Core;

namespace AppleCat.Core.Tests;

/// <summary>/exec, with commands that every system has and that change nothing.</summary>
public sealed class ExecTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "applecat-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private static List<string> Lines(TestApp t) => [.. t.Network.Server.Lines.Where(l => l.Kind != LineKind.Day).Select(l => l.PlainText)];

    private static Task<bool> Type(TestApp t, string text) => Commands.TypedAsync(t.App, t.Network.Server, text);

    /// <summary>A command that goes on until it is ended or gets a line.</summary>
    private static string Waiting => OperatingSystem.IsWindows() ? "set /p x=& call echo got %x%" : "read x; echo got $x";

    [Fact]
    public void What_a_program_writes_is_shown_and_read() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: _folder);
        Assert.True(await Type(t, "/exec echo one&& echo two"));
        await t.Until(() => Lines(t).Any(l => l.Contains("ended with code", StringComparison.Ordinal)), "the end");
        Assert.Equal(["one", "two", "Process %0 (echo one&& echo two) ended with code 0"], Lines(t).TakeLast(3));
        Assert.Contains(t.Listener.Said, s => s.Contains("one", StringComparison.Ordinal) && s.Contains("two", StringComparison.Ordinal));
        Assert.True(await Type(t, "/exec"));
        Assert.Equal("No program is running", Lines(t)[^1]);

        // Not told about the end, and what isn't English stays whole.
        Assert.True(await Type(t, "/exec - echo žluťoučký"));
        await t.Until(() => Lines(t)[^1] == "žluťoučký", "the word");
        await Task.Delay(500, TestContext.Current.CancellationToken);
        Assert.Equal("žluťoučký", Lines(t)[^1]);

        // Quotes and signs are for the shell.
        Assert.True(await Type(t, OperatingSystem.IsWindows() ? "/exec - echo \"a & b\" ^& %OS% !x!" : "/exec - echo '\"a & b\" & Windows_NT !x!'"));
        await t.Until(() => Lines(t)[^1] == "\"a & b\" & Windows_NT !x!", "the signs");

        Assert.True(await Type(t, "/exec exit 3"));
        await t.Until(() => Lines(t)[^1] == "Process %0 (exit 3) ended with code 3", "the code");
    });

    [Fact]
    public void Much_is_only_counted_aloud() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: _folder);
        Assert.True(await Type(t, "/set exec_shown 30"));
        Assert.True(await Type(t, OperatingSystem.IsWindows() ? "/exec - for /l %i in (1,1,45) do @echo row%i" : "/exec - for i in $(seq 45); do echo row$i; done"));
        await t.Until(() => Lines(t)[^1].StartsWith("45 lines", StringComparison.Ordinal), "the count");
        Assert.Equal("45 lines, the last 15 not shown", Lines(t)[^1]);
        Assert.Equal(30, Lines(t).Count(l => l.StartsWith("row", StringComparison.Ordinal)));
        Assert.Contains(t.Listener.Said, s => s.Contains("45 lines", StringComparison.Ordinal));
        Assert.DoesNotContain(t.Listener.Said, s => s.Contains("row25", StringComparison.Ordinal));
    });

    [Fact]
    public void One_that_waits_can_be_written_to_and_closed() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: _folder);
        Assert.True(await Type(t, "/exec -name asks " + Waiting));
        Assert.False(await Type(t, "/exec -name asks " + Waiting));
        Assert.True(await Type(t, "/exec"));
        Assert.StartsWith("%0 asks: ", Lines(t)[^1], StringComparison.Ordinal);
        Assert.Equal(["%0", "asks"], Commands.AfterExec(t.App, ["exec", "-close"]));
        Assert.True(await Type(t, "/exec -in asks hello"));
        await t.Until(() => Lines(t).Contains("got hello"), "the answer");
        await t.Until(() => Lines(t)[^1].EndsWith("ended with code 0", StringComparison.Ordinal), "the end");

        Assert.True(await Type(t, "/exec " + Waiting));
        Assert.True(await Type(t, "/exec -close %0"));
        await t.Until(() => Lines(t)[^1].EndsWith("was closed", StringComparison.Ordinal), "closed");
        Assert.False(await Type(t, "/exec -close 0"));

        // Nothing goes on without AppleCat.
        Assert.True(await Type(t, "/exec " + Waiting));
        t.App.Programs.CloseAll();
        await t.Until(() => Lines(t).Count(l => l.EndsWith("was closed", StringComparison.Ordinal)) == 2, "closed too");
    });

    [Fact]
    public void Only_a_conversation_with_others_takes_it() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: _folder);
        Assert.False(await Type(t, "/exec -o echo hi"));
        Assert.StartsWith("There is nobody to send it to here", Lines(t)[^1], StringComparison.Ordinal);
        Assert.False(await Type(t, "/exec -nosh no-such-program-here"));
        Assert.StartsWith("It couldn't be started", Lines(t)[^1], StringComparison.Ordinal);
        Assert.False(await Type(t, "/exec -name"));
    });

    [Fact]
    public void It_is_sent_line_by_line_and_mistakes_stay_here() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config(), folder: _folder) { Server = server };
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");
        Assert.True(await Type(t, "/set exec_sent 2"));
        Assert.True(await Type(t, "/exec -m ann echo oops 1>&2&& echo one&& echo two&& echo three"));
        await t.Until(() => Lines(t).Any(l => l.Contains("ended with code", StringComparison.Ordinal)), "the end");
        Assert.Contains("oops", Lines(t).Select(l => l.Trim()));
        Assert.Contains("1 more line wasn't sent", Lines(t));
        Assert.EndsWith("one", await server.Expect("PRIVMSG ann"), StringComparison.Ordinal);
        Assert.EndsWith("two", await server.Expect("PRIVMSG ann"), StringComparison.Ordinal);
        Assert.DoesNotContain(await server.Rest(t), l => l.Contains("three", StringComparison.Ordinal) || l.Contains("oops", StringComparison.Ordinal));
    });

    [Fact]
    public void Much_of_it_can_be_stopped_on_its_way_to_others() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config(), folder: _folder, pace: Irc.Net.SendPace.Usual) { Server = server };
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");
        var rows = OperatingSystem.IsWindows() ? "for /l %i in (1,1,45) do @echo row%i" : "for i in $(seq 45); do echo row$i; done";

        Assert.True(await Type(t, "/exec -msg ann " + rows));
        await t.Until(() => Lines(t).Any(l => l.Contains(" lines still to send", StringComparison.Ordinal)), "all of them");
        Assert.Single(t.App.Programs.Running);
        Assert.True(await Type(t, "/exec -close"));
        await t.Until(() => t.App.Programs.Running.IsEmpty, "stopped");
        Assert.False(await Type(t, "/exec -close"));

        // A program that takes its time for each line doesn't get past the waiting.
        var slowly = OperatingSystem.IsWindows() ? "for /l %i in (1,1,30) do @(echo slow%i & cmd /c exit)" : "for i in $(seq 30); do echo slow$i; sleep 0.02; done";
        Assert.True(await Type(t, "/exec -msg ann " + slowly));
        await t.Until(() => Lines(t).Count(l => l.Contains(" lines still to send", StringComparison.Ordinal)) == 2, "all of the slow ones");
        var left = Lines(t).Last(l => l.Contains(" lines still to send", StringComparison.Ordinal));
        Assert.InRange(int.Parse(left.Split(' ')[0], System.Globalization.CultureInfo.InvariantCulture), 15, 26);
        Assert.True(await Type(t, "/exec -close"));
        await t.Until(() => t.App.Programs.Running.IsEmpty, "the slow one stopped");

        // Once with a limit, and what goes with it.
        Assert.False(await Type(t, "/exec -limit many -msg ann " + rows));
        Assert.True(await Type(t, "/exec -limit 2 -msg bob " + rows));
        await t.Until(() => Lines(t).Contains("43 more lines weren't sent"), "the limit");
        Assert.Equal(0, t.App.Preferences.ExecSent);
        await t.Network.SayAsync("ann", "enough");
        await server.Expect("PRIVMSG ann enough");

        // How many went out before depends on how busy this computer is, but it stopped on the way.
        Assert.InRange(server.Received.Count(l => l.StartsWith("PRIVMSG ann row", StringComparison.Ordinal)), 1, 40);
        Assert.Equal(2, server.Received.Count(l => l.StartsWith("PRIVMSG bob row", StringComparison.Ordinal)));
    });

    [Theory]
    [InlineData("-o dir", "Here", "", "dir")]
    [InlineData("-msg #a dir -o", "Message", "#a", "dir -o")]
    [InlineData("- -noti ann dir", "Notice", "ann", "dir")]
    [InlineData("-- -x", "User", "", "-x")]
    public void Options_go_first(string text, string to, string target, string command)
    {
        var (request, wrong) = ExecRequest.Read(text);
        Assert.Null(wrong);
        Assert.Equal((to, target, command), (request.To.ToString(), request.Target, request.Command));
    }

    [Theory]
    [InlineData("-n dir", "-n can be -nosh or -notice or -name")]
    [InlineData("-bad dir", "/exec has no option -bad")]
    [InlineData("-msg", "To whom? Give a nick or a channel after it")]
    [InlineData("-in", "Which program? /exec lists them")]
    [InlineData("-kill", "Which program? /exec lists them")]
    public void A_wrong_option_is_told(string text, string wrong) => Assert.Equal(wrong, ExecRequest.Read(text).Wrong);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_early_line_ending_is_read_in_the_programs_encoding(bool wide)
    {
        var reader = new ProgramLines();
        byte[] bytes = wide ? Encoding.Unicode.GetBytes("\nUbuntu\n上へ\n") : [65, 0, 10, 66, 10];
        string[] expected = wide ? ["", "Ubuntu", "上へ"] : ["A", "B"];
        Assert.Equal(expected, reader.Add(bytes));
        Assert.Null(reader.End());
    }

    [Theory]
    [InlineData(1200, false)]
    [InlineData(1200, true)]
    [InlineData(1201, false)]
    [InlineData(1201, true)]
    [InlineData(65001, false)]
    [InlineData(65001, true)]
    public void A_program_can_write_wide_letters_one_byte_at_a_time(int code, bool mark)
    {
        var encoding = Encoding.GetEncoding(code);
        var reader = new ProgramLines();
        List<string> lines = [];
        // One of the bytes of 上 is also the end of a line.
        foreach (var one in (mark ? encoding.GetPreamble() : []).Concat(encoding.GetBytes("Ubuntu\r\nDebian\r\n上へ\nlast")))
        {
            lines.AddRange(reader.Add(new byte[] { one }));
        }

        Assert.Equal(["Ubuntu", "Debian", "上へ"], lines);
        Assert.Equal("last", reader.End());
        Assert.Null(reader.End());
    }

    [Theory]
    [InlineData(65001, "я")]
    [InlineData(65001, "月")]
    [InlineData(65001, "🐈")]
    [InlineData(1200, "🐈")]
    [InlineData(1201, "🐈")]
    public void A_programs_long_lines_break_between_letters(int code, string letter)
    {
        var encoding = Encoding.GetEncoding(code);
        var text = (letter == "月" ? "XX" : "X") + string.Concat(Enumerable.Repeat(letter, 5000));
        var reader = new ProgramLines();
        var lines = reader.Add((code == 65001 ? Array.Empty<byte>() : encoding.GetPreamble()).Concat(encoding.GetBytes(text + "\r\n")).ToArray()).ToList();
        Assert.True(lines.Count > 1);
        Assert.Equal(text, string.Concat(lines));
        Assert.All(lines, line => Assert.InRange(encoding.GetByteCount(line), 1, 4000));
        Assert.Null(reader.End());
    }

    [Fact]
    public void A_return_at_the_end_of_program_output_is_not_an_overwrite() =>
        Assert.Equal("done", ProgramLines.Clean("start\rdone\r\0"));

    [Fact]
    public void Lines_come_out_as_a_terminal_would_show_them()
    {
        var reader = new ProgramLines();
        List<string> lines = [.. reader.Add(Encoding.UTF8.GetBytes("\u001b[31mred\u001b[0m\r\n10%\r50%\r100%\nhal")), .. reader.Add(Encoding.UTF8.GetBytes("f\n\u001b]0;title\u0007a\tb"))];
        Assert.Equal(["red", "100%", "half"], lines);
        Assert.Equal("a  b", reader.End());
        Assert.Null(reader.End());
        Assert.Equal(["a b", "c", ""], ExecRequest.Words("\"a b\" c ''"));
    }
}
