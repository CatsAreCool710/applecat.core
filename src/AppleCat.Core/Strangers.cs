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
using AppleCat.Irc.Protocol;
using AppleCat.Irc.Session;

namespace AppleCat.Core;

/// <summary>Someone who isn't known yet, and what they wrote so far.</summary>
public sealed class HeldChat
{
    internal HeldChat(string nick) => Nick = nick;

    public string Nick { get; internal set; }

    /// <summary>Their address, as far as it is known.</summary>
    public string Address { get; internal set; } = "";

    public DateTimeOffset Since { get; internal set; }

    /// <summary>How many messages there were, more than are kept when there were many.</summary>
    public int Count { get; internal set; }

    internal List<MessageEvent> Messages { get; } = [];

    internal bool IsRefused { get; set; }
}

/// <summary>Lets only so many through within a time.</summary>
internal sealed class Few(TimeProvider clock, int most, TimeSpan within)
{
    private readonly Queue<long> _taken = [];

    public bool Take()
    {
        while (_taken.TryPeek(out var first) && clock.GetElapsedTime(first) > within)
        {
            _taken.Dequeue();
        }

        if (_taken.Count >= most)
        {
            return false;
        }

        _taken.Enqueue(clock.GetTimestamp());
        return true;
    }
}

/// <summary>
/// Private messages from people the user doesn't know wait here until the user takes them, when
/// that is wanted. They make no chat, and no more than one line and sound for each person.
/// </summary>
public sealed class Strangers
{
    private const int MostKept = 50;
    private const int MostPeople = 100;
    private const int MostTold = 5;
    private static readonly TimeSpan ToldWithin = TimeSpan.FromMinutes(1);
    private readonly ChatNetwork _network;
    private readonly Dictionary<string, HeldChat> _held;
    private readonly HashSet<string> _met;
    private readonly Queue<long> _told = [];

    internal Strangers(ChatNetwork network)
    {
        (_network, _held, _met) = (network, new Dictionary<string, HeldChat>(network.Names), new HashSet<string>(network.Names));
        foreach (var kept in network.Config.Requests.Where(r => r.Nick.Length > 0))
        {
            kept.Nick = DirectChats.IsName(kept.Nick) ? NetworkNames.Shown(kept.Nick) : kept.Nick;
            var held = new HeldChat(kept.Nick) { Address = kept.Address, Since = kept.Since, Count = kept.Count };
            var at = kept.Address.IndexOf('@', StringComparison.Ordinal);
            var source = at > 0 ? new IrcSource(kept.Nick, kept.Address[..at], kept.Address[(at + 1)..]) : new IrcSource(kept.Nick);
            held.Messages.AddRange(kept.Texts.Select(t => new MessageEvent
            {
                Sender = source,
                Conversation = kept.Nick,
                Text = t.Text,
                Time = t.Time,
                MessageId = t.Id,
                Kind = t.IsAction ? MessageKind.Action : MessageKind.Message,
            }));
            _held[kept.Nick] = held;
        }
    }

    /// <summary>Puts those who wait into the settings. What was encrypted isn't written down.</summary>
    internal void Remember() => _network.Config.Requests =
    [
        .. Waiting.Select(h => new HeldRequest
        {
            Nick = h.Nick, Address = h.Address, Since = h.Since, Count = h.Count,
            Texts = [.. h.Messages.Where(m => !m.IsEncrypted).Select(m => new HeldText { Time = m.Time, Text = m.Text, IsAction = m.Kind == MessageKind.Action, Id = m.MessageId })],
        }),
    ];

    /// <summary>Those who wait, the newest last.</summary>
    public IReadOnlyList<HeldChat> Waiting => [.. _held.Values.Where(h => !h.IsRefused).OrderBy(h => h.Since)];

    /// <summary>Someone came or went, or wrote more.</summary>
    private void Change()
    {
        _network.App.TellRequests();
        _network.App.SaveSoon();
    }

    /// <summary>Someone the user wrote to, or took a message from. It lasts while AppleCat runs, and longer for those in <see cref="NetworkConfig.Known"/>.</summary>
    internal void Meet(string nick) => _met.Add(nick);

    internal void Renamed(string from, string to)
    {
        if (_met.Contains(from))
        {
            _met.Add(to);
        }

        if (_held.Remove(from, out var held))
        {
            held.Nick = to;
            _held[to] = held;
            Change();
        }
    }

    /// <summary>The user has talked with them, or said that they are known.</summary>
    internal bool IsFamiliar(string nick) => _met.Contains(nick) || _network.Config.Known.Contains(nick, _network.Names) || _network.Config.Friends.Contains(nick, _network.Names);

