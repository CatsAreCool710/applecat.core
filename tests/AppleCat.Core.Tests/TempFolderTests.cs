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

namespace AppleCat.Core.Tests;

public sealed class TempFolderTests
{
    [Fact]
    public void Each_app_has_its_own_folder_only_as_long_as_it_needs_it() => OneThread.Run(async () =>
    {
        await using var other = new TestApp();
        string folder;
        await using (var t = new TestApp())
        {
            folder = t.App.DataFolder;
            Assert.NotEqual(other.App.DataFolder, folder);
            Assert.False(Directory.Exists(folder));
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "saved.txt"), "only here");
            Assert.False(Directory.Exists(other.App.DataFolder));
        }

        Assert.False(Directory.Exists(folder));
    });

    [Fact]
    public void A_folder_given_to_an_app_stays_for_the_next_one() => OneThread.Run(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("applecat-given-");
        try
        {
            await using (var t = new TestApp(folder: folder.FullName))
            {
                File.WriteAllText(Path.Combine(t.App.DataFolder, "saved.txt"), "kept");
            }

            Assert.Equal("kept", File.ReadAllText(Path.Combine(folder.FullName, "saved.txt")));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    });
}
