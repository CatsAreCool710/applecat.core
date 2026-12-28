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

using System.Text.Json;
using AppleCat.Irc.Session;

namespace AppleCat.Core;

/// <summary>
/// Who was away when AppleCat was closed, so that how long they are goes on when it is opened again
/// soon, as after an update. Servers don't tell since when someone is away.
/// </summary>
internal sealed class AwayKept(ChatApp app)
{
    private Dictionary<string, AwayMemory>? _all;

    private string Place => Path.Combine(app.DataFolder, "away.json");

    /// <summary>Those of a network, or null.</summary>
    public AwayMemory? Of(string networkId) => (_all ??= Read()).GetValueOrDefault(networkId);

    private Dictionary<string, AwayMemory> Read()
    {
        try
        {
            if (File.Exists(Place))
            {
                var text = File.ReadAllText(Place);

                // It counts once. After that, it is old.
                File.Delete(Place);
                return JsonSerializer.Deserialize<Dictionary<string, AwayMemory>>(text) ?? [];
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            // Then the time starts now.
        }

        return [];
    }

    /// <summary>Before the networks are left.</summary>
    public async Task SaveAsync()
    {
        Dictionary<string, AwayMemory> all = [];
        foreach (var network in app.Networks)
        {
            if (await network.WhoIsAwayAsync() is { People.Count: > 0 } memory)
            {
                all[network.Config.Id] = memory;
            }
        }

        try
        {
            if (all.Count > 0)
            {
                await using var file = PrivateFile.Create(Place);
                await JsonSerializer.SerializeAsync(file, all);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // It is only for convenience.
        }
    }
}
