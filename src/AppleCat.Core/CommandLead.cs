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

public static partial class Commands
{
    /// <summary>More than anyone's aliases come to. Those that name each other in turn would go on for very long.</summary>
    private const int MostLeads = 200;

    /// <summary>
    /// The names of AppleCat's own commands that a line comes to, through the user's aliases, such as msg for "/tell ann hi".
    /// One that runs others, such as /timer, is only named itself. A message is what /say does. Null when nobody can tell:
    /// for a command of a script or plugin, one that isn't there, or a name that comes from a variable.
    /// </summary>
    internal static IReadOnlySet<string>? LeadsTo(ChatApp app, string text)
    {
        var (found, left) = (new SortedSet<string>(StringComparer.Ordinal), MostLeads);
        return Follow(text, []) && found.Count > 0 ? found : null;

        // Goes the same way as RunAsync and RunAliasAsync.
        bool Follow(string line, ImmutableHashSet<string> within)
        {
            line = line.TrimEnd();
            if (left-- <= 0 || line.Length == 0)
            {
                return false;
            }

            line = line.StartsWith("/^", StringComparison.Ordinal) ? Bare(line) : line;
            if (line[0] != '/' || line.StartsWith("//", StringComparison.Ordinal))
            {
                found.Add("say");
                return true;
            }

            var name = CommandCall.Split(line[1..]).First;
            if (name.Contains('$', StringComparison.Ordinal))
            {
                return false;
            }

            var isAdded = app.Extensions.Commands.Any(c => c.Command.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (!within.Contains(name.ToUpperInvariant())
                && app.Settings.Aliases.FirstOrDefault(a => a.Key.Equals(name, StringComparison.OrdinalIgnoreCase)) is { Key: not null } alias
                && !(isAdded && DefaultAliases.Has(alias.Key, alias.Value)))
            {
                return SplitCommands(alias.Value ?? "").All(p => Follow("/" + p.Trim().TrimStart('/'), within.Add(name.ToUpperInvariant())));
            }

            if (isAdded || ByName.GetValueOrDefault(name) is not { } own || Needs.WhyNot(app, own.Name) is not null)
            {
                return false;
            }

            found.Add(own.Name);
            return true;
        }
    }
}
