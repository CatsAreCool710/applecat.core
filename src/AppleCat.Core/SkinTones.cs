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

using System.Text;

namespace AppleCat.Core;

/// <summary>The skin tone of the emoji that the user writes.</summary>
public enum SkinTone
{
    /// <summary>The yellow of the emoji themselves.</summary>
    None,
    Light,
    MediumLight,
    Medium,
    MediumDark,
    Dark,
}

/// <summary>Gives emoji a skin tone, those that have one.</summary>
public static class SkinTones
{
    private const int Joiner = 0x200D;
    private const int Handshake = 0x1F91D;
    private const int Family = 0x1F46A;

    /// <summary>Unicode's emoji that a tone can follow (Emoji_Modifier_Base).</summary>
    private static readonly (int First, int Last)[] Bases =
    [
        (0x261D, 0x261D), (0x26F9, 0x26F9), (0x270A, 0x270D), (0x1F385, 0x1F385), (0x1F3C2, 0x1F3C4), (0x1F3C7, 0x1F3C7), (0x1F3CA, 0x1F3CC),
        (0x1F442, 0x1F443), (0x1F446, 0x1F450), (0x1F466, 0x1F478), (0x1F47C, 0x1F47C), (0x1F481, 0x1F483), (0x1F485, 0x1F487), (0x1F48F, 0x1F48F),
        (0x1F491, 0x1F491), (0x1F4AA, 0x1F4AA), (0x1F574, 0x1F575), (0x1F57A, 0x1F57A), (0x1F590, 0x1F590), (0x1F595, 0x1F596), (0x1F645, 0x1F647),
        (0x1F64B, 0x1F64F), (0x1F6A3, 0x1F6A3), (0x1F6B4, 0x1F6B6), (0x1F6C0, 0x1F6C0), (0x1F6CC, 0x1F6CC), (0x1F90C, 0x1F90C), (0x1F90F, 0x1F90F),
        (0x1F918, 0x1F91F), (0x1F926, 0x1F926), (0x1F930, 0x1F939), (0x1F93C, 0x1F93E), (0x1F977, 0x1F977), (0x1F9B5, 0x1F9B6), (0x1F9B8, 0x1F9B9),
        (0x1F9BB, 0x1F9BB), (0x1F9CD, 0x1F9CF), (0x1F9D1, 0x1F9DD), (0x1FAC3, 0x1FAC5), (0x1FAF0, 0x1FAFA),
    ];

    /// <summary>What it is called, for people who don't see it.</summary>
    public static string NameOf(SkinTone tone) => tone switch
    {
        SkinTone.Light => "Light",
        SkinTone.MediumLight => "Medium-light",
        SkinTone.Medium => "Medium",
        SkinTone.MediumDark => "Medium-dark",
        SkinTone.Dark => "Dark",
        _ => "None",
    };

    /// <summary>The emoji in that tone, or as it is when there is none for it.</summary>
    public static string Apply(string emoji, SkinTone tone)
    {
        ArgumentNullException.ThrowIfNull(emoji);
        var runes = emoji.EnumerateRunes().Select(r => r.Value).ToList();

        // Families have no tones: there would be too many of them.
        if (tone == SkinTone.None || runes.Contains(Family) || (runes.Contains(Joiner) && runes.Exists(r => r is 0x1F466 or 0x1F467 or 0x1F9D2)))
        {
            return emoji;
        }

        var made = new StringBuilder();
        var isStart = true;
        for (var i = 0; i < runes.Count; i++)
        {
            made.Append(new Rune(runes[i]));
            if (isStart && Bases.Any(b => runes[i] >= b.First && runes[i] <= b.Last) && !(runes[i] == Handshake && runes.Contains(Joiner)))
            {
                made.Append(new Rune(0x1F3FB + (int)tone - 1));
                i += i + 1 < runes.Count && runes[i + 1] is 0xFE0F or >= 0x1F3FB and <= 0x1F3FF ? 1 : 0;
            }

            isStart = i < runes.Count && runes[i] == Joiner;
        }

        return made.ToString();
    }
}
