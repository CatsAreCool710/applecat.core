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
using AppleCat.Core.Extensions;

namespace AppleCat.Core;

/// <summary>What is kept from one conversation: writing it to a file, and deleting it.</summary>
public sealed partial class ChatApp
{
    /// <summary>What a kept conversation is called here, or its own name when it isn't open.</summary>
    public string NameOf(SavedConversation saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        var network = Networks.FirstOrDefault(n => n.Config.Id == saved.NetworkId);
        return OpenOf(saved.NetworkId, saved.Name)?.Name
            ?? network?.Config.Conversations.Find(c => network.Names.Equals(c.Name, saved.Name))?.Name
            ?? saved.Name;
    }

    /// <summary>The network's name, or null for one that was removed.</summary>
    public string? NetworkOf(SavedConversation saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        return Networks.FirstOrDefault(n => n.Config.Id == saved.NetworkId)?.Title;
    }

    /// <summary>What to call the network of a kept conversation when it isn't in the list any more.</summary>
    public const string RemovedNetwork = "a removed network";

    /// <summary>All that something is kept from, by network and name.</summary>
    public async Task<IReadOnlyList<SavedConversation>> KeptAsync()
    {
        var (rows, problem) = await TryKeptAsync();
        if (problem is not null)
        {
            TellProblem(problem);
        }

        return rows;
    }

    /// <summary>The list of saved buffers, or why it couldn't be read, for a window that gives its own answer.</summary>
    public async Task<(IReadOnlyList<SavedConversation> Rows, string? Problem)> TryKeptAsync()
    {
        try
        {
            return (await ReadKeptAsync(), null);
        }
        catch (HistoryException e)
        {
            return ([], "The history can't be read: " + e.Message);
        }
    }

    internal async Task<IReadOnlyList<SavedConversation>> ReadKeptAsync() =>
        [.. (await History.ReadListAsync()).OrderBy(s => NetworkOf(s) ?? RemovedNetwork, StringComparer.CurrentCultureIgnoreCase).ThenBy(NameOf, StringComparer.CurrentCultureIgnoreCase)];

    /// <summary>A kept conversation in one line, with how much there is of it.</summary>
    public string Describe(SavedConversation saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        return $"{NameOf(saved)} on {NetworkOf(saved) ?? RemovedNetwork}, {Wording.Count(saved.Count, "line", "lines")}, last {Wording.Moment(saved.Last)}";
    }

    /// <summary>Whether this is what a kept conversation is called.</summary>
    internal bool IsNamed(SavedConversation saved, string name) =>
        saved.Name == (Networks.FirstOrDefault(n => n.Config.Id == saved.NetworkId)?.HistoryKey(name) ?? name)
            || NameOf(saved).Equals(name, StringComparison.OrdinalIgnoreCase);

    private Conversation? OpenOf(string networkId, string key) =>
        Networks.FirstOrDefault(n => n.Config.Id == networkId) is { } network ? network.Conversations.FirstOrDefault(c => c.IsTalk && network.HistoryKey(c.Name) == key) : null;

    /// <summary>The file that a conversation is written to when none was chosen.</summary>
    public string ExportPath(string network, string name) => Path.Combine(LogFolder, $"{TextLog.FileName(network)} {TextLog.FileName(name)}.txt");

    /// <summary>Writes what is kept from a conversation to a file. Gives how many lines, or what went wrong.</summary>
    public async Task<(int Count, string? Problem)> ExportAsync(string networkId, string key, string path, ExportChoice? choice = null)
    {
        var result = await ExportAsync([new SavedConversation(networkId, key, 0, default, default)], path, choice);
        return (result.Lines, result.Problem);
    }

    /// <summary>Writes each conversation of a network, or of all, to a file of its own in a folder.</summary>
    public async Task<(int Files, string? Problem)> ExportAllAsync(string? networkId, string folder, ExportChoice? choice = null)
    {
        try
        {
            var result = await ExportAsync([.. (await History.ReadListAsync()).Where(s => networkId is null || s.NetworkId == networkId)], folder, choice, isFolder: true);
            return (result.Files, result.Problem);
        }
        catch (HistoryException e)
        {
            return (0, "The history can't be read: " + e.Message);
        }
    }

