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

using System.Buffers;
using System.Globalization;
using System.Runtime.InteropServices;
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
    private bool _started;
    private Encoding? _wide;

    /// <summary>What is whole now.</summary>
    public IEnumerable<string> Add(ReadOnlyMemory<byte> bytes)
    {
        for (var i = 0; i < bytes.Length; i++)
        {
            if (_started)
            {
                if (Put(bytes.Span[i]) is { } line)
                {
                    yield return line;
                }

                continue;
            }

            _begun.Add(bytes.Span[i]);
            _started = Start();
            if (_started && _begun.Count > 0)
            {
                // Even the first few bytes can have a whole line.
                var first = _begun.ToArray();
                _begun.Clear();
                foreach (var one in first)
                {
                    if (Put(one) is { } line)
                    {
                        yield return line;
                    }
                }
            }
        }
    }

    private string? Put(byte one)
    {
        _begun.Add(one);
        if (EndsLine())
        {
            var width = _wide is null ? 1 : 2;
            _begun.RemoveRange(_begun.Count - width, width);
            return Take(_begun.Count);
        }

        return _begun.Count >= Longest ? Take(Whole()) : null;
    }

    /// <summary>A mark at the start, or a zero in every other byte, tells how the program writes.</summary>
    private bool Start()
    {
        switch (_begun)
        {
            case [0xff, 0xfe]:
                _wide = Encoding.Unicode;
                break;
            case [0xfe, 0xff]:
                _wide = Encoding.BigEndianUnicode;
                break;
            case [0xef, 0xbb, 0xbf]:
                break;
            case [_, 0, _, 0]:
                _wide = Encoding.Unicode;
                return true;
            case [0, _, 0, _]:
                _wide = Encoding.BigEndianUnicode;
                return true;
            default:
                return _begun.Count >= 4 || (_begun.Count >= 2 && _begun.Contains((byte)'\n') && !_begun.Contains(0));
        }

        _begun.Clear();
        return true;
    }

    private bool EndsLine() => _wide is null ? _begun[^1] == '\n'
        : _begun.Count % 2 == 0 && (_wide == Encoding.Unicode ? _begun is [.., 10, 0] : _begun is [.., 0, 10]);

    /// <summary>Leave an unfinished letter at the start of the next piece.</summary>
    private int Whole()
    {
        if (_wide is not null)
        {
            // The first half of a surrogate pair.
            return _begun[_wide == Encoding.Unicode ? ^1 : ^2] is >= 0xd8 and <= 0xdb ? Longest - 2 : Longest;
        }

        var bytes = CollectionsMarshal.AsSpan(_begun);
        var start = Longest - 1;
        while (start > Longest - 4 && bytes[start] is >= 0x80 and <= 0xbf)
        {
            start--;
        }

        return Rune.DecodeFromUtf8(bytes[start..], out _, out _) == OperationStatus.NeedMoreData ? start : Longest;
    }

    /// <summary>The last line, when nothing ended it.</summary>
    public string? End() => _begun.Count == 0 ? null : Take(_begun.Count);

    private string Take(int count)
    {
        var bytes = CollectionsMarshal.AsSpan(_begun)[..count];
        var encoding = _wide ?? (System.Text.Unicode.Utf8.IsValid(bytes) ? Encoding.UTF8 : _old);
        var text = encoding.GetString(bytes);
        _begun.RemoveRange(0, count);
        return Clean(text);
    }

    /// <summary>What a terminal would show of a line in the end: without colors, and only what was written over the rest.</summary>
    internal static string Clean(string text)
    {
        text = Escapes().Replace(text, "").Replace("\t", "  ", StringComparison.Ordinal);
        text = string.Concat(text.Where(c => c == '\r' || !char.IsControl(c))).TrimEnd('\r');
        return text[(text.LastIndexOf('\r') + 1)..].TrimEnd();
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
