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

namespace AppleCat.Core;

/// <summary>A color, for any program to turn into its own kind.</summary>
public readonly record struct Rgb(byte R, byte G, byte B)
{
    public static Rgb Black => new(0, 0, 0);

    public static Rgb White => new(255, 255, 255);

    /// <summary>From a number such as 0xFF8000.</summary>
    public static Rgb From(int rgb) => new((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
}

/// <summary>Works out colors that can be read on the background they are on.</summary>
public static class ReadableColors
{
    /// <summary>What WCAG asks of ordinary text.</summary>
    public const double Enough = 4.5;

    /// <summary>What it asks of text for people who see less well.</summary>
    public const double Strong = 7;

    /// <summary>What it asks of marks and other things that aren't text.</summary>
    public const double Mark = 3;

    // In order of how different they look, also when they are small.
    private const string Shapes = "●▲■◆★▼♥♣♠✚✖◀▶○△□◇☆";

    // The colors that messages name by number, from 0 to 98.
    private static readonly int[] Numbered =
    [
        0xFFFFFF, 0x000000, 0x00007F, 0x009300, 0xFF0000, 0x7F0000, 0x9C009C, 0xFC7F00,
        0xFFFF00, 0x00FC00, 0x009393, 0x00FFFF, 0x0000FC, 0xFF00FF, 0x7F7F7F, 0xD2D2D2,
        0x470000, 0x472100, 0x474700, 0x324700, 0x004700, 0x00472C, 0x004747, 0x002747, 0x000047, 0x2E0047, 0x470047, 0x47002A,
        0x740000, 0x743A00, 0x747400, 0x517400, 0x007400, 0x007449, 0x007474, 0x004074, 0x000074, 0x4B0074, 0x740074, 0x740045,
        0xB50000, 0xB56300, 0xB5B500, 0x7DB500, 0x00B500, 0x00B571, 0x00B5B5, 0x0063B5, 0x0000B5, 0x7500B5, 0xB500B5, 0xB5006B,
        0xFF0000, 0xFF8C00, 0xFFFF00, 0xB2FF00, 0x00FF00, 0x00FFA0, 0x00FFFF, 0x008CFF, 0x0000FF, 0xA500FF, 0xFF00FF, 0xFF0098,
        0xFF5959, 0xFFB459, 0xFFFF71, 0xCFFF60, 0x6FFF6F, 0x65FFC9, 0x6DFFFF, 0x59B4FF, 0x5959FF, 0xC459FF, 0xFF66FF, 0xFF59BC,
        0xFF9C9C, 0xFFD39C, 0xFFFF9C, 0xE2FF9C, 0x9CFF9C, 0x9CFFDB, 0x9CFFFF, 0x9CD3FF, 0x9C9CFF, 0xDC9CFF, 0xFF9CFF, 0xFF94D3,
        0x000000, 0x131313, 0x282828, 0x363636, 0x4D4D4D, 0x656565, 0x818181, 0x9F9F9F, 0xBCBCBC, 0xE2E2E2, 0xFFFFFF,
    ];

    public static Rgb From(Irc.Text.TextColor color) =>
        Rgb.From(color.IsExact ? color.Value : Numbered[Math.Clamp(color.Value, 0, Numbered.Length - 1)]);

    public static double Contrast(Rgb a, Rgb b)
    {
        var (light, dark) = (Luminance(a), Luminance(b));
        return (Math.Max(light, dark) + 0.05) / (Math.Min(light, dark) + 0.05);
    }

    /// <summary>Whether text on it is best light.</summary>
    public static bool IsDark(Rgb background) => Luminance(background) <= 0.18;

    /// <summary>The same color, made darker or lighter until it can be read.</summary>
    public static Rgb On(Rgb background, Rgb color, double enough = Enough)
    {
        // On a color between light and dark, only one of the two may be far enough from it.
        var towards = IsDark(background) ? Rgb.White : Rgb.Black;
        if (Contrast(towards, background) < enough)
        {
            towards = Contrast(Rgb.White, background) > Contrast(Rgb.Black, background) ? Rgb.White : Rgb.Black;
        }

        for (var part = 0.0; part < 1; part += 0.05)
        {
            var mixed = Mix(color, towards, part);
            if (Contrast(mixed, background) >= enough)
            {
                return mixed;
            }
        }

        return towards;
    }

    /// <summary>A color for a nick, always the same one.</summary>
    public static Rgb ForNick(string nick, Rgb background, double enough = Enough) => On(background, FromHue(NumberOf(nick) % 24 * 15), enough);

    /// <summary>A shape for a nick, always the same one. It says nothing about the nick's color.</summary>
    public static char ShapeOf(string nick) => Shapes[(int)(NumberOf(nick) / 24 % (uint)Shapes.Length)];

    private static uint NumberOf(string nick)
    {
        // Not string.GetHashCode, which differs each time the program runs.
        var hash = 2166136261u;
        foreach (var c in nick.ToUpperInvariant())
        {
            hash = (hash ^ c) * 16777619;
        }

        return hash;
    }

    private static Rgb FromHue(double hue)
    {
        byte Part(double n)
        {
            var k = (n + (hue / 30)) % 12;
            return (byte)Math.Round(255 * (0.5 - (0.375 * Math.Max(-1, Math.Min(Math.Min(k - 3, 9 - k), 1)))));
        }

        return new Rgb(Part(0), Part(8), Part(4));
    }

    /// <summary>A part of the way from one color to another, from 0 to 1.</summary>
    public static Rgb Mix(Rgb from, Rgb to, double part)
    {
        byte Part(byte a, byte b) => (byte)Math.Round(a + ((b - a) * part));
        return new Rgb(Part(from.R, to.R), Part(from.G, to.G), Part(from.B, to.B));
    }

    private static double Luminance(Rgb color)
    {
        static double Part(byte value)
        {
            var part = value / 255.0;
            return part <= 0.04045 ? part / 12.92 : Math.Pow((part + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Part(color.R)) + (0.7152 * Part(color.G)) + (0.0722 * Part(color.B));
    }
}
