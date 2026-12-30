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

using System.Buffers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace AppleCat.Core;

/// <summary>What reads the command of /exec.</summary>
internal enum ExecReader
{
    /// <summary>The program itself gets the words, with -nosh.</summary>
    Direct,
    Sh,
    Cmd,
    PowerShell,
}

/// <summary>
/// What variables stand for in a command of /exec. Others wrote much of it, such as the topic, so it is only
/// ever a word or a text for the program, and nothing that the shell reads. From where a command is filled in
/// until it runs, each value is kept in a mark, which holds the variable's name and the value.
/// </summary>
internal static partial class ExecValues
{
    // No text has these two signs, and nobody outside can know the key, so a mark is always one of ours.
    private const char Begin = '\uFDD0';
    private const char End = '\uFDD1';
    private static readonly string Key = Convert.ToHexString(RandomNumberGenerator.GetBytes(8));

    /// <summary>What AppleCat itself works out, in which nobody can write anything.</summary>
    private static readonly HashSet<string> Own = new(StringComparer.Ordinal)
    {
        "J", "app", "running", "F", "K", "connected", "awaytime", "Z", "date", "day", "time", "timezone", "locale", "lag",
        "users", "ops", "voices", "gone", "unread", "mentions", "channels", "networks", "window", "idle",
    };

    /// <summary>These run the text that they get, or a part of it.</summary>
    private static readonly HashSet<string> RunText = new(StringComparer.OrdinalIgnoreCase)
    {
        "eval", "iex", "invoke-expression", "invoke-command", "icm", "ssh", "wsl", "watch", "osascript", "cmd", "powershell", "pwsh", "su", "tclsh", "expect",
        "awk", "gawk", "mawk", "nawk", "sed", "gsed", "sqlite3", "psql", "mysql", "mariadb", "make", "gmake", "nmake", "gdb", "parallel", "wmic", "schtasks", "at",
        "forfiles", "mshta", "[[", "let", "declare", "typeset", "local", "unset", "trap", "alias", "source", ".", "add-type", "invoke-wmimethod",
    };

