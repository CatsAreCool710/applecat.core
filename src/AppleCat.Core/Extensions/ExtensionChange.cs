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
using System.Globalization;
using System.Net;
using System.Text;

namespace AppleCat.Core.Extensions;

/// <summary>What changed in one version of a script or plugin, in words for the people who use it.</summary>
public sealed record ExtensionChange(string Version, ImmutableArray<string> What)
{
    private const string Desktop = "Desktop: ";
    private const string Terminal = "Terminal: ";

    /// <summary>
    /// What concerns this version of AppleCat. A line that begins with "Desktop: " or "Terminal: " is only for
    /// that one, and is shown without it. A version with nothing else is left out.
    /// </summary>
    public static ImmutableArray<ExtensionChange> For(IEnumerable<ExtensionChange> changes, ClientKind kind)
    {
        var (its, others) = kind == ClientKind.Cli ? (Terminal, Desktop) : (Desktop, Terminal);
        return
        [
            .. changes.Select(c => c with
            {
                What = [.. c.What.Where(w => !w.StartsWith(others, StringComparison.Ordinal)).Select(w => w.StartsWith(its, StringComparison.Ordinal) ? w[its.Length..] : w)],
            }).Where(c => c.What.Length > 0),
        ];
    }

    /// <summary>Several, the newest first, as text.</summary>
    public static string TextOf(IEnumerable<ExtensionChange> changes) =>
        string.Join('\n', changes.Select(c => string.Join('\n', c.What.Select(w => "- " + w).Prepend($"New in {c.Version}:"))));

    /// <summary>Those of one or more, with a heading for each version, for a page.</summary>
    public static string PageOf(IEnumerable<(string Name, IEnumerable<ExtensionChange> Changes)> all)
    {
        ArgumentNullException.ThrowIfNull(all);
        var page = new StringBuilder();
        foreach (var (name, changes) in all)
        {
            foreach (var change in changes)
            {
                page.Append(CultureInfo.InvariantCulture, $"<h2>{WebUtility.HtmlEncode($"{name} {change.Version}")}</h2>\n<ul>\n");
                foreach (var what in change.What)
                {
                    page.Append(CultureInfo.InvariantCulture, $"<li>{WebUtility.HtmlEncode(what)}</li>\n");
                }

                page.Append("</ul>\n");
            }
        }

        return page.ToString();
    }
}