    public bool IsKnown(string nick) => _met.Contains(nick) || _network.Find(nick) is not null
        || _network.Config.Known.Contains(nick, _network.Names) || _network.Config.Friends.Contains(nick, _network.Names)
        || (_network.Preferences.KnowsChannels && _network.Conversations.Any(c => c.Kind == ConversationKind.Channel && c.FindPerson(nick) is not null));

    /// <summary>Whether a message is one to keep back.</summary>
    internal bool Holds(MessageEvent e) => _network.Preferences.HoldsStrangers && !LineRedactor.IsKnownService(e.Sender.Name, e.Sender.Host) && !e.IsFromServerOperator && !IsKnown(e.Sender.Name);

    /// <summary>Keeps a message back if a stranger sent it. Returns whether it did.</summary>
    internal bool Hold(MessageEvent e)
    {
        var nick = e.Sender.Name;
        if (!Holds(e))
        {
            return false;
        }

        if (!_held.TryGetValue(nick, out var held))
        {
            if (_held.Count >= MostPeople)
            {
                _held.Remove(_held.Values.MinBy(h => (!h.IsRefused, h.Since))!.Nick);
            }

            _held[nick] = held = new HeldChat(nick) { Since = e.Time };
        }

        held.Address = e.Sender.Host is { } host ? $"{e.Sender.User}@{host}" : held.Address;

        // One line of Off-the-Record says all that there is to say of them, and a long message is many.
        if (e.Kind == MessageKind.Message && OtrLine.Read(e.Text) is not null && held.Messages.Exists(m => m.Kind == MessageKind.Message && OtrLine.Read(m.Text) is not null))
        {
            return true;
        }

        held.Count++;
        if (held.IsRefused)
        {
            return true;
        }

        held.Messages.Add(e);
        if (held.Messages.Count > MostKept)
        {
            held.Messages.RemoveAt(0);
        }

        if (held.Count == 1 && MayTell())
        {
            var who = held.Address.Length > 0 ? $"{nick} ({held.Address})" : nick;
            _network.Tell(null, LineKind.Info, Levels.ClientNotice, $"{who} wants to talk to you. /requests accept {nick} shows what they wrote, /requests refuse {nick} doesn't",
                place: RoutePlace.ServerAndCurrent);
            _network.App.Sound(SoundEvent.Notice, null);
        }

        Change();
        return true;
    }

    /// <summary>Many who come at once are one flood, which the list has and nobody needs to hear.</summary>
    private bool MayTell()
    {
        var clock = _network.App.Clock;
        while (_told.TryPeek(out var first) && clock.GetElapsedTime(first) > ToldWithin)
        {
            _told.Dequeue();
        }

        if (_told.Count >= MostTold)
        {
            return false;
        }

        _told.Enqueue(clock.GetTimestamp());
        return true;
    }

    /// <summary>Takes what someone wrote, which opens the chat with them. They aren't a stranger from then on.</summary>
    public bool Accept(string nick)
    {
        var isHeld = _held.Remove(nick, out var held);
        Meet(nick);
        if (!_network.Config.Known.Contains(nick, _network.Names))
        {
            _network.Config.Known.Add(nick);
            _network.App.SaveSoon();
        }

        foreach (var message in held?.Messages ?? [])
        {
            _network.HearHeld(message);
        }

        Change();
        return isHeld;
    }

    /// <summary>The user opened a chat with someone, who isn't a stranger then.</summary>
    internal void Opened(string nick)
    {
        if (_held.TryGetValue(nick, out var held) && !held.IsRefused)
        {
            Accept(nick);
        }
    }

    /// <summary>Forgets what someone wrote, and says nothing about what they still write until AppleCat ends.</summary>
    public bool Refuse(string nick)
    {
        if (!_held.TryGetValue(nick, out var held) || held.IsRefused)
        {
            return false;
        }

        held.IsRefused = true;
        held.Messages.Clear();
        Change();
        return true;
    }

    /// <summary>What there is to see of someone who waits, which is not yet what they wrote.</summary>
    public static string TextOf(HeldChat held)
    {
        ArgumentNullException.ThrowIfNull(held);
        return string.Create(CultureInfo.CurrentCulture, $"{held.Nick}{(held.Address.Length > 0 ? $" ({held.Address})" : "")}: {Wording.Count(held.Count, "message", "messages")} since {held.Since.ToLocalTime():t}");
    }
}
