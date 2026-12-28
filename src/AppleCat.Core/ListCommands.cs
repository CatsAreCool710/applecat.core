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

using System.Collections.Immutable;

namespace AppleCat.Core;

/// <summary>/set -add and -remove, for one entry of a setting that is a list, and small things that several commands share.</summary>
public static partial class Commands
{
    /// <summary>All, as a word or as an option.</summary>
    private static bool IsAll(string text) => IsWordOrOption(text, "all");

    private static bool IsWordOrOption(string text, string word) => text.AsSpan().Trim().TrimStart('-').Equals(word, StringComparison.OrdinalIgnoreCase);

    /// <summary>Opens the program's own window for something, or says how to type it where there is none.</summary>
    private static Task<bool> OpenWindow(CommandCall c, string action, string command) =>
        ActionsOf(c.App).FirstOrDefault(a => a.Name == action) is { } window ? Act(c.With(""), window) : Usage(c, command);

    /// <summary>The first word, which has spaces when it is in quotes, and what is after it.</summary>
    private static (string Value, string After) TakeValue(string text)
    {
        text = text.TrimStart();
        return CommandOptions.SplitWords(text) is [var (first, isQuoted), ..] ? (first, text[(first.Length + (isQuoted ? 2 : 0))..].TrimStart()) : ("", "");
    }

    private static string Given(CommandOptions typed) => string.Join(' ', typed.Words);

    /// <summary>What a program did, or why it couldn't.</summary>
    private static async Task<bool> Told(CommandCall c, Task<ClientAnswer>? answer, string otherwise)
    {
        var (isDone, text) = answer is null ? new(false, otherwise) : await answer;
        return isDone ? await Answer(c, text) : await Problem(c, text);
    }

    private static Task<bool> ChangeEntries<T>(CommandCall c, ImmutableArray<NamedSetting<T>> options, T on, bool isAdded, Func<(string? Wrong, string Note)> changed) where T : class
    {
        var (name, value) = CommandCall.Split(c.Rest);
        if (name.Length == 0 || value.Length == 0)
        {
            return Problem(c, $"{(isAdded ? "-add" : "-remove")} needs the name of a setting that is a list, and what to {(isAdded ? "add to" : "take from")} it");
        }

        if (NotHere(c, options, name) is { } why)
        {
            return Problem(c, why);
        }

        options = Needs.In(c.App, options);
        var found = Options.Find([.. options.Where(o => o.IsList)], name);
        if (found.Length != 1)
        {
            return found.IsEmpty && Options.Find(options, name) is [var other] ? Problem(c, $"{other.Name} isn't a list. Type its name and what it should be") : Which(c, found);
        }

        var option = found[0];
        if (option.TakesLevels)
        {
            var signed = value.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries).Select(w => (isAdded ? '+' : '-') + w.TrimStart('+', '-'));
            if (option.Write(on, string.Join(' ', signed)) is { } wrong)
            {
                return Problem(c, wrong);
            }

            var (whyNot, note) = changed();
            return whyNot is not null ? Problem(c, whyNot) : Answer(c, $"{option.Name}: {Shown(option, on)}{note}");
        }

        List<string> all = [.. option.Entries!(on)];
        bool Has(string entry) => all.Contains(entry, StringComparer.OrdinalIgnoreCase);
        List<string> typed = !isAdded && Has(value) ? [value]
            : option.IsOfWords ? [.. CommandOptions.SplitWords(value).Select(w => w.IsQuoted ? w.Text.Trim() : w.Text.Trim(',')).Where(w => w.Length > 0)]
            : Options.Parts(CommandOptions.SplitWords(value) is [(var quoted, true)] ? quoted : value);

        // A command can be there twice, such as one that waits.
        var isOfCommands = option.Name == "commands";
        var wanted = (isOfCommands && isAdded ? typed : typed.Distinct(StringComparer.OrdinalIgnoreCase).Where(e => Has(e) != isAdded)).ToList();
        string Names(List<string> entries) => isOfCommands ? string.Join("; ", entries.Select(ShownCommand)) : Wording.Names(entries);
        if (wanted.Count == 0)
        {
            return Problem(c, typed.Count == 0 ? "There is nothing to add in that" : $"{Names(typed)} {(typed.Count == 1 ? "is" : "are")}{(isAdded ? "" : "n't")} in {option.Name}{(isAdded ? " already" : "")}");
        }

        if (isAdded)
        {
            all.AddRange(wanted);
        }
        else
        {
            all.RemoveAll(e => wanted.Contains(e, StringComparer.OrdinalIgnoreCase));
        }

        if (option.Keep!(on, all) is { } problem)
        {
            return Problem(c, problem);
        }

        var (refusal, after) = changed();
        return refusal is not null ? Problem(c, refusal) : Answer(c, (isAdded ? $"Added {Names(wanted)} to {option.Name}" : $"Removed {Names(wanted)} from {option.Name}") + after);
    }

    private static string WithoutEntryOption(string rest) =>
        CommandCall.Split(rest) is var (first, after) && first.ToUpperInvariant() is "-ADD" or "-REMOVE" ? after : rest;

    /// <summary>Whether one of the words is -password, or a short form of it.</summary>
    private static bool HasBackupPassword(string rest) =>
        CommandOptions.SplitWords(rest).Any(w => w is { IsQuoted: false, Text: ['-', 'p' or 'P', ..] });

    /// <summary>What comes after /network set commands, also when it names the network or adds only one. Null when it is about anything else.</summary>
    private static string? CommandsSet(string rest)
    {
        var (word, after) = TakeValue(rest);
        if (!word.Equals("set", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        while (true)
        {
            (word, var more) = TakeValue(after);
            switch (word.ToUpperInvariant())
            {
                case "-NETWORK":
                    after = TakeValue(more).After;
                    break;
                case "-ADD" or "-REMOVE":
                    after = more;
                    break;
                default:
                    return word.Length > 0 && Options.Find(Options.Network, word) is [{ Name: "commands" }] ? more : null;
            }
        }
    }
}
