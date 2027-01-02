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

using System.Collections.Immutable;
using System.Globalization;

namespace AppleCat.Core;

/// <summary>What is kept from all conversations, also of networks that were removed: /history list, /export and /deletehistory.</summary>
public static partial class Commands
{
    /// <summary>What stands for the networks that aren't there any more.</summary>
    internal const string RemovedNetworks = "removed";

    private static readonly ImmutableDictionary<string, bool> DeleteOptions = ImmutableDictionary<string, bool>.Empty.Add("network", true).Add("yes", false);

    private static ImmutableArray<Command> KeptCommands() =>
    [
        new("history", "[list [-closed] [TEXT], open [-network NAME] BUFFER, or repair]", "Loads older messages, lists all buffers that something is kept from, or opens a closed one to read it, without joining the channel", async c =>
        {
            var (word, rest) = CommandCall.Split(c.Rest);
            return word.Length == 0 ? await LoadOlderAsync(c.App, c.Conversation) >= 0
                : word.Equals("list", StringComparison.OrdinalIgnoreCase) ? await ListKept(c, rest)
                : word.Equals("open", StringComparison.OrdinalIgnoreCase) ? await OpenKept(c, rest)
                : word.Equals("repair", StringComparison.OrdinalIgnoreCase) && rest.Length == 0 ? await RepairHistory(c)
                : await Usage(c, "history");
        }),
        new("export", "[-buffer NAME, -all or -closed] [-network NAME] [-from DAY] [-to DAY] [-days NUMBER] [-only KINDS] [-messages] [-nohosts] [-nonicks] [-format NAME] [-files one, year, month or day] [-time FORMAT] [-utc] [-colors] [-header] [-day_lines] [-zip] [-password PASSWORD] [FILE or FOLDER]", "Writes what is kept from buffers to files: as text, as a web page, for a spreadsheet, or for other programs", Export),
        new("deletehistory", "[-network NAME] [BUFFER] [-yes]", "Deletes a buffer's history from this computer. Text logs and bookmarks stay. Without -yes it only says how much there is", DeleteHistory),
    ];

    private static async Task<bool> RepairHistory(CommandCall c)
    {
        var (worked, answer) = await c.App.History.RepairAsync();
        return worked ? await Answer(c, answer) : await Problem(c, answer);
    }

    private static async Task<bool> ListKept(CommandCall c, string text)
    {
        var isClosed = CommandCall.Split(text) is var (first, after) && first.Equals("-closed", StringComparison.OrdinalIgnoreCase);
        text = isClosed ? after : text;
        var all = (await c.App.ReadKeptAsync()).Where(s => !isClosed || !c.App.IsOpen(s)).Select(s => (Saved: s, Text: c.App.Describe(s))).Where(s => s.Text.Contains(text, StringComparison.CurrentCultureIgnoreCase)).ToList();
        if (all.Count == 0)
        {
            return await Problem(c, text.Length == 0 ? isClosed ? "No closed buffer has history" : "No history is saved" : $"No history for {text}");
        }

        foreach (var saved in all)
        {
            Show(c, saved.Text);
        }

        return await Answer(c, Listed(c, Wording.Count(all.Count, "buffer", "buffers"), $" with {Wording.Count(all.Sum(s => s.Saved.Count), "line", "lines")}"));
    }

    private static readonly ImmutableDictionary<string, bool> OpenOptions = ImmutableDictionary<string, bool>.Empty.Add("network", true);

    private static async Task<bool> OpenKept(CommandCall c, string text)
    {
        var typed = CommandOptions.Read(text, OpenOptions);
        if (typed.Problem is { } wrong)
        {
            return await Problem(c, wrong);
        }

        if (typed.Words.Count != 1)
        {
            return await Usage(c, "history");
        }

        var (found, problem) = await FindKept(c, typed.Has("network") ? typed["network"] : null, typed.Words[0]);
        return found is null ? await Problem(c, problem!)
            : c.App.OpenKept(found) is not null || await Problem(c, $"{c.App.NameOf(found)} is of a network that you removed. To read it, use /export");
    }

    /// <summary>The networks that something typed after -network means, by their IDs. One that was removed is known by "removed", or by the start of its ID.</summary>
    private static async Task<IReadOnlyList<string>> KeptNetworks(ChatApp app, string typed)
    {
        if (NamedNetwork(app, typed) is { } network)
        {
            return [network.Config.Id];
        }

        var gone = (await app.ReadKeptAsync()).Where(s => app.NetworkOf(s) is null).Select(s => s.NetworkId).Distinct().ToList();
        return typed.Equals(RemovedNetworks, StringComparison.OrdinalIgnoreCase) ? gone
            : typed.Length < 4 ? [] : [.. gone.Where(i => i.StartsWith(typed, StringComparison.OrdinalIgnoreCase))];
    }

