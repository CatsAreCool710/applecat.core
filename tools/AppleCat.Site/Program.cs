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
using AppleCat.Site;

const string Usage = """
    Usage:
      AppleCat.Site docs SCRIPTING-FILE DIFFERENCES-FILE OUTPUT-FOLDER VERSION=GUIDES-FOLDER...
          The front page, and a section for each version of AppleCat: windows, mac, linux, terminal and mac-terminal.
          VERSION-dev has the guides for its development builds, which are the only ones until it has a release.
      AppleCat.Site help GUIDES-FOLDER SCRIPTING-FILE OUTPUT-FOLDER VERSION
          The project of the Windows help file.
      AppleCat.Site catalog scripts|plugins PACKAGES-FOLDER OUTPUT-FOLDER
          The list of scripts or plugins, with a page for each.
      AppleCat.Site contents SITE-FOLDER
          All pages by section, once the guides and both catalogs are in place.
      AppleCat.Site check SITE-FOLDER
          Whether every page of the finished site has what screen readers and keyboards need, and links that work.
    """;

try
{
    switch (args)
    {
        case ["docs", var scripting, var differences, var output, .. { Length: > 0 } folders]:
            GuidePages.Write(scripting, differences, output, folders.Select(f => f.Split('=', 2)).ToDictionary(f => f[0], f => f.ElementAtOrDefault(1) ?? "", StringComparer.Ordinal));
            return 0;
        case ["help", var guides, var scripting, var output, var version]:
            HelpProject.Write(Guide.ReadAll(guides, scripting, ClientVersion.Windows), output, version);
            return 0;
        case ["catalog", "scripts" or "plugins", var packages, var output]:
            CatalogPages.Write(args[1], packages, output);
            return 0;
        case ["contents", var site]:
            Pages.Contents(site);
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
