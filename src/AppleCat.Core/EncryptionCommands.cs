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

namespace AppleCat.Core;

/// <summary>The commands for encrypted conversations.</summary>
public static partial class Commands
{
    private static IEnumerable<Command> EncryptionCommands() =>
    [
        new("setkey", "[CHANNEL OR NICK] KEY", "Encrypts a channel or private chat with FiSH. Everyone in it needs the same key", c =>
        {
            var (first, rest) = CommandCall.Split(c.Rest);
            var (where, key) = rest.Length > 0 ? (first, rest) : (c.Conversation is { IsTalk: true, Kind: not ConversationKind.Direct } ? c.Conversation.Name : "", first);
            if (rest.Length > 0 && !IsPlace(c.Network, where))
            {
                // It may be the first word of a key, which isn't repeated aloud.
                return Problem(c, "No key was set, because the first word isn't a channel or anyone who is here. A key with spaces needs the name before it, "
                    + "such as /setkey #channel KEY. For a private chat, open it with /query first, and then type /setkey NICK KEY");
            }

            return where.Length == 0 || key.Length == 0 || LineRedactor.IsService(where) ? Usage(c, "setkey") : Task.FromResult(SetKey(c.Network, where, key));
        }, "key"),
        new("delkey", "[CHANNEL OR NICK]", "Stops encrypting a channel or private chat, and forgets its key", c =>
        {
            var where = c.Rest.Length > 0 ? c.Rest : c.Conversation is { IsTalk: true, Kind: not ConversationKind.Direct } ? c.Conversation.Name : "";
            if (where.Length > 0 && !c.Network.Fish.Has(where))
            {
                c.App.Announcer.Answer($"{where} isn't encrypted");
                return Task.FromResult(false);
            }

            return where.Length == 0 ? Usage(c, "delkey") : Task.FromResult(SetKey(c.Network, where, null));
        }),
        new("otr", "[INIT | FINISH | INFO | TRUST | DISTRUST | AUTH SECRET | AUTHQ QUESTION? ANSWER | AUTHABORT | NEWKEY]",
            "Talks Off-the-Record in this private chat: encrypted, with proof of who is there. INIT starts it or agrees to it, FINISH ends it, AUTH and AUTHQ compare a secret", Otr),
        new("keys", "", "Lists the channels and private chats that are encrypted, without their keys", c =>
        {
            if (c.Rest.Length > 0)
            {
                return Usage(c, "keys");
            }

            var names = c.Network.Fish.Names.Concat(c.Network.Conversations.Where(o => o.IsEncrypted).Select(o => o.Name)).Distinct(c.Network.Names).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
            c.App.Announcer.Answer(names.Count == 0 ? "Nothing is encrypted here" : "Encrypted: " + Wording.And(names));
            return Yes;
        }),
    ];

    /// <summary>Whether a word is the name of a channel, or of someone the user has to do with.</summary>
    private static bool IsPlace(ChatNetwork network, string name) => network.Rules.IsChannel(name) || network.Fish.Has(name)
        || network.Find(name) is { Kind: ConversationKind.Chat } || network.Conversations.Any(c => c.Kind == ConversationKind.Channel && c.FindPerson(name) is not null);

    private static async Task<bool> Otr(CommandCall c)
    {
        var otr = c.Network.Otr;
        var nick = c.Conversation.Name;
        if (c.Conversation.Kind != ConversationKind.Chat)
        {
            return await Problem(c, "Off-the-Record is for private chats. Open one first");
        }

        var (what, rest) = CommandCall.Split(c.Rest);
        switch (what.ToUpperInvariant())
        {
            case "INIT" or "START":
                return await otr.StartAsync(nick);
            case "FINISH" or "END":
                return await otr.EndAsync(nick);
            case "TRUST":
                return otr.SetVerified(nick, true);
            case "DISTRUST":
                return otr.SetVerified(nick, false);
            case "AUTH" when rest.Length > 0:
                return await otr.VerifyAsync(nick, null, rest);
            case "AUTHQ" when rest.IndexOf('?', StringComparison.Ordinal) is > 0 and var end && rest[(end + 1)..].Trim() is { Length: > 0 } answer:
                return await otr.VerifyAsync(nick, rest[..(end + 1)], answer);
            case "AUTHABORT":
                return await otr.StopVerifyingAsync(nick);
            case "NEWKEY":
                return await otr.MakeNewKeyAsync();
            case "" or "INFO":
                c.App.Announcer.Answer(OtrInfo(c.Network, nick));
                return true;
            default:
                return await Usage(c, "otr");
        }
    }

    /// <summary>How Off-the-Record stands with someone, with the keys to compare.</summary>
    public static string OtrInfo(ChatNetwork network, string nick)
    {
        ArgumentNullException.ThrowIfNull(network);
        ArgumentNullException.ThrowIfNull(nick);
        var otr = network.Otr;
        var key = otr.KeyOf(nick);
        var text = otr.StateOf(nick) switch
        {
            OtrState.Waiting => $"Off-the-Record with {nick} hasn't started yet",
            OtrState.On when key is { IsVerified: true } => $"Off-the-Record with {nick} is on, and verified",
            OtrState.On => $"Off-the-Record with {nick} is on, but not verified",
            OtrState.Ended when otr.WhyEnded(nick) is var why => why.StartsWith("the ", StringComparison.Ordinal) ? "The" + why[3..] : why,
            _ => $"Off-the-Record with {nick} is off",
        };
        return text + (key is null ? "" : $". The key of {nick}: {key.Fingerprint}") + (otr.Fingerprint.Length > 0 ? $". Your key: {otr.Fingerprint}" : "");
    }

    /// <summary>Encrypts a conversation, or stops that when the key is null, and says so.</summary>
    public static bool SetKey(ChatNetwork network, string where, string? key)
    {
        ArgumentNullException.ThrowIfNull(network);
        ArgumentNullException.ThrowIfNull(where);
        if (network.Fish.Set(where, key) is { } trouble)
        {
            network.App.Announcer.Answer(trouble);
            return false;
        }

        network.App.Announcer.Answer(key is null ? $"What you say to {where} isn't encrypted any more"
            : $"What you say to {where} is encrypted from now on" + (key.Length < Fish.ShortestGoodKey ? $". A key of {Fish.ShortestGoodKey} characters or more is harder to guess" : ""));
        network.App.Sound(key is null ? SoundEvent.Unencrypted : SoundEvent.Encrypted, network.Find(where) ?? network.Server);
        return true;
    }
}
