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

/// <summary>Variables in commands of /exec. Everything here only looks at what would be started, and starts nothing.</summary>
public sealed class ExecValueTests
{
    private const string Signs = "cats & calc | x; $(calc) `calc` > f \" ' %OS% ^ \\";

    private static string Mark(string value, string name = "$topic") => ExecValues.Put(name, value);

    /// <summary>With T for the value. The answer has what the program gets beside the command.</summary>
    private static (string Command, string? Wrong, Dictionary<string, string> Given) Made(string reader, string command, string value)
    {
        Dictionary<string, string> given = [];
        var (made, wrong) = ExecValues.For(Enum.Parse<ExecReader>(reader), command.Replace("T", Mark(value), StringComparison.Ordinal), (n, v) => given[n] = v);
        return (made, wrong, given);
    }

    [Theory]
    [InlineData("echo T", "echo \"${APPLECAT_TOPIC}\"")]
    [InlineData("echo \"now: T!\"", "echo \"now: ${APPLECAT_TOPIC}!\"")]
    [InlineData("echo 'now: T!'", "echo 'now: '\"${APPLECAT_TOPIC}\"'!'")]
    [InlineData("echo \\T", "echo \"${APPLECAT_TOPIC}\"")]
    [InlineData("echo \"\\T\"", "echo \"${APPLECAT_TOPIC}\"")]
    [InlineData("echo \"$(echo T)\"", "echo \"$(echo \"${APPLECAT_TOPIC}\")\"")]
    [InlineData("echo `echo T`", "echo `echo \"${APPLECAT_TOPIC}\"`")]
    [InlineData("mytool --title=T -- T 2>&1 | grep T", "mytool --title=\"${APPLECAT_TOPIC}\" -- \"${APPLECAT_TOPIC}\" 2>&1 | grep \"${APPLECAT_TOPIC}\"")]
    [InlineData("X=T mytool", "X=\"${APPLECAT_TOPIC}\" mytool")]
    [InlineData("python3 say.py T", "python3 say.py \"${APPLECAT_TOPIC}\"")]
    [InlineData("python3 say.py -e T", "python3 say.py -e \"${APPLECAT_TOPIC}\"")]
    [InlineData("cat ${HOME}/x; echo T", "cat ${HOME}/x; echo \"${APPLECAT_TOPIC}\"")]
    [InlineData("sudo -u me mytool T", "sudo -u me mytool \"${APPLECAT_TOPIC}\"")]
    [InlineData("sudo -n mytool T", "sudo -n mytool \"${APPLECAT_TOPIC}\"")]
    public void In_sh_a_value_is_a_word_beside_the_command(string command, string expected)
    {
        var (made, wrong, given) = Made("Sh", command, Signs);
        Assert.Null(wrong);
        Assert.Equal(expected, made);
        Assert.Equal(Signs, Assert.Single(given).Value);
    }

    [Theory]
    [InlineData("echo T", "echo ${env:APPLECAT_TOPIC}")]
    [InlineData("echo \"now: T!\"", "echo \"now: ${env:APPLECAT_TOPIC}!\"")]
    [InlineData("Write-Output `T", "Write-Output ${env:APPLECAT_TOPIC}")]
    [InlineData("T | Set-Clipboard", "${env:APPLECAT_TOPIC} | Set-Clipboard")]
    [InlineData("$x = T; echo $x", "$x = ${env:APPLECAT_TOPIC}; echo $x")]
    [InlineData("if (T -like '*cat*') { echo T }", "if (${env:APPLECAT_TOPIC} -like '*cat*') { echo ${env:APPLECAT_TOPIC} }")]
    public void In_PowerShell_too(string command, string expected)
    {
        var (made, wrong, given) = Made("PowerShell", command, Signs);
        Assert.Null(wrong);
        Assert.Equal(expected, made);
        Assert.Equal(Signs, Assert.Single(given).Value);
    }