    /// <summary>
    /// Writes histories to files. The path is that of the file when it is one: a zip file, or that
    /// of one conversation when not each day or month has its own. Otherwise it is a folder. A file
    /// that was chosen is replaced, but none that is in a folder already.
    /// </summary>
    public async Task<ExportResult> ExportAsync(IReadOnlyList<SavedConversation> which, string path, ExportChoice? choice = null, bool isFolder = false, IProgress<int>? progress = null, CancellationToken stop = default) =>
        (await WriteHistoryAsync(which, path, choice ?? new(), isFolder, progress, beforeDeletion: false, stop)).Result;

    private Task<(ExportResult Result, IReadOnlyList<Exporter.ReadBuffer> Read)> WriteHistoryAsync(
        IReadOnlyList<SavedConversation> which, string path, ExportChoice choice, bool isFolder, IProgress<int>? progress, bool beforeDeletion, CancellationToken stop)
    {
        ArgumentNullException.ThrowIfNull(which);
        var sources = which.Select(s =>
        {
            var network = Networks.FirstOrDefault(n => n.Config.Id == s.NetworkId);
            var rules = network?.Rules ?? Irc.Protocol.ServerRules.Default;
            return new Exporter.Source(beforeDeletion ? s : s with { End = null }, network?.Title ?? RemovedNetwork, NameOf(s), rules.IsChannel(s.Name), rules);
        }).ToList();
        var now = Clock.GetUtcNow();

        // A long one takes a while, and a zip file has to be packed.
        return Task.Run(
            async () =>
            {
                using var exporter = new Exporter(History, choice, now, progress, stop);
                var result = await exporter.RunAsync(sources, path, isFolder).ConfigureAwait(false);
                return (result, exporter.Read);
            },
            CancellationToken.None);
    }

    /// <summary>Where an export goes when nothing was chosen, for <see cref="ExportAsync(IReadOnlyList{SavedConversation}, string, ExportChoice?, bool, IProgress{int}?, CancellationToken)"/>.</summary>
    public string ExportPath(IReadOnlyList<SavedConversation> which, ExportChoice choice, bool isFolder = false)
    {
        ArgumentNullException.ThrowIfNull(which);
        ArgumentNullException.ThrowIfNull(choice);
        var ending = choice.MakesZip ? ".zip" : !isFolder && choice.Files == ExportFiles.One && which.Count == 1 ? choice.Ending : "";
        return Path.ChangeExtension(which.Count == 1 && !(choice.HidesNicks && !Irc.Protocol.ServerRules.Default.IsChannel(which[0].Name))
            ? ExportPath(NetworkOf(which[0]) ?? RemovedNetwork, NameOf(which[0]))
            : Path.Combine(LogFolder, string.Create(CultureInfo.InvariantCulture, $"Export {Clock.GetLocalNow():yyyy-MM-dd HH.mm}.txt")), null) + ending;
    }

    /// <summary>What was chosen for the last export, for the next one. Without the password.</summary>
    public ExportChoice LastExport { get; set => field = value with { Password = "", Since = null, Until = null }; } = new();

    private sealed record ClosingHistory(ChatNetwork Network, string Title, string Key, Task<HistoryEnd> End, ChatLine[] Waiting);

    private readonly List<ClosingHistory> _closingHistories = [];
    private bool _askingAboutHistory;

    internal void HistoryOnClosing(ChatNetwork network, Conversation closed)
    {
        if (Preferences.ClosedHistory == ClosedHistory.Keep)
        {
            return;
        }

        // Get in the queue before the first line of a reopened chat.
        var key = network.HistoryKey(closed.Name);
        var item = new ClosingHistory(network, closed.Title, key, History.EndAsync(network.Config.Id, key), network.WaitingIn(key));
        if (Preferences.ClosedHistory == ClosedHistory.Delete)
        {
            _ = network.WatchAsync(DecideAsync([item]));
            return;
        }

        _closingHistories.Add(item);
        if (!_askingAboutHistory)
        {
            _ = network.WatchAsync(AskAboutHistoryAsync());
        }
    }

