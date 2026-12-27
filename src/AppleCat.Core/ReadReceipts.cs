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

using AppleCat.Irc.Net;
using AppleCat.Irc.Session;

namespace AppleCat.Core;

/// <summary>
/// Tells people in private chats that their messages were read, and shows when they read ours. Both
/// have to want it. It is no standard: it is a tag that the programs which have this agree on.
/// </summary>
public sealed partial class ChatNetwork
{
    private const string ReadTag = "hexdroid.org/read";

    /// <summary>Says that the newest message of the open chat was read. Once for each.</summary>
    private void TellThatRead()
    {
        if (!App.Preferences.SendsReadReceipts || App.Current is not { Kind: ConversationKind.Chat } chat || chat.Network != this || !App.IsReading(chat) || !IsConnected
            || chat.Lines.LastOrDefault(l => l is { IsChat: true, IsOwn: false, MessageId: not null }) is not { MessageId: { } id } line
            || id == chat.ToldRead || !line.Sender.Equals(chat.Name, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        chat.ToldRead = id;
        _ = TellThatReadAsync(chat.Name, id);
    }

    private async Task TellThatReadAsync(string nick, string id)
    {
        try
        {
            if (_irc is { } irc)
            {
                await irc.SendTagAsync(nick, ReadTag, id);
            }
        }
        catch (Exception e) when (e is NotConnectedException or RequestFailedException or ObjectDisposedException or ArgumentException)
        {
            // This server doesn't pass it on. Nobody misses it.
        }
    }

    private void WasRead(ClientTagEvent e)
    {
        if (App.Preferences.SendsReadReceipts && e.Name == ReadTag && Find(e.Sender.Name) is { Kind: ConversationKind.Chat } chat
            && Names.Equals(e.Conversation, e.Sender.Name) && chat.Find(e.Value) is { IsOwn: true } line)
        {
            chat.WasReadUpTo(line);
        }
    }
}
