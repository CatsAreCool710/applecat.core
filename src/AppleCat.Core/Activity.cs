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

/// <summary>What is new in a conversation, by what matters most in it.</summary>
public enum ActivityKind
{
    /// <summary>Nothing, or it is muted.</summary>
    None,

    /// <summary>Lines of a level that counts as unread.</summary>
    Message,

    /// <summary>Private messages.</summary>
    Private,

    /// <summary>Mentions of the user.</summary>
    Mention,
}

public sealed partial class Conversation
{
    /// <summary>One of the unread lines mentions the user. <see cref="Mentions"/> counts private messages too.</summary>
    private bool _hasMention;

    /// <summary>
    /// What is new here, for its color in the list of conversations and the tabs. It goes by what counts as
    /// unread, and a muted conversation has none. It changes with <see cref="Spoken"/> and <see cref="IsMuted"/>.
    /// </summary>
    public ActivityKind Activity => Unread == 0 || IsMuted ? ActivityKind.None
        : IsPrivate ? ActivityKind.Private
        : Mentions == 0 ? ActivityKind.Message
        : _hasMention ? ActivityKind.Mention : ActivityKind.Private;
}
