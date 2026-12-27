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

using System.Text.Json;
using AppleCat.Core.Extensions;

if (args.Length < 2)
{
    Console.Error.WriteLine("Usage: AppleCat.Pack OUTPUT-FOLDER SCRIPT-OR-PLUGIN-FOLDER...");
    return 2;
}

Directory.CreateDirectory(args[0]);
var failed = 0;
foreach (var what in args[1..])
{
    try
    {
        var package = Directory.Exists(what) ? ExtensionPackage.OfPlugin(what) : ExtensionPackage.OfScript(what);
        var info = package.Info;

        // Whoever is asked to install it should know all of this.
        if (new[] { info.Version, info.About, info.Author, info.License }.Any(string.IsNullOrEmpty))
        {
            throw new InvalidDataException("It has to say its version, what it does, its author and its license.");
        }

        var file = Path.Combine(args[0], info.Name + ExtensionPackage.Ending);
        package.Save(file);
        Console.WriteLine($"{Path.GetFileName(file)}: {info.Version}");
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
    {
        Console.Error.WriteLine($"{what}: {e.Message}");
        failed = 1;
    }
}

return failed;
