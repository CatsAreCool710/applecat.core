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
    /// <summary>What comes after /away: the reason, and for how long. Null when the time isn't one.</summary>
    private static (string Reason, TimeSpan? Time)? ReadAway(CommandCall c)
    {
        var (first, after) = CommandCall.Split(c.Rest);
        if (!first.Equals("-time", StringComparison.OrdinalIgnoreCase))
        {
            return (c.Rest, null);
        }

        var (time, reason) = CommandCall.Split(after);
        var now = c.App.Clock.GetUtcNow();
        return DoNotDisturb.Read(time, now) is { } until ? (reason, until - now) : null;
    }

    private static Task<bool> NoTime(CommandCall c) => Problem(c, "That isn't a time. Type 30 for minutes, 2h, or 1d");

    private static IEnumerable<Command> ShortCommands() =>
    [
        new("url", "[NUMBER, copy NUMBER, goto NUMBER or -all]", "Opens the newest link here, copies it, or goes to its message. 2 is the second newest. With -all, lists the links of every buffer", Url),
        new("markread", "[NAME or -all]", "Marks this buffer, another or all of them as read", c =>
        {
            var all = IsAll(c.Rest);
            var wanted = c.Rest.Length == 0 ? c.Conversation : c.Network.Find(c.Rest) ?? (c.App.Search(c.Rest) is [var found, ..] ? found : null);
            if (!all && wanted is null)
            {
                return Problem(c, $"There is no buffer {c.Rest}");
            }

            foreach (var one in all ? [.. c.App.Conversations] : new[] { wanted! })
            {
                one.MarkAllRead();
            }

            return Answer(c, all ? "All marked as read" : $"{wanted!.SpokenTitle} marked as read");
        }),
        new("wii", "NICK", "Looks up a user, with idle time from the server they are on", c =>
            (c.Rest.Length > 0 ? CommandCall.Split(c.Rest).First : c.Conversation.IsPrivate ? c.Conversation.Nick : null) is { } nick
                ? c.Network.SendAsync("WHOIS", nick, nick) : Usage(c, "wii")),
        new("describe", "NAME ACTION", "Sends an action to a nick or channel", c =>
        {
            var (name, text) = CommandCall.Split(c.Rest);
            return text.Length == 0 ? Usage(c, "describe") : c.Network.SayToAsync(name, text, MessageKind.Action, null);
        }),
        new("onotice", "[CHANNEL] MESSAGE", "Sends a notice to the ops of a channel", c => c.TakeChannel() is ({ } channel, { Length: > 0 } text)
            ? c.Network.SayToAsync("@" + channel, text, MessageKind.Notice, null) : Usage(c, "onotice")),
        new("wall", "[CHANNEL] MESSAGE", "Sends a notice to the ops of a channel that says where it is for, as wall_format has it", c => c.TakeChannel() is ({ } channel, { Length: > 0 } text)
            ? c.Network.SayToAsync("@" + channel, WallText(c.Network.Preferences.WallFormat, channel, text), MessageKind.Notice, null) : Usage(c, "wall")),
        new("anick", "NICK", "Changes your nick on every connected network", c => c.Rest.Length == 0 ? Usage(c, "anick")
            : OnEach(c, n => n.SendAsync("NICK", CommandCall.Split(c.Rest).First))),
        new("aaway", "[-time 30m] [REASON]", "Sets you away on every connected network, or back when you type nothing after it", c =>
            ReadAway(c) is not { } away ? NoTime(c) : OnEach(c, n => c.Rest.Length == 0 ? n.ComeBackAsync() : n.GoAwayAsync(away.Reason, away.Time),
                // Nobody sees that on a bouncer itself. Its answer would count as one more network.
                n => !n.HasNoNetwork || (c.Rest.Length == 0 && n.IsAway))),
        new("partall", "[REASON]", "Parts every channel of this network", async c =>
        {
            var channels = c.Network.Conversations.Where(o => o.Kind == ConversationKind.Channel).ToList();
            foreach (var channel in channels)
            {
                await c.Network.CloseAsync(channel, c.Rest);
                if (c.Network.Find(channel.Name) is not null)
                {
                    // The server wasn't told, and it would be the same with the others.
                    return false;
                }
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
        new("rmrejoins", "", "Doesn't go back to the channels that you were just kicked from", c =>
        {
            var waiting = c.App.Networks.SelectMany(n => n.StopRejoining()).ToList();
            return Answer(c, waiting.Count == 0 ? "No channel is waiting to be joined again" : $"Not going back to {Phrases.Join(waiting)}");
        }),
        Alone("save", "Saves all settings now. AppleCat does that by itself too, a moment after each change", async c =>
            await c.App.SaveNowAsync() is { } problem ? await Problem(c, "Settings couldn't be saved: " + problem) : await Answer(c, "Settings saved")),
        new("beep", "[SOUND]", "Plays a sound, such as in an alias or a timer. Alone, it is the one for mentions", c =>
            PlaySounds(c, c.Rest.Length > 0 ? c.Rest : Sounds.All.First(s => s.Event == SoundEvent.Mention).File)),
        new("cat", "[-all] FILE", "Shows a text file here that only you see", Cat),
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
    ];

    private static async Task<bool> LagAsync(CommandCall c)
    {
        if (c.Rest.Length > 0 && !IsAll(c.Rest))
        {
            return await Usage(c, "lag");
        }

        var networks = IsAll(c.Rest) ? c.App.Networks.Where(n => n.IsConnected).ToList() : [c.Network];
        var lags = await Task.WhenAll(networks.Select(async n => (Network: n, Lag: await n.MeasureLagAsync())));
        return lags.Length == 0 ? await Problem(c, "Not connected")
            : await Answer(c, string.Join(". ", lags.Select(l => $"Lag to {l.Network.SpokenName}: " + (l.Lag is { } lag ? Wording.Lag(lag)
                : l.Network.IsConnected ? "no answer yet" : "not connected"))));
    }

    /// <summary>Shows a text file, only to the user.</summary>
    private static async Task<bool> Cat(CommandCall c)
    {
        const int Most = 200;
        var showsAll = CommandCall.Split(c.Rest).First.Equals("-all", StringComparison.OrdinalIgnoreCase);
        var name = (showsAll ? CommandCall.Split(c.Rest).After : c.Rest).Trim('"');
        if (name.Length == 0)
        {
            return await Usage(c, "cat");
        }

        List<string> lines = [];
        try
        {
            await foreach (var line in File.ReadLinesAsync(Uploads.PathOf(name)))
            {
                if (line.Contains('\0', StringComparison.Ordinal))
                {
                    return await Problem(c, $"{Path.GetFileName(name)} isn't a text file");
                }

                lines.Add(line);
                if (lines.Count > Most && !showsAll)
                {
                    break;
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return await Problem(c, $"Can't read {name}: {e.Message}");
        }

        var isMore = lines.Count > Most && !showsAll;
        c.App.Write(c.Conversation, lines.Take(isMore ? Most : lines.Count).Append(
            isMore ? $"Those are the first {Most} lines. /cat -all {name} shows all of it" : lines.Count == 0 ? "The file is empty" : "").Where(l => l.Trim().Length > 0));
        return true;
    }

    private static async Task<bool> DnsAsync(CommandCall c)
    {
        var asked = CommandCall.Split(c.Rest).First;
        if (asked.Length == 0)
        {
            return await Usage(c, "dns");
        }

        if (c.Network.UsesProxy)
        {
            return await Problem(c, "Not looked up, because it wouldn't go through the proxy");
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

    private static async Task<bool> OnEach(CommandCall c, Func<ChatNetwork, Task<bool>> run, Func<ChatNetwork, bool>? isMeant = null)
    {
        var networks = c.App.Networks.Where(n => n.IsConnected && isMeant?.Invoke(n) != false).ToList();
        foreach (var network in networks)
        {
            await run(network);
        }

        return networks.Count > 0 || await Problem(c, c.App.Networks.Any(n => n.IsConnected) ? "Only the bouncer itself is connected, and none of your networks" : "Not connected");
    }

    private static Task<bool> Url(CommandCall c)
    {
        var (word, after) = CommandCall.Split(c.Rest);
        if (IsAll(word))
        {
            var all = c.App.Conversations.SelectMany(LinksIn).OrderBy(l => l.Line.Time).TakeLast(50).ToList();
            foreach (var (where, line, link) in all)
            {
                Show(c, $"{where.Title}, {line.Sender}: {link}", line.IsSecret);
            }

            return Answer(c, all.Count == 0 ? "No links" : $"{Wording.Count(all.Count, "link", "links")} listed");
        }

        var copies = word.Equals("copy", StringComparison.OrdinalIgnoreCase);
        var isGoing = word.Equals("goto", StringComparison.OrdinalIgnoreCase);
        var number = copies || isGoing ? after : c.Rest;
        var back = 1;
        if (number.Length > 0 && (!int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out back) || back == 0))
        {
            return Usage(c, "url");
        }

        var found = LinksIn(c.Conversation).ToList();
        if (back > found.Count)
        {
            return Answer(c, found.Count switch
            {
                0 => "No links here",
                1 => "There is only 1 link here",
                _ => $"There are only {found.Count} links here",
            });
        }

        var wanted = found[^back];
        return isGoing ? GoTo(c, (wanted.Where, wanted.Line), "")
            : copies ? Ask(c.With(wanted.Link), WindowRequest.Copy)
            : c.App.OpeningOf(wanted.Link) is { Problem: { } problem } ? Problem(c, problem)
            : Ask(c.With(wanted.Link), WindowRequest.Browse);
    }
}
