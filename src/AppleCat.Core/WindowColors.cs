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

namespace AppleCat.Core;

/// <summary>The colors of a program's windows, apart from what is in messages.</summary>
/// <param name="Selected">Behind what is selected.</param>
/// <param name="Line">Borders, and lines between things.</param>
/// <param name="Mention">Behind messages that mention the user.</param>
/// <param name="Shade">Behind every other message, when those are shaded.</param>
public sealed record WindowColors(bool IsDark, Rgb Back, Rgb Text, Rgb Dim, Rgb Selected, Rgb Line, Rgb Accent, Rgb AccentText, Rgb Mention, Rgb Shade)
{
    /// <summary>The row on which ordinary text is hardest to read. Found words have their own text color.</summary>
    public Rgb Hardest => HardestFor(Text);

    internal Rgb HardestFor(Rgb text) => HardestOf(text, Back, Selected, Shade, Mention);

    private static Rgb HardestOf(Rgb text, params ReadOnlySpan<Rgb> backgrounds)
    {
        var least = double.MaxValue;
        var hardest = backgrounds[0];
        foreach (var back in backgrounds)
        {
            var contrast = ReadableColors.Contrast(back, text);
            if (contrast < least)
            {
                (hardest, least) = (back, contrast);
            }
        }

        return hardest;
    }

    /// <summary>Behind words that were found.</summary>
    public Rgb Found { get; init; } = Rgb.From(0xFFA733);

    /// <summary>Those words, whatever color they have otherwise.</summary>
    public Rgb FoundText => ReadableColors.On(Found, Text, ReadableColors.Strong);

    public static WindowColors Light { get; } = Make(false, 0xFFFFFF, 0x1A1A1A, 0x595959, 0xCCE4F7, 0x8A8A8A, 0x0B5CAD, 0xFFFFFF, 0xFFF3C4, 0xF2F2F2);

    public static WindowColors Dark { get; } = Make(true, 0x1E1E1E, 0xF2F2F2, 0xCACACA, 0x264F78, 0x808080, 0x6CB8FF, 0x101010, 0x4A3F12, 0x2B2B2B) with { Found = Rgb.From(0xFFD24D) };

    /// <summary>Everything at 7 to 1 or more, and lines and marks that stand out.</summary>
    public static WindowColors StrongLight { get; } = Make(false, 0xFFFFFF, 0x000000, 0x000000, 0xFFE680, 0x000000, 0x003A75, 0xFFFFFF, 0xFFF3C4, 0xF2F2F2);

    public static WindowColors StrongDark { get; } = Make(true, 0x000000, 0xFFFFFF, 0xFFFFFF, 0x003A75, 0xFFFFFF, 0xFFE14D, 0x000000, 0x332900, 0x141414) with { Found = Rgb.From(0xFFD24D) };

    /// <summary>
    /// The colors that the user has, from their own, their color theme, and the usual ones for what neither has.
    /// Text can always be read on what it is on, whatever was chosen.
    /// </summary>
    /// <param name="isSystemDark">What the system uses, for those who go by that.</param>
    public static WindowColors Of(Preferences preferences, bool isSystemDark)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        Rgb? Own(string name) => ChatColors.OwnOf(preferences, name);

        var own = Own("background");
        var isDark = own is { } chosen ? ReadableColors.IsDark(chosen)
            : preferences.ColorTheme?.IsDark ?? (preferences.Theme == ThemeChoice.Dark || (preferences.Theme == ThemeChoice.System && isSystemDark));
        var usual = (isDark, preferences.HasHighContrast) switch { (true, true) => StrongDark, (true, _) => Dark, (_, true) => StrongLight, _ => Light };
        var enough = preferences.HasHighContrast ? ReadableColors.Strong : ReadableColors.Enough;
        var back = own ?? usual.Back;
        var accent = ReadableColors.On(back, Own("accent") ?? usual.Accent, enough);
        var plain = Own("window_text") ?? Own("text") ?? usual.Text;

        // What goes with the usual background may not go with another.
        Rgb Behind(string name, Rgb its, Rgb towards, double part) => Own(name) ?? (own is null ? its : ReadableColors.Mix(back, towards, part));

        // An accent color of its own is in the selection too, but strong contrast has colors that were made for it.
        var selected = own is null && !preferences.HasHighContrast && Own("accent") is not null && Own("selected") is null
            ? ReadableColors.Mix(back, accent, 0.25) : Behind("selected", usual.Selected, accent, 0.3);

        // No text can be read on both a light and a dark color, so the selection comes closer to the background until some can.
        var onBack = ReadableColors.On(back, plain, enough);
        var isFound = false;
        for (var (nearer, i) = (selected, 0); i < 20; nearer = ReadableColors.Mix(nearer, back, 0.15), i++)
        {
            var onBoth = ReadableColors.On(nearer, onBack, enough);
            if (ReadableColors.Contrast(back, onBoth) >= enough && ReadableColors.Contrast(nearer, onBoth) >= enough)
            {
                (selected, isFound) = (nearer, true);
                break;
            }
        }

        if (!isFound)
        {
            // On a color between light and dark, text is barely far enough from it. A selection on its other side is farther still.
            selected = ReadableColors.Mix(back, ReadableColors.Contrast(onBack, Rgb.White) < ReadableColors.Contrast(onBack, Rgb.Black) ? Rgb.Black : Rgb.White, 0.25);
        }

        // Text is on both, so it has to be read on the one that is harder.
        var text = isFound ? ReadableColors.On(selected, onBack, enough) : onBack;

        // The user's own colors behind messages give way when nobody could read those.
        Rgb UnderText(Rgb its)
        {
            for (var i = 0; i < 40 && ReadableColors.Contrast(its, text) < enough; i++)
            {
                its = ReadableColors.Mix(its, back, 0.1);
            }

            return ReadableColors.Contrast(its, text) < enough ? back : its;
        }

        var mention = UnderText(Behind("mention_background", usual.Mention, Rgb.From(0xFFC800), 0.2));
        var shade = UnderText(Behind("shade", usual.Shade, text, 0.06));
        var hardest = HardestOf(text, back, selected, shade, mention);
        Rgb Across(Rgb color, double contrast)
        {
            var made = ReadableColors.On(hardest, ReadableColors.On(back, color, contrast), contrast);
            // Both black and white can be read on gray, but not on the same rows beside it.
            return ReadableColors.Contrast(HardestOf(made, back, selected, shade, mention), made) >= contrast ? made : text;
        }

        var dim = preferences.HasFullContrast ? text : Across(own is null ? usual.Dim : ReadableColors.Mix(text, back, 0.25), enough);
        var line = Across(Behind("lines", usual.Line, text, 0.5), ReadableColors.Mark);
        accent = Across(accent, ReadableColors.Mark);
        return new(isDark, back, text, dim, selected, line, accent, ReadableColors.On(accent, usual.AccentText, enough), mention, shade)
        {
            Found = Own("found") ?? usual.Found,
        };
    }

    private static WindowColors Make(bool isDark, params int[] c) =>
        new(isDark, Rgb.From(c[0]), Rgb.From(c[1]), Rgb.From(c[2]), Rgb.From(c[3]), Rgb.From(c[4]), Rgb.From(c[5]), Rgb.From(c[6]), Rgb.From(c[7]), Rgb.From(c[8]));
}
