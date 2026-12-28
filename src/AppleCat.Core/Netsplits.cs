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

using AppleCat.Irc.Session;

namespace AppleCat.Core;

/// <summary>
/// When servers lose each other, everyone on the other side quits at once, and joins again later.
/// That is told in one line for each channel, instead of one for each person.
/// </summary>
public sealed partial class ChatNetwork
{
    private const int MostSplitUsers = 5000;
    private static readonly TimeSpan SplitPause = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan LongestSplit = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan SplitMemory = TimeSpan.FromHours(1);

    /// <summary>Those of one split who quit, or who are back, in one channel. They are told of when no more come.</summary>
    private sealed record SplitGroup(string Channel, string Servers, bool AreBack, IrcEvent First, long Since)
    {
        public List<string> Nicks { get; } = [];

        public long LastAt { get; set; }
    }

    private readonly List<SplitGroup> _splits = [];

    /// <summary>Who quit in a split, by channel and nick, with the two servers and when.</summary>
    private readonly Dictionary<(string Channel, string Nick), (string Servers, long At)> _splitUsers = [];

    /// <summary>Whether this is part of a split, and is told together with the others.</summary>
    private bool HoldSplit(Conversation where, UserInfo who, IrcEvent e)
    {
        if (e.IsHistory || where.Kind != ConversationKind.Channel || !App.Preferences.FoldsNetsplits)
        {
            return false;
        }

        var user = (Key(where.Name), Key(who.Nick));
        string servers;
        switch (e)
        {
            case QuitEvent { IsNetsplit: true } quit:
                if (_splitUsers.Count >= MostSplitUsers)
                {
                    _splitUsers.Clear();
                }

                _splitUsers[user] = (servers = quit.Reason, App.Clock.GetTimestamp());
                break;
            case JoinedEvent join:
                var wasSplit = _splitUsers.Remove(user, out var split) && App.Clock.GetElapsedTime(split.At) < SplitMemory;
                if (!wasSplit && !join.IsNetjoin)
                {
                    return false;
                }

                servers = split.Servers ?? "";
                break;
            default:
                return false;
        }

        var now = App.Clock.GetTimestamp();
        var areBack = e is JoinedEvent;
        var group = _splits.Find(s => s.AreBack == areBack && s.Servers == servers && Names.Equals(s.Channel, where.Name));
        if (group is null)
        {
            _splits.Add(group = new SplitGroup(where.Name, servers, areBack, e, now));
        }

        group.Nicks.Add(who.Nick);
        group.LastAt = now;
        return true;
    }

    /// <summary>Tells of the splits that nobody was added to for a moment, or of all of them.</summary>
    private void TellSplits(bool all = false)
    {
        foreach (var split in _splits.Where(s => all || App.Clock.GetElapsedTime(s.LastAt) >= SplitPause || App.Clock.GetElapsedTime(s.Since) >= LongestSplit).ToList())
        {
            _splits.Remove(split);
            if (Find(split.Channel) is { } where)
            {
                Tell(where, LineKind.Traffic, split.AreBack ? Levels.Joins : Levels.Quits, Wording.Netsplit(split.Servers, split.Nicks, split.AreBack, split.AreBack ? Preferences.MostNetjoinNicks : Preferences.MostSplitNicks), split.First);
            }
        }
    }
}
