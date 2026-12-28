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

/// <summary>Making an account on a network, as the window for it does.</summary>
public static partial class Commands
{
    internal static ImmutableDictionary<string, bool> RegisterOptions { get; } = new Dictionary<string, bool>
    {
        ["email"] = true,
        ["password"] = true,
        ["network"] = true,
    }.ToImmutableDictionary();

    private static readonly ImmutableDictionary<string, bool> VerifyOptions = ImmutableDictionary<string, bool>.Empty.Add("network", true);

    private static bool HasRegisterSecret(string text) => CommandOptions.Read(text, RegisterOptions) is var typed && (typed.Has("password") || typed.Problem is not null);

    /// <summary>The network that -network names, or the one it was typed in.</summary>
    private static ChatNetwork? NetworkOf(CommandCall c, CommandOptions typed) => typed.Has("network") ? NamedNetwork(c.App, typed["network"]) : c.Network;

    private static async Task<bool> Register(CommandCall c, string text)
    {
        var typed = CommandOptions.Read(text, RegisterOptions);
        if (typed.Problem is { } wrong)
        {
            return await Problem(c, wrong);
        }

        if (NetworkOf(c, typed) is not { } network)
        {
            return await Problem(c, $"There is no network {typed["network"]}");
        }

        if (typed.Words.Count > 1)
        {
            return await Usage(c, "network");
        }

        var password = typed.Has("password") ? typed["password"] : c.App.Secrets.Find(Secrets.Account(network.Config.Id)) ?? "";
        var account = typed.Words.Count == 1 ? typed.Words[0] : network.Nick;
        var problem = !network.IsConnected ? "Not connected"
            : network.Account is { } known ? $"You are logged in to {known} already"
            : password.Length == 0 ? "Type a password for the account, after -password"
            : ChatNetwork.WhyNotPassword(password)
            ?? (!network.MakesAccounts && !network.Names.Equals(account, network.Nick) ? $"On {network.Title}, NickServ makes accounts, and only for your nick, which is {network.Nick}" : null);
        if (problem is not null)
        {
            return await Problem(c, problem);
        }

        var answer = await network.RegisterAsync(account, typed["email"], password);
        return answer.IsDone ? await Answer(c, IsYours(account))
            : answer.NeedsCode ? await Answer(c, $"{answer.Text.TrimEnd('.')}. Type /network verify and the code you were sent")
            : answer.IsAsked ? await Answer(c, answer.Text) : await Problem(c, answer.Text);
    }

    private static async Task<bool> Verify(CommandCall c, string text)
    {
        var typed = CommandOptions.Read(text, VerifyOptions);
        if (typed.Problem is { } wrong)
        {
            return await Problem(c, wrong);
        }

        if (NetworkOf(c, typed) is not { } network)
        {
            return await Problem(c, $"There is no network {typed["network"]}");
        }

        if (typed.Words.Count != 1)
        {
            return await Usage(c, "network");
        }

        if (network.Unverified is not { } account)
        {
            return await Problem(c, network.MakesAccounts ? "No account waits for a code here. For one that you began before AppleCat was closed, type /verify ACCOUNT CODE"
                : "No account waits for a code here. With NickServ, its notice or email says what to type, such as /ns confirm CODE");
        }

        var answer = await network.FinishAccountAsync(typed.Words[0]);
        return answer.IsDone ? await Answer(c, IsYours(account)) : await Problem(c, answer.Text);
    }

    private static string IsYours(string account) => $"The account {account} is yours, and AppleCat logs in to it from now on";
}
