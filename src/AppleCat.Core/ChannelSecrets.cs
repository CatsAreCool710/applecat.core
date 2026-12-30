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

/// <summary>What is kept for a channel apart from its settings: its key, and what runs after joining it.</summary>
public sealed partial class ChatNetwork
{
    /// <summary>Channels whose command needs a bot that isn't set, which is told once.</summary>
    private readonly HashSet<string> _toldOfBots = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether some of what runs after joining is for a bot, and none is set. That part never runs.</summary>
    internal static bool LacksBot(ChannelConfig channel, string? commands) =>
        commands?.Contains("$0", StringComparison.Ordinal) == true && MasksOf(channel).Length == 0;

    internal static string WithoutBot(string channel) =>
        $"The command of {channel} is for a bot, and none is set, so it doesn't run. /channel modify -bots NICK!USER@HOST {channel} sets one";

    private static string[] MasksOf(ChannelConfig channel) =>
        [.. channel.Bots.Split((char[])[' ', ','], StringSplitOptions.RemoveEmptyEntries).Where(m => m.Trim('@').Length > 0)];

    private Person? BotIn(Conversation where, string[] masks) => masks.Select(m => where.People.FirstOrDefault(p =>
        (m[0] != '@' || p.Status.AsSpan().ContainsAny("~&!@")) && BanMasks.Fits(m.TrimStart('@'), p.Member.User, Rules.CaseMapping))).FirstOrDefault(p => p is not null);

    /// <summary>Runs what was set for a channel, once it is known who is in it. $0 is the nick of the bot.</summary>
    private async Task RunChannelCommandsAsync(Conversation where)
    {
        if (Config.Channels.Find(c => Names.Equals(c.Name, where.Name)) is not { } channel
            || App.Secrets.Find(Core.Secrets.ChannelCommand(Config.Id, channel.Name)) is not { Length: > 0 } commands)
        {
            return;
        }

        var masks = MasksOf(channel);
        var ready = _readyAt;
        var entered = where.EnteredAt;
        foreach (var command in Commands.SplitCommands(commands))
        {
            if (!IsConnected || _readyAt != ready || !where.IsIn || where.IsClosed || where.EnteredAt != entered)
            {
                return;
            }

            // Looked for each time, as the bot can leave while a command waits.
            var bot = BotIn(where, masks);
            if (bot is null && masks.Length > 0)
            {
                return;
            }

            if (bot is null && command.Contains("$0", StringComparison.Ordinal))
            {
                if (_toldOfBots.Add(channel.Name))
                {
                    Trouble(WithoutBot(channel.Name));
                }
            }
            else if (!IsExposed(command))
            {
                await App.DoKeptAsync(command, () => Commands.TypedAsync(App, where, Commands.FillNick(command, bot?.Nick ?? "", where)));
            }
        }
    }

    /// <summary>Each key and command of a channel, with the channel's name in capital letters, as they are kept.</summary>
    private IEnumerable<(string Secret, string Channel, bool IsCommand)> ChannelSecrets()
    {
        var (key, command) = (Core.Secrets.ChannelKey(Config.Id, ""), Core.Secrets.ChannelCommand(Config.Id, ""));
        var names = App.Secrets.Names;
        return names.Where(n => n.StartsWith(key, StringComparison.Ordinal)).Select(n => (n, n[key.Length..], false))
            .Concat(names.Where(n => n.StartsWith(command, StringComparison.Ordinal)).Select(n => (n, n[command.Length..], true)));
    }

    /// <summary>Compared by the server's rules, as they may have been saved in other letters.</summary>
    private void ForgetSecretsOf(string channel, bool onlyCommand = false)
    {
        if (!onlyCommand)
        {
            _linkKeys.Remove(channel);
        }

        foreach (var (secret, _, _) in ChannelSecrets().Where(s => (s.IsCommand || !onlyCommand) && Names.Equals(s.Channel, channel.ToUpperInvariant())).ToList())
        {
            App.Secrets.Keep(secret, null);
        }
    }

    /// <summary>
    /// Forgets keys and commands of channels that aren't in the settings any more. Closing a channel
    /// once left its command behind, which would run without its bot when the channel is joined again.
    /// </summary>
    internal void ForgetLeftSecrets()
    {
        var left = ChannelSecrets().Where(s => !Config.Channels.Exists(c => Names.Equals(s.Channel, c.Name.ToUpperInvariant()))).ToList();
        if (left.Count > 0)
        {
            left.ForEach(s => App.Secrets.Keep(s.Secret, null));
            TellForgotten(left.Select(s => $"the {(s.IsCommand ? "command" : "key")} of {s.Channel.ToLowerInvariant()}"));
        }
    }

    private void TellForgotten(IEnumerable<string> what) =>
        App.TellProblem($"{Title} still had something from channels that were closed: {Wording.And([.. what])}. It is deleted now, so that no password goes to the wrong person. /channel add saves it again");

    /// <summary>A channel that is new in the settings has no command yet, so what is there is from before it was closed.</summary>
    private void ForgetOldCommand(string channel)
    {
        if (ChannelSecrets().Any(s => s.IsCommand && Names.Equals(s.Channel, channel.ToUpperInvariant())))
        {
            ForgetSecretsOf(channel, onlyCommand: true);
            TellForgotten([$"the command of {channel}"]);
        }
    }

    /// <summary>The settings of a channel, its key and its command go along with its new name.</summary>
    private void RenameInSettings(string old, string now)
    {
        var known = Config.Channels.Find(c => Names.Equals(c.Name, old));
        var key = App.Secrets.Find(Core.Secrets.ChannelKey(Config.Id, known?.Name ?? old));
        var command = known is null ? null : App.Secrets.Find(Core.Secrets.ChannelCommand(Config.Id, known.Name));

        // One that had the new name before is gone.
        Config.Channels.RemoveAll(c => c != known && Names.Equals(c.Name, now));
        ForgetSecretsOf(old);
        ForgetSecretsOf(now);
        App.Secrets.Keep(Core.Secrets.ChannelKey(Config.Id, now), key);
        if (known is not null)
        {
            known.Name = now;
            App.Secrets.Keep(Core.Secrets.ChannelCommand(Config.Id, now), command);
        }
    }
}
