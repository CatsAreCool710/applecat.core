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

/// <summary>Makes a reply clear to those whose programs don't show what it answers.</summary>
internal static class Replies
{
    /// <summary>
    /// The text of a reply: with the nick it is for in a channel, and with the start of the message
    /// it answers. Also where the server passes on which one that is, since not everyone's program shows it.
    /// </summary>
    public static string Write(Conversation where, ChatLine line, string text)
    {
        var preferences = where.Network.App.Preferences;
        var quotes = preferences.QuotesReplies && MayQuote(where, line);
        var names = preferences.NamesInReplies && where.Kind == ConversationKind.Channel && !line.IsOwn && !StartsWith(text, line.Sender);
        if (quotes)
        {
            text = Quote(line) + text;
        }

        return names ? $"{line.Sender}: {text}" : text;
    }

    /// <summary>A reply without the quote at its start, for where what it answers is shown anyway. The nick before it stays.</summary>
    public static string WithoutQuote(string text, ChatLine answered)
    {
        var name = answered.Sender + ": ";
        var at = text.StartsWith(name, StringComparison.OrdinalIgnoreCase) ? name.Length : 0;
        var quote = Quote(answered);
        return !answered.IsDeleted && text.AsSpan(at).StartsWith(quote, StringComparison.Ordinal) ? text.Remove(at, quote.Length) : text;
    }

    private static string Quote(ChatLine line) => $"({Wording.Shorten(line.ShownPlainText)}) - ";

    /// <summary>Only what everyone there could read already.</summary>
    private static bool MayQuote(Conversation where, ChatLine line) =>
        !line.IsDeleted && line.OnlyFor.Length == 0 && !line.IsPrivateInChannel && (!line.IsSecret || where.IsEncrypted)
        && where.Lines.Contains(line);

    private static bool StartsWith(string text, string nick) =>
        text.TrimStart('@').StartsWith(nick, StringComparison.OrdinalIgnoreCase)
        && (text.TrimStart('@').Length == nick.Length || text.TrimStart('@')[nick.Length] is ':' or ',' or ' ');
}
