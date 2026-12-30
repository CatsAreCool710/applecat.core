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

/// <summary>NickServ asks, and there is no login, so the user is asked. A password is only kept once it worked.</summary>
public sealed partial class ChatNetwork
{
    private static readonly TimeSpan ServicesAnswerWithin = TimeSpan.FromSeconds(30);

    private bool _hasOfferedLogin;

    /// <summary>What the user typed, until NickServ says what it thinks of it.</summary>
    private OfferedLogin? _offered;

    private sealed record OfferedLogin(string Nick, string Password, string Address, bool IsForLater);

    /// <summary>The server takes a password to log in with, which works before we are in any channel.</summary>
    private bool OffersSasl => IsConnected && OfferedCapabilities.TryGetValue("sasl", out var ways)
        && (ways.Length == 0 || ways.Split(',').Any(w => w.Equals("PLAIN", StringComparison.OrdinalIgnoreCase) || w.StartsWith("SCRAM", StringComparison.OrdinalIgnoreCase)));

    /// <summary>Nobody on the way can read what goes over the connection that there is.</summary>
    private bool IsConnectionEncrypted => _irc is { IsLessPrivate: false }
        && (Config.UseTls || Config.Servers.ElementAtOrDefault(ServerIndex) is { } server && (server.IsEncrypted(false) || App.Promises.Find(server.Host) is not null));

    /// <summary>NickServ asked, and there is no login. One question on each connection, and another after a password that was refused.</summary>
    private async Task OfferLoginAsync(string address)
    {
        // Where the user wanted encryption and this server has none, no password is sent, so none is asked for.
        if (_hasOfferedLogin || !App.Preferences.OffersLogin || Config.Bouncer != BouncerKind.None || Account is not null || _irc?.IsLessPrivate != false || App.Client is not { } client)
        {
            return;
        }

        _hasOfferedLogin = true;

        // The services can give us another nick while the question is open. It is about this one.
        var nick = Nick;
        var answers = await client.AskAsync(new Question($"Log in to {Title}",
            $"NickServ at {address} says that the nick {nick} belongs to an account. If it is yours, type its password."
                + (IsConnectionEncrypted ? "" : " This connection isn't encrypted, so others can read the password on its way."),
            [
                new("password", "Password") { Kind = Extensions.ExtensionSettingKind.Secret },
                new("keep", "Log in with it each time I connect", "off") { Kind = Extensions.ExtensionSettingKind.Switch },
            ])
        { Yes = "Log in" });
        if (answers is not [{ Length: > 0 } password, var keep] || !IsConnected || _nickServ != address || _irc?.IsLessPrivate != false || HasLogin || Account is not null)
        {
            return;
        }

        var sending = IdentifyAsync(nick, password);

        // After it, as any other password that goes to NickServ makes this one forgotten.
        var offered = _offered = new OfferedLogin(nick, password, address, keep == "on");
        if (!await sending || !offered.IsForLater)
        {
            return;
        }

        await Task.Delay(ServicesAnswerWithin, App.Clock);
        if (_offered == offered)
        {
            _offered = null;
            Trouble($"NickServ didn't say whether the password for {nick} was right, so it isn't kept. If you are logged in, set the login in the settings of the network");
        }
    }

    /// <summary>NickServ said what came of the password that the user typed.</summary>
    private void OfferAnswered(string address, bool isRight)
    {
        if (_offered is not { } offered || offered.Address != address)
        {
            return;
        }

        _offered = null;
        if (isRight)
        {
            KeepOffered(offered, Account ?? offered.Nick);
        }
        else
        {
            // It can ask again, and so can we.
            _hasOfferedLogin = false;
            Trouble(offered.IsForLater ? "NickServ didn't take the password, so it isn't kept" : "NickServ didn't take the password");
        }
    }

    private void KeepOffered(OfferedLogin offered, string account)
    {
        if (offered.IsForLater && !HasLogin)
        {
            KeepLogin(account, offered.Password);
            Tell(null, LineKind.Info, Levels.ClientNotice, $"AppleCat logs in to the account {account} from now on");
        }
    }
}
