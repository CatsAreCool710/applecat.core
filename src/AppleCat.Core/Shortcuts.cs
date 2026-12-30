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
    /// <summary>What the Mac calls a shortcut. In a sentence, "Enter" by itself can be a verb.</summary>
    public static string OnMac(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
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
