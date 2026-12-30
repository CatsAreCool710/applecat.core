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

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using AppleCat.Core;
using AppleCat.Core.Extensions;
using static AppleCat.Site.Pages;

namespace AppleCat.Site;

/// <summary>The list of scripts or plugins, for people and for AppleCat itself.</summary>
internal static class CatalogPages
{
    public static void Write(string kind, string packages, string output)
    {
        var isPlugins = kind == "plugins";
        var items = new List<CatalogItem>();
        Directory.CreateDirectory(Path.Combine(output, "packages"));
        foreach (var file in Directory.GetFiles(packages, "*" + ExtensionPackage.Ending))
        {
            var package = ExtensionPackage.Open(file);
            if (package.Info.IsPlugin != isPlugins || package.Info.Name + ExtensionPackage.Ending != Path.GetFileName(file))
            {
                throw new InvalidDataException($"{file} isn't one of the {kind}, or has another name than what is in it.");
            }

            var bytes = File.ReadAllBytes(file);
            items.Add(new CatalogItem(package.Info, [.. package.Uses], bytes.Length, Convert.ToHexStringLower(SHA256.HashData(bytes))));
            File.WriteAllBytes(Path.Combine(output, "packages", Path.GetFileName(file)), bytes);
        }

        if (items.Count == 0)
        {
            throw new InvalidDataException($"There are no packages in {packages}.");
        }

        items.Sort((a, b) => string.Compare(a.Info.Name, b.Info.Name, StringComparison.OrdinalIgnoreCase));
        Pages.Write(Path.Combine(output, "index.json"), new CatalogIndex([.. items]).Write());
        var one = kind[..^1];
        var list = new StringBuilder(isPlugins
            ? "<p>Plugins are programs that can do anything that AppleCat can. Install one only when you trust who made it.</p>\n"
            : "<p>Scripts add commands and more to AppleCat. Each page says what a script uses besides AppleCat, such as the web.</p>\n");
        var groups = items.GroupBy(i => i.Info.Group).OrderBy(g => Categories.RankOf(g.Key)).ToList();
        var first = groups.Select(g => g.Key).FirstOrDefault(g => Categories.All.Contains(g));
        var example = first is null ? "" : $" /{one} find -category {Categories.TypedAs(first)} lists those of one category.";
        list.Append(CultureInfo.InvariantCulture, $"<p>In AppleCat, type /{one} find to see this list, and /{one} install and a name to get one.{example}</p>\n");
        foreach (var group in groups)
        {
            if (group.Key.Length > 0)
            {
                list.Append(CultureInfo.InvariantCulture, $"<h2>{Encode(group.Key)}</h2>\n");
            }

            list.Append("<ul>\n");
            foreach (var item in group)
            {
                // Only what isn't for everyone says so here. The page of each has all of it.
                var where = item.Info.SystemNames.Length > 0 || !(item.Info.WorksIn(ClientKind.Gui) && item.Info.WorksIn(ClientKind.Cli)) ? ". " + item.Info.Places : "";
                list.Append(CultureInfo.InvariantCulture, $"<li><a href=\"{item.Info.Name}/\">{Encode(item.Info.Name)}</a>: {Encode(item.Info.About.TrimEnd('.') + where)}</li>\n");
            }

            list.Append("</ul>\n");
        }

        // This part is a folder of the site, and its front page is one up.
        Save(output, "", 1, isPlugins ? "Plugins" : "Scripts", kind, list.ToString());
        var names = items.ToDictionary(i => i.Info.Name, i => i.Info.Name, StringComparer.OrdinalIgnoreCase);
        items.ForEach(i => Save(output, i.Info.Name, 2, i.Info.Name, kind, Details(i, one, names)));
    }

    private static string Details(CatalogItem item, string kind, Dictionary<string, string> names)
    {
        var info = item.Info;
        var page = new StringBuilder($"<p>{Encode(info.About)}</p>\n<ul>\n");
        void Add(string name, string value)
        {
            if (value.Length > 0)
            {
                page.Append(CultureInfo.InvariantCulture, $"<li>{name}: {value}</li>\n");
            }
        }

        Add("Version", Encode(info.Version));
        Add("Author", Encode(info.Author));
        Add("License", Encode(info.License));
        Add("Website", Uri.TryCreate(info.Website, UriKind.Absolute, out var site) && site.Scheme is "https" or "http" ? $"<a href=\"{Encode(info.Website)}\">{Encode(info.Website)}</a>" : "");
        Add("Works on", Encode(info.SystemNames.Length > 0 ? info.SystemNames : "Windows, Linux and macOS"));
        Add("Works in", Encode(info.AppNames.Length > 0 ? info.AppNames : "the desktop and terminal versions"));
        Add("Needs AppleCat", Encode(info.NeedsInWords));
        foreach (var need in info.Libraries)
        {
            var name = Encode(names.GetValueOrDefault(need.Name) ?? need.Name);
            var version = need.Version.Length == 0 ? "" : $" {Encode(need.Version)} or later";
            Add("Needs the library", $"<a href=\"../{name}/\">{name}</a>{version}");
        }

        Add("Uses", info.IsPlugin ? "anything, because it is a plugin" : item.Uses.Length > 0 ? Encode(string.Join(", ", item.Uses)) : info.Libraries.IsEmpty ? "nothing besides AppleCat" : "");
        Add("Size", $"{Math.Max(1, item.Size / 1024)} KB");
        page.Append("</ul>\n");
        foreach (var change in info.Changes)
        {
            page.Append(CultureInfo.InvariantCulture, $"<h2>New in {Encode(change.Version)}</h2>\n<ul>\n").AppendJoin("", change.What.Select(w => $"<li>{Encode(w)}</li>\n")).Append("</ul>\n");
        }

        page.Append(CultureInfo.InvariantCulture, $"<h2>Install</h2>\n<p>In AppleCat, type <code>/{kind} install {Encode(info.Name)}</code>. ")
            .Append(info.Libraries.Length switch { 0 => "", 1 => "AppleCat installs the library too. ", _ => "AppleCat installs the libraries too. " })
            .Append(CultureInfo.InvariantCulture, $"Or <a href=\"../packages/{info.Name}{ExtensionPackage.Ending}\">download {Encode(info.Name)}</a> and open the file. AppleCat asks before it installs it.</p>\n")
            .Append(CultureInfo.InvariantCulture, $"<p><a href=\"../\">All {kind}s</a>.</p>\n");
        return page.ToString();
    }
}
