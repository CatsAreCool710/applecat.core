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

namespace AppleCat.Core;

/// <summary>Whom bans and +i don't keep out, and naming several people at once.</summary>
public static partial class Commands
{
    private const string ExceptionUsage = "[list] [CHANNEL], add [-host, -nick, -user, -domain, -normal or -account] [-time 30m] [CHANNEL] NICK OR MASK…, or remove [CHANNEL] NICK, MASK OR NUMBER…";

    /// <summary>The command that lists what has numbers there.</summary>
    private static string ListCommand(char mode) => mode switch { 'b' => "bans", 'e' => "exceptions", 'I' => "invites", _ => "quiets" };

    private static async Task<bool> Exceptions(CommandCall c, char mode, string command)
    {
        var (what, rest) = CommandCall.Split(c.Rest);
        if (what.ToUpperInvariant() is not ("ADD" or "REMOVE"))
        {
            return await ListOf(what.Equals("list", StringComparison.OrdinalIgnoreCase) ? c.With(rest) : c, mode, command);
        }

        var request = BanRequest.Read(c.With(rest));
        if (request.Wrong is { } wrong)
        {
            return await Problem(c, wrong);
        }

        var names = CommandCall.Words(request.Rest);
        if (request.Channel is not { } channel || names.Length == 0)
        {
            return await Usage(c, command);
        }

        if (!c.Network.Rules.ListModes.Contains(mode, StringComparison.Ordinal))
        {
            return await Problem(c, $"This server has no {(mode == 'e' ? "ban" : "invite")} exceptions");
        }

        return what.Equals("add", StringComparison.OrdinalIgnoreCase) ? await Add(c, request, channel, mode, names, m => (mode, m)) : await TakeBack(c, request, channel, mode, names, m => (mode, m));
    }

    /// <summary>Nicks with commas between them, also with a space after a comma, and what is after them.</summary>
    private static (List<string> Nicks, string After) TakeNicks(string text)
    {
        List<string> nicks = [];
        while (true)
        {
            var (word, after) = CommandCall.Split(text);
            nicks.AddRange(word.Split(',', StringSplitOptions.RemoveEmptyEntries));
            if (!word.EndsWith(','))
            {
                return (nicks, after);
            }

            text = after;
        }
    }

    /// <summary>Whose files are taken without asking: lists them, or adds or removes one.</summary>
    private static Task<bool> Trust(CommandCall c, string text)
    {
        var typed = CommandOptions.Read(text, TrustOptions);
        var known = c.Network.Config.TrustedSenders;
        if (typed.Problem is { } wrong)
        {
            return Problem(c, wrong);
        }

        if (typed.Words.Count == 0 && !typed.Has("remove"))
        {
            return Answer(c, known.Count == 0 ? $"No accounts on {c.Network.Title} whose files are taken without asking" : $"Files are taken without asking from {Phrases.Join(known)}");
        }

        if (typed.Words is not [var account])
        {
            return Usage(c, "dcc");
        }

        var isTrusted = !typed.Has("remove");
        if (!isTrusted && !known.Contains(account, StringComparer.OrdinalIgnoreCase))
        {
            return Problem(c, $"{account} isn't among the accounts whose files are taken without asking");
        }

        c.Network.SetTrustedSender(account, isTrusted);
        return Answer(c, isTrusted ? $"Files from the account {account} are taken without asking, up to 1 GB" : $"You are asked again about files from the account {account}");
    }

    private static readonly ImmutableDictionary<string, bool> TrustOptions = ImmutableDictionary<string, bool>.Empty.Add("remove", false);
}

public sealed partial class ChatNetwork
{
    /// <summary>Takes the files of an account without asking, or asks about them again.</summary>
    public void SetTrustedSender(string account, bool isTrusted)
    {
        var others = Config.TrustedSenders.Where(t => !t.Equals(account, StringComparison.OrdinalIgnoreCase));
        Config.TrustedSenders = [.. others, .. isTrusted ? [account] : Array.Empty<string>()];
        App.SaveSoon();
    }
}
