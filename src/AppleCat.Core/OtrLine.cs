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

using System.Buffers.Binary;
using System.Globalization;
using System.Text.RegularExpressions;

namespace AppleCat.Core;

/// <summary>What a line of Off-the-Record is for.</summary>
internal enum OtrLineKind
{
    /// <summary>Someone wants to start.</summary>
    Request,

    /// <summary>The first answer to that. It is for any program of whoever asked, as nobody knows their numbers yet.</summary>
    Answer,

    /// <summary>A later step of starting, which only makes sense to who began it.</summary>
    KeyExchange,

    /// <summary>Something that was said.</summary>
    Data,
    Error,

    /// <summary>A piece of a long line that isn't its first, so it doesn't show what the line is.</summary>
    Piece,
}

/// <summary>
/// What the outside of a line of Off-the-Record says: what it is for, and between which programs.
/// What is in it is only for libotr. Programs have a number since version 3, and 0 is for any.
/// </summary>
/// <param name="Kind">What it is for.</param>
/// <param name="From">The number of the program that sent it.</param>
/// <param name="To">The number of the one that it is meant for.</param>
/// <param name="IsLast">Nothing of the same line comes after it.</param>
/// <param name="IsUnimportant">Whoever can't read it needn't be told, as nobody typed it.</param>
internal readonly partial record struct OtrLine(OtrLineKind Kind, uint From, uint To, bool IsLast, bool IsUnimportant)
{
    /// <summary>As many letters as the outside of a line takes.</summary>
    private const int Outside = 16;

    /// <summary>Null for ordinary text, also for one that only begins like such a line.</summary>
    public static OtrLine? Read(string text)
    {
        if (!text.StartsWith("?OTR", StringComparison.Ordinal))
        {
            return null;
        }

        if (text.StartsWith("?OTR Error:", StringComparison.Ordinal))
        {
            return new OtrLine(OtrLineKind.Error, 0, 0, IsLast: true, IsUnimportant: false);
        }

        if (RequestShape().IsMatch(text))
        {
            return new OtrLine(OtrLineKind.Request, 0, 0, IsLast: true, IsUnimportant: false);
        }

        if (PieceShape().Match(text) is { Success: true } piece)
        {
            uint Number(string name, NumberStyles style = NumberStyles.None) => uint.TryParse(piece.Groups[name].ValueSpan, style, CultureInfo.InvariantCulture, out var number) ? number : 0;
            var at = Number("at");
            var whole = at == 1 ? ReadWhole(text[piece.Length..]) : null;
            return new OtrLine(whole?.Kind ?? OtrLineKind.Piece, Number("from", NumberStyles.AllowHexSpecifier), Number("to", NumberStyles.AllowHexSpecifier), at == Number("of"), whole?.IsUnimportant == true);
        }

        return ReadWhole(text);
    }

    private static OtrLine? ReadWhole(string text)
    {
        if (!WholeShape().IsMatch(text))
        {
            return null;
        }

        // The version, what it is, and since version 3 the two numbers. What was said has a byte of marks after that.
        var letters = text["?OTR:".Length..];
        letters = letters[..(Math.Min(letters.Length, Outside) / 4 * 4)];
        Span<byte> outside = stackalloc byte[Outside / 4 * 3];
        if (!Convert.TryFromBase64String(letters, outside, out var length) || length < 3)
        {
            return new OtrLine(OtrLineKind.Data, 0, 0, IsLast: true, IsUnimportant: false);
        }

        var hasNumbers = outside[1] >= 3 && length == outside.Length;
        var marks = outside[1] >= 3 ? 11 : 3;
        var kind = outside[2] switch
        {
            0x02 => OtrLineKind.Answer,
            0x03 => OtrLineKind.Data,
            _ => OtrLineKind.KeyExchange,
        };
        return new OtrLine(kind, hasNumbers ? BinaryPrimitives.ReadUInt32BigEndian(outside[3..]) : 0, hasNumbers ? BinaryPrimitives.ReadUInt32BigEndian(outside[7..]) : 0,
            IsLast: true, IsUnimportant: kind == OtrLineKind.Data && outside[1] >= 2 && length > marks && (outside[marks] & 1) != 0);
    }

    /// <summary>With the versions that they take, or as the first version had it.</summary>
    [GeneratedRegex(@"^\?OTR(\?|\??v[0-9x]{0,20}\?)", RegexOptions.CultureInvariant)]
    private static partial Regex RequestShape();

    [GeneratedRegex(@"^\?OTR(\|(?<from>[0-9A-Fa-f]{1,8})\|(?<to>[0-9A-Fa-f]{1,8}))?,(?<at>[0-9]{1,5}),(?<of>[0-9]{1,5}),", RegexOptions.CultureInvariant)]
    private static partial Regex PieceShape();

    // The first letters are the version, of which there have been four.
    [GeneratedRegex(@"^\?OTR:AA[EIMQ][A-Za-z0-9+/]", RegexOptions.CultureInvariant)]
    private static partial Regex WholeShape();
}