    /// <summary>Finds a kept conversation by its name, here or on another network. Gives what is wrong when there isn't exactly one.</summary>
    private static async Task<(SavedConversation? Found, string? Problem)> FindKept(CommandCall c, string? network, string name)
    {
        var networks = network is null ? [c.Network.Config.Id] : await KeptNetworks(c.App, network);
        if (networks.Count == 0)
        {
            return (null, $"There is no network {network}");
        }

        var found = (await c.App.ReadKeptAsync()).Where(s => networks.Contains(s.NetworkId) && c.App.IsNamed(s, name)).ToList();
        return found switch
        {
            [] => (null, $"No history for {name}"),
            [var only] => (only, null),
            _ => (null, $"{name} was on {found.Count} removed networks. Type one of these after -network: {string.Join("; ", found.Select(s => $"{s.NetworkId}, last {Wording.Moment(s.Last)}"))}"),
        };
    }

    private static readonly ImmutableDictionary<string, bool> ExportOptions = new Dictionary<string, bool>
    {
        ["days"] = true,
        ["from"] = true,
        ["to"] = true,
        ["only"] = true,
        ["messages"] = false,
        ["nohosts"] = false,
        ["nonicks"] = false,
        ["format"] = true,
        ["files"] = true,
        ["time"] = true,
        ["utc"] = false,
        ["colors"] = false,
        ["header"] = false,
        ["day_lines"] = false,
        ["zip"] = false,
        ["password"] = true,
        ["network"] = true,
        ["buffer"] = true,
        ["conversation"] = true,
        ["all"] = false,
        ["closed"] = false,
    }.ToImmutableDictionary();

    /// <summary>All networks, after -network.</summary>
    internal const string AllNetworks = "all";

    private static readonly (string Word, ExportKinds Kinds)[] KindWords =
        [("messages", ExportKinds.Messages), ("actions", ExportKinds.Actions), ("joins", ExportKinds.Joins), ("quits", ExportKinds.Quits), ("other", ExportKinds.Other)];

    internal static IEnumerable<string> ExportWords(string option) => option switch
    {
        "format" => Enum.GetNames<ExportFormat>().Select(n => n.ToLowerInvariant()),
        "files" => Enum.GetNames<ExportFiles>().Select(n => n.ToLowerInvariant()),
        "only" => KindWords.Select(k => k.Word),
        "time" => ExportChoice.Times.Select(t => t.Length == 0 ? "none" : t == ExportChoice.Iso ? "iso" : CommandOptions.Quoted(t)),
        _ => [],
    };

    /// <summary>There is a password in it for the zip file.</summary>
    private static bool HasExportPassword(string rest) => CommandOptions.Read(rest, ExportOptions).Has("password");

    /// <summary>What the options say, or what is wrong with them.</summary>
    private static (ExportChoice Choice, string? Problem) ReadExport(ChatApp app, CommandOptions typed)
    {
        var problem = typed.Problem;
        T One<T>(string option)
            where T : struct, Enum
        {
            if (typed.Has(option) && (!Enum.TryParse<T>(typed[option], ignoreCase: true, out var value) || !ExportWords(option).Contains(typed[option], StringComparer.OrdinalIgnoreCase)))
            {
                problem ??= $"-{option} takes {Wording.Or(ExportWords(option))}";
                return default;
            }

            return typed.Has(option) ? Enum.Parse<T>(typed[option], ignoreCase: true) : default;
        }

        var now = app.Clock.GetUtcNow();
        DateTimeOffset? Day(string option)
        {
            if (!typed.Has(option))
            {
                return null;
            }

            var at = ExportChoice.DayOf(typed[option], isEnd: option == "to", typed.Has("utc"), now);
            problem ??= at is null ? string.Create(CultureInfo.InvariantCulture, $"-{option} takes a day such as {app.Clock.GetLocalNow():yyyy-MM-dd}") : null;
            return at;
        }

        var days = 0;
        if (typed.Has("days") && !(int.TryParse(typed["days"], out days) && days is > 0 and < 100_000))
        {
            problem ??= "-days takes a number of days";
        }

        var kinds = typed.Has("messages") ? ExportKinds.Said : typed.Has("only") ? ExportKinds.None : ExportKinds.All;
        foreach (var word in typed["only"].Split([',', ' '], StringSplitOptions.RemoveEmptyEntries))
        {
            var kind = KindWords.FirstOrDefault(k => k.Word.Equals(word, StringComparison.OrdinalIgnoreCase)).Kinds;
            problem ??= kind == ExportKinds.None ? $"-only takes {Wording.Or(ExportWords("only"))}, or several with commas between them" : null;
            kinds |= kind;
        }

        var time = !typed.Has("time") ? LogStyle.UsualTime : typed["time"].ToUpperInvariant() switch
        {
            "NONE" or "" => "",
            "ISO" => ExportChoice.Iso,
            "UNIX" => ExportChoice.Unix,
            _ => typed["time"],
        };
        problem ??= ExportChoice.WhyNotTime(time);
        return (new ExportChoice
        {
            Since = days > 0 ? now.AddDays(-days) : Day("from"),
            Until = Day("to"),
            Kinds = kinds,
            HidesAddresses = typed.Has("nohosts") || typed.Has("nonicks"),
            HidesNicks = typed.Has("nonicks"),
            Format = One<ExportFormat>("format"),
            Files = One<ExportFiles>("files"),
            Time = time,
            IsUtc = typed.Has("utc"),
            KeepsFormatting = typed.Has("colors"),
            HasHeader = typed.Has("header"),
            MarksDays = typed.Has("day_lines"),
            IsZip = typed.Has("zip"),
            Password = typed["password"],
        }, problem);
    }