    [Theory]
    [InlineData("echo T", "cats, or: dogs!", "echo cats, or: dogs!")]
    [InlineData("mytool T x", "a b", "mytool \"a b\" x")]
    [InlineData("mytool T x", "a /s b\\", "mytool \"a /s b\\\\\" x")]
    [InlineData("mytool \"T\" x", "a b\\", "mytool \"a b\\\\\" x")]
    [InlineData("mytool ^T", "a b", "mytool \"a b\"")]
    [InlineData("mytool T", "#cats", "mytool \"#cats\"")]
    [InlineData("echo hi>> T.txt", "#cats", "echo hi>> \"#cats\".txt")]
    [InlineData("start \"\" T", "https://example.org/a?b=c", "start \"\" \"https://example.org/a?b=c\"")]
    public void In_the_Command_Prompt_it_is_one_word(string command, string value, string expected) => Assert.Equal((expected, null), (Made("Cmd", command, value).Command, Made("Cmd", command, value).Wrong));

    [Fact]
    public void The_Command_Prompt_gets_no_sign_of_its_own()
    {
        foreach (var sign in "&|<>^%\"\uFF02\uFF06")
        {
            foreach (var command in new[] { "echo T", "echo \"T\"", "mytool T", "call echo T", "echo x > T", "(echo T)" })
            {
                var (made, wrong, given) = Made("Cmd", command, $"cats {sign} calc");
                Assert.Equal(("", 0), (made, given.Count));
                Assert.NotNull(wrong);
            }
        }

        Assert.Contains("bracket", Made("Cmd", "(echo T)", "a) x").Wrong, StringComparison.Ordinal);
        Assert.Null(Made("Cmd", "echo T", "a (b) c").Wrong);
    }

    [Theory]
    [InlineData("Sh", "T")]
    [InlineData("Sh", "echo hi; T x")]
    [InlineData("Sh", "echo hi && T")]
    [InlineData("Sh", "echo hi | ./T")]
    [InlineData("Sh", "echo $(T)")]
    [InlineData("Sh", "echo \"`T`\"")]
    [InlineData("Sh", "sudo -u me -- T")]
    [InlineData("Sh", "sudo -u me T")]
    [InlineData("Sh", "sudo --user me T")]
    [InlineData("Sh", "timeout -s KILL 5 T")]
    [InlineData("Sh", "nice -n 5 env -u X Y=1 T")]
    [InlineData("Sh", "cat list | xargs -I x T x")]
    [InlineData("Sh", "perl -ne \"T\"")]
    [InlineData("Sh", "a[T]=1")]
    [InlineData("Sh", "((T))")]
    [InlineData("Sh", "timeout 5 T")]
    [InlineData("Sh", "X=1 T")]
    [InlineData("Sh", "sh T")]
    [InlineData("Sh", "bash -c T")]
    [InlineData("Sh", "/usr/bin/env T")]
    [InlineData("Sh", "if true; then T; fi")]
    [InlineData("Sh", "{ T; }")]
    [InlineData("Sh", "xdg-open T")]
    [InlineData("Cmd", "T")]
    [InlineData("Cmd", "echo hi & T")]
    [InlineData("Cmd", "@T")]
    [InlineData("Cmd", "\"T\"")]
    [InlineData("Cmd", "call T")]
    [InlineData("Cmd", "start T")]
    [InlineData("Cmd", "start \"\" T")]
    [InlineData("Cmd", "start notepad T")]
    [InlineData("Cmd", "C:\\Windows\\explorer.exe T")]
    [InlineData("Cmd", "cmd /c T")]
    [InlineData("PowerShell", "& T")]
    [InlineData("PowerShell", ". T")]
    [InlineData("PowerShell", "& { & T }")]
    [InlineData("PowerShell", "Start-Process T")]
    [InlineData("PowerShell", "myT x")]
    public void Not_even_a_harmless_word_says_which_program_starts(string reader, string command)
    {
        if (command == "cmd /c T")
        {
            // Letters alone would be its text, so this one is about the rest.
            Assert.NotNull(Made(reader, command, "calc & x").Wrong);
            return;
        }

        Assert.NotNull(Made(reader, command, "calc").Wrong);
        Assert.NotNull(Made(reader, command, "calc.exe").Wrong);
    }

