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

namespace AppleCat.Core;

/// <summary>What is kept from all conversations, also of networks that were removed: /history list, /export and /deletehistory.</summary>
public static partial class Commands
{
    /// <summary>What stands for the networks that aren't there any more.</summary>
    internal const string RemovedNetworks = "removed";

    private static readonly ImmutableDictionary<string, bool> DeleteOptions = ImmutableDictionary<string, bool>.Empty.Add("network", true).Add("yes", false);

    private static ImmutableArray<Command> KeptCommands() =>
    [
        new("history", "[list [-closed] [TEXT], or open [-network NAME] BUFFER]", "Loads older messages, lists all buffers that something is kept from, or opens a closed one to read it, without joining the channel", async c =>
        {
            var (word, rest) = CommandCall.Split(c.Rest);
            return word.Length == 0 ? await LoadOlderAsync(c.App, c.Conversation) >= 0
                : word.Equals("list", StringComparison.OrdinalIgnoreCase) ? await ListKept(c, rest)
                : word.Equals("open", StringComparison.OrdinalIgnoreCase) ? await OpenKept(c, rest)
                : await Usage(c, "history");
        }),
        new("export", "[-days NUMBER] [-messages] [-nohosts] [-network NAME] [-buffer NAME or -all] [FILE or FOLDER]", "Writes everything kept from a buffer to a text file", Export),
        new("deletehistory", "[-network NAME] [BUFFER] [-yes]", "Deletes a buffer's history from this computer. Text logs and bookmarks stay. Without -yes it only says how much there is", DeleteHistory),
    ];

    private static async Task<bool> ListKept(CommandCall c, string text)
    {
        var isClosed = CommandCall.Split(text) is var (first, after) && first.Equals("-closed", StringComparison.OrdinalIgnoreCase);
        text = isClosed ? after : text;
        var all = (await c.App.KeptAsync()).Where(s => !isClosed || !c.App.IsOpen(s)).Select(s => (Saved: s, Text: c.App.Describe(s))).Where(s => s.Text.Contains(text, StringComparison.CurrentCultureIgnoreCase)).ToList();
        if (all.Count == 0)
        {
            return await Problem(c, text.Length == 0 ? isClosed ? "No closed buffer has history" : "No history is saved" : $"No history for {text}");
        }

        foreach (var saved in all)
        {
            Show(c, saved.Text);
        }

        return await Answer(c, $"{Wording.Count(all.Count, "buffer", "buffers")}, {Wording.Count(all.Sum(s => s.Saved.Count), "line", "lines")}");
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

        var gone = (await app.KeptAsync()).Where(s => app.NetworkOf(s) is null).Select(s => s.NetworkId).Distinct().ToList();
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

        var found = (await c.App.KeptAsync()).Where(s => networks.Contains(s.NetworkId) && c.App.IsNamed(s, name)).ToList();
        return found switch
        {
            [] => (null, $"No history for {name}"),
            [var only] => (only, null),
            _ => (null, $"{name} was on {found.Count} removed networks. Type one of these after -network: {string.Join("; ", found.Select(s => $"{s.NetworkId}, last {Wording.Moment(s.Last)}"))}"),
        };
    }

    private static async Task<bool> Export(CommandCall c)
    {
        var here = c.Conversation;
        var rest = c.Rest;
        var (choice, isAll) = (new ExportChoice(), false);
        string? network = null, conversation = null;
        while (rest.StartsWith('-'))
        {
            var (option, after) = CommandCall.Split(rest);
            rest = after;
            switch (option.ToUpperInvariant())
            {
                case "-ALL":
                    isAll = true;
                    break;
                case "-MESSAGES":
                    choice = choice with { IsOnlyMessages = true };
                    break;
                case "-NOHOSTS":
                    choice = choice with { HidesAddresses = true };
                    break;
                case "-DAYS" when CommandCall.Split(rest) is var (number, left) && int.TryParse(number, out var days) && days is > 0 and < 100_000:
                    (choice, rest) = (choice with { Since = c.App.Clock.GetUtcNow().AddDays(-days) }, left);
                    break;
                case "-NETWORK" when rest.Length > 0:
                    (network, rest) = TakeValue(rest);
                    break;
                case "-BUFFER" or "-CONVERSATION" when rest.Length > 0:
                    (conversation, rest) = TakeValue(rest);
                    break;
                default:
                    return await Usage(c, "export");
            }
        }

        // A name alone is a file in the user's own folder. The program's folder is no place for it.
        var path = rest.Trim('"', ' ') is { Length: > 0 } typed ? Uploads.PathOf(typed) : "";
        if (isAll)
        {
            var networks = network is null ? [c.Network.Config.Id] : await KeptNetworks(c.App, network);
            if (networks.Count != 1)
            {
                return await Problem(c, networks.Count == 0 ? $"There is no network {network}" : $"There are {networks.Count} removed networks. Type one of these after -network: {string.Join("; ", networks)}");
            }

            path = path.Length > 0 ? path : Path.Combine(c.App.LogFolder, $"Export {c.App.Clock.GetLocalNow():yyyy-MM-dd HH.mm}");
            var (files, wrong) = await c.App.ExportAllAsync(networks[0], path, choice);
            return wrong is null ? await Answer(c, $"{Wording.Count(files, "buffer", "buffers")} written to {path}") : await Problem(c, wrong);
        }

        if (conversation is null && (network is not null || !here.IsTalk))
        {
            return await Problem(c, network is null ? "Only channels and private chats can be exported" : "Say which buffer with -buffer, or take all with -all");
        }

        SavedConversation? found = null;
        if (conversation is not null)
        {
            (found, var why) = await FindKept(c, network, conversation);
            if (found is null)
            {
                return await Problem(c, why!);
            }
        }

        if (path.Length == 0)
        {
            path = found is null ? c.App.ExportPath(c.Network.Title, here.Name) : c.App.ExportPath(c.App.NetworkOf(found) ?? ChatApp.RemovedNetwork, c.App.NameOf(found));
        }

        if (File.Exists(path))
        {
            return await Problem(c, $"There is a file {path} already");
        }

        var (count, problem) = await c.App.ExportAsync(found?.NetworkId ?? c.Network.Config.Id, found?.Name ?? c.Network.HistoryKey(here.Name), path, choice);
        return problem is null ? await Answer(c, $"{Wording.Count(count, "line", "lines")} written to {path}") : await Problem(c, problem);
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
            var again = network is null ? name : $"-network {CommandOptions.Quoted(network)} {name}";
            return await Answer(c, $"{where} has {Wording.Count(found.Count, "line", "lines")} in the history. To delete them for good, type /deletehistory {again} -yes. Text logs and bookmarks stay");
        }

        return await c.App.DeleteHistoryAsync(found.NetworkId, found.Name) is null
            ? await Problem(c, $"The history of {where} couldn't be deleted{(c.App.History.Problem is { } why ? ": " + why : "")}")
            : await Answer(c, $"{Wording.Count(found.Count, "line", "lines")} deleted from the history of {where}");
    }
}
