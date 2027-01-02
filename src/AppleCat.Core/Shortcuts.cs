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

using System.Text.RegularExpressions;

namespace AppleCat.Core;

/// <summary>Shortcuts of more than one key, such as "Ctrl+K, C": what is held together, a comma, and what is pressed after it.</summary>
public static partial class Shortcuts
{
    /// <summary>How the settings tell the terminal's shortcuts apart from those of the window.</summary>
    public const string TerminalPrefix = "terminal/";

    /// <summary>A copy for one program. The name in the settings can be different from the keys to press.</summary>
    public static Dictionary<string, string> CommandsFor(Preferences preferences, ClientKind kind)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        var terminal = kind == ClientKind.Cli;
        return preferences.CommandKeys.Where(k => k.Key.StartsWith(TerminalPrefix, StringComparison.Ordinal) == terminal)
            .ToDictionary(k => terminal ? k.Key[TerminalPrefix.Length..] : k.Key, k => k.Value);
    }

    /// <summary>Replaces one program's shortcuts without changing any of the other's.</summary>
    public static void SetCommands(Preferences preferences, ClientKind kind, IReadOnlyDictionary<string, string> commands)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        ArgumentNullException.ThrowIfNull(commands);
        var terminal = kind == ClientKind.Cli;
        var all = preferences.CommandKeys;
        var next = all.Where(k => k.Key.StartsWith(TerminalPrefix, StringComparison.Ordinal) != terminal).ToDictionary();
        foreach (var (keys, command) in commands)
        {
            if (!keys.StartsWith(TerminalPrefix, StringComparison.Ordinal))
            {
                next[terminal ? TerminalPrefix + keys : keys] = command;
            }
        }

        preferences.CommandKeys = next;
        if (terminal)
        {
            preferences.HasTerminalCommands = true;
        }
    }

    /// <summary>
    /// The first time old settings are used in a terminal, keep commands on keys that have nothing of their own there.
    /// The terminal supplies the name of a free shortcut or null for one that can't be used.
    /// </summary>
    public static void StartTerminal(Preferences preferences, Func<string, string?> free)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        ArgumentNullException.ThrowIfNull(free);
        if (preferences.HasTerminalCommands)
        {
            return;
        }

        var commands = CommandsFor(preferences, ClientKind.Cli);
        foreach (var (keys, command) in CommandsFor(preferences, ClientKind.Gui))
        {
            if (free(keys) is { Length: > 0 } use && !commands.Keys.Any(k => k == use || IsStart(k, use) || IsStart(use, k)))
            {
                commands.Add(use, command);
            }
        }

        SetCommands(preferences, ClientKind.Cli, commands);
    }

    /// <summary>
    /// This program runs in a terminal. That gets the keys as Ctrl and Alt on a Mac too, and never the Command key. The
    /// program says so once, when it starts.
    /// </summary>
    public static bool IsInTerminal { get => _readsInTerminal.Value ?? field; set; }

    private static readonly AsyncLocal<bool?> _readsInTerminal = new();

    /// <summary>What is read as if for another program has its keys meanwhile. What runs beside that keeps its own.</summary>
    internal static bool? ReadsInTerminal { get => _readsInTerminal.Value; set => _readsInTerminal.Value = value; }

    /// <summary>What the Mac calls a shortcut. In a sentence, "Enter" by itself can be a verb.</summary>
    public static string OnMac(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (IsInTerminal)
        {
            return text;
        }

        return MacKeys().Replace(text, m => m.Value switch
        {
            "Ctrl+Tab" => "Control+Tab",
            "Ctrl+Shift+Tab" => "Control+Shift+Tab",
            "Ctrl" => "Command",
            "Alt" => "Option",
            "Enter" => "Return",
            "Backspace" => "Delete",
            _ => "Forward Delete",
        });
    }

    [GeneratedRegex(@"\b(?:Ctrl\+(?:Shift\+)?Tab|Ctrl|Alt)\b|(?<=\+)(?:Enter|Backspace|Delete)\b|(?:^|(?<=, ))(?:Enter|Backspace|Delete)(?=$|, )")]
    private static partial Regex MacKeys();

    /// <summary>The parts of a text. A comma that is a key itself stays one.</summary>
    public static string[] Split(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Between().Split(text.Trim());
    }

    /// <summary>Whether something longer starts with these keys.</summary>
    public static bool IsStart(string keys, string longer)
    {
        ArgumentNullException.ThrowIfNull(longer);
        return longer.StartsWith(keys + ", ", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Gives every action its usual keys, unless a command has them.</summary>
    /// <param name="ofActions">The keys of actions that aren't the usual ones.</param>
    /// <param name="ofCommands">The keys that commands have.</param>
    /// <param name="actionWith">The action that has some keys now, or null.</param>
    public static void ResetAll(IDictionary<string, string> ofActions, IEnumerable<string> ofCommands, Func<string, string?> actionWith)
    {
        ArgumentNullException.ThrowIfNull(ofActions);
        ofActions.Clear();
        foreach (var taken in ofCommands.Select(actionWith).OfType<string>().ToList())
        {
            ofActions[taken] = "";
        }
    }

    [GeneratedRegex(@"(?<=[^+\s,]|\+,)\s*,\s*(?=\S)")]
    private static partial Regex Between();
}
