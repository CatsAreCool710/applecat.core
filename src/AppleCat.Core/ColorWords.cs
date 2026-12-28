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

/// <summary>Says what a color looks like, for those who can't see it or don't know it by its number.</summary>
public static class ColorWords
{
    // Where each hue ends, in degrees.
    private static readonly (double End, string Name)[] Hues =
        [(14, "red"), (42, "orange"), (68, "yellow"), (90, "yellow green"), (155, "green"), (185, "teal"), (202, "sky blue"), (252, "blue"), (292, "purple"), (320, "magenta"), (346, "pink"), (361, "red")];

    /// <summary>"dark purple", "nearly white" or "light grayish blue".</summary>
    public static string Of(Rgb color)
    {
        double max = Math.Max(color.R, Math.Max(color.G, color.B)), min = Math.Min(color.R, Math.Min(color.G, color.B));
        var (light, colorful) = ((max + min) / 510, (max - min) / 255);
        if (colorful < 0.05 || (light is < 0.06 or > 0.97 && colorful < 0.1))
        {
            return light switch
            {
                0 => "black",
                1 => "white",
                < 0.1 => "nearly black",
                > 0.93 => "nearly white",
                < 0.25 => "very dark gray",
                < 0.42 => "dark gray",
                < 0.62 => "gray",
                < 0.8 => "light gray",
                _ => "very light gray",
            };
        }

        double r = color.R, g = color.G, b = color.B;
        var hue = 60 * (max == r ? (g - b) / (max - min) : max == g ? 2 + ((b - r) / (max - min)) : 4 + ((r - g) / (max - min)));
        hue = hue < 0 ? hue + 360 : hue;
        var name = Hues.First(h => hue < h.End).Name;

        // Light red is called pink, and dark orange brown.
        name = name switch
        {
            "red" when light > 0.72 => "pink",
            "orange" when light < 0.4 => "brown",
            _ => name,
        };
        var depth = light switch { < 0.18 => "very dark ", < 0.36 => "dark ", < 0.64 => "", < 0.84 => "light ", _ => "very light " };
        var strength = colorful / (1 - Math.Abs((2 * light) - 1)) < 0.25 ? "grayish " : "";
        return depth + strength + name;
    }

    /// <summary>"7.2 to 1", how much a text stands out on what it is on.</summary>
    public static string Contrast(Rgb text, Rgb background) => $"{Math.Floor(ReadableColors.Contrast(text, background) * 10) / 10:0.#} to 1";
}
