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

using AppleCat.Site;

const string Usage = """
    Usage:
      AppleCat.Site docs GUIDES-FOLDER SCRIPTING-FILE OUTPUT-FOLDER [dev]
          The front page and the guides, or with dev only the guides, for development builds.
      AppleCat.Site help GUIDES-FOLDER SCRIPTING-FILE OUTPUT-FOLDER VERSION
          The project of the Windows help file.
      AppleCat.Site catalog scripts|plugins PACKAGES-FOLDER OUTPUT-FOLDER
          The list of scripts or plugins, with a page for each.
      AppleCat.Site check SITE-FOLDER
          Whether every page of the finished site has what screen readers and keyboards need, and links that work.
    """;

try
{
    switch (args)
    {
        case ["docs", var guides, var scripting, var output, .. var rest]:
            Pages.WriteSite(Guide.ReadAll(guides, scripting, isForWeb: true), output, isDevelopment: rest is ["dev"]);
            return 0;
        case ["help", var guides, var scripting, var output, var version]:
            HelpProject.Write(Guide.ReadAll(guides, scripting, isForWeb: false), output, version);
            return 0;
        case ["catalog", "scripts" or "plugins", var packages, var output]:
            CatalogPages.Write(args[1], packages, output);
            return 0;
        case ["check", var folder]:
            var problems = PageCheck.Problems(folder);
            problems.ForEach(Console.Error.WriteLine);
            return problems.Count > 0 ? 1 : 0;
        default:
            Console.Error.WriteLine(Usage);
            return 2;
    }
}
catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}
