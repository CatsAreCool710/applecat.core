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

using AppleCat.Core;

namespace AppleCat.Core.Tests;

/// <summary>The fonts that come with AppleCat.</summary>
public sealed class OwnFontTests
{
    [Fact]
    public void They_are_chosen_however_they_are_typed() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Assert.True(await Commands.TypedAsync(t.App, t.App.Current!, "/set font opendyslexic"));
        Assert.True(await Commands.TypedAsync(t.App, t.App.Current!, "/set window_font ATKINSON hyperlegible"));
        Assert.Equal((OwnFonts.Dyslexia, OwnFonts.LowVision), (t.App.Preferences.Font, t.App.Preferences.WindowFont));
        Assert.True(await Commands.TypedAsync(t.App, t.App.Current!, "/set font Verdana"));
        Assert.Equal("Verdana", t.App.Preferences.Font);
    });

    [Fact]
    public void Each_has_its_files_and_its_license() => Assert.All(OwnFonts.All, name =>
    {
        var files = OwnFonts.FilesOf(name)!;
        var folder = Path.Combine(Path.GetDirectoryName(Here())!, "../../src/AppleCat.Core/Fonts", files.Folder);
        Assert.Equal(files.All.Append("OFL.txt").Order(StringComparer.Ordinal), Directory.GetFiles(folder).Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal));
        Assert.Null(OwnFonts.FilesOf("Verdana"));
    });

    private static string Here([System.Runtime.CompilerServices.CallerFilePath] string file = "") => file;
}