    /// <summary>These run a file, or a text after an option such as -c.</summary>
    private static readonly HashSet<string> RunFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "sh", "bash", "dash", "zsh", "ksh", "fish", "busybox", "python", "python2", "python3", "py", "perl", "ruby", "node", "nodejs", "deno", "bun", "php", "lua", "luajit",
        "cscript", "wscript", "rundll32", "regsvr32", "java", "dotnet",
    };

    /// <summary>The program comes after these.</summary>
    private static readonly HashSet<string> Before = new(StringComparer.OrdinalIgnoreCase)
    {
        "exec", "nohup", "sudo", "doas", "env", "nice", "ionice", "time", "timeout", "command", "builtin", "setsid", "stdbuf", "call", "xargs", "then", "do", "else", "if", "elif",
        "while", "until", "!", "&", ".", "runas",
    };

    /// <summary>The options of those that have a word after them, which isn't the program yet.</summary>
    private static readonly Dictionary<string, string> WithWord = new(
        [new("sudo", "ugpCTRDrth"), new("doas", "uC"), new("nice", "n"), new("env", "uC"), new("timeout", "sk"), new("xargs", "InPLdasE"), new("ionice", "cnp"), new("stdbuf", "ioe"), new("exec", "a")],
        StringComparer.OrdinalIgnoreCase);

    /// <summary>These open whatever they are given: a file, a program or a page.</summary>
    private static readonly HashSet<string> Open = new(StringComparer.OrdinalIgnoreCase)
    {
        "start", "start-process", "saps", "open", "xdg-open", "gio", "kde-open", "explorer", "ii", "invoke-item",
    };

    /// <summary>What the Command Prompt reads as its own, and signs that it or a program can turn into those.</summary>
    private static readonly SearchValues<char> CmdSigns = SearchValues.Create("&|<>^%\"\uFF02\uFF05\uFF06\uFF1C\uFF1E\uFF3E\uFF5C");

    /// <summary>A mark for what a variable stands for, or the text itself where nobody else can have written it.</summary>
    /// <param name="found">The variable, as it was written: $topic or ${topic:40}.</param>
    /// <param name="value">What it stands for.</param>
    public static string Put(string found, string value) => value == found || Own.Contains(Variables.NameIn(found).Split(':')[0]) ? value
        : $"{Begin}{Key}{Convert.ToHexString(MemoryMarshal.AsBytes<char>($"{found}\0{value}"))}{End}";

    public static bool HasAny(string text) => text.Contains(Begin, StringComparison.Ordinal) && Marks().Matches(text).Any(m => Read(m) is not null);

    /// <summary>The text with the values in their places, for everything that starts no program.</summary>
    public static string Settle(string text) => Change(text, (_, value) => value);

    /// <summary>With the variables as they were written, for a command that is kept and filled in when it runs.</summary>
    public static string Unfill(string text) => Change(text, (found, _) => found);

    /// <summary>With only the first word of each value, or a _ when there is none, so that the words after it stay in their places.</summary>
    public static string SettleWords(string text) => Change(text, (_, value) => CommandCall.Words(value) is [var first, ..] ? first : "_");

    /// <summary>With each word of the values as a value of its own, to take one by its number.</summary>
    public static string InWords(string text) => Change(text, (found, value) => string.Join(' ', CommandCall.Words(value).Select(w => Put(found, w))));

    private static string Change(string text, Func<string, string, string> change) => !text.Contains(Begin, StringComparison.Ordinal) ? text
        : Marks().Replace(text, m => Read(m) is var (found, value) ? change(found, value) : m.Value);

    private static (string Found, string Value)? Read(Match mark)
    {
        if (!mark.Groups[1].ValueSpan.SequenceEqual(Key))
        {
            return null;
        }

        var text = new string(MemoryMarshal.Cast<byte, char>(Convert.FromHexString(mark.Groups[2].ValueSpan)));
        var at = text.IndexOf('\0', StringComparison.Ordinal);
        return (text[..at], text[(at + 1)..]);
    }

    /// <summary>The command as the reader gets it, or why that can't be.</summary>
    /// <param name="reader">What reads it.</param>
    /// <param name="command">The command, with marks.</param>
    /// <param name="give">Gives the program an environment variable, by its name and value.</param>
    public static (string Command, string? Wrong) For(ExecReader reader, string command, Action<string, string> give)
    {
        if (!HasAny(command))
        {
            return (command, null);
        }

        var scan = new Scan(reader, command, give);
        return scan.Run() is { } wrong ? ("", wrong) : (scan.Result, null);
    }

    /// <summary>The words for a program that is started without a shell, or why that can't be.</summary>
    /// <param name="command">The command, with marks.</param>
    /// <param name="isBatch">Whether a program is a file of the Command Prompt, which reads its words once more.</param>
    public static (List<string> Words, string? Wrong) ForWords(string command, Func<string, bool> isBatch)
    {
        var words = ExecRequest.Words(command);
        var part = new Part();
        for (var i = 0; i < words.Count; i++)
        {
            var (made, at) = (new StringBuilder(), 0);
            foreach (Match mark in Marks().Matches(words[i]))
            {
                if (Read(mark) is not var (found, raw))
                {
                    continue;
                }

                made.Append(words[i], at, mark.Index - at);
                part.Word.Clear().Append(made);
                var value = Clean(raw);
                var wrong = i == 0 ? NoProgram(found) : part.WhyNot(ExecReader.Direct, found, value);
                if (wrong is null && value.AsSpan().ContainsAny(CmdSigns) && isBatch(words[0]))
                {
                    wrong = HasSigns(found, value);
                }

                if (wrong is not null)
                {
                    return ([], wrong);
                }

                made.Append(value);
                at = mark.Index + mark.Length;
            }

            words[i] = made.Append(words[i], at, words[i].Length - at).ToString();
            part.Words.Add(words[i]);
        }

        return (words, null);
    }

    /// <summary>A line for a program that is running, or why it can't get that.</summary>
    public static (string Line, string? Wrong) ForInput(string text, string running)
    {
        string? wrong = null;
        var line = Change(text, (found, raw) =>
        {
            var value = Clean(raw);
            if (!IsPlain(value) && Separators().Split(running).Select(Base).FirstOrDefault(w => RunText.Contains(w) || RunFiles.Contains(w)) is { } program)
            {
                wrong = Runs(found, program);
            }

            return value;
        });
        return (line, wrong);
    }

    private static string NoProgram(string found) => $"{found} can't say which program is started, as others can have written it";

    private static string Runs(string found, string program) => $"{found} has signs in it that {program} could run, as others can have written it. It works with letters and digits only";

    private static string HasSigns(string found, string value) =>
        $"{found} has {value[value.AsSpan().IndexOfAny(CmdSigns)]} in it now, which the Command Prompt would take as its own. It works after /set exec_shell power_shell";

    /// <summary>One line, and nothing in it that nobody sees.</summary>
    private static string Clean(string value) => Unseen().Replace(value, " ");

    /// <summary>One word that means nothing to any shell or program.</summary>
    private static bool IsPlain(string value) => value.Length == 0 || PlainWord().IsMatch(value);

    /// <summary>The name of a program without its folder and ending.</summary>
    private static string Base(string word)
    {
        var name = word.TrimStart('@')[(word.TrimStart('@').LastIndexOfAny(['/', '\\']) + 1)..];
        return Ending().Replace(name.Length == 0 ? word : name, "");
    }

    [GeneratedRegex("\uFDD0([0-9A-F]{16})((?:[0-9A-F]{4})+)\uFDD1", RegexOptions.CultureInvariant)]
    private static partial Regex Marks();

    [GeneratedRegex(@"[\p{Cc}\u2028\u2029\uFDD0\uFDD1]", RegexOptions.CultureInvariant)]
    private static partial Regex Unseen();

    [GeneratedRegex(@"\A[\p{L}\p{N}_][\p{L}\p{N}_.:+@-]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex PlainWord();

    [GeneratedRegex(@"\A[\p{L}\p{N} ._:!?+/=~*-]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex Mild();

    [GeneratedRegex(@"\.(?:exe|com|cmd|bat|ps1)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Ending();

    [GeneratedRegex(@"[\s|&;(){}""']+", RegexOptions.CultureInvariant)]
    private static partial Regex Separators();

    [GeneratedRegex(@"\A-[a-z]*[cerp][a-z]*\z|\A--?(?:eval|print|command|execute|run)\b|\A/[ck]|\Aeval\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TextOption();

    [GeneratedRegex(@"\.(?:py|js|mjs|cjs|ts|rb|pl|sh|php|lua|ps1|jar|dll|vbs|wsf)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ScriptFile();

    [GeneratedRegex(@"\A[A-Za-z_][A-Za-z0-9_]*\+?=", RegexOptions.CultureInvariant)]
    private static partial Regex Assignment();

    /// <summary>One program of a command and its words so far, up to a | or a ; or the like.</summary>
    private sealed class Part
    {
        public List<string> Words { get; } = [];

        public StringBuilder Word { get; } = new();

        /// <summary>The word that begins now is a file to write to or to read.</summary>
        public bool IsFile { get; set; }

        /// <summary>The sign that ends this one, when it is inside another, as in $(…).</summary>
        public char Closer { get; init; }

        /// <summary>Why a value can't go where it is, or null.</summary>
        public string? WhyNot(ExecReader reader, string found, string value)
        {
            if (IsFile)
            {
                return value.AsSpan().ContainsAny('/', '\\', ':') || value.StartsWith('.') || value.StartsWith('~') ? $"{found} isn't the name of a file now, but {Wording.Shorten(value, 40)}" : null;
            }

            var first = Word.Length == 0;
            var (isFirst, opener) = Place(reader, first);
            if (isFirst)
            {
                return NoProgram(found);
            }

            if (opener is not null)
            {
                return first && (value.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || value.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) ? null
                    : $"{found} isn't the address of a web page now, and {opener} could start a program with it";
            }

            if (!IsPlain(value) && RunsText() is { } program)
            {
                return Runs(found, program);
            }

            // The commands of PowerShell never take a value for an option, and echo has none that matter.
            var isOption = value.StartsWith('-') || (value.StartsWith('/') && reader != ExecReader.Sh && OperatingSystem.IsWindows()) || (value.StartsWith('/') && reader == ExecReader.Cmd);
            return first && isOption && !Words.Contains("--") && !IsHarmless(reader)
                ? $"{found} begins with a {value[0]} now, which {Base(Words[0])} could take for an option. It works with a word before it, in the same quotes" : null;
        }

        /// <summary>Whether it only writes what it gets, or is a command of PowerShell's own, which gets values whole.</summary>
        public bool IsHarmless(ExecReader reader) => Words.Count == 0 ? reader == ExecReader.PowerShell
            : Base(Words[0]).StartsWith("echo", StringComparison.OrdinalIgnoreCase) || (reader == ExecReader.PowerShell && (Words[0].StartsWith('$') || Verb().IsMatch(Words[0])));

        /// <summary>Whether a program's name goes here, and what opens anything that it gets, if that is what is started.</summary>
        private (bool IsProgram, string? Opener) Place(ExecReader reader, bool isWordFirst)
        {
            var (isDue, isAfter, options, isOwn) = (true, false, "", false);
            foreach (var word in Words)
            {
                if (!isDue)
                {
                    break;
                }

                if (isOwn)
                {
                    isOwn = false;
                    continue;
                }

                var name = Base(word);
                if (reader == ExecReader.Sh && Assignment().IsMatch(word))
                {
                    continue;
                }

                if (isAfter && (word.Length == 0 || word[0] == '-' || char.IsAsciiDigit(word[0]) || Assignment().IsMatch(word) || (word[0] == '/' && reader == ExecReader.Cmd)))
                {
                    isOwn = word.Length > 2 && word.StartsWith("--", StringComparison.Ordinal) ? options.Length > 0 && !word.Contains('=', StringComparison.Ordinal)
                        : word.Length == 2 && word[0] == '-' && options.Contains(word[1], StringComparison.Ordinal);
                    continue;
                }

                if (Open.Contains(name))
                {
                    return (false, name);
                }

                isAfter = Before.Contains(name) || RunFiles.Contains(name);
                options = WithWord.GetValueOrDefault(name, "");
                isDue = isAfter && (!RunFiles.Contains(name) || isWordFirst);
            }

            if (!isDue)
            {
                return (false, null);
            }

            // A value of its own stays one in PowerShell, unless something before it starts what follows.
            return reader == ExecReader.PowerShell && !isAfter && (isWordFirst || Word[0] is '$' or '[') ? (false, null)
                : (reader != ExecReader.Sh && !isAfter) || !Assignment().IsMatch(Word.ToString()) ? (true, null) : (false, null);
        }

        /// <summary>What runs the text that it gets, if it is that.</summary>
        private string? RunsText()
        {
            for (var i = 0; i < Words.Count; i++)
            {
                var name = Base(Words[i]);
                if (RunText.Contains(name) || (RunFiles.Contains(name) && Words.Skip(i + 1).TakeWhile(w => !ScriptFile().IsMatch(w)).Any(w => TextOption().IsMatch(w))))
                {
                    return name;
                }
            }

            return null;
        }
    }

    [GeneratedRegex(@"\A(?:[A-Za-z]+-[A-Za-z]+|write)\z", RegexOptions.CultureInvariant)]
    private static partial Regex Verb();

    /// <summary>
    /// Goes through a command as its shell does, to see where each value is. When that goes wrong somewhere, a value
    /// can at worst be split or lose its spaces: for sh and PowerShell only a reference gets into the text, and for
    /// the Command Prompt nothing with a sign in it does.
    /// </summary>
    private sealed class Scan(ExecReader reader, string text, Action<string, string> give)
    {
        private readonly StringBuilder _made = new();
        private readonly Dictionary<string, string> _given = new(StringComparer.OrdinalIgnoreCase);
        private readonly Stack<(Part Part, char Quote)> _outer = new();
        private Part _part = new();
        private char _quote;
        private bool _isWord;

        /// <summary>From a sum of the shell's on, since some shells run what is in the texts of those.</summary>
        private bool _isSum;

        public string Result => _made.ToString();

        private char Escape => reader switch { ExecReader.Cmd => '^', ExecReader.PowerShell => '`', _ => '\\' };

        public string? Run()
        {
            for (var i = 0; i < text.Length;)
            {
                if (text[i] == Begin && Marks().Match(text, i) is { Success: true } mark && mark.Index == i && Read(mark) is var (found, raw))
                {
                    var value = Clean(raw);
                    if (Insert(found, value) is { } wrong)
                    {
                        return wrong;
                    }

                    _part.Word.Append(value);
                    _isWord = true;
                    i += mark.Length;
                    continue;
                }

                i += Step(i);
            }

            return null;
        }

        /// <summary>Takes one sign or a few that belong together, and gives how many.</summary>
        private int Step(int i)
        {
            var c = text[i];
            var next = i + 1 < text.Length ? text[i + 1] : '\0';
            var isQuoted = _quote == '\'' || (_quote == '"' && reader == ExecReader.Cmd);
            if (c == Escape && !isQuoted)
            {
                // Before a value it would be for the sign that comes in its place.
                if (next == Begin)
                {
                    return 1;
                }

                Add(next == '\0' ? "" : next.ToString());
                _made.Append(c);
                if (next != '\0')
                {
                    _made.Append(next);
                }

                return next == '\0' ? 1 : 2;
            }

            _made.Append(c);
            if (c == '$' && _quote != '\'' && reader != ExecReader.Cmd)
            {
                _isSum |= next == '[' || (next == '(' && i + 2 < text.Length && text[i + 2] == '(');
                if (next == '{')
                {
                    // The name of a variable of the shell's own, up to its end.
                    var end = text.IndexOf('}', i);
                    var name = end < 0 ? text[(i + 1)..] : text[(i + 1)..(end + 1)];
                    _isSum |= name.Contains(Begin, StringComparison.Ordinal);
                    name = name.Split(Begin)[0];
                    _made.Append(name);
                    Add(c + name);
                    return 1 + name.Length;
                }
            }

            if (_quote != '\0')
            {
                if (KindOf(c) == _quote)
                {
                    _quote = '\0';
                }
                else if (_quote == '"' && reader != ExecReader.Cmd && c == '$' && next == '(')
                {
                    _made.Append(next);
                    Enter(')');
                    return 2;
                }
                else if (_quote == '"' && reader == ExecReader.Sh && c == '`')
                {
                    Leave('`', opens: true);
                }
                else
                {
                    Add(c.ToString());
                }

                return 1;
            }

            if (KindOf(c) is '\'' or '"')
            {
                (_quote, _isWord) = (KindOf(c), true);
            }
            else if (char.IsWhiteSpace(c) && c != '\n')
            {
                EndWord();
            }
            else if (c is '<' or '>')
            {
                EndWord();
                _part.IsFile = true;
            }
            else if (c == '(' || (c == '$' && next == '(' && reader != ExecReader.Cmd))
            {
                _isSum |= next == '(' && c == '(' && reader == ExecReader.Sh;
                Enter(')');
                if (c == '$')
                {
                    _made.Append(next);
                    return 2;
                }
            }
            else if (c == ')')
            {
                Leave(')', opens: false);
            }
            else if (c == '`' && reader == ExecReader.Sh)
            {
                Leave('`', opens: true);
            }
            else if (c == '&' && (next == '>' || (_part.IsFile && !_isWord)))
            {
                // As in 2>&1, where no other program begins.
            }
            else if (c is '|' or '&' or '\n' || (c == ';' && reader != ExecReader.Cmd)
                || (c is '{' or '}' && reader != ExecReader.Cmd && (reader == ExecReader.PowerShell || (!_isWord && (next == '\0' || char.IsWhiteSpace(next))))))
            {
                _part = new Part { Closer = _part.Closer };
                _isWord = false;
                if (c == '&' && reader == ExecReader.PowerShell && next != '&')
                {
                    // It starts what comes after it.
                    _part.Words.Add("&");
                }
            }
            else
            {
                Add(c.ToString());
            }

            return 1;
        }

        /// <summary>A quote as ' or ", or the sign itself. PowerShell takes printed ones for the same.</summary>
        private char KindOf(char c) => c switch
        {
            '"' => '"',
            '\'' when reader != ExecReader.Cmd => '\'',
            '\u201C' or '\u201D' or '\u201E' when reader == ExecReader.PowerShell => '"',
            '\u2018' or '\u2019' or '\u201A' or '\u201B' when reader == ExecReader.PowerShell => '\'',
            _ => c == '\'' ? '\0' : c,
        };

        private void Add(string sign)
        {
            _part.Word.Append(sign);
            _isWord = true;
        }

        private void EndWord()
        {
            if (!_isWord)
            {
                return;
            }

            if (_part.IsFile)
            {
                _part.IsFile = false;
            }
            else
            {
                _part.Words.Add(_part.Word.ToString());
            }

            _part.Word.Clear();
            _isWord = false;
        }

        private void Enter(char closer)
        {
            _outer.Push((_part, _quote));
            (_part, _quote, _isWord) = (new Part { Closer = closer }, '\0', false);
        }

        private void Leave(char closer, bool opens)
        {
            if (_part.Closer == closer && _outer.TryPop(out var outer))
            {
                (_part, _quote, _isWord) = (outer.Part, outer.Quote, true);
            }
            else if (opens)
            {
                Enter(closer);
            }
            else
            {
                (_part, _isWord) = (new Part { Closer = _part.Closer }, false);
            }
        }

        /// <summary>Writes a value where it is, or gives why it can't be there.</summary>
        private string? Insert(string found, string value)
        {
            if (_isSum && value.Length is > 0 and < 19 && value.All(char.IsAsciiDigit))
            {
                _made.Append(value);
                return null;
            }

            if (_part.WhyNot(reader, found, value) is { } wrong)
            {
                return wrong;
            }

            // A place in a list, as in a[...], is a sum too.
            var word = _part.Word.ToString();
            if ((_isSum || (reader == ExecReader.Sh && _quote == '\0' && word.LastIndexOf('[') > word.LastIndexOf(']'))) && !IsPlain(value))
            {
                return Runs(found, "the shell");
            }

            switch (reader)
            {
                case ExecReader.Cmd:
                    return InsertInCmd(found, value);
                case ExecReader.PowerShell:
                    return InsertInPowerShell(found, value);
                default:
                    var name = Give(found, value);
                    _made.Append(IsPlain(value) ? value : _quote switch
                    {
                        '\'' => $"'\"${{{name}}}\"'",
                        '"' => $"${{{name}}}",
                        _ => $"\"${{{name}}}\"",
                    });
                    return null;
            }
        }

        private string? InsertInPowerShell(string found, string value)
        {
            if (_quote == '\'')
            {
                _made.Append(value);
                return Mild().IsMatch(value) ? null : $"{found} has signs in it now that end a text in '. It works in \"";
            }

            // Programs get their words in one line, where a " or a \ at the end would make others of them.
            if (!_part.IsHarmless(reader) && (value.Contains('"', StringComparison.Ordinal) || value.EndsWith('\\')))
            {
                return $"{found} has a \" in it now, or a \\ at its end, which programs don't get whole from PowerShell. It works with -nosh";
            }

            if (_part.Words is [var first, ..] && !_part.IsHarmless(reader) && value.AsSpan().ContainsAny(CmdSigns) && IsBatch(first))
            {
                return $"{found} has {value[value.AsSpan().IndexOfAny(CmdSigns)]} in it now, which {first} would take as its own, as it runs in the Command Prompt";
            }

            _made.Append(value.Length is > 0 and < 9 && value.All(char.IsAsciiDigit) ? value : $"${{env:{Give(found, value)}}}");
            return null;
        }

        private string? InsertInCmd(string found, string value)
        {
            if (value.AsSpan().ContainsAny(CmdSigns))
            {
                return HasSigns(found, value);
            }

            if (_quote == '\0' && _outer.Count > 0 && value.AsSpan().ContainsAny('(', ')'))
            {
                return $"{found} has a bracket in it now, which the Command Prompt would take as its own. It works in quotes";
            }

            // As one word, and without a \ that would be for the quote after it.
            var isShown = _part.IsHarmless(reader) && !_part.IsFile;
            var isWhole = _quote == '"' || IsPlain(value) || isShown;
            var slashes = isShown || (isWhole && _quote == '\0') ? "" : new string('\\', value.Length - value.TrimEnd('\\').Length);
            _made.Append(isWhole ? value + slashes : $"\"{value}{slashes}\"");
            return null;
        }

        /// <summary>The name of the variable that the program gets it in.</summary>
        private string Give(string found, string value)
        {
            var name = "APPLECAT_" + (found == "$0" ? "NICK" : Variables.NameIn(found).Split(':')[0].Replace('.', '_').ToUpperInvariant());
            name = name == ExecPrograms.CommandVariable ? name + "_VALUE" : name;
            var one = name;
            for (var i = 2; _given.TryGetValue(one, out var other) && other != value; i++)
            {
                one = $"{name}_{i}";
            }

            _given[one] = value;
            give(one, value);
            return one;
        }

        private static bool IsBatch(string program) => OperatingSystem.IsWindows() && (Programs.IsBatch(program)
            || (Path.GetExtension(program).Length == 0 && Programs.Find(program) is null && (Programs.Find(program + ".cmd") ?? Programs.Find(program + ".bat")) is not null));
    }
}
