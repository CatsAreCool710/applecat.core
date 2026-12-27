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

using System.Collections.Immutable;
using AppleCat.Irc.Text;

namespace AppleCat.Core;

/// <summary>A message that the user wants to find again, with a note of their own.</summary>
/// <param name="Place">What the conversation was called, with its network, for when that isn't there any more.</param>
public sealed record Bookmark(long Id, string NetworkId, string Conversation, string Place, DateTimeOffset Time, LineKind Kind, string Sender, string Text, string Note)
{
    /// <summary>For going to it.</summary>
    public FoundLine Found => new(NetworkId, Conversation, new StoredLine(Time, Kind, Sender, Text));

    public override string ToString() =>
        $"{(Note.Length > 0 ? Note + ", " : "")}{(Kind == LineKind.Action ? $"{Sender} " : $"{Sender}: ")}{FormattedText.Strip(Text)}, {Place}, {Wording.Moment(Time)}";
}

/// <summary>Messages kept by themselves, whatever happens to the history they are from.</summary>
public sealed class Bookmarks(ChatApp app)
{
    /// <summary>Raised after one was added, changed or removed.</summary>
    public event Action? Changed;

    /// <summary>The newest first.</summary>
    public Task<ImmutableArray<Bookmark>> ListAsync() => app.History.BookmarksAsync();

    /// <summary>Keeps a message, or changes the note when it is kept already. Returns why it can't be, or null.</summary>
    public string? Add(Conversation shown, ChatLine line, string note = "")
    {
        ArgumentNullException.ThrowIfNull(shown);
        ArgumentNullException.ThrowIfNull(line);
        var home = ChatApp.HomeOf(shown, line);
        if (!line.IsChat || line.IsDeleted)
        {
            return "Only messages can be bookmarked";
        }

        if (line.IsSecret && !home.Network.Preferences.KeepsEncrypted)
        {
            return "Encrypted messages aren't kept, so this one can't be bookmarked. The setting keep_encrypted changes that";
        }

        var place = home.Kind == ConversationKind.Server ? home.Network.Title : $"{home.Title} on {home.Network.Title}";
        app.History.AddBookmark(new(0, home.Network.Config.Id, home.Network.HistoryKey(home.Name), place, line.Time, line.Kind, line.Sender, line.Text, note.Trim()));
        Changed?.Invoke();
        return null;
    }

    public void Note(Bookmark bookmark, string note)
    {
        ArgumentNullException.ThrowIfNull(bookmark);
        app.History.NoteBookmark(bookmark.Id, note.Trim());
        Changed?.Invoke();
    }

    public void Remove(Bookmark bookmark)
    {
        ArgumentNullException.ThrowIfNull(bookmark);
        app.History.RemoveBookmark(bookmark.Id);
        Changed?.Invoke();
    }
}
