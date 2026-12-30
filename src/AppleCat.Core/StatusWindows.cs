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

/// <summary>
/// Where the servers write: a Status window for each network, or one for all of them. That one is a
/// buffer of the user's with the servers as its parts, so typing goes to the network that was used
/// there last. A Status window can be closed. It goes on taking its lines and stays out of the list
/// until the user opens it. When AppleCat has nothing else to show, it is there as long as that is so.
/// </summary>
public sealed partial class Conversation
{
    private const string OneName = "Status";

    /// <summary>The server's own buffer, or the one with the servers of all networks.</summary>
    public bool IsStatus => Kind == ConversationKind.Server || Window?.IsStatus == true;

    /// <summary>The user closed this Status window. For a server, also when it is in one with the others.</summary>
    public bool IsStatusClosed
    {
        get => !Network.App.HasOwnStatus && (Buffer.Window is { IsStatus: true } window ? window.IsClosed : Kind == ConversationKind.Server && Network.Config.HidesStatus);
        internal set
        {
            if (Buffer.Window is { IsStatus: true } window)
            {
                window.IsClosed = value;
            }
            else if (Kind == ConversationKind.Server)
            {
                Network.Config.HidesStatus = value;
            }
        }
    }

    /// <summary>What it is under in a list with branches: its server, when that has a row. Null for a row at the top.</summary>
    public Conversation? Above => IsTalk && !IsPart && Network.Server.IsListed ? Network.Server : null;

    /// <summary>Nothing in the list says which network it is on, and there are several.</summary>
    internal bool NamesNetwork { get; private set; }

    /// <summary>Its name for the list, with the network when nothing else there says that.</summary>
    public string ListedName => Kind == ConversationKind.Server ? Network.Title : NamesNetwork ? $"{Name} ({Network.Title})" : Name;

    internal void LookAtNetworkName(bool namesNetwork)
    {
        if (NamesNetwork != namesNetwork)
        {
            NamesNetwork = namesNetwork;
            OnPropertyChanged(nameof(ListedName));
            OnPropertyChanged(nameof(Spoken));
        }
    }

    internal static WindowConfig NewStatus(IEnumerable<WindowConfig> others) => new()
    {
        Name = others.Any(w => w.Name.Equals(OneName, StringComparison.OrdinalIgnoreCase)) ? "Server status" : OneName,
        IsStatus = true,
    };
}

public sealed partial class ChatApp
{
    /// <summary>
    /// The program shows what all servers write in a place of its own that is always there, as one in a
    /// terminal does. The Status windows that the user chose in another program with the same settings
    /// stay as they are, and count for nothing here.
    /// </summary>
    public bool HasOwnStatus { get; }

    /// <summary>The Status window for all networks, or null when each has its own.</summary>
    public Conversation? StatusWindow => Windows.FirstOrDefault(w => w.Window!.IsStatus);

    /// <summary>Makes or takes away the one for all networks, as the settings say.</summary>
    private void LookAtStatus()
    {
        var config = Settings.Windows.Find(w => w.IsStatus);
        if (HasOwnStatus || Preferences.UsesStatusWindow == config is not null)
        {
            return;
        }

        if (config is null)
        {
            if (Networks.Count > 0)
            {
                Settings.Windows.Insert(0, Conversation.NewStatus(Settings.Windows));
                PlaceWindows();
            }

            return;
        }

        Settings.Windows.Remove(config);
        if (Windows.FirstOrDefault(w => w.Window == config) is { } window)
        {
            var network = Current?.Buffer == window ? Current.Network : null;
            window.SetParts([]);
            Splits.Close(window);
            _used.Remove(window);
            if (network is not null)
            {
                Current = network.Server;
            }

            Windows.Remove(window);
        }
    }

    /// <summary>Opens the Status window of a network, or the one for all with typing going to that network.</summary>
    public void OpenStatus(ChatNetwork network)
    {
        ArgumentNullException.ThrowIfNull(network);
        network.Server.IsStatusClosed = false;
        Current = network.Server;
        LookAtList();
        SaveSoon();
    }

    /// <summary>Closes a Status window until the user opens it. False when it is the only buffer there is.</summary>
    public bool CloseStatus(Conversation status)
    {
        ArgumentNullException.ThrowIfNull(status);
        var buffer = status.Buffer;
        if (HasOwnStatus && buffer.IsStatus)
        {
            return false;
        }

        if (!buffer.IsStatus || (buffer.IsStatusClosed && !buffer.IsListed))
        {
            return true;
        }

        var all = Conversations.ToList();
        var at = all.IndexOf(buffer);
        if (all.Count < 2 && at >= 0)
        {
            return false;
        }

        _isOpeningOrClosing = true;
        TakeOwnWindow(buffer);
        Splits.Close(buffer);
        if (Current?.Buffer == buffer)
        {
            var others = all.Where(c => c != buffer).ToList();
            var here = others.Where(c => !HasOwnWindow(c)).ToList() is { Count: > 0 } inWindow ? inWindow : others;
            Current = (Preferences.AfterClosing == AfterClosing.Last ? LastUsed(c => !HasOwnWindow(c)) : null)
                ?? here.Find(c => all.IndexOf(c) > at && c.Network == buffer.Network && c.IsTalk)
                ?? here.LastOrDefault(c => all.IndexOf(c) < at) ?? here[0];
        }

        _isOpeningOrClosing = false;
        _used.RemoveAll(c => c.Buffer == buffer);
        buffer.IsStatusClosed = true;
        Closed(new(status.Kind == ConversationKind.Server ? status.Network : buffer.Network, buffer.Name, ConversationKind.Server));
        SoundClosed();
        LookAtList();
        SaveSoon();
        return true;
    }
}

public sealed partial class ChatNetwork
{
    /// <summary>What to go to here when the user didn't say: the Status window, or the first buffer while that is closed.</summary>
    internal Conversation? UsualPlace(Conversation? leaving = null) =>
        !Server.IsStatusClosed ? Server : Conversations.FirstOrDefault(c => c != leaving && c.IsTalk && (c.IsListed || c.IsPart));
}
