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
/// Channels that a server says we joined, which nobody asked for here. A bouncer does that with
/// all of its channels, and services with a few. So they open like others, up to a number.
/// </summary>
public sealed partial class ChatNetwork
{
    /// <summary>With this many channels, one that nobody asked for doesn't open by itself any more.</summary>
    internal const int MostClaimed = 300;

    /// <summary>The same with a bouncer, which has all the channels of its user.</summary>
    internal const int MostFromBouncer = 1000;

    /// <summary>Channels that are being joined from here.</summary>
    private readonly HashSet<string> _joinsAsked;

    /// <summary>Those that we are in, by the word of the server, and that didn't open.</summary>
    private readonly Dictionary<string, JoinedEvent> _claimed;

    private readonly HashSet<string> _toldMany = [];

    /// <summary>Tells once for each connection that something doesn't open by itself any more.</summary>
    private void TellMany(string text)
    {
        if (_toldMany.Add(text))
        {
            Trouble(text);
        }
    }

    private bool LooksLikeBouncer => Config.Bouncer != BouncerKind.None
        || OfferedCapabilities.Keys.Any(c => c.StartsWith("soju.im/", StringComparison.OrdinalIgnoreCase) || c.StartsWith("znc.in/", StringComparison.OrdinalIgnoreCase));

    private bool MayOpenJoined(JoinedEvent e)
    {
        if (_joinsAsked.Remove(e.Channel) || Find(e.Channel) is not null || Config.Channels.Exists(c => Names.Equals(c.Name, e.Channel))
            || Config.Channels.Count < (LooksLikeBouncer ? MostFromBouncer : MostClaimed))
        {
            return true;
        }

        if (_claimed.Count < MostFromBouncer)
        {
            _claimed[e.Channel] = e;
        }

        TellMany($"The server says that you are in more channels than the {Config.Channels.Count} here. Further ones don't open by themselves. /join and the name opens one");
        return false;
    }

    /// <summary>Opens those that we are in already, where the server may not answer when they are joined again. Null when there are none.</summary>
    private Task<bool>? OpenClaimed(string[] channels)
    {
        if (!IsConnected || channels.Length == 0 || !Array.TrueForAll(channels, _claimed.ContainsKey))
        {
            return null;
        }

        foreach (var channel in channels)
        {
            if (_claimed.Remove(channel, out var joined))
            {
                Joined(joined);
            }
        }

        // Who is there was told before it was open.
        return SendAsync("NAMES", string.Join(',', channels));
    }
}
