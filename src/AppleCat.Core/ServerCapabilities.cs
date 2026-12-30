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

using System.Collections.Immutable;
using System.Text;

namespace AppleCat.Core;

/// <summary>One thing that a server can offer, under all the names it goes by.</summary>
/// <param name="Title">What it does, for people.</param>
/// <param name="Names">What servers call it.</param>
/// <param name="IsForBouncers">Only soju or ZNC have it.</param>
public sealed record ServerCapability(string Title, ImmutableArray<string> Names, bool IsForBouncers = false);

/// <summary>What servers offer besides plain IRC (IRCv3), what AppleCat uses of it, and what the user turned off.</summary>
public static class ServerCapabilities
{
    internal const string WithoutBatch = "Without it, AppleCat can't ask for missed messages";

    /// <summary>All that AppleCat uses and that can be turned off, by what it does.</summary>
    public static ImmutableArray<ServerCapability> All { get; } =
    [
        new("Message details, such as IDs, replies and typing", ["message-tags"]),
        new("The server's time on messages", ["server-time", "znc.in/server-time-iso"]),
        new("Lines that belong together. " + WithoutBatch, ["batch"]),
        new("Answers that say what they answer", ["labeled-response"]),
        new("Your own messages, sent back to you", ["echo-message"]),
        new("Clear error messages", ["standard-replies"]),
        new("All of someone's roles, not only the highest", ["multi-prefix"]),
        new("Addresses in the nick list", ["userhost-in-names"]),
        new("Accounts and real names in joins", ["extended-join"]),
        new("Who logs in and out", ["account-notify"]),
        new("The sender's account on messages", ["account-tag"]),
        new("Who goes away and comes back", ["away-notify"]),
        new("Changed addresses", ["chghost"]),
        new("Changed real names", ["setname"]),
        new("Invites of others", ["invite-notify"]),
        new("More news of friends", ["extended-monitor", "draft/extended-monitor"]),
        new("Being away while connecting", ["draft/pre-away"]),
        new("Message history", ["draft/chathistory"]),
        new("Joins and other events in the history", ["draft/event-playback"]),
        new("How far you have read, in all your programs", ["draft/read-marker", "soju.im/read"]),
        new("Deleted messages", ["draft/message-redaction"]),
        new("Messages of several lines", ["draft/multiline"]),
        new("Renamed channels", ["draft/channel-rename"]),
        new("Relayed messages", ["draft/relaymsg"]),
        new("Profiles, such as display names", ["draft/metadata-2"]),
        new("Making an account", ["draft/account-registration"]),
        new("Staying connected without AppleCat", ["draft/persistence"]),
        new("What notices to server operators are about", ["unrealircd.org/json-log"]),
        new("The server's rules before the login", ["draft/extended-isupport"]),
        new("Joining channels without their nick lists", ["no-implicit-names", "draft/no-implicit-names", "soju.im/no-implicit-names"]),
        new("The bouncer's networks", ["soju.im/bouncer-networks", "soju.im/bouncer-networks-notify"], IsForBouncers: true),
        new("Searching the bouncer's history", ["soju.im/search"], IsForBouncers: true),
        new("Logging in to soju with a certificate", ["soju.im/client-cert"], IsForBouncers: true),
        new("Your messages from other programs, on ZNC", ["znc.in/self-message"], IsForBouncers: true),
        new("What you missed, on ZNC", ["znc.in/playback"], IsForBouncers: true),
    ];

    /// <summary>What a name does, or null for one that AppleCat doesn't use.</summary>
    public static string? TitleOf(string name) => string.Equals(name, "cap-notify", StringComparison.OrdinalIgnoreCase)
        ? "News of what the server offers"
        : All.FirstOrDefault(c => c.Names.Contains(name, StringComparer.OrdinalIgnoreCase))?.Title;

    // Older settings could have this on the list, though the server always sends it.
    internal static IEnumerable<string> TurnedOff(NetworkConfig config) =>
        config.UnwantedCapabilities.Where(n => !n.Equals("cap-notify", StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether the user turned it off for a network.</summary>
    public static bool IsOff(NetworkConfig config, ServerCapability capability)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(capability);
        return capability.Names.All(n => config.UnwantedCapabilities.Contains(n, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Turns one off or on for a network, by all its names. It counts from the next connection.</summary>
    public static void Turn(NetworkConfig config, ServerCapability capability, bool isOn)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(capability);
        config.UnwantedCapabilities.RemoveAll(n => capability.Names.Contains(n, StringComparer.OrdinalIgnoreCase));
        if (!isOn)
        {
            config.UnwantedCapabilities.AddRange(capability.Names);
        }
    }

    /// <summary>All there is to know about them on a network, in Markdown.</summary>
    public static string Page(ChatNetwork network)
    {
        ArgumentNullException.ThrowIfNull(network);
        var page = new StringBuilder();
        void Part(string title, IEnumerable<string> names)
        {
            var all = names.ToList();
            if (all.Count > 0)
            {
                page.AppendLine("## " + title).AppendLine();
                all.ForEach(n => page.AppendLine("- " + n));
                page.AppendLine();
            }
        }

        string Named(string name) => $"{(TitleOf(name) is { } title ? title + ": " : "")}`{name}`{(network.OfferedCapabilities.GetValueOrDefault(name) is { Length: > 0 } value ? $", {value}" : "")}";
        var (offered, used) = (network.OfferedCapabilities, network.Capabilities);
        var off = TurnedOff(network.Config);
        Part("In use", used.Select(Named));
        Part("Turned off by you", offered.Keys.Where(n => off.Contains(n, StringComparer.OrdinalIgnoreCase)).Select(Named));
        Part("Refused by the server", network.RefusedCapabilities.Select(Named));
        Part("Taken back by the server", network.WithdrawnCapabilities.Select(Named));
        Part("Offered, and not used", offered.Keys.Where(n => !used.Contains(n) && !off.Contains(n, StringComparer.OrdinalIgnoreCase) && !network.RefusedCapabilities.Contains(n)).Select(Named));
        Part("What the server supports", network.Rules.Tokens.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => $"`{t.Key}`{(t.Value.Length > 0 ? ": " + t.Value : "")}"));
        return page.Length == 0 ? "This server offers nothing besides plain IRC." : page.ToString();
    }

    /// <summary>What changed, in words for the server's lines, or null when nothing did.</summary>
    internal static IEnumerable<string> News(IReadOnlyCollection<string> usedBefore, IReadOnlyCollection<string> used, IReadOnlyCollection<string> offeredBefore, IReadOnlyCollection<string> offered,
        IReadOnlyCollection<string> refusedBefore, IReadOnlyCollection<string> refused)
    {
        static string? Line(string text, IEnumerable<string> names) => names.ToList() is { Count: > 0 } all ? $"{text}: {string.Join(", ", all)}" : null;
        return new[]
        {
            Line(offeredBefore.Count == 0 ? "The server offers" : "The server also offers now", offered.Except(offeredBefore)),
            Line("In use", used.Except(usedBefore)),
            Line("Refused by the server", refused.Except(refusedBefore)),
            Line("Not in use any more", usedBefore.Except(used)),
            Line("Taken back by the server", offeredBefore.Except(offered)),
        }.OfType<string>();
    }
}