    [Theory]
    [InlineData("Sh", "eval echo T")]
    [InlineData("Sh", "sh -c \"echo T\"")]
    [InlineData("Sh", "bash -lc 'echo T'")]
    [InlineData("Sh", "python3 -c 'print(\"T\")'")]
    [InlineData("Sh", "ssh host echo T")]
    [InlineData("Sh", "echo \"${x:T}\"")]
    [InlineData("Sh", "[[ T -eq 1 ]]")]
    [InlineData("Sh", "awk 'T'")]
    [InlineData("Sh", "echo hi | sed \"s/hi/T/\"")]
    [InlineData("Cmd", "powershell -Command echo 'T'")]
    [InlineData("PowerShell", "iex \"echo T\"")]
    [InlineData("PowerShell", "cmd /c echo T")]
    [InlineData("PowerShell", "powershell echo T")]
    [InlineData("PowerShell", "python -c \"print('T')\"")]
    public void What_would_be_run_again_takes_only_plain_words(string reader, string command)
    {
        Assert.NotNull(Made(reader, command, "a[$(calc)]").Wrong);
        Assert.NotNull(Made(reader, command, "x; calc").Wrong);
        Assert.Null(Made(reader, command, "cats").Wrong);
    }

    [Theory]
    [InlineData("echo $((T))")]
    [InlineData("echo \"$((T + 1))\"")]
    [InlineData("echo $(( (1) + (T) ))")]
    [InlineData("echo $[T]")]
    public void A_sum_takes_only_numbers(string command)
    {
        Assert.NotNull(Made("Sh", command, "a[$(calc)]").Wrong);
        Assert.Equal((command.Replace("T", "5", StringComparison.Ordinal), null), (Made("Sh", command, "5").Command, Made("Sh", command, "5").Wrong));
    }

    [Theory]
    [InlineData("Sh")]
    [InlineData("Cmd")]
    [InlineData("PowerShell")]
    public void A_value_is_no_option_and_no_other_file(string reader)
    {
        Assert.Contains("option", Made(reader, "mytool T", "-rf").Wrong, StringComparison.Ordinal);
        Assert.Contains("option", Made(reader, "mytool \"T\"", "-rf").Wrong, StringComparison.Ordinal);
        Assert.Null(Made(reader, "mytool \"now: T\"", "-rf").Wrong);
        Assert.Null(Made(reader, "mytool -- T", "-rf").Wrong);
        Assert.Null(Made(reader, "echo T", "-=[ hello ]=-").Wrong);
        foreach (var file in new[] { "../../.bashrc", ".profile", "~", "C:x", "a\\b" })
        {
            Assert.NotNull(Made(reader, "echo hi > T", file).Wrong);
        }

        Assert.Null(Made(reader, "echo hi > T.txt", "#cats").Wrong);
        Assert.Contains("option", Made("Cmd", "del T", "/s").Wrong, StringComparison.Ordinal);
    }

    [Fact]
    public void Values_have_no_line_ends_and_several_get_names_of_their_own()
    {
        Dictionary<string, string> given = [];
        var (made, wrong) = ExecValues.For(ExecReader.Sh, $"echo {Mark("a\nb\0c")} {Mark("a b")} {Mark("a b")} {Mark("x y", "$np.track")} {Mark("p q", "${exec}")} {Mark("n|n", "$0")} {Mark("5", "$np.track")}", (n, v) => given[n] = v);
        Assert.Null(wrong);
        Assert.Equal("echo \"${APPLECAT_TOPIC}\" \"${APPLECAT_TOPIC_2}\" \"${APPLECAT_TOPIC_2}\" \"${APPLECAT_NP_TRACK}\" \"${APPLECAT_EXEC_VALUE}\" \"${APPLECAT_NICK}\" 5", made);
        Assert.Equal(("a b c", "a b", "x y", "p q", "n|n"), (given["APPLECAT_TOPIC"], given["APPLECAT_TOPIC_2"], given["APPLECAT_NP_TRACK"], given["APPLECAT_EXEC_VALUE"], given["APPLECAT_NICK"]));
    }

