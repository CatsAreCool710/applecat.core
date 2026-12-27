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

    private Conversation? OpenOf(string networkId, string key) =>
        Networks.FirstOrDefault(n => n.Config.Id == networkId) is { } network ? network.Conversations.FirstOrDefault(c => c.IsTalk && network.HistoryKey(c.Name) == key) : null;

    /// <summary>The file that a conversation is written to when none was chosen.</summary>
    public string ExportPath(string network, string name) => Path.Combine(LogFolder, $"{TextLog.FileName(network)} {TextLog.FileName(name)}.txt");

    /// <summary>Writes everything that is kept from a conversation to a text file. Gives how many lines, or what went wrong.</summary>
    public async Task<(int Count, string? Problem)> ExportAsync(string networkId, string key, string path)
    {
        var all = await History.FindAsync(networkId, key, l => !l.IsDeleted, null, 0, 0, int.MaxValue);
        if (all.Count == 0)
        {
            return (0, "No history for this conversation");
        }

        try
        {
            if (Path.GetDirectoryName(Path.GetFullPath(path)) is { } folder)
            {
                Directory.CreateDirectory(folder);
            }

            await File.WriteAllLinesAsync(path, all.Lines.Select(l => TextLog.Write(l!)));
            return (all.Count, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return (0, e.Message);
        }
    }

    /// <summary>Deletes everything that is kept from a conversation, and clears it if it is open. Text logs, and what the server keeps, stay.</summary>
    public void DeleteHistory(string networkId, string key)
    {
        History.Forget(networkId, key);
        OpenOf(networkId, key)?.Clear();
    }
}
