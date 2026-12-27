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

using AppleCat.Irc.Session;

namespace AppleCat.Core;

/// <summary>A list that a server keeps for the user.</summary>
public enum ServerListKind
{
    /// <summary>Whose messages the server holds back.</summary>
    Silence,

    /// <summary>Who may write while the user only takes messages from some, which is user mode +g.</summary>
    Accept,
}

/// <summary>Reads and changes the lists that a server keeps for the user, for a window in place of lines.</summary>
public sealed class ServerLists(ChatNetwork network)
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);
    private (ServerListKind Kind, List<string> Found, TaskCompletionSource<IReadOnlyList<string>> Done)? _asked;

    /// <summary>Whether this server has the list. Few have both.</summary>
    public bool Has(ServerListKind kind) => network.IsConnected && (kind == ServerListKind.Silence
        ? network.Rules.Tokens.ContainsKey("SILENCE") : network.Rules.Tokens.ContainsKey("CALLERID") || network.Rules.Tokens.ContainsKey("ACCEPT"));

    /// <summary>What is in a list, or null when the server didn't say.</summary>
    public async Task<IReadOnlyList<string>?> AskAsync(ServerListKind kind)
    {
        _asked?.Done.TrySetCanceled();
        var done = new TaskCompletionSource<IReadOnlyList<string>>();
        _asked = (kind, [], done);
        if (!await (kind == ServerListKind.Silence ? network.SendAsync("SILENCE") : network.SendAsync("ACCEPT", "*")))
        {
            _asked = null;
            return null;
        }

        try
        {
            return await done.Task.WaitAsync(Limit, network.App.Clock);
        }
        catch (Exception e) when (e is TimeoutException or OperationCanceledException)
        {
            return null;
        }
        finally
        {
            if (_asked?.Done == done)
            {
                _asked = null;
            }
        }
    }

    public Task<bool> ChangeAsync(ServerListKind kind, string who, bool isAdded)
    {
        ArgumentNullException.ThrowIfNull(who);
        return kind == ServerListKind.Silence ? network.SendAsync("SILENCE", (isAdded ? "+" : "-") + who) : network.SendAsync("ACCEPT", (isAdded ? "" : "-") + who);
    }

    /// <summary>A reply that belongs to a list that was asked for, and so isn't shown as a line.</summary>
    internal bool Take(ServerReplyEvent e)
    {
        if (_asked is not { } asked)
        {
            return false;
        }

        // Servers have the user's own nick before it, or not, and some a time or flags after it.
        var words = e.Context.Append(e.Text).SelectMany(w => w.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Where(w => !network.Names.Equals(w, network.Nick)).ToList();
        switch (e.Code, asked.Kind)
        {
            case ("271", ServerListKind.Silence):
                asked.Found.AddRange(words.Take(1));
                return true;
            case ("281", ServerListKind.Accept):
                asked.Found.AddRange(words);
                return true;
            case ("272", ServerListKind.Silence) or ("282", ServerListKind.Accept):
                asked.Done.TrySetResult(asked.Found);
                return true;
            default:
                return false;
        }
    }
}