    [Fact]
    public void Without_a_shell_each_value_stays_in_its_word()
    {
        var (words, wrong) = ExecValues.ForWords($"mytool {Mark(Signs)} \"now: {Mark("a b")}\" --x={Mark("c d")}", _ => false);
        Assert.Null(wrong);
        Assert.Equal(["mytool", Signs, "now: a b", "--x=c d"], words);
        Assert.NotNull(ExecValues.ForWords($"{Mark("calc")} x", _ => false).Wrong);
        Assert.NotNull(ExecValues.ForWords($"mytool {Mark("-x")}", _ => false).Wrong);
        Assert.NotNull(ExecValues.ForWords($"sh -c \"echo {Mark("$(calc)")}\"", _ => false).Wrong);
        Assert.NotNull(ExecValues.ForWords($"tool.cmd {Mark("a & calc")}", _ => true).Wrong);
        Assert.Null(ExecValues.ForWords($"tool.cmd {Mark("a b")}", _ => true).Wrong);
    }

    [Fact]
    public void Nobody_else_can_write_a_mark()
    {
        var made = Mark("x; calc");
        Assert.Equal("x; calc", ExecValues.Settle(made));
        Assert.Equal("$topic", ExecValues.Unfill(made));
        var other = made[..5] + (made[5] == '0' ? '1' : '0') + made[6..];
        Assert.False(ExecValues.HasAny(other));
        Assert.Equal(other, ExecValues.Settle(other));

        // One in a value is only text there.
        Assert.Equal(made, ExecValues.Settle(Mark(made)));
        Assert.Equal("lone \uD800 one", ExecValues.Settle(Mark("lone \uD800 one")));
    }

    [Fact]
    public void Input_for_a_shell_takes_only_plain_words()
    {
        Assert.NotNull(ExecValues.ForInput(Mark("x; calc"), "bash -i").Wrong);
        Assert.NotNull(ExecValues.ForInput(Mark("x; calc"), "cat | sh").Wrong);
        Assert.Null(ExecValues.ForInput(Mark("cats"), "bash -i").Wrong);
        Assert.Equal(("say a b", null), ExecValues.ForInput("say " + Mark("a\nb"), "mytool"));
    }

    private const string Bad = "x & y ; $(z)";

    private static async Task<TestApp> InChannel(ScriptedServer server, string topic = Bad)
    {
        var t = new TestApp(server.Config()) { Server = server };
        _ = t.Network.ConnectAsync();
        await server.Accept();
        await server.Send(":me!u@h JOIN #a", $":s 332 me #a :{topic}");
        await t.Until(() => t.Network.Find("#a")?.Topic == topic, "the topic");
        return t;
    }

    /// <summary>What /exec would get, with each value of another between brackets.</summary>
    private static string Shown(string filled) => ExecValues.HasAny(filled) ? ExecValues.Unfill(filled).Replace("$topic", "[topic]", StringComparison.Ordinal) : filled;

    [Fact]
    public void Only_commands_that_come_to_exec_keep_values_apart() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await InChannel(server);
        var where = t.Conversation("#a");
        t.App.Settings.Aliases["run"] = "/exec echo $*";
        t.App.Settings.Aliases["deep"] = "/say hi; /run $*";
        t.App.Settings.Aliases["loop"] = "/loop $*";
        (string Command, string Expected)[] all =
        [
            ("/say $topic", "/say " + Bad), ("$topic", Bad), ("/msg ann use /exec $topic", "/msg ann use /exec " + Bad), ("/loop $topic", "/loop " + Bad),
            ("/exec echo $topic", "/exec echo [topic]"), ("/^exec echo $topic", "/^exec echo [topic]"), ("/EXEC -o echo $topic", "/EXEC -o echo [topic]"),
            ("/run $topic", "/run [topic]"), ("/deep $topic", "/deep [topic]"), ("/allchan /exec echo $topic", "/allchan /exec echo [topic]"),
            ("/allserv deep $topic", "/allserv deep [topic]"), ("/timer a 1 5 /exec echo $topic", "/timer a 1 5 /exec echo [topic]"),
            ("/timer $topic 1 5 /exec echo $topic", "/timer x 1 5 /exec echo [topic]"), ("/debug time /exec echo $topic", "/debug time /exec echo [topic]"),
            ("/foreach channel /exec echo $topic", "/foreach channel /exec echo [topic]"),
            ("/exec echo $C $N $date", $"/exec echo $C $N {Variables.Fill("$date", t.Network)}"),
            ("/exec echo $$HOME $HOME", "/exec echo $HOME $HOME"),
        ];
        foreach (var (command, expected) in all)
        {
            Assert.Equal(expected, Shown(Commands.FillTyped(command, where)));
        }

