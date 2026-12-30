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

/// <summary>What one network of a bouncer has in common with another, and what it must not have.</summary>
public sealed partial class ChatApp
{
    /// <summary>
    /// The settings of another network of the same bouncer: how the bouncer is reached, and the
    /// usual nick. All else is about one network only, above all what is sent on connecting. So
    /// each setting that belongs here is named, and a new one doesn't come along by itself.
    /// </summary>
    internal static NetworkConfig SameBouncer(NetworkConfig from)
    {
        ArgumentNullException.ThrowIfNull(from);
        var config = new NetworkConfig
        {
            Host = from.Host,
            Port = from.Port,
            UseTls = from.UseTls,
            ServerOptions = from.ServerOptions,
            OtherServers = [.. from.OtherServers],
            AcceptedCertificates = [.. from.AcceptedCertificates],
            CertificateFile = from.CertificateFile,
            Bouncer = from.Bouncer,
            BouncerUser = from.BouncerUser,
            UsesBouncerCertificate = from.UsesBouncerCertificate,
            Device = from.Device,
            Playback = from.Playback,
            ClearsPlayback = from.ClearsPlayback,
            SharesMutes = from.SharesMutes,
            SharesPins = from.SharesPins,
            UnwantedCapabilities = [.. from.UnwantedCapabilities],
            ProxyUse = from.ProxyUse,
            ProxyKind = from.ProxyKind,
            ProxyHost = from.ProxyHost,
            ProxyPort = from.ProxyPort,
            ProxyUser = from.ProxyUser,
            ConnectAtStart = from.ConnectAtStart,
            Nick = from.Nick,
            UserName = from.UserName,
            RealName = from.RealName,
        };

        // The way out of this computer.
        foreach (var name in (string[])["ip_version", "local_address"])
        {
            if (from.Own.TryGetValue(name, out var value))
            {
                config.Own[name] = value;
            }
        }

        return config;
    }

    /// <summary>
    /// Tells once of networks of a bouncer that send the same password on connecting. AppleCat
    /// copied that when it added one of them, but it can also be meant, so the user decides.
    /// </summary>
    private void TellCopiedCommands()
    {
        if (Settings.HasToldCopiedCommands)
        {
            return;
        }

        Settings.HasToldCopiedCommands = true;
        List<ChatNetwork> left = [.. Networks.Where(n => n.Config.Bouncer != BouncerKind.None && n.Config.CommandsOnConnect.Exists(Commands.HasSecret))];
        while (left.Count > 0)
        {
            var same = left.Where(n => n == left[0] || (n.IsOnSameBouncer(left[0]) && n.Config.CommandsOnConnect.SequenceEqual(left[0].Config.CommandsOnConnect))).ToList();
            left.RemoveAll(same.Contains);
            if (same.Count > 1)
            {
                var text = $"{Wording.And(same.Select(n => n.Title))} send the same commands on connecting, with a password in them. AppleCat may have copied them when it added a network from your bouncer. "
                    + $"Where they don't belong, take them away with /network modify -autosendcmd '' and the name, such as {CommandOptions.Quoted(same[^1].Title)}, and change that password";
                Announcer.Problem(text);
                same.ForEach(n => n.Tell(null, LineKind.Error, Levels.ClientError, text, isSaid: false));
            }
        }
    }
}