    private async Task AskAboutHistoryAsync()
    {
        _askingAboutHistory = true;
        try
        {
            while (_closingHistories.Count > 0)
            {
                if (Preferences.ClosedHistory == ClosedHistory.Ask)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(500), Clock);
                }

                var closed = _closingHistories.ToArray();
                _closingHistories.Clear();
                await DecideAsync(closed);
            }
        }
        finally
        {
            _askingAboutHistory = false;
        }
    }

    private async Task DecideAsync(ClosingHistory[] closed)
    {
        List<(ClosingHistory Buffer, SavedConversation Saved)> histories = [];
        foreach (var item in closed)
        {
            try
            {
                var end = await item.End;
                if (end.Count > 0)
                {
                    var id = item.Network.Config.Id;
                    histories.RemoveAll(h => h.Saved.NetworkId == id && h.Saved.Name == item.Key);
                    histories.Add((item, new SavedConversation(id, item.Key, end.Count, default, default) { End = end }));
                }
            }
            catch (HistoryException e)
            {
                item.Network.Tell($"The history of {item.Title} is kept because it couldn't be read: {e.Message}");
            }
        }

        if (histories.Count == 0 || Preferences.ClosedHistory == ClosedHistory.Keep)
        {
            return;
        }

        var export = false;
        var remember = false;
        if (Preferences.ClosedHistory == ClosedHistory.Ask)
        {
            var first = histories[0].Buffer;
            var start = histories.Count == 1 ? $"{first.Title} is closed. Its" : $"{Wording.Count(histories.Count, "buffer", "buffers")} are closed. Their";
            var amount = Wording.Count(histories.Sum(h => h.Saved.Count), "line", "lines");
            if (Client is not { } client || await client.AskAsync(new Question("History of closed buffers",
                $"{start} history of {amount} is still on this computer. Deleting it can't be undone, but text logs and bookmarks stay.",
            [
                new("what", "What to do with it", "keep")
                {
                    Kind = ExtensionSettingKind.Choice,
                    Choices = ["keep", "delete", "export"],
                    ChoiceLabels = ["Keep it", "Delete it", "Export it to a text file, then delete it"],
                },
                new("always", "Always keep or delete it from now on, without asking", "off") { Kind = ExtensionSettingKind.Switch },
            ])) is not [var what, var always])
            {
                return;
            }

            export = what == "export";
            remember = always == "on";
            if (export && remember)
            {
                first.Network.Tell("Always works only for keeping and deleting, so AppleCat asks again the next time");
                remember = false;
            }

            if (!export && what != "delete")
            {
                if (remember && what == "keep")
                {
                    Preferences.ClosedHistory = ClosedHistory.Keep;
                    SaveSoon();
                }

                return;
            }
        }

        foreach (var (buffer, saved) in histories)
        {
            await DeleteClosedAsync(buffer, saved, export);
        }

        if (remember)
        {
            Preferences.ClosedHistory = ClosedHistory.Delete;
            SaveSoon();
        }
    }

    private async Task DeleteClosedAsync(ClosingHistory buffer, SavedConversation saved, bool export)
    {
        var title = buffer.Title;
        var prefix = "";
        if (export)
        {
            var usual = ExportPath([saved], new());
            var path = usual;
            for (var number = 2; File.Exists(path); number++)
            {
                path = Path.ChangeExtension(usual, null) + $" {number}{Path.GetExtension(usual)}";
            }

            var (result, read) = await WriteHistoryAsync([saved], path, new(), false, null, beforeDeletion: true, default);
            if (result.Problem is { } problem)
            {
                buffer.Network.Tell($"The history of {title} is kept, because it couldn't be exported: {problem}");
                return;
            }

            if (read is not [var one] || one.End != saved.End || one.Read != saved.Count || result.Lines != saved.Count)
            {
                buffer.Network.Tell($"The history of {title} was exported, but not deleted, as it changed meanwhile");
                return;
            }

            prefix = $"{Wording.Count(result.Lines, "line", "lines")} of {title} exported to {path}, ";
        }

        if (await DeleteHistoryAsync(saved) is null)
        {
            buffer.Network.Tell(prefix + (export ? "but its history couldn't be deleted. The error log says why" : $"The history of {title} couldn't be deleted. The error log says why"));
        }
        else
        {
            buffer.Network.ForgetWaiting(buffer.Waiting);
            var rest = await NewerLinesAsync(saved);
            if (rest.Length > 0)
            {
                buffer.Network.Tell(prefix + (export ? "and its history up to when you closed it is deleted" : $"The history of {title} up to when you closed it is deleted") + rest);
            }
            else if (export)
            {
                buffer.Network.Tell(prefix + "and its history is deleted");
            }
        }
    }

    // The number in /deletehistory's answer and what its confirmation can remove belong together.
    private readonly Dictionary<(string Network, string Name), SavedConversation> _deleteQuestions = [];

    internal void AskedToDelete(SavedConversation saved) => _deleteQuestions[(saved.NetworkId, saved.Name)] = saved;

    internal SavedConversation ConfirmedDeletion(SavedConversation saved) =>
        _deleteQuestions.Remove((saved.NetworkId, saved.Name), out var asked) ? asked : saved;

    /// <summary>Deletes the lines kept so far. Text logs, and what the server keeps, stay.</summary>
    public void DeleteHistory(string networkId, string key) => _ = TellDeletionAsync(networkId, key);

    private async Task TellDeletionAsync(string networkId, string key)
    {
        if (await DeleteHistoryAsync(networkId, key) is null)
        {
            var text = $"The history of {key} couldn't be deleted. The error log says why";
            if (Networks.FirstOrDefault(n => n.Config.Id == networkId) is { } network)
            {
                network.Tell(text);
            }
            else
            {
                Announcer.Say(text);
            }
        }
    }

    /// <summary>The number of lines deleted, or null when the disk didn't let it.</summary>
    public Task<int?> DeleteHistoryAsync(string networkId, string key) =>
        DeleteHistoryAsync(new SavedConversation(networkId, key, 0, default, default));

    /// <summary>Deletes only the history counted for the question. Newer messages stay in the buffer.</summary>
    public async Task<int?> DeleteHistoryAsync(SavedConversation saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        try
        {
            var network = saved.End is null ? Networks.FirstOrDefault(n => n.Config.Id == saved.NetworkId) : null;
            var waiting = network?.WaitingIn(saved.Name);
            var end = saved.End ?? await History.EndAsync(saved.NetworkId, saved.Name);
            var count = await History.ForgetAsync(saved.NetworkId, saved.Name, end.LastId);
            if (count is not null)
            {
                OpenOf(saved.NetworkId, saved.Name)?.ClearThrough(end.LastId);
                network?.ForgetWaiting(waiting!);
            }

            return count;
        }
        catch (HistoryException)
        {
            return null;
        }
    }

    /// <summary>What is still there after deleting a history that was counted earlier.</summary>
    public async Task<string> NewerLinesAsync(SavedConversation saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        try
        {
            var end = await History.EndAsync(saved.NetworkId, saved.Name);
            return end.Count switch
            {
                0 => "",
                1 => ". 1 newer line stays",
                _ => $". {Wording.Count(end.Count, "newer line", "newer lines")} stay",
            };
        }
        catch (HistoryException e)
        {
            return $". The rest of the history couldn't be counted: {e.Message}";
        }
    }

    /// <summary>Whether a kept conversation is in the list of buffers now.</summary>
    public bool IsOpen(SavedConversation saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        return OpenOf(saved.NetworkId, saved.Name) is not null;
    }

    /// <summary>
    /// Shows a kept conversation again without joining the channel. Until it is closed or joined, it
    /// is only there to be read. Null for a network that was removed: that can only be exported.
    /// </summary>
    public Conversation? OpenKept(SavedConversation saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        if (Networks.FirstOrDefault(n => n.Config.Id == saved.NetworkId) is not { } network)
        {
            return null;
        }

        var name = NameOf(saved);
        var conversation = network.Rules.IsChannel(name) ? network.Open(name, ConversationKind.Channel) : network.OpenChat(name);
        Current = conversation;
        return conversation;
    }
}
