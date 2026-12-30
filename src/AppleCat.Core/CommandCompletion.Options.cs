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

using System.Collections.Frozen;
using System.Collections.Immutable;

namespace AppleCat.Core;

/// <summary>What can come after the options of commands, for Tab.</summary>
internal static partial class CommandCompletion
{
    /// <summary>The options of commands that also take other words. They are offered once a dash is typed.</summary>
    private static readonly FrozenDictionary<string, string[]> Dashed = new Dictionary<string, string[]>
    {
        ["export"] = ["-days", "-from", "-to", "-only", "-messages", "-nohosts", "-nonicks", "-format", "-files", "-time", "-utc", "-colors", "-header", "-day_lines", "-zip", "-password", "-network", "-buffer", "-all", "-closed"],
        ["deletehistory"] = ["-network", "-yes"],
        ["import_log"] = ["-network", "-buffer", "-year", "-yes", "-stop"],
        ["gsearch"] = ["-nick", "-network", "-channel", "-server"],
        ["nick_color"] = ["-network"],
        ["copy"] = ["-words", "-time", "-nick", "-last"],
        ["part"] = ["-keep"],
        ["picture"] = ["-hide"],
        ["clear"] = ["-all"],
        ["lag"] = ["-all"],
        ["url"] = ["-all"],
        ["markread"] = ["-all"],
        ["colors"] = ["-all", "-reset", "-yes"],
        ["filter"] = ["-here"],
        ["speechfilter"] = ["-here"],
        ["rawlog"] = ["-window"],
        ["update"] = ["-install", "-skip"],
        ["portable_copy"] = ["-data", "-passwords"],
        ["format"] = ["-yes"],
        ["bind"] = ["-list", "-delete", "-reset", "-all", "-yes"],
    }.ToFrozenDictionary();

    /// <summary>What goes on after an option, or the options themselves. Null where something else goes.</summary>
    private static IEnumerable<string>? AfterOption(Conversation here, string name, IReadOnlyList<string> words, string word)
    {
        var app = here.Network.App;
        var at = words.Count;
        var (verb, last) = (at > 1 ? words[1].ToUpperInvariant() : "", at > 1 ? words[at - 1].ToUpperInvariant() : "");
        var networks = app.Networks.Select(n => CommandOptions.Quoted(n.Title));
        string Typed(int from) => string.Concat(words.Skip(from).Select(w => w + " "));

        // Where the file begins, after the options and what one of them takes.
        int AfterOptions(int from, string withValue)
        {
            for (var i = from; i < at && words[i].StartsWith('-'); i++)
            {
                i += words[i].Equals(withValue, StringComparison.OrdinalIgnoreCase) ? 1 : 0;
                from = Math.Min(i + 1, at);
            }

            return from;
        }

        // What takes a value, and the value itself.
        switch (name, last)
        {
            case ("export", "-NETWORK"):
                return networks.Append(Commands.RemovedNetworks).Append(Commands.AllNetworks);
            case ("export", "-FORMAT" or "-FILES" or "-ONLY" or "-TIME"):
                return Commands.ExportWords(last[1..].ToLowerInvariant());
            case ("deletehistory" or "history", "-NETWORK"):
                return networks.Append(Commands.RemovedNetworks);
            case ("gsearch" or "import_log" or "nick_color", "-NETWORK"):
                return networks;
            case ("export", "-BUFFER" or "-CONVERSATION") or ("import_log", "-BUFFER") or ("gsearch", "-CHANNEL"):
                return here.Network.Conversations.Where(c => c.IsTalk).Select(c => c.Name);
            case ("export", "-DAYS" or "-FROM" or "-TO" or "-PASSWORD") or ("import_log", "-YEAR" or "-STOP") or ("copy", "-LAST") or ("backup", "-PASSWORD"):
                return [];
            case ("soundtheme", "-THEME"):
                return SoundThemes.List(app.DataFolder).Select(t => CommandOptions.Quoted(t.Name)).Append("default");
        }

        string[] options = (name, verb) switch
        {
            ("backup", "CREATE") => ["-nohistory", "-password"],
            ("backup", "RESTORE") => ["-password", "-yes"],
            ("soundtheme", "SAVE") => ["-author"],
            ("history", "LIST") => ["-closed"],
            ("history", "OPEN") => ["-network"],
            ("soundtheme", "PLAY") => ["-theme"],
            ("script" or "plugin", "UPDATE" or "INSTALL") when at > 2 => ["-yes"],
            ("script" or "plugin", "REMOVE") when at > 2 => ["-data", "-yes"],
            ("script" or "plugin", "CLEANUP") => ["-all", "-yes"],
            _ => Dashed.GetValueOrDefault(name, []),
        };
        if (word.StartsWith('-') && options.Length > 0)
        {
            return options.Except(words, StringComparer.OrdinalIgnoreCase);
        }

        switch (name)
        {
            // The words that some commands begin with, when nothing else is offered for them.
            case "backup" or "format" or "history" or "mentions" or "url" when at == 1:
                return Verbs.Of(name);
            case "format" when verb != "LIST":
                return Rest(Commands.PresetsOf(verb), words, 2);
            case "backup" when verb is "CREATE" or "RESTORE":
                return Files(Typed(AfterOptions(2, "-password")), word);
            case "portable_copy" or "export" when !words.Any(w => w.Equals("-network", StringComparison.OrdinalIgnoreCase) || w.Equals("-buffer", StringComparison.OrdinalIgnoreCase) || w.Equals("-conversation", StringComparison.OrdinalIgnoreCase)):
                return Files(Typed(AfterOptions(1, "-days")), word);
            case "soundtheme" when verb == "PLAY":
                return Rest([.. Sounds.All.Select(s => s.Group).Distinct(), .. Sounds.All.Select(s => s.File), "stop"], words, at > 2 && words[2].Equals("-theme", StringComparison.OrdinalIgnoreCase) ? at : 2);
            case "script" or "plugin" when at == 2 && verb is "PAGE":
                return app.Extensions.Available(name == "plugin").Union(app.Catalog.Items.Where(i => i.Info.IsPlugin == (name == "plugin")).Select(i => i.Info.Name), StringComparer.OrdinalIgnoreCase);
            case "dcc" when verb == "SHOW":
                var files = app.Files.All.Where(t => t.IsHere && t.Network == here.Network).ToList();
                return at == 2 ? files.Select(t => t.Nick).Distinct(here.Network.Names) : Rest(files.Select(t => t.Name), words, 3);
            default:
                return null;
        }
    }

