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
using AppleCat.Irc.Net;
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
            ? c.Network.SayToAsync("@" + channel, text, MessageKind.Notice, null) : Usage(c, "onotice"), "wallchops", "wall"),
        new("anick", "NICK", "Changes your nick on every connected network", c => c.Rest.Length == 0 ? Usage(c, "anick")
            : OnEach(c, n => n.SendAsync("NICK", CommandCall.Split(c.Rest).First))),
        new("aaway", "[REASON]", "Sets you away on every connected network, or back when you give no reason", c =>
            OnEach(c, n => c.Rest.Length == 0 ? n.SendAsync("AWAY") : n.SendAsync("AWAY", ChatNetwork.OneLine(c.Rest)))),
        new("partall", "[REASON]", "Parts every channel of this network", async c =>
        {
            var channels = c.Network.Conversations.Where(o => o.Kind == ConversationKind.Channel).ToList();
            foreach (var channel in channels)
            {
                await c.Network.CloseAsync(channel, c.Rest);
            }

            return channels.Count > 0 || await Problem(c, "You are in no channels here");
        }),
        new("rmreconns", "", "Stops every network that is waiting to reconnect", async c =>
        {
            var waiting = c.App.Networks.Where(n => n.State is not (ConnectionState.Connected or ConnectionState.Disconnected)).ToList();
            foreach (var network in waiting)
            {
                await network.DisconnectAsync();
            }

            return await Answer(c, waiting.Count == 0 ? "No network is reconnecting" : $"Stopped {string.Join(", ", waiting.Select(n => n.Title))}");
        }),
        new("dns", "NICK or HOST", "Looks up the addresses of a host, or the names of an address", DnsAsync),
        new("spell", "[WORD]", "Spells a word, or the nick of the last person who spoke here", c =>
        {
            var word = c.Rest.Length > 0 ? c.Rest : c.Conversation.Lines.LastOrDefault(l => l is { IsChat: true, IsOwn: false })?.Sender ?? "";
            return word.Length == 0 ? Problem(c, "Nobody has spoken here") : Answer(c, Wording.Spell(word));
        }),
        new("hush", "", "Stops speaking what is being spoken", c =>
        {
            c.App.Announcer.Silence();
            return Yes;
        }, "stfu"),
        new("sysinfo", "[-me]", "Tells this conversation about your computer. With -me, only you", c => Tells(c, "$sysname $sysrelease ($sysbuild, $sysarch), "
            + (c.App.HasVariable("cpu") ? "$cpu, " : "") + "$cores threads, $memory memory, $storage, up $uptime")),
        new("np", "[-me]", "Tells this conversation what is playing. With -me, only you", c => c.App.HasVariable("track") && Variables.Fill("$track", c.Network).Length > 0
            ? Tells(c, "is listening to $track", MessageKind.Action) : Problem(c, "Nothing is playing"), "nowplaying"),
    ];

    /// <summary>Says something with variables in it here, or only to the user.</summary>
    private static Task<bool> Tells(CommandCall c, string text, MessageKind kind = MessageKind.Message)
    {
        text = Variables.Fill(text, c.Network, c.Conversation);
        return c.Rest.Equals("-me", StringComparison.OrdinalIgnoreCase) || !c.Conversation.IsTalk ? Answer(c, text) : c.Network.SayAsync(c.Conversation, text, kind);
    }

    private static async Task<bool> LagAsync(CommandCall c)
    {
        var networks = c.Rest.Equals("all", StringComparison.OrdinalIgnoreCase) ? c.App.Networks.Where(n => n.IsConnected).ToList() : [c.Network];
        var lags = await Task.WhenAll(networks.Select(async n => (Network: n, Lag: await n.MeasureLagAsync())));
        return lags.Length == 0 ? await Problem(c, "Not connected")
            : await Answer(c, string.Join(". ", lags.Select(l => $"Lag to {l.Network.SpokenName}: " + (l.Lag is { } lag ? Wording.Lag(lag)
                : l.Network.IsConnected ? "no answer yet" : "not connected"))));
    }

    private static async Task<bool> DnsAsync(CommandCall c)
    {
        var asked = CommandCall.Split(c.Rest).First;
        if (asked.Length == 0)
        {
            return await Usage(c, "dns");
        }

        if (c.Network.Config.UseProxy)
        {
            return await Problem(c, "Not looked up, because it wouldn't go through the proxy of this network");
        }

        var host = c.Conversation.FindPerson(asked)?.Member.User.Host ?? asked;
        try
        {
            var isAddress = System.Net.IPAddress.TryParse(host, out var address);
            var found = isAddress ? [(await System.Net.Dns.GetHostEntryAsync(address!)).HostName]
                : (await System.Net.Dns.GetHostAddressesAsync(host)).Select(a => a.ToString()).ToArray();
            return await Answer(c, $"{host}: {string.Join(", ", found)}");
        }
        catch (Exception e) when (e is System.Net.Sockets.SocketException or ArgumentException)
        {
            return await Problem(c, $"Nothing found for {host}");
        }
    }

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
