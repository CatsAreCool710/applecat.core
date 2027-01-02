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

using AppleCat.Irc.Net;
using AppleCat.Irc.Session;

namespace AppleCat.Core;

/// <summary>Does what the options say that AppleCat was started with.</summary>
public sealed partial class ChatApp
{
    private static readonly TimeSpan StartLimit = TimeSpan.FromSeconds(60);

    /// <summary>No network is connected to by itself this time.</summary>
    public bool StaysOffline { get; private set; }

    /// <summary>Scripts and plugins weren't loaded this time, although some are on.</summary>
    public bool LeavesExtensions { get; private set; }

    /// <summary>
    /// Takes what matters before anything is connected to. To be called before <see cref="StartAsync"/>.
    /// Where no nick was ever given, the one from the options stays, and answers what setup asks.
    /// </summary>
    public void Take(StartOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        (StaysOffline, LeavesExtensions) = (options.StaysOffline, options.LeavesExtensions);
        if (options.Nick is not { } nick)
        {
            return;
        }

        if (!Settings.IsSetUp && Networks.All(n => n.Config.Nick.Length == 0))
        {
            UseNick(nick);
            Settings.IsSetUp = true;
            SaveSoon();
        }
        else
        {
            foreach (var network in Networks)
            {
                network.UseForNow(nick);
            }
        }
    }

    /// <summary>What only a start can do, by the option for it.</summary>
    private static IEnumerable<string> OnlyAtStart(StartOptions options) =>
        new[] { options.StaysOffline ? "--no-connect" : null, options.LeavesExtensions ? "--no-scripts" : null }.OfType<string>();

    /// <summary>
    /// Connects, joins and runs the commands, at the start once nothing is asked any more, or when AppleCat
    /// was started again while it was running.
    /// </summary>
    /// <param name="isRunning">It was running already, so its nick changes now, and not at the start.</param>
    public async Task FollowAsync(StartOptions options, bool isRunning = false)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (isRunning && OnlyAtStart(options).ToList() is { Count: > 0 } late)
        {
            TellProblem($"AppleCat is running already, so {Wording.And(late)} {(late.Count == 1 ? "wasn't" : "weren't")} used. Close it first");
        }

        var network = Current?.Network;
        int? at = null;
        if (options.Connect is { } where)
        {
            network = Commands.ServerFor(this, where, out at, out var problem);
            if (network is null)
            {
                TellProblem(problem);
                return;
            }

            if (options.Channel is null)
            {
                Current = network.Server;
            }
        }

        if (options.Nick is { } nick && (isRunning || options.Connect is not null))
        {
            // With a network, it is meant for that one.
            foreach (var one in options.Connect is not null ? [network!] : Networks.ToList())
            {
                one.UseForNow(nick);
                if (one.IsConnected && one.Nick != nick)
                {
                    await one.SendAsync(irc => irc.ChangeNickAsync(nick));
                }
            }
        }

        if (options.Channel is { } channel)
        {
            if (network is null || network.Config.Servers.IsEmpty)
            {
                TellProblem($"AppleCat doesn't know which network {channel} is on. Add --connect and its name");
                return;
            }

            if (network.IsConnected && (at is null || network.ServerIndex == at))
            {
                await JoinAsync(network, channel);
            }
            else
            {
                channel = network.Rules.IsChannel(channel) ? channel : "#" + channel;
                _joining = (network, channel, Ask());
                network.JoinOnConnecting(channel, null);
                await network.ConnectAsync(at);
            }
        }
        else if (options.Connect is not null && network is not null && (!network.IsConnected || (at is not null && network.ServerIndex != at)))
        {
            await network.ConnectAsync(at);
        }

        if (options.Commands.Count == 0)
        {
            return;
        }

        if (network is not null)
        {
            // That it connects is told a moment later. Whoever starts offline has nothing to wait for.
            if (options.Connect is not null || options.Channel is not null)
            {
                await UntilAsync(network, () => network.State != ConnectionState.Disconnected, TimeSpan.FromSeconds(5));
            }

            // Most commands need the connection, and those about a channel need us in it.
            await UntilAsync(network, () => network.State == ConnectionState.Disconnected || (network.IsConnected
                && (options.Channel is not { } wanted || (network.Find(wanted) ?? network.Find("#" + wanted)) is { IsIn: true })), StartLimit);
        }

        foreach (var command in options.Commands)
        {
            if (Current is { } open && !IsLeaving)
            {
                await Commands.TypedAsync(this, open, command);
            }
        }
    }

    /// <summary>Waits until something is so with a network, but not for ever.</summary>
    private async Task UntilAsync(ChatNetwork network, Func<bool> isSo, TimeSpan limit)
    {
        var until = Clock.GetTimestamp();
        while (!isSo() && !IsLeaving && Networks.Contains(network) && Clock.GetElapsedTime(until) < limit)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), Clock);
        }
    }
}
