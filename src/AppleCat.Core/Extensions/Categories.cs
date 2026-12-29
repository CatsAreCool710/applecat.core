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

namespace AppleCat.Core.Extensions;

/// <summary>What scripts and plugins are for, so that people find those that they want. Each has one, which is its group.</summary>
public static class Categories
{
    /// <summary>The category of libraries, which come along by themselves.</summary>
    public const string Libraries = "For script writers";

    /// <summary>All of them, in the order that lists have.</summary>
    public static ImmutableArray<string> All { get; } =
    [
        "Channel games", "Games for yourself", "Fun", "Text and faces", "Channel tools", "People", "Look things up", "Notes and reminders", "Writing and sending",
        "Music and computer", Libraries,
    ];

    /// <summary>Where it comes in a list. One with another category, or none, is after the rest.</summary>
    public static int RankOf(string category) => All.IndexOf(category) is >= 0 and var at ? at : All.Length;

    /// <summary>How it is typed: channel_games for Channel games.</summary>
    public static string TypedAs(string category)
    {
        ArgumentNullException.ThrowIfNull(category);
        return category.ToLowerInvariant().Replace(' ', '_');
    }

    /// <summary>Those that were meant: games is both kinds of games, and channel_games only one.</summary>
    public static IReadOnlyList<string> Find(string typed)
    {
        ArgumentNullException.ThrowIfNull(typed);
        var wanted = TypedAs(typed.Trim().Trim('"'));
        return All.FirstOrDefault(c => TypedAs(c) == wanted) is { } one ? [one] : wanted.Length == 0 ? [] : [.. All.Where(c => TypedAs(c).Contains(wanted, StringComparison.Ordinal))];
    }

    /// <summary>
    /// Whether it belongs in a list of what one can get. A library comes with the scripts that need it, so it is only there
    /// for whoever asks for it: by its category, by its name, or since there is an update.
    /// </summary>
    public static bool IsListed(ExtensionInfo info, string? category, string text, bool isUpdate = false)
    {
        ArgumentNullException.ThrowIfNull(info);
        ArgumentNullException.ThrowIfNull(text);
        bool Has(string where) => where.Contains(text, StringComparison.CurrentCultureIgnoreCase);
        return (category is null || info.Group == category) && (Has(info.Name) || Has(info.About) || Has(info.Group))
            && (!info.IsLibrary || isUpdate || category == Libraries || (text.Length > 0 && Has(info.Name)));
    }
}
