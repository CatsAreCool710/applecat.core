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

/// <summary>Taking over networks from the settings files of other programs.</summary>
public static partial class Commands
{
    /// <summary>What was typed after /import. The options come first, and the rest is the file, whose path can have spaces.</summary>
    internal static (bool IsAll, bool IsList, ImportConnect Connects, List<string> Names, string Path, string? Problem) ReadImport(string text)
    {
        var (isAll, isList, connects, names, rest) = (false, false, ImportConnect.Starting, new List<string>(), text.Trim());
        while (rest.StartsWith('-'))
        {
            var (option, after) = CommandCall.Split(rest);
            switch (option.ToUpperInvariant())
            {
                case "-ALL":
                    isAll = true;
                    break;
                case "-LIST":
                    isList = true;
                    break;
                case "-CONNECT":
                    connects = ImportConnect.All;
                    break;
                case "-NOCONNECT":
                    connects = ImportConnect.None;
                    break;
                case "-NETWORK" when CommandOptions.SplitWords(after) is [var (name, isQuoted), ..]:
                    names.Add(name);
                    after = after[(name.Length + (isQuoted ? 2 : 0))..].TrimStart();
                    break;
                default:
                    return (isAll, isList, connects, names, "", option.Equals("-network", StringComparison.OrdinalIgnoreCase) ? "-network needs the name of a network after it, in quotes when it has spaces" : $"There is no option {option}");
            }

            rest = after;
        }

        return (isAll, isList, connects, names, rest.Trim().Trim('"'), null);
    }

    private static async Task<bool> Import(CommandCall c)
    {
        var (isAll, isList, connects, names, path, problem) = ReadImport(c.Rest);
        if (problem is not null)
        {
            return await Problem(c, problem);
        }

        if (path.Length == 0)
        {
            return await Usage(c, "import");
        }

        IReadOnlyList<ImportedNetwork> found;
        try
        {
            found = await Importing.ReadAsync([Uploads.PathOf(path)]);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return await Problem(c, e.Message);
        }

        if (found.Count == 0)
        {
            return await Problem(c, "There are no networks in that file that AppleCat can read");
        }

        bool IsCalled(ImportedNetwork network, string name) => name.Equals(network.Config.ToString(), StringComparison.OrdinalIgnoreCase);
        if (names.Find(n => !found.Any(f => IsCalled(f, n))) is { } unknown)
        {
            return await Problem(c, $"There is no network {unknown} in that file. /import -list and the file lists them");
        }

        var meant = names.Count == 0 ? found : [.. found.Where(f => names.Exists(n => IsCalled(f, n)))];
        if (isList)
        {
            foreach (var network in meant.OrderByDescending(n => n.IsOwn))
            {
                Show(c, $"{network}{(Importing.Fate(c.App, network) is { Length: > 0 } fate ? ", " + fate : Importing.IsUnused(c.App, network) ? ", in your networks but not used yet" : network.IsOwn ? "" : ", as it came with the program")}");
            }

            return await Answer(c, Listed(c, Wording.Count(meant.Count, "network", "networks")));
        }

        var wanted = meant.Where(n => (isAll || names.Count > 0 || n.IsOwn) && Importing.Known(c.App, n) is null).ToList();
        if (wanted.Count > 0)
        {
            wanted.ForEach(n => Show(c, n.ToString()));
            var result = Importing.AddAll(c.App, wanted, connects);
            await Answer(c, result.Text);
            await result.ConnectAsync(connects);
            return true;
        }

        return await Answer(c,
            names.Count == 1 ? $"{names[0]} is in your networks already"
            : meant.Any(n => n.IsOwn) || isAll || names.Count > 0 ? "All of them are in your networks already" : $"Nothing was changed in its {Wording.Count(found.Count, "network", "networks")}. To add them all, type /import -all and the file");
    }
}