    private static async Task<bool> Export(CommandCall c)
    {
        var here = c.Conversation;
        var typed = CommandOptions.Read(c.Rest, ExportOptions,
            ("all", "buffer"), ("all", "conversation"), ("closed", "buffer"), ("closed", "conversation"),
            ("all", "closed"), ("buffer", "conversation"), ("days", "from"), ("messages", "only"));
        var (choice, wrong) = ReadExport(c.App, typed);
        if (wrong is not null)
        {
            return await Problem(c, wrong);
        }

        var network = typed.Has("network") ? typed["network"] : null;
        var name = typed.Has("buffer") ? typed["buffer"] : typed.Has("conversation") ? typed["conversation"] : null;
        IReadOnlyList<SavedConversation> which;
        if (typed.Has("all") || typed.Has("closed"))
        {
            var isEverywhere = AllNetworks.Equals(network, StringComparison.OrdinalIgnoreCase);
            var networks = network is null ? [c.Network.Config.Id] : isEverywhere ? [] : await KeptNetworks(c.App, network);
            if (networks.Count == 0 && !isEverywhere)
            {
                return await Problem(c, $"There is no network {network}");
            }

            which = [.. (await c.App.ReadKeptAsync()).Where(s => (isEverywhere || networks.Contains(s.NetworkId)) && (!typed.Has("closed") || !c.App.IsOpen(s)))];
            if (which.Count == 0)
            {
                return await Problem(c, typed.Has("closed") ? "No closed buffer has history" : "No history is saved");
            }
        }
        else if (name is not null)
        {
            var (found, why) = await FindKept(c, network, name);
            if (found is null)
            {
                return await Problem(c, why!);
            }

            which = [found];
        }
        else if (network is not null || !here.IsTalk)
        {
            return await Problem(c, network is null ? "Only channels and private chats can be exported" : "Say which buffer with -buffer, or take all with -all");
        }
        else
        {
            which = [new SavedConversation(c.Network.Config.Id, c.Network.HistoryKey(here.Name), 0, default, default)];
        }

        // A name alone is a file in the user's own folder. The program's folder is no place for it.
        var isFolder = !choice.MakesZip && (typed.Has("all") || typed.Has("closed") || choice.Files != ExportFiles.One);
        var path = string.Join(' ', typed.Words) is { Length: > 0 } text ? Uploads.PathOf(text) : c.App.ExportPath(which, choice, isFolder);
        if (choice.MakesZip && !Path.HasExtension(path))
        {
            path += ".zip";
        }

        if (File.Exists(path))
        {
            return await Problem(c, $"There is a file {path} already");
        }

        var result = await c.App.ExportAsync(which, path, choice, isFolder: isFolder);
        var written = $"{Wording.Count(result.Lines, "line", "lines")}{(which.Count > 1 ? $" from {Wording.Count(result.Buffers, "buffer", "buffers")}" : "")} written to {path}";
        return result.Problem is null ? await Answer(c, written) : await Problem(c, result.Files == 0 ? result.Problem : $"{result.Problem}. {written}");
    }

    private static async Task<bool> DeleteHistory(CommandCall c)
    {
        var typed = CommandOptions.Read(c.Rest, DeleteOptions);
        var network = typed.Has("network") ? typed["network"] : null;
        if (typed.Problem is { } wrong)
        {
            return await Problem(c, wrong);
        }

        if (typed.Words.Count > 1 || (typed.Words.Count == 0 && (network is not null || !c.Conversation.IsTalk)))
        {
            return await Usage(c, "deletehistory");
        }

        var name = typed.Words.Count > 0 ? typed.Words[0] : c.Conversation.Name;
        var (found, problem) = await FindKept(c, network, name);
        if (found is null)
        {
            return await Problem(c, problem!);
        }

        name = c.App.NameOf(found);
        var where = network is null ? name : $"{name} on {c.App.NetworkOf(found) ?? ChatApp.RemovedNetwork}";
        if (!typed.Has("yes"))
        {
            c.App.AskedToDelete(found);
            var again = network is null ? name : $"-network {CommandOptions.Quoted(network)} {name}";
            return await Answer(c, $"{where} has {Wording.Count(found.Count, "line", "lines")} in the history. To delete them for good, type /deletehistory {again} -yes. Text logs and bookmarks stay");
        }

        var asked = c.App.ConfirmedDeletion(found);
        var count = await c.App.DeleteHistoryAsync(asked);
        return count is null
            ? await Problem(c, $"The history of {where} couldn't be deleted{(c.App.History.Problem is { } why ? ": " + why : "")}")
            : await Answer(c, $"{Wording.Count(count.Value, "line", "lines")} deleted from the history of {where}{await c.App.NewerLinesAsync(asked)}");
    }
}
