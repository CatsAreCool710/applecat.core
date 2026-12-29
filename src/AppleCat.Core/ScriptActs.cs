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

using System.Security.Cryptography;
using System.Text;

namespace AppleCat.Core;

/// <summary>What only the user may change, and how a script's doing is told from theirs, also when it comes later.</summary>
public sealed partial class ChatApp
{
    private readonly AsyncLocal<UserAct?> _script = new();

    /// <summary>What is being done now is what a script wants, whoever set it off.</summary>
    internal bool IsScriptActing => _script.Value?.IsGoingOn == true;

    /// <summary>Does what a script wants. A connection or timer that starts then goes on without counting as the script.</summary>
    internal async Task<T> AsScriptAsync<T>(Func<Task<T>> what)
    {
        var act = new UserAct();
        _script.Value = act;
        try
        {
            return await what();
        }
        finally
        {
            act.IsGoingOn = false;
        }
    }

    // ---- Commands that are kept for later: aliases, keys, what is done on connecting, and messages for later.

    /// <summary>These can keep a command for later.</summary>
    internal static bool KeepsCommands(string command) => command is "alias" or "bind" or "network" or "server" or "channel" or "schedule" or "import";

    /// <summary>All commands that are kept, whoever set them.</summary>
    private IEnumerable<string> KeptCommands() =>
    [
        .. Settings.Aliases.Values, .. Preferences.CommandKeys.Values, .. Settings.Later.Select(l => l.Text), .. Networks.SelectMany(n => n.Config.CommandsOnConnect),
        .. Networks.SelectMany(n => n.Config.Channels.SelectMany(c => Commands.SplitCommands(Secrets.Find(Core.Secrets.ChannelCommand(n.Config.Id, c.Name)) ?? ""))),
    ];

    /// <summary>Not the command itself, as there can be a password in it.</summary>
    private static string SumOf(string command) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(command.Trim().TrimStart('/', '^').Trim())))[..32];

    /// <summary>Does a command that can keep others, and notes which of them are a script's.</summary>
    internal async Task<bool> KeepingAsync(string typed, Func<Task<bool>> run)
    {
        var isScript = IsScriptActing;
        var before = isScript ? KeptCommands().ToHashSet(StringComparer.Ordinal) : null;
        try
        {
            return await run();
        }
        finally
        {
            var now = KeptCommands().ToList();
            var known = Settings.ScriptCommands.Count;
            if (before is not null)
            {
                Settings.ScriptCommands = [.. Settings.ScriptCommands.Union(now.Where(c => !before.Contains(c)).Select(SumOf)).Intersect(now.Select(SumOf))];
            }
            else if (known > 0)
            {
                // What the user types is theirs, also when a script had set the same.
                Settings.ScriptCommands = [.. Settings.ScriptCommands.Except(now.Where(c => c.Length > 0 && typed.Contains(c.Trim().TrimStart('/', '^'), StringComparison.Ordinal)).Select(SumOf))];
            }

            if (Settings.ScriptCommands.Count != known || before is not null)
            {
                SaveSoon();
            }
        }
    }

    /// <summary>Does a command that was kept. One that a script set goes on counting as the script's.</summary>
    internal Task<bool> DoKeptAsync(string command, Func<Task<bool>> run) =>
        Settings.ScriptCommands.Count > 0 && !IsScriptActing && Settings.ScriptCommands.Contains(SumOf(command)) ? AsScriptAsync(run) : run();
}
