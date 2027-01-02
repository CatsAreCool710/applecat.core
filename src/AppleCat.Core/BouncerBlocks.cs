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

using AppleCat.Irc.Protocol;
using AppleCat.Irc.Session;

namespace AppleCat.Core;

/// <summary>
/// The people that a bouncer hides in all programs of its user. soju has this. It hides them itself from
/// programs that don't ask for the list. AppleCat asks, to show the list, and so it gets their messages and hides them.
/// </summary>
public sealed class BouncerBlocks(ChatNetwork network)
{
    internal const string Key = "soju.im/blocked";

    /// <summary>What the bouncer hides: what someone says, and not that they come and go.</summary>
    private const Levels Hidden = Levels.Msgs | Levels.Public | Levels.Notices | Levels.PubNotices | Levels.Ctcps | Levels.Actions | Levels.Invites | Levels.Dcc | Levels.DccMsgs;

    /// <summary>What the bouncer told so far, until it is done. Null after that.</summary>
    private HashSet<string>? _told = [];

    /// <summary>The bouncer of this network can do it, and is connected.</summary>
    public bool IsAvailable => _told is null && network.IsConnected;

    /// <summary>Who is blocked, as far as it is known.</summary>
    public IReadOnlyList<string> Nicks => network.Config.Blocked;

    public bool Has(string nick) => network.Config.Blocked.Contains(nick, network.Names);

    /// <summary>Why nobody can be blocked here now, or null.</summary>
    public string? WhyNot => IsAvailable ? null
        : network.Config.Bouncer != BouncerKind.Soju && network.FoundBouncer == BouncerKind.Soju ? $"Choose soju as the bouncer in the settings of {network.Title} first"
        : network.Config.Bouncer != BouncerKind.Soju ? $"Only a bouncer can block people for all your programs, and {network.Title} has none that does"
        : !network.IsConnected ? "Not connected"
        : $"The bouncer of {network.Title} can't block people";

    /// <summary>What is wrong with a name to block, or null.</summary>
    public string? WhyNotNick(string nick)
    {
        ArgumentNullException.ThrowIfNull(nick);
        return nick.Length == 0 || nick[0] == '*' || nick.Any(" !@*?,:".Contains) || network.Rules.IsChannel(nick) ? "The bouncer blocks a nick, not a mask or channel"
            : network.Names.Equals(nick, network.Nick) ? "That is you" : null;
    }

    /// <summary>Blocks someone in all programs, or stops that. False when it can't be done.</summary>
    public bool Set(string nick, bool isBlocked)
    {
        if (!IsAvailable || WhyNotNick(nick) is not null)
        {
            return false;
        }

        Take(nick, isBlocked);
        _ = network.SendAsync(irc => irc.SetMetadataAsync(nick, Key, isBlocked ? "1" : "0"));
        return true;
    }

    /// <summary>What to say after that.</summary>
    public static string Said(ChatNetwork network, string nick, bool isBlocked, bool was = false)
    {
        ArgumentNullException.ThrowIfNull(network);
        return isBlocked ? $"{nick} is {(was ? "already " : "")}blocked on {network.Title}, in all your programs"
            : was ? $"{nick} is no longer blocked on {network.Title}" : $"{nick} wasn't blocked on {network.Title}";
    }

    internal bool Hides(IrcSource who, Levels level) =>
        (level & Hidden) != Levels.None && network.Config.Blocked.Count > 0 && network.Config.Bouncer == BouncerKind.Soju && Has(who.Name);

    /// <summary>A new connection: the bouncer tells everything again.</summary>
    internal void Reset() => _told = [];

    internal void Handle(MetadataEvent e)
    {
        if (e.Key != Key || e.Target.Length == 0 || e.Target[0] == '*' || network.Rules.IsChannel(e.Target))
        {
            return;
        }

        if (_told is null)
        {
            Take(e.Target, e.Value == "1");
        }
        else if (e.Value == "1")
        {
            _told.Add(e.Target);
        }
        else
        {
            _told.RemoveWhere(n => network.Names.Equals(n, e.Target));
        }
    }

    internal void Handle(MetadataFollowedEvent e)
    {
        if (_told is not { } told)
        {
            return;
        }

        if (e.Keys.Contains(Key))
        {
            _told = null;
            Keep([.. told]);
        }
        else if (e.Keys.Any(k => k.StartsWith("soju.im/", StringComparison.Ordinal)))
        {
            // An older one that knows the others and not this. Nobody must stay hidden without a way to see that.
            Keep([]);
        }
    }

    private void Take(string nick, bool isBlocked)
    {
        if (Has(nick) != isBlocked)
        {
            Keep(isBlocked ? [.. network.Config.Blocked, nick] : [.. network.Config.Blocked.Where(n => !network.Names.Equals(n, nick))]);
        }
    }

    private void Keep(List<string> nicks)
    {
        if (!nicks.SequenceEqual(network.Config.Blocked, network.Names))
        {
            // A new list each time, as the one for ignored people.
            network.Config.Blocked = nicks;
            network.App.SaveSoon();
            network.App.SilenceAll();
        }
    }
}
