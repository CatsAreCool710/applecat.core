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

/// <summary>What happens to a channel that we are in when its buffer is closed in a window.</summary>
public enum JoinedClosing
{
    /// <summary>It is left and closed.</summary>
    Leave,

    /// <summary>The user is asked first.</summary>
    Ask,

    /// <summary>It is only left. Closing it once more closes it.</summary>
    KeepOpen,
}

/// <summary>What the usual key for closing closes.</summary>
public enum CloseKey
{
    Buffer,
    Window,
}

/// <summary>A buffer that was closed, with what it takes to have it back.</summary>
internal sealed record ClosedBuffer(ChatNetwork Network, string Name, ConversationKind Kind)
{
    /// <summary>How a channel was in the settings, or null when it wasn't.</summary>
    public ChannelConfig? Channel { get; init; }

    /// <summary>The key of the channel, which isn't written anywhere.</summary>
    public string? Key { get; init; }

    /// <summary>We were in the channel.</summary>
    public bool WasIn { get; init; }

    /// <summary>A buffer of the user's own, and what was in it.</summary>
    public WindowConfig? Window { get; init; }

    public IReadOnlyList<HeldPlace> Places { get; init; } = [];
}

public sealed partial class ChatApp
{
    private const int MostClosed = 50;

    /// <summary>What the user closed since AppleCat started, the last one last.</summary>
    private readonly List<ClosedBuffer> _closed = [];

    internal void Closed(ClosedBuffer buffer)
    {
        _closed.Add(buffer);
        if (_closed.Count > MostClosed)
        {
            _closed.RemoveAt(0);
        }
    }

    private void ForgetClosed(ChatNetwork network)
    {
        var other = Networks.FirstOrDefault(n => n != network);
        for (var i = _closed.Count - 1; i >= 0; i--)
        {
            var closed = _closed[i];
            if (closed.Network != network)
            {
                continue;
            }

            // A buffer of the user's own can be opened on another network.
            if (closed.Window is { } window && other is not null)
            {
                if (window.Network == network.Config.Id)
                {
                    window.Network = "";
                }

                _closed[i] = closed with { Network = other };
            }
            else
            {
                _closed.RemoveAt(i);
            }
        }
    }

    /// <summary>Whether <see cref="ReopenBufferAsync"/> has something to open.</summary>
    public bool CanReopen => _closed.Exists(CanOpen);

    private bool CanOpen(ClosedBuffer closed) => closed.Window is { } window ? Networks.Count > 0 && !Windows.Any(w => w.Name.Equals(window.Name, StringComparison.OrdinalIgnoreCase))
        : Networks.Contains(closed.Network) && closed.Network.IsShown
            && (closed.Kind == ConversationKind.Server ? closed.Network.Server.IsStatusClosed : closed.Network.Find(closed.Name) is null);

    /// <summary>
    /// Opens the buffer that the user closed last, and goes to it. A channel is joined again when we
    /// were in it. The next time, it is the one that was closed before it. False when there is none.
    /// </summary>
    public async Task<bool> ReopenBufferAsync()
    {
        // One that is open again by now, or whose network is gone, is no longer of use.
        _closed.RemoveAll(c => !CanOpen(c));
        if (_closed.Count == 0)
        {
            return false;
        }

        var closed = _closed[^1];
        _closed.RemoveAt(_closed.Count - 1);
        if (closed.Window is not { } window)
        {
            await closed.Network.ReopenAsync(closed);
            return true;
        }

        window.Places.AddRange(closed.Places.Where(p => !Settings.Windows.Exists(w => w.Places.Exists(o => o.Network == p.Network && o.Name == p.Name))));
        Settings.Windows.Add(window);
        PlaceWindows();
        LookAtList();
        Current = Windows.First(w => w.Window == window);
        SaveSoon();
        return true;
    }
}

public sealed partial class ChatNetwork
{
    /// <summary>
    /// Closes a buffer as the user does it in a window, with a key, a menu or the mouse. For a channel
    /// that we are in, the user chose what that does. A command that was typed does what it says.
    /// </summary>
    public async Task CloseByHandAsync(Conversation conversation)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        if (conversation.IsProtected)
        {
            App.Reply(conversation, Wording.Protected(conversation));
            return;
        }

        if (conversation is not { Kind: ConversationKind.Channel, IsIn: true } || !IsConnected)
        {
            await CloseAsync(conversation);
            return;
        }

        // The answer to the first press isn't here yet.
        if (_staying.Contains(conversation.Name) || _closing.Contains(conversation.Name) || !_isAskedToClose.Add(conversation))
        {
            return;
        }

        try
        {
            switch (App.Preferences.JoinedClosing)
            {
                case JoinedClosing.KeepOpen:
                    await LeaveAsync(conversation, staysOpen: true);
                    return;
                case JoinedClosing.Ask when App.Client is { } client
                    && await client.AskAsync(new Question($"Leave {conversation.Title}?", $"You are in {conversation.Title}. Closing it leaves the channel.", []) { Yes = "Leave and close" }) is null:
                    return;
            }

            // It can have been closed another way while the question was open.
            if (Conversations.Contains(conversation))
            {
                await CloseAsync(conversation);
            }
        }
        finally
        {
            _isAskedToClose.Remove(conversation);
        }
    }

    private readonly HashSet<Conversation> _isAskedToClose = [];

    /// <summary>What it takes to have a channel or chat back that is about to be closed.</summary>
    private ClosedBuffer ToReopen(Conversation conversation)
    {
        var channel = Config.Channels.Find(c => Names.Equals(c.Name, conversation.Name));
        return new(this, conversation.Name, conversation.Kind)
        {
            Channel = channel,
            Key = App.Secrets.Find(Core.Secrets.ChannelKey(Config.Id, conversation.Name)),
            WasIn = conversation.Kind == ConversationKind.Channel && (IsConnected ? conversation.IsIn : channel is { IsLeft: false }),
        };
    }

    internal async Task ReopenAsync(ClosedBuffer closed)
    {
        if (closed.Kind == ConversationKind.Server)
        {
            App.OpenStatus(this);
            return;
        }

        if (closed.Kind == ConversationKind.Chat)
        {
            App.Current = OpenChat(closed.Name);
            return;
        }

        if (closed.Channel is { } channel && !Config.Channels.Exists(c => Names.Equals(c.Name, closed.Name)))
        {
            Config.Channels.Add(channel);
            App.Secrets.Keep(Core.Secrets.ChannelKey(Config.Id, closed.Name), closed.Key);
            RefreshSettings();
        }

        App.Current = Open(closed.Name, ConversationKind.Channel);
        App.SaveSoon();
        if (closed.WasIn && IsConnected)
        {
            await JoinAsync(closed.Name);
        }
        else if (closed.WasIn)
        {
            JoinAgain(closed.Name);
        }
    }
}
