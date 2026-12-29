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

/// <summary>Deleting everything of AppleCat's, and nothing else.</summary>
public sealed class OwnDataTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("applecat-test-").FullName;

    private void Write(params string[] files)
    {
        foreach (var file in files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(_folder, file))!);
            File.WriteAllText(Path.Combine(_folder, file), "x");
        }
    }

    [Fact]
    public void Everything_of_its_own_goes_and_the_empty_folder_too()
    {
        Write("settings.json", "settings.json.old", "history.db", "history.db-wal", "secrets.json", "errors.log.old", "loading.txt", "restore.0123456789abcdef0123456789abcdef.new/settings.json", "scripts/a.js", "plugins/A/A.dll", "themes/b/c.wav");
        Assert.Empty(OwnData.Delete(_folder));
        Assert.False(Directory.Exists(_folder));
    }

    [Fact]
    public void What_the_user_put_there_stays()
    {
        Write("settings.json", "my notes.txt", "pictures/cat.png");
        Assert.Empty(OwnData.Delete(_folder));
        Assert.Equal(["my notes.txt", "pictures"], Directory.EnumerateFileSystemEntries(_folder).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Another_folder_is_left_alone()
    {
        Write("scripts/a.js", "words.lex");
        OwnData.Delete(_folder);
        OwnData.Delete("");
        OwnData.Delete("scripts");
        Assert.True(File.Exists(Path.Combine(_folder, "scripts", "a.js")));
        Assert.True(File.Exists(Path.Combine(_folder, "words.lex")));
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }
}