        // What is kept has the variable itself, so that it is filled in when it runs.
        Assert.Equal("/alias mine /exec echo $topic", Commands.FillTyped("/alias mine /exec echo $topic", where));
        Assert.Equal("/alias mine /say " + Bad, Commands.FillTyped("/alias mine /say $topic", where));
        Assert.Equal("/bind Ctrl+K /run ${topic:40}", Commands.FillTyped("/bind Ctrl+K /run ${topic:40}", where));
        Assert.True(ExecValues.HasAny(Commands.FillNick("/exec echo $0", "a|b", where)));
        Assert.Equal("/msg a|b op", Commands.FillNick("/msg $0 op", "a|b", where));
    });

    [Fact]
    public void Aliases_and_keys_do_as_before_and_start_nothing_that_others_wrote() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = await InChannel(server, "/exec notthere");
        var where = t.Conversation("#a");
        List<string> Said() => [.. t.Listener.Take()];
        t.App.Settings.Aliases["tell"] = "/say $topic";
        t.App.Settings.Aliases["whole"] = "$topic";
        t.App.Settings.Aliases["all"] = "/allchan $topic";
        t.App.Settings.Aliases["start"] = "/exec -nosh $topic";
        t.App.Settings.Aliases["pass"] = "/start x";
        t.App.Settings.Aliases["word"] = "/second $topic";
        t.App.Settings.Aliases["second"] = "/exec -nosh notthere-either $1";
        Assert.True(await Commands.TypedAsync(t.App, where, "/tell"));
        Assert.Equal("PRIVMSG #a :/exec notthere", await server.Expect("PRIVMSG"));

        // The topic is a command here, which isn't run. Said without a space of its own, it is no command at all.
        foreach (var alias in new[] { "/whole", "/all" })
        {
            Said();
            Assert.False(await Commands.TypedAsync(t.App, where, alias));
            Assert.Contains(Said(), s => s.Contains("There is no command /exec notthere", StringComparison.Ordinal) || s.Contains("There is no command exec notthere", StringComparison.Ordinal));
        }

        foreach (var alias in new[] { "/start", "/pass" })
        {
            Said();
            Assert.False(await Commands.TypedAsync(t.App, where, alias));
            Assert.Contains(Said(), s => s.Contains("$topic can't say which program is started", StringComparison.Ordinal));
        }

        // A word of it by its number, as before.
        Said();
        Assert.False(await Commands.TypedAsync(t.App, where, "/word"));
        Assert.Contains(Said(), s => s.Contains("notthere-either isn't installed", StringComparison.Ordinal));

        Assert.True(await Commands.KeyedAsync(t.App, where, "/timer tea 1 600 /exec -nosh notthere $topic"));
        var timer = Assert.Single(t.App.Timers);
        Assert.Equal("/exec -nosh notthere /exec notthere", timer.Shown);
        Assert.True(ExecValues.HasAny(timer.Text));
        Assert.Empty(t.App.Programs.Running);
    });

    [Fact]
    public void What_would_be_started_has_the_value_beside_it() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.App.Preferences.ExecShell = ExecShell.PowerShell;
        var (how, wrong) = t.App.Programs.Described(new ExecRequest { Command = "echo " + Mark(Bad) });
        Assert.Null(wrong);
        Assert.Equal(Bad, how.Environment["APPLECAT_TOPIC"]);
        Assert.DoesNotContain(how.ArgumentList, a => a.Contains("$(z)", StringComparison.Ordinal));
        if (OperatingSystem.IsWindows())
        {
            t.App.Preferences.ExecShell = ExecShell.Cmd;
            Assert.Contains("has & in it now", t.App.Programs.Described(new ExecRequest { Command = "echo " + Mark(Bad) }).Wrong, StringComparison.Ordinal);
            Assert.Equal("mytool \"a b\"", t.App.Programs.Described(new ExecRequest { Command = "mytool " + Mark("a b") }).How.Environment["APPLECAT_EXEC"]);
        }
    });
}
