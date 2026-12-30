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

using System.Globalization;

namespace AppleCat.Core;

/// <summary>Where the output of a program goes.</summary>
internal enum ExecTarget
{
    /// <summary>Only the user sees it.</summary>
    User,

    /// <summary>To the open channel or chat.</summary>
    Here,
    Message,
    Notice,
}

/// <summary>What was asked for with /exec.</summary>
internal sealed record ExecRequest
{
    private static readonly string[] _options = ["nosh", "out", "msg", "notice", "name", "in", "window", "close", "quiet", "limit"];
    private static readonly string[] _signals = ["hup", "int", "quit", "kill", "term", "usr1", "usr2", "stop", "cont"];

    /// <summary>In place of the number of a program: all that are running.</summary>
    public const string Everything = "*";

    public static IEnumerable<string> Options => _options.Select(o => "-" + o);

    /// <summary>What to run, or to write to a program.</summary>
    public string Command { get; init; } = "";

    public ExecTarget To { get; init; }

    /// <summary>The channel or nick for the output.</summary>
    public string Target { get; init; } = "";

    public string Name { get; init; } = "";

    /// <summary>Not through the shell.</summary>
    public bool IsDirect { get; init; }

    /// <summary>Doesn't say that it ended.</summary>
    public bool IsSilent { get; init; }

    /// <summary>So many lines are shown or sent at most, in place of what the settings say. 0 is all.</summary>
    public int? Most { get; init; }

    /// <summary>It was typed with a ^, so nothing is shown of it, nor of what it sends.</summary>
    public bool IsHushed { get; init; }

    /// <summary>Shows nothing of what it writes.</summary>
    public bool IsQuiet { get; init; }

    /// <summary>The running program that this is about, by its number or name.</summary>
    public string Running { get; init; } = "";

    /// <summary>Show its output here from now on.</summary>
    public bool MovesHere { get; init; }

    /// <summary>What to send it: a signal, or "close".</summary>
    public string Signal { get; init; } = "";

    /// <summary>Reads what stands after /exec. The second is what is wrong with it, or null.</summary>
    public static (ExecRequest ExecRequest, string? Wrong) Read(string text)
    {
        var request = new ExecRequest();
        var rest = text.Trim();
        while (rest.StartsWith('-'))
        {
            var (word, after) = Split(rest);
            rest = after;
            if (word == "-")
            {
                request = request with { IsSilent = true };
                continue;
            }

            if (word == "--")
            {
                break;
            }

            var name = word[1..].ToLowerInvariant();

            // A signal is only for a program that is running, and "quit" isn't "quiet".
            if (_signals.Contains(name))
            {
                return (request with { Signal = name, Running = Split(rest).First }, rest.Length == 0 ? "Which program? /exec lists them" : null);
            }

            var fits = _options.Contains(name) ? [name] : _options.Where(o => o.StartsWith(name, StringComparison.Ordinal)).ToArray();
            if (fits.Length != 1)
            {
                return (request, fits.Length == 0 ? $"/exec has no option {word}" : $"{word} can be {string.Join(" or ", fits.Select(f => "-" + f))}");
            }

            string Value()
            {
                // A value of a variable is one word here too.
                (var value, rest) = Split(rest);
                return ExecValues.HasAny(value) ? ExecValues.SettleWords(value) : value;
            }

            request = fits[0] switch
            {
                "nosh" => request with { IsDirect = true },
                "out" => request with { To = ExecTarget.Here },
                "msg" => request with { To = ExecTarget.Message, Target = Value() },
                "notice" => request with { To = ExecTarget.Notice, Target = Value() },
                "name" => request with { Name = Value() },
                "quiet" => request with { IsQuiet = true },
                "limit" => request with { Most = int.TryParse(Value(), NumberStyles.None, CultureInfo.InvariantCulture, out var most) ? most : -1 },
                "window" => request with { MovesHere = true },
                "close" => request with { Signal = "close", Running = Value() is { Length: > 0 } which ? which : Everything },
                _ => request with { Running = Value() },
            };
            if (request.To is ExecTarget.Message or ExecTarget.Notice && request.Target.Length == 0)
            {
                return (request, "To whom? Give a nick or a channel after it");
            }

            if (request.Most < 0)
            {
                return (request, "How many lines? Give a number after -limit, as in -limit 10");
            }

            if (fits[0] is "close" or "in" && request.Running.Length == 0)
            {
                return (request, "Which program? /exec lists them");
            }

            if (fits[0] == "in")
            {
                // The rest is for the program, whatever it looks like.
                break;
            }
        }

        // On its own, -window is about one that is running already.
        if (request.MovesHere && rest.StartsWith('%') && !rest.Contains(' ', StringComparison.Ordinal))
        {
            return (request with { Running = rest }, null);
        }

        return (request with { Command = rest }, null);
    }

    internal static (string First, string After) Split(string text)
    {
        var at = text.IndexOf(' ', StringComparison.Ordinal);
        return at < 0 ? (text, "") : (text[..at], text[(at + 1)..].TrimStart());
    }

    /// <summary>The words of a command line, with those in quotes as one.</summary>
    internal static List<string> Words(string text)
    {
        var (words, word, quote, isBegun) = (new List<string>(), new System.Text.StringBuilder(), '\0', false);
        foreach (var c in text)
        {
            if (quote != '\0' ? c == quote : c is '"' or '\'')
            {
                quote = quote == '\0' ? c : '\0';
                isBegun = true;
            }
            else if (c == ' ' && quote == '\0')
            {
                if (isBegun)
                {
                    words.Add(word.ToString());
                }

                word.Clear();
                isBegun = false;
            }
            else
            {
                word.Append(c);
                isBegun = true;
            }
        }

        if (isBegun)
        {
            words.Add(word.ToString());
        }

        return words;
    }
}
