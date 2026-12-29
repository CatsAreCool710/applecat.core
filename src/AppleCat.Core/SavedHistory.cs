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

/// <summary>What is kept from one conversation: writing it to a file, and deleting it.</summary>
public sealed partial class ChatApp
{
    /// <summary>What a kept conversation is called here, or its own name when it isn't open.</summary>
    public string NameOf(SavedConversation saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        return OpenOf(saved.NetworkId, saved.Name)?.Name
            ?? Networks.FirstOrDefault(n => n.Config.Id == saved.NetworkId)?.Config.Conversations.Find(c => c.Name.Equals(saved.Name, StringComparison.OrdinalIgnoreCase))?.Name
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
    public async Task<IReadOnlyList<SavedConversation>> KeptAsync() =>
        [.. (await History.ListAsync()).OrderBy(s => NetworkOf(s) ?? RemovedNetwork, StringComparer.CurrentCultureIgnoreCase).ThenBy(NameOf, StringComparer.CurrentCultureIgnoreCase)];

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
        var result = await ExportAsync([.. (await History.ListAsync()).Where(s => networkId is null || s.NetworkId == networkId)], folder, choice, isFolder: true);
        return (result.Files, result.Problem);
    }

    /// <summary>
    /// Writes histories to files. The path is that of the file when it is one: a zip file, or that
    /// of one conversation when not each day or month has its own. Otherwise it is a folder. A file
    /// that was chosen is replaced, but none that is in a folder already.
    /// </summary>
    public Task<ExportResult> ExportAsync(IReadOnlyList<SavedConversation> which, string path, ExportChoice? choice = null, bool isFolder = false, IProgress<int>? progress = null, CancellationToken stop = default)
    {
        ArgumentNullException.ThrowIfNull(which);
        choice ??= new ExportChoice();
        var sources = which.Select(s =>
        {
            var network = Networks.FirstOrDefault(n => n.Config.Id == s.NetworkId);
            var rules = network?.Rules ?? Irc.Protocol.ServerRules.Default;
            return new Exporter.Source(s, network?.Title ?? s.NetworkId, NameOf(s), rules.IsChannel(s.Name), rules);
        }).ToList();
        var now = Clock.GetUtcNow();

        // A long one takes a while, and a zip file has to be packed.
        return Task.Run(
            async () =>
            {
                using var exporter = new Exporter(History, choice, now, progress, stop);
                return await exporter.RunAsync(sources, path, isFolder).ConfigureAwait(false);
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
            : Path.Combine(LogFolder, $"Export {Clock.GetLocalNow():yyyy-MM-dd HH.mm}.txt"), null) + ending;
    }

    /// <summary>What was chosen for the last export, for the next one. Without the password.</summary>
    public ExportChoice LastExport { get; set => field = value with { Password = "", Since = null, Until = null }; } = new();

    /// <summary>Deletes everything that is kept from a conversation, and clears it if it is open. Text logs, and what the server keeps, stay.</summary>
    public void DeleteHistory(string networkId, string key) => _ = DeleteHistoryAsync(networkId, key);

    /// <summary>The same, and gives how many lines were deleted, or null when the disk didn't let it. Then nothing is cleared.</summary>
    public async Task<int?> DeleteHistoryAsync(string networkId, string key)
    {
        var count = await History.ForgetAsync(networkId, key);
        if (count is not null)
        {
            OpenOf(networkId, key)?.Clear();
        }

        return count;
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
