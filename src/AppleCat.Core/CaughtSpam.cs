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

namespace AppleCat.Core;

/// <summary>A message that spam protection caught, and the network that it came on.</summary>
public sealed record CaughtMessage(ChatNetwork Network, SpamMessage Message)
{
    public string Describe(ChatApp app)
    {
        ArgumentNullException.ThrowIfNull(app);
        var time = Message.Time.ToLocalTime();
        return $"{time.ToString(time.Date == app.Clock.GetLocalNow().Date ? "t" : "g", CultureInfo.CurrentCulture)}, {Message.Nick}"
            + (Network.Names.Equals(Message.Conversation, Message.Nick) ? "" : $" in {Message.Conversation}") + (app.Networks.Count > 1 ? $", {Network.Title}" : "")
            + $": {Message.Text}. {Message.Reason}";
    }
}

/// <summary>What spam protection caught, on every network, for a window.</summary>
public static class CaughtSpam
{
    public const string About = "The newest messages that spam protection took for spam since AppleCat started. If one wasn't spam, say so, and what that person writes is never taken for it again.";

    /// <summary>What an empty list says.</summary>
    public static string Empty(ChatApp app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.Preferences.GuardsSpam ? "Nothing caught" : "Spam protection is off. Settings, Privacy and security, Spam protection turns it on";
    }

    /// <summary>The newest first. Who is known never sends spam, so what came from them was cleared since.</summary>
    public static IReadOnlyList<CaughtMessage> Of(ChatApp app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return
        [
            .. app.Networks.SelectMany(n => n.Spam.Caught.Where(m => !n.Config.Known.Contains(m.Nick, n.Names)).Select(m => new CaughtMessage(n, m))).OrderByDescending(c => c.Message.Time),
        ];
    }

    public static void Clear(ChatApp app)
    {
        ArgumentNullException.ThrowIfNull(app);
        foreach (var network in app.Networks)
        {
            network.Spam.Forget();
        }
    }

    /// <summary>Has whoever sent it count as known from now on, and ends what they were ignored for. Gives what to say.</summary>
    public static string Allow(CaughtMessage caught)
    {
        ArgumentNullException.ThrowIfNull(caught);
        var (network, nick) = (caught.Network, caught.Message.Nick);
        network.Strangers.Accept(nick);

        // They are ignored by their address, which a channel that they are in tells.
        var user = network.Conversations.Select(c => c.FindPerson(nick)?.Member.User).FirstOrDefault(u => u is { User: not null, Host: not null });
        bool IsFor(string mask) => network.Names.Equals(mask, nick) || (user is not null && mask.Contains('!', StringComparison.Ordinal)
            && IrcMask.IsMatch(mask, $"{user.Nick}!{user.User}@{user.Host}", network.Rules.CaseMapping));
        List<IgnoredEntry> temporary = [.. network.IgnoredEntries.Where(i => !i.IsEverywhere && i.Text.Contains(" -until ", StringComparison.OrdinalIgnoreCase))];
        var ended = temporary.FindAll(i => IsFor(i.Mask));
        ended.ForEach(network.StopIgnoring);
        return $"{nick} is known now" + (ended.Count > 0 ? " and no longer ignored"
            : user is null && temporary.Count > 0 ? ". If they are still ignored, remove them under Ignored, friends, relay bots and nick colors in the Tools menu" : "");
    }
}
