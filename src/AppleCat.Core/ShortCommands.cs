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

using System.Globalization;
using AppleCat.Irc.Session;

namespace AppleCat.Core;

/// <summary>Commands that save a few steps: links, reading marks, every network at once, and shorter names.</summary>
public static partial class Commands
{
    private static IEnumerable<Command> ShortCommands() =>
    [
        new("url", "[NUMBER, copy NUMBER or all]", "Opens the newest link here, or copies it. 2 is the second newest. With all, lists the links of every conversation", Url),
        new("markread", "[NAME or all]", "Marks this conversation, another or all of them as read", c =>
        {
            var all = c.Rest.Equals("all", StringComparison.OrdinalIgnoreCase);
            var wanted = c.Rest.Length == 0 ? c.Conversation : c.Network.Find(c.Rest) ?? (c.App.Search(c.Rest) is [var found, ..] ? found : null);
            if (!all && wanted is null)
            {
                return Problem(c, $"There is no conversation {c.Rest}");
            }

            foreach (var one in all ? [.. c.App.Conversations] : new[] { wanted! })
            {
                one.MarkAllRead();
            }

            return Answer(c, all ? "All marked as read" : $"{wanted!.SpokenTitle} marked as read");
        }, "mr"),
        new("wii", "NICK", "Looks up a user, with idle time from the server they are on", c =>
            (c.Rest.Length > 0 ? CommandCall.Split(c.Rest).First : c.Conversation.Kind == ConversationKind.Chat ? c.Conversation.Name : null) is { } nick
                ? c.Network.SendAsync("WHOIS", nick, nick) : Usage(c, "wii")),
        new("describe", "NAME ACTION", "Sends an action to a nick or channel", c =>
        {
            var (name, text) = CommandCall.Split(c.Rest);
            return text.Length == 0 ? Usage(c, "describe") : c.Network.SayToAsync(name, text, MessageKind.Action, null);
        }),
        new("onotice", "[CHANNEL] MESSAGE", "Sends a notice to the ops of a channel", c => c.TakeChannel() is ({ } channel, { Length: > 0 } text)
            ? c.Network.SayToAsync("@" + channel, text, MessageKind.Notice, null) : Usage(c, "onotice"), "wallchops"),
        new("anick", "NICK", "Changes your nick on every connected network", c => c.Rest.Length == 0 ? Usage(c, "anick")
            : OnEach(c, n => n.SendAsync("NICK", CommandCall.Split(c.Rest).First))),
        new("aaway", "[REASON]", "Sets you away on every connected network, or back when you give no reason", c =>
            OnEach(c, n => c.Rest.Length == 0 ? n.SendAsync("AWAY") : n.SendAsync("AWAY", ChatNetwork.OneLine(c.Rest)))),
    ];

    private static async Task<bool> OnEach(CommandCall c, Func<ChatNetwork, Task<bool>> run)
    {
        var networks = c.App.Networks.Where(n => n.IsConnected).ToList();
        foreach (var network in networks)
        {
            await run(network);
        }

        return networks.Count > 0 || await Problem(c, "Not connected");
    }

    private static Task<bool> Url(CommandCall c)
    {
        static IEnumerable<(Conversation Where, ChatLine Line, string Link)> Of(Conversation where) => where.Lines
            .Where(l => l is { IsChat: true, IsDeleted: false })
            .SelectMany(l => Links.Find(l.PlainText, where.Network.Rules).Select(k => (where, l, k.Target)))
            .Where(l => !where.Network.Rules.IsChannel(l.Target));
        var (word, after) = CommandCall.Split(c.Rest);
        if (word.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            var all = c.App.Conversations.SelectMany(Of).OrderBy(l => l.Line.Time).TakeLast(50).ToList();
            foreach (var (where, line, link) in all)
            {
                Show(c, $"{where.Title}, {line.Sender}: {link}", line.IsSecret);
            }

            return Answer(c, all.Count == 0 ? "No links" : $"{Wording.Count(all.Count, "link", "links")} listed");
        }

        var copies = word.Equals("copy", StringComparison.OrdinalIgnoreCase);
        var number = copies ? after : c.Rest;
        var back = 1;
        if (number.Length > 0 && (!int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out back) || back == 0))
        {
            return Usage(c, "url");
        }

        return Of(c.Conversation).Reverse().Skip(back - 1).Select(l => l.Link).FirstOrDefault() is { } wanted
            ? Ask(c.With(wanted), copies ? WindowRequest.Copy : WindowRequest.Browse) : Answer(c, "No links here");
    }
}
