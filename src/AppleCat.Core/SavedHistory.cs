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

    /// <summary>Writes what is kept from a conversation to a text file. Gives how many lines, or what went wrong.</summary>
    public async Task<(int Count, string? Problem)> ExportAsync(string networkId, string key, string path, ExportChoice? choice = null)
    {
        choice ??= new ExportChoice();
        var since = choice.Since ?? DateTimeOffset.UnixEpoch;
        bool Fits(StoredLine l) => !l.IsDeleted && (!choice.IsOnlyMessages || l.Kind is LineKind.Message or LineKind.Action or LineKind.Notice);
        var page = await History.PageAsync(networkId, key, since, null, ExportPage);

        // The file is only made when there is something for it.
        while (!page.IsEmpty && !page.Any(Fits))
        {
            page = await History.PageAsync(networkId, key, since, page[^1], ExportPage);
        }

        if (page.IsEmpty)
        {
            return (0, NothingKept);
        }

        var count = 0;
        try
        {
            if (Path.GetDirectoryName(Path.GetFullPath(path)) is { } folder)
            {
                Directory.CreateDirectory(folder);
            }

            try
            {
                PrivateFile.Prepare(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Some USB sticks know nothing about whose file it is. What really fails, fails below.
            }

            // What comes in while it is written is for the next time.
            var end = Clock.GetUtcNow();
            await using var file = new StreamWriter(path);
            for (; !page.IsEmpty; page = await History.PageAsync(networkId, key, since, page[^1], ExportPage))
            {
                foreach (var line in page.Where(Fits))
                {
                    var text = TextLog.Write(line);
                    await file.WriteLineAsync(choice.HidesAddresses && line.Kind is not (LineKind.Message or LineKind.Action or LineKind.Notice) ? Address().Replace(text, "") : text);
                    count++;
                }

                if (page[^1].Time > end)
                {
                    break;
                }
            }

            return (count, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return (0, e.Message);
        }
    }

    /// <summary>Writes each conversation of a network, or of all, to a file of its own in a folder.</summary>
    public async Task<(int Files, string? Problem)> ExportAllAsync(string? networkId, string folder, ExportChoice? choice = null)
    {
        var files = 0;
        string? trouble = null;
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var saved in (await History.ListAsync()).Where(s => networkId is null || s.NetworkId == networkId))
        {
            var network = Networks.FirstOrDefault(n => n.Config.Id == saved.NetworkId)?.Title ?? saved.NetworkId;
            var path = Path.Combine(folder, Path.GetFileName(ExportPath(network, saved.Name)));
            var (name, ending) = (Path.GetFileNameWithoutExtension(path), Path.GetExtension(path));

            // Two channels can have the same name once it has only what file names can have in them.
            for (var number = 2; !used.Add(path); number++)
            {
                path = Path.Combine(folder, $"{name} ({number}){ending}");
            }

            if (File.Exists(path))
            {
                // One that is there from before stays, and the others go on.
                trouble ??= $"There is a file {path} already";
                continue;
            }

            var (count, problem) = await ExportAsync(saved.NetworkId, saved.Name, path, choice);
            if (count > 0)
            {
                files++;
            }
            else if (problem is not null && problem != NothingKept)
            {
                trouble ??= problem;
            }
        }

        return (files, trouble ?? (files == 0 ? NothingKept : null));
    }

    private const int ExportPage = 2000;
    private const string NothingKept = "No history for this buffer";

    /// <summary>Where someone connects from, behind their nick.</summary>
    [System.Text.RegularExpressions.GeneratedRegex(@" ?\([^()\s@]+@[^()\s]+\)")]
    private static partial System.Text.RegularExpressions.Regex Address();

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

/// <summary>What of a history goes into a file.</summary>
public sealed record ExportChoice
{
    /// <summary>Only from then on.</summary>
    public DateTimeOffset? Since { get; init; }

    /// <summary>What people said, without joins and the like.</summary>
    public bool IsOnlyMessages { get; init; }

    /// <summary>Leaves out where people connect from.</summary>
    public bool HidesAddresses { get; init; }
}
