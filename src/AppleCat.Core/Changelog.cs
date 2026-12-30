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
using System.Text.RegularExpressions;

namespace AppleCat.Core;

/// <summary>What changed in one version, in Markdown.</summary>
/// <param name="Date">When it came out, or "Unreleased".</param>
public sealed record ChangelogSection(string Version, string Date, string Text);

/// <summary>
/// A CHANGELOG.md in the style of Keep a Changelog. The same text is the notes of a release, what the
/// updater shows before it updates, and What's new in the program.
/// </summary>
public static partial class Changelog
{
    /// <summary>The kinds of changes there are, in this order.</summary>
    public static ImmutableArray<string> Kinds { get; } = ["Added", "Changed", "Removed", "Fixed", "Security"];

    /// <summary>Every version, the newest first.</summary>
    public static ImmutableArray<ChangelogSection> Read(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        text = text.ReplaceLineEndings("\n");
        var heads = Head().Matches(text);
        return [.. heads.Select((h, i) => new ChangelogSection(
            h.Groups["version"].Value, h.Groups["date"].Value,
            text[(h.Index + h.Length)..(i + 1 < heads.Count ? heads[i + 1].Index : text.Length)].Trim()))];
    }

    /// <summary>What changed after a version, in Markdown, with a heading for each version when there are several.</summary>
    public static string Since(IEnumerable<ChangelogSection> sections, string version) => Join(sections.Where(s => ProgramVersion.IsNewer(s.Version, version)));

    public static string Join(IEnumerable<ChangelogSection> sections)
    {
        var all = sections.ToList();
        return all.Count == 1 ? News(all[0]) : string.Join("\n\n", all.Select(s => $"## {s.Version}{(s.Date.Length > 0 ? ", " + s.Date.ToLowerInvariant() : "")}\n\n{News(s)}"));
    }

    private static string News(ChangelogSection section)
    {
        var text = section.Text.Trim();
        if (section.Date.Length == 0)
        {
            var notes = text.ReplaceLineEndings("\n");
            const string Rule = "\n\n---\n\n";
            var end = notes.IndexOf(Rule, StringComparison.Ordinal);
            if (end >= 0 && notes.StartsWith("### Downloads\n\n- [", StringComparison.Ordinal))
                return notes[(end + Rule.Length)..].Trim();
        }
        return text;
    }

    [GeneratedRegex(@"^## \[(?<version>[^\]\n]+)\](?: - | )?(?<date>[^\n]*)$", RegexOptions.Multiline)]
    private static partial Regex Head();
}
