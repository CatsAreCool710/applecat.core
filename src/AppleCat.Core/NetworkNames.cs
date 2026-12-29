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
using AppleCat.Irc.Protocol;
using AppleCat.Irc.Session;

namespace AppleCat.Core;

/// <summary>
/// Keeps names from the network apart from those of direct chats, which begin with <see cref="DirectChats.Sign"/>.
/// Few servers allow such a nick. Where one does, that person is called "≡=ann" here, and is someone else than "=ann".
/// </summary>
internal static class NetworkNames
{
    private const char Mark = '≡';

    /// <summary>What a name from the network is called here.</summary>
    public static string Shown(string name) => IsMarked(name) ? Mark + name : name;

    /// <summary>What the server calls it.</summary>
    public static string OnServer(string name) => name.StartsWith(Mark) && IsMarked(name) ? name[1..] : name;

    /// <summary>Names that have the mark already get another, so that no two become one.</summary>
    private static bool IsMarked(string name) => name.TrimStart(Mark).StartsWith(DirectChats.Sign, StringComparison.Ordinal);

    private static bool IsChannel(string name) => DirectChats.IsName(name);

    /// <summary>The same with names that are safe here, or null for a channel that would pass for a direct chat.</summary>
    public static IrcEvent? Shown(IrcEvent happened) => happened switch
    {
        MessageEvent { Conversation: { } name } e when IsMarked(name) => e with
        {
            Conversation = Shown(name),
            Sender = e.IsOwn ? e.Sender : e.Sender with { Name = Shown(e.Sender.Name) },
        },
        MessageQueuedEvent e when IsMarked(e.Conversation) => e with { Conversation = Shown(e.Conversation) },
        SendFailedEvent e when IsMarked(e.Target) => e with { Target = Shown(e.Target) },
        TypingEvent e when IsMarked(e.Conversation) => e with { Conversation = Shown(e.Conversation) },
        ReactionEvent e when IsMarked(e.Conversation) => e with { Conversation = Shown(e.Conversation) },
        RedactedEvent e when IsMarked(e.Conversation) => e with { Conversation = Shown(e.Conversation) },
        ReadMarkerEvent e when IsMarked(e.Conversation) => e with { Conversation = Shown(e.Conversation) },
        ClientTagEvent e when IsMarked(e.Conversation) => e with { Conversation = Shown(e.Conversation) },
        PresenceEvent e when IsMarked(e.Nick) => e with { Nick = Shown(e.Nick) },
        AwayReplyEvent e when IsMarked(e.Nick) => e with { Nick = Shown(e.Nick) },
        JoinedEvent e when IsChannel(e.Channel) => null,
        PartedEvent e when IsChannel(e.Channel) => null,
        KickedEvent e when IsChannel(e.Channel) => null,
        ChannelModeChangedEvent e when IsChannel(e.Channel) => null,
        ChannelModesEvent e when IsChannel(e.Channel) => null,
        ChannelListEvent e when IsChannel(e.Channel) => null,
        ChannelCreatedEvent e when IsChannel(e.Channel) => null,
        ChannelKeyChangedEvent e when IsChannel(e.Channel) => null,
        ChannelRenamedEvent e when IsChannel(e.NewName) || IsChannel(e.OldName) => null,
        TopicEvent e when IsChannel(e.Channel) => null,
        TopicSetByEvent e when IsChannel(e.Channel) => null,
        MembersEvent e when IsChannel(e.Channel) => null,
        QuitEvent e when e.Channels.Any(IsChannel) => e with { Channels = [.. e.Channels.Where(c => !IsChannel(c))] },
        NickChangedEvent e when e.Channels.Any(IsChannel) => e with { Channels = [.. e.Channels.Where(c => !IsChannel(c))] },
        _ => happened,
    };
}
