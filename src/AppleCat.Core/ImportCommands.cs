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
    internal static (bool IsAll, bool IsList, ImportConnect Connects, List<string> Names, Dictionary<string, ImportAnswer> Answers, string Path, string? Problem) ReadImport(string text)
    {
        var (isAll, isList, connects, names, rest) = (false, false, ImportConnect.Starting, new List<string>(), text.Trim());
        var answers = new Dictionary<string, ImportAnswer>(StringComparer.OrdinalIgnoreCase);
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
                case "-CONNECT" when connects == ImportConnect.None:
                case "-NOCONNECT" when connects == ImportConnect.All:
                    return (isAll, isList, connects, names, answers, "", "-connect and -noconnect can't go together");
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
                case "-BOUNCER" or "-SERVER" or "-APART" or "-WITHOUT" when CommandCall.Split(after) is ({ Length: > 0 } host, var left) && Uri.CheckHostName(host.Trim('[', ']')) != UriHostNameType.Unknown:
                    answers[host.Trim('[', ']')] = Enum.Parse<ImportAnswer>(option[1..], ignoreCase: true);
                    after = left;
                    break;
                default:
                    return (isAll, isList, connects, names, answers, "", option.ToUpperInvariant() switch
                    {
                        "-NETWORK" => "-network needs the name of a network after it, in quotes when it has spaces",
                        "-BOUNCER" or "-SERVER" or "-APART" or "-WITHOUT" => $"{option} needs the address of a server in the file after it",
                        _ => $"There is no option {option}",
                    });
            }

            rest = after;
        }

        return (isAll, isList, connects, names, answers, rest.Trim().Trim('"'), null);
    }

    private static string OptionOf(ImportAnswer answer, string host) => answer switch
    {
        ImportAnswer.Bouncer => $"-bouncer {host} if it's your bouncer",
        ImportAnswer.Server => $"-server {host} if it's one of its servers",
        ImportAnswer.Apart => $"-apart {host} to keep it apart",
        _ => $"-without {host} to leave it out",
    };

    private static async Task<bool> Import(CommandCall c)
    {
        var (isAll, isList, connects, names, answers, path, problem) = ReadImport(c.Rest);
        if (problem is not null)
        {
            return await Problem(c, problem);
        }

        if (path.Length == 0)
        {
            return await Usage(c, "import");
        }

        IReadOnlyList<ImportedNetwork> found;
        string notice;
        try
        {
            (found, notice) = await Importing.PreviewAsync([Uploads.PathOf(path)]);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return await Problem(c, e.Message);
        }

        string WithNotice(string text) => notice.Length == 0 ? text : $"{text}. {notice}";
        if (found.Count == 0)
        {
            return await Problem(c, WithNotice("There are no networks in that file that AppleCat can read"));
        }

        if (answers.Keys.FirstOrDefault(h => !found.Any(f => f.Config.Servers.Any(s => s.Host.Equals(h, StringComparison.OrdinalIgnoreCase)))) is { } nowhere)
        {
            return await Problem(c, $"There is no server {nowhere} in that file");
        }

        foreach (var network in found)
        {
            foreach (var (host, answer) in answers.Where(a => network.Config.Servers.Any(s => s.Host.Equals(a.Key, StringComparison.OrdinalIgnoreCase))))
            {
                network.Answers[host] = answer;
            }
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

            return await Answer(c, Listed(c, Wording.Count(meant.Count, "network", "networks"), notice.Length == 0 ? "" : ". " + notice));
        }

        var wanted = meant.Where(n => (isAll || names.Count > 0 || n.IsOwn) && Importing.Known(c.App, n) is null).ToList();
        // What only the user can know is asked, and that network waits.
        var doubts = wanted.Select(n => Importing.Doubt(c.App, n)).OfType<ImportDoubt>().ToList();
        wanted.RemoveAll(n => doubts.Exists(d => d.Network == n));
        var asked = string.Join(". ", doubts.GroupBy(d => d.Host, StringComparer.OrdinalIgnoreCase).Select(g => (First: g.First(), Names: g.Select(d => d.Network.Config.ToString()).Distinct().ToList()))
            .Select(d => $"{Wording.And(d.Names)} {(d.Names.Count == 1 ? "isn't" : "aren't")} imported yet. {d.First.Question} Type /import {Wording.Or(d.First.Answers.Select(a => OptionOf(a, d.First.Host)))}, and the file"));
        if (wanted.Count > 0)
        {
            wanted.ForEach(n => Show(c, n.ToString()));
            var result = Importing.AddAll(c.App, wanted, connects);
            await Answer(c, WithNotice(asked.Length > 0 ? $"{result.Text}. {asked}" : result.Text));
            await result.ConnectAsync(connects);
            return true;
        }

        if (asked.Length > 0)
        {
            return await Answer(c, WithNotice(asked));
        }

        return await Answer(c, WithNotice(
            names.Count == 1 ? $"{names[0]} is in your networks already"
            : meant.Any(n => n.IsOwn) || isAll || names.Count > 0 ? "All of them are in your networks already" : $"Nothing was changed in its {Wording.Count(found.Count, "network", "networks")}. To add them all, type /import -all and the file"));
    }
}
