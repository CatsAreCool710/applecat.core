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

/// <summary>
/// A picture behind the messages. It is mixed with the background of the theme, and never so strong
/// that a message could be hard to read on it, whatever is in the picture. Pixels are four bytes
/// each: blue, green, red and alpha.
/// </summary>
public static class Backdrop
{
    /// <summary>Drawing a picture in another size can be off by this much in each part of a color.</summary>
    private const int Slack = 1;

    /// <summary>The file that was typed as the picture, or nothing for none. It can start at the user's own folder.</summary>
    public static string PathOf(string typed)
    {
        ArgumentNullException.ThrowIfNull(typed);
        return typed.Trim(' ', '"') is { Length: > 0 } path ? Uploads.PathOf(path) : "";
    }

    /// <summary>What is wrong with it, or null. Whether it is a picture shows when it is read.</summary>
    public static string? WhyNot(string typed) => PathOf(typed) is { Length: > 0 } path && !File.Exists(path) ? $"There is no file {path}" : null;

    /// <summary>
    /// The least and the most of red, green and blue anywhere in the picture. No pixel of it is
    /// darker than the first or lighter than the second.
    /// </summary>
    public static (Rgb Darkest, Rgb Lightest) RangeOf(ReadOnlySpan<byte> pixels)
    {
        byte b0 = 255, g0 = 255, r0 = 255, b1 = 0, g1 = 0, r1 = 0;
        for (var i = 0; i + 3 < pixels.Length; i += 4)
        {
            var (b, g, r) = (pixels[i], pixels[i + 1], pixels[i + 2]);
            (b0, g0, r0) = (Math.Min(b0, b), Math.Min(g0, g), Math.Min(r0, r));
            (b1, g1, r1) = (Math.Max(b1, b), Math.Max(g1, g), Math.Max(r1, r));
        }

        return pixels.Length < 4 ? (Rgb.Black, Rgb.White) : (new(r0, g0, b0), new(r1, g1, b1));
    }

    /// <summary>
    /// How much of the picture is shown, in percent: as much as is wanted, or as much as leaves
    /// messages readable. Their colors are made for the background of a selected message, the one
    /// they are hardest to read on. So they can be read on everything that isn't nearer to them than
    /// that, and no spot of the picture may be.
    /// </summary>
    public static int PercentOf(int wanted, WindowColors colors, double enough, Rgb darkest, Rgb lightest)
    {
        ArgumentNullException.ThrowIfNull(colors);
        static double Light(Rgb color) => ReadableColors.Contrast(color, Rgb.Black);
        var (back, selected) = (colors.Back, colors.Selected);

        // On a few colors in the middle, both light and dark text can be read.
        var hasLightText = ReadableColors.IsDark(selected) || ReadableColors.Contrast(Rgb.White, selected) >= enough;
        var hasDarkText = !ReadableColors.IsDark(selected) || ReadableColors.Contrast(Rgb.Black, selected) >= enough;
        var most = hasLightText ? Math.Max(Light(back), Light(selected)) : double.MaxValue;
        var least = hasDarkText ? Math.Min(Light(back), Light(selected)) : 0;

        // Where the picture is transparent, the background shows.
        static Rgb Each(Rgb a, Rgb b, Func<byte, byte, byte> which) => new(which(a.R, b.R), which(a.G, b.G), which(a.B, b.B));
        var (dark, light) = (Each(darkest, back, Math.Min), Each(lightest, back, Math.Max));
        static Rgb Off(Rgb color, int by) => new((byte)Math.Clamp(color.R + by, 0, 255), (byte)Math.Clamp(color.G + by, 0, 255), (byte)Math.Clamp(color.B + by, 0, 255));
        for (var percent = Math.Clamp(wanted, 0, 100); percent > 0; percent--)
        {
            if (Light(Off(ReadableColors.Mix(back, dark, percent / 100.0), -Slack)) >= least && Light(Off(ReadableColors.Mix(back, light, percent / 100.0), Slack)) <= most)
            {
                return percent;
            }
        }

        return 0;
    }

    /// <summary>Mixes the picture with the background. Nothing in it is transparent after that.</summary>
    public static void Mix(Span<byte> pixels, Rgb back, int percent)
    {
        // Nearly all pixels are opaque, so what comes of each value is worked out once.
        Span<byte> known = stackalloc byte[3 * 256];
        static byte Part(byte back, int value, double part) => (byte)Math.Round(back + ((value - back) * part));
        for (var value = 0; value < 256; value++)
        {
            known[value] = Part(back.B, value, percent / 100.0);
            known[256 + value] = Part(back.G, value, percent / 100.0);
            known[512 + value] = Part(back.R, value, percent / 100.0);
        }

        for (var i = 0; i + 3 < pixels.Length; i += 4)
        {
            if (pixels[i + 3] == 255)
            {
                (pixels[i], pixels[i + 1], pixels[i + 2]) = (known[pixels[i]], known[256 + pixels[i + 1]], known[512 + pixels[i + 2]]);
                continue;
            }

            var part = percent / 100.0 * pixels[i + 3] / 255;
            (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (Part(back.B, pixels[i], part), Part(back.G, pixels[i + 1], part), Part(back.R, pixels[i + 2], part), 255);
        }
    }
}
