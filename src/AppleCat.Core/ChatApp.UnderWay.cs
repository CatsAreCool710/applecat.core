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

public sealed partial class ChatApp
{
    private const int MostNamed = 5;

    /// <summary>
    /// The question to ask before AppleCat closes, also for an update, while files, uploads or direct chats are
    /// still under way, or a long text that wouldn't come back in the message box. Null when nothing would be lost.
    /// </summary>
    public string? WhatClosingCutsOff()
    {
        List<string> all =
        [
            .. Files.All.Where(t => t.State is TransferState.Waiting or TransferState.Running).Select(t => t.Title + (t is { State: TransferState.Running, Percent: { } percent } ? $" ({percent}%)" : " (waiting)")),
            .. Uploads.Running.Where(u => u.Text is null).Select(u => $"the upload of {u.Name} for {u.Where.TalkName} ({u.Percent}%)"),
            .. Uploads.UnsavedTexts.Select(u => $"a long text for {u.Where.TalkName}"),
            .. DirectChats.All.Where(c => c.State is DirectChatState.Waiting or DirectChatState.Open).Select(c => $"the direct chat with {c.Nick}"),
        ];
        return all.Count == 0 ? null
            : $"If AppleCat closes now, this is cut off: {Phrases.Join(all.Count > MostNamed ? [.. all.Take(MostNamed), $"{all.Count - MostNamed} more"] : all)}. Close anyway?";
    }
}