    /// <summary>The choices after /set -add and the like, which name a list and then something in it. False when it is about anything else.</summary>
    private static bool IsAboutEntries(Conversation here, string name, IReadOnlyList<string> words, out IEnumerable<string>? offered)
    {
        offered = null;
        var from = 1;
        var where = here;
        var network = here.Network;
        if (name == "chanset" && here.Network.Rules.IsChannel(words.ElementAtOrDefault(1) ?? ""))
        {
            (from, where) = (2, here.Network.Find(words[1]) ?? here);
        }
        else if (name == "network")
        {
            if (words.Count < 3 || !words[1].Equals("set", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            from = 2;
            if (words[2].Equals("-network", StringComparison.OrdinalIgnoreCase) && words.Count > 3)
            {
                // Its name can have spaces, and then it is in quotes.
                var typed = CommandOptions.SplitWords(string.Join(' ', words.Skip(3)))[0].Text;
                network = network.App.Networks.FirstOrDefault(n => n.Title.Equals(typed, StringComparison.OrdinalIgnoreCase)) ?? network;
                from = 3 + CommandCall.Words(typed).Length;
            }
        }
        else if (name is not ("set" or "chanset"))
        {
            return false;
        }

        if (words.Count <= from || words[from].ToUpperInvariant() is not ("-ADD" or "-REMOVE"))
        {
            return false;
        }

        var isRemoval = words[from].Equals("-remove", StringComparison.OrdinalIgnoreCase);
        offered = name switch
        {
            "set" => Entries(Options.Offered(here.Network.App), words, from + 1, here.Network.App.Preferences, isRemoval),
            "chanset" => Entries(Needs.In(here.Network.App, Options.Here), words, from + 1, where, isRemoval),
            _ => Entries(Options.Network, words, from + 1, network.Config, isRemoval),
        };
        return true;
    }

    private static IEnumerable<string>? Entries<T>(ImmutableArray<NamedSetting<T>> options, IReadOnlyList<string> words, int from, T now, bool isRemoval)
    {
        ImmutableArray<NamedSetting<T>> lists = [.. options.Where(o => o.IsList)];
        if (words.Count == from)
        {
            return lists.Select(o => o.Name);
        }

        return Options.Find(lists, words[from]) is not [var option] ? null
            : option.TakesLevels ? LevelNames
            : !isRemoval ? null
            : option.IsOfWords ? option.Entries!(now).Except(words.Skip(from + 1), StringComparer.OrdinalIgnoreCase).Select(CommandOptions.Quoted)
            : Rest(option.Entries!(now).Where(e => option.Name != "commands" || !Commands.HasSecret(e)), words, from + 1);
    }
}
