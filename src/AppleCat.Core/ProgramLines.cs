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
using System.Text;
using System.Text.RegularExpressions;
using AppleCat.Irc.Text;

namespace AppleCat.Core;

/// <summary>Makes lines of text from what a program writes, however it cuts that up.</summary>
internal sealed partial class ProgramLines
{
    /// <summary>Longer than anyone reads. The rest goes on as a line of its own.</summary>
    private const int Longest = 4000;

    private static readonly Encoding _old = Old();
    private readonly List<byte> _begun = [];

    /// <summary>What is whole now.</summary>
    public IEnumerable<string> Add(ReadOnlyMemory<byte> bytes)
    {
        for (var i = 0; i < bytes.Length; i++)
        {
            var one = bytes.Span[i];
            if (one != (byte)'\n')
            {
                _begun.Add(one);
            }

            if (one == (byte)'\n' || _begun.Count >= Longest)
            {
                yield return Take();
            }
        }
    }

    /// <summary>The last line, when nothing ended it.</summary>
    public string? End() => _begun.Count == 0 ? null : Take();

    private string Take()
    {
        var text = TextEncodings.Decode([.. _begun], _old);
        _begun.Clear();
        return Clean(text);
    }

    /// <summary>What a terminal would show of a line in the end: without colors, and only what was written over the rest.</summary>
    internal static string Clean(string text)
    {
        text = Escapes().Replace(text, "").TrimEnd('\r');
        text = text[(text.LastIndexOf('\r') + 1)..].Replace("\t", "  ", StringComparison.Ordinal);
        return string.Concat(text.Where(c => !char.IsControl(c))).TrimEnd();
    }

    /// <summary>What programs on Windows write in when they don't know UTF-8.</summary>
    private static Encoding Old()
    {
        if (OperatingSystem.IsWindows() && CodePagesEncodingProvider.Instance.GetEncoding(CultureInfo.InstalledUICulture.TextInfo.OEMCodePage) is { } old)
        {
            return old;
        }

        return TextEncodings.Western;
    }

    // Colors and moving about, titles, and the short ones.
    [GeneratedRegex(@"\x1b(?:\[[0-?]*[ -/]*[@-~]|\][^\x07\x1b]*(?:\x07|\x1b\\)|[ -/]*[0-~])")]
    private static partial Regex Escapes();
}
