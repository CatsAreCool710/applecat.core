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

/// <summary>The files of a font, in the folder Fonts. For programs that need each by itself, such as for a web page.</summary>
/// <param name="Folder">The folder in Fonts, which has the license too, as OFL.txt.</param>
/// <param name="Regular">The file for ordinary text.</param>
/// <param name="Bold">The file for bold text.</param>
/// <param name="Italic">The file for italic text.</param>
/// <param name="BoldItalic">The file for text that is both.</param>
public sealed record OwnFontFiles(string Folder, string Regular, string Bold, string Italic, string BoldItalic)
{
    /// <summary>All four, by name only.</summary>
    public IReadOnlyList<string> All => [Regular, Bold, Italic, BoldItalic];
}

/// <summary>
/// The fonts that come with AppleCat, so that they can be chosen without installing anything. Their
/// files are in the folder Fonts, each with its license. Each program with windows copies them itself.
/// </summary>
public static class OwnFonts
{
    /// <summary>Made for people with low vision, with letters that are hard to mistake for each other.</summary>
    public const string LowVision = "Atkinson Hyperlegible";

    /// <summary>Made for people with dyslexia, with letters that are heavier at the bottom.</summary>
    public const string Dyslexia = "OpenDyslexic";

    /// <summary>The names of all of them.</summary>
    public static IReadOnlyList<string> All { get; } = [LowVision, Dyslexia];

    /// <summary>One of them as it is written, however it was typed, or null for any other font.</summary>
    public static string? Find(string? name) => All.FirstOrDefault(f => f.Equals(name?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The files of one of them, or null for any other font.</summary>
    public static OwnFontFiles? FilesOf(string? name) => Find(name) switch
    {
        LowVision => new("AtkinsonHyperlegible", "atkinson_hyperlegible_regular.ttf", "atkinson_hyperlegible_bold.ttf", "atkinson_hyperlegible_italic.ttf", "atkinson_hyperlegible_bold_italic.ttf"),
        Dyslexia => new("OpenDyslexic", "OpenDyslexic-Regular.otf", "OpenDyslexic-Bold.otf", "OpenDyslexic-Italic.otf", "OpenDyslexic-Bold-Italic.otf"),
        _ => null,
    };
}
