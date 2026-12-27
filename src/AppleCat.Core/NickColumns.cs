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
using System.Text;
using AppleCat.Irc.Protocol;
using AppleCat.Irc.Session;

namespace AppleCat.Core;

/// <summary>Which nicks to list.</summary>
[Flags]
public enum NickGroups
{
    None = 0,

    /// <summary>Owners and admins too.</summary>
    Ops = 1,
    Halfops = 2,
    Voices = 4,
    Normal = 8,
    All = Ops | Halfops | Voices | Normal,
}

/// <summary>One row of a list in columns: how it is shown in a font of fixed width, and how it reads.</summary>
public sealed record ColumnRow(string Shown, string Text);

/// <summary>A channel's nicks in columns, those with the highest status first, and how many of each there are.</summary>
public static class NickColumns
{
    // The brackets, the sign and the space after them.
    private const int Around = 4;

    public static ImmutableArray<ChannelMember> Sort(IEnumerable<ChannelMember> members, ServerRules rules, NickGroups groups = NickGroups.All)
    {
        ArgumentNullException.ThrowIfNull(rules);
        int Rank(ChannelMember m) => m.Status.Length > 0 && rules.StatusSymbols.IndexOf(m.Status[0], StringComparison.Ordinal) is >= 0 and var at ? at : int.MaxValue;
        return [.. members.Where(m => (GroupOf(m) & groups) != NickGroups.None).OrderBy(Rank).ThenBy(m => m.User.Nick, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// As many columns as fit in <paramref name="width"/> letters. The nicks go along the rows, so that they
    /// come in order when the rows are read.
    /// </summary>
    /// <param name="most">No more columns than this, or 0 for any number.</param>
    public static ImmutableArray<ColumnRow> Lay(ImmutableArray<ChannelMember> members, int width, int most = 0)
    {
        if (members.IsEmpty)
        {
            return [];
        }

        // None is narrower than a nick of three letters, so there is no need to try with more.
        var columns = Math.Clamp((width + 1) / (Around + 3), 1, Math.Min(most > 0 ? most : int.MaxValue, members.Length));
        int[] widths;
        while (true)
        {
            widths = [.. Enumerable.Range(0, columns).Select(c => Enumerable.Range(0, (members.Length - c + columns - 1) / columns)
                .Max(r => Math.Max(3, Length(members[(r * columns) + c].User.Nick))))];
            if (columns == 1 || widths.Sum() + (columns * Around) - 1 <= width)
            {
                break;
            }

            columns--;
        }

        return
        [
            .. members.Chunk(columns).Select(row =>
            {
                var shown = new StringBuilder();
                for (var c = 0; c < row.Length; c++)
                {
                    var nick = row[c].User.Nick;
                    shown.Append('[').Append(row[c].Status.Length > 0 ? row[c].Status[0] : ' ').Append(nick)
                        .Append(' ', widths[c] - Math.Min(widths[c], Length(nick))).Append("] ");
                }

                return new ColumnRow(shown.ToString().TrimEnd(), Text(row));
            }),
        ];
    }

    /// <summary>The nicks with their signs, one after the other.</summary>
    public static string Text(IEnumerable<ChannelMember> members) =>
        string.Join(", ", members.Select(m => (m.Status.Length > 0 ? m.Status[..1] : "") + m.User.Nick));

    /// <summary>Such as "#cats: Total of 5 nicks [1 op, 0 halfops, 1 voice, 3 normal]", with what the server has.</summary>
    public static string Summary(string channel, ImmutableArray<ChannelMember> members, ServerRules rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        int Of(char sign) => members.Count(m => m.Status.StartsWith(sign));
        var parts = new List<string>();
        foreach (var sign in rules.StatusSymbols)
        {
            // Few channels have owners and admins, so they are only told of when there are some.
            var (count, name) = (Of(sign), Wording.StatusName(sign));
            if (count > 0 || sign is '@' or '%' or '+')
            {
                parts.Add(name.Length == 1 ? $"{count} {name}" : Wording.Count(count, name, name + "s"));
            }
        }

        parts.Add($"{members.Count(m => m.Status.Length == 0).ToString(CultureInfo.CurrentCulture)} normal");
        return $"{channel}: Total of {Wording.Count(members.Length, "nick", "nicks")} [{string.Join(", ", parts)}]";
    }

    private static NickGroups GroupOf(ChannelMember member) => member.Status.Length == 0 ? NickGroups.Normal : member.Status[0] switch
    {
        '+' => NickGroups.Voices,
        '%' => NickGroups.Halfops,
        _ => NickGroups.Ops,
    };

    private static int Length(string nick) => new StringInfo(nick).LengthInTextElements;
}
