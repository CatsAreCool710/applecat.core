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

/// <summary>Telling NickServ which account is meant, though the server may give us another nick than the one it belongs to.</summary>
public sealed partial class ChatNetwork
{
    /// <summary>Where NickServ takes only a password, for the nick that asks. People with another one there can say what to tell it.</summary>
    private static readonly string[] _takeOnlyPassword = [".geekshed.net"];

    /// <summary>The account was named on connecting though we have its nick, so NickServ may only not know that form.</summary>
    private long? _namedAt;

    /// <summary>What is saved for logging in through NickServ, or null when that isn't wanted.</summary>
    private string? NickServPassword => Config is { Login: LoginKind.NickServ, Bouncer: BouncerKind.None } && App.Secrets.Find(Core.Secrets.Account(Config.Id)) is { Length: > 0 } password ? password : null;

    private bool TakesOnlyPassword => Config.NickServCommand.Length == 0 && Array.Exists(_takeOnlyPassword, h => ("." + Config.Host.Trim()).EndsWith(h, StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether the account goes along on connecting. A command of the user's own says itself what it needs.</summary>
    private bool NamesAccount => Config.NickServCommand.Length == 0 && Config.Account.Trim().Length > 0;

    /// <summary>Connected, and the password is on its way. Without an account in the settings it is the nick there that is meant, so another one needs more words.</summary>
    private void NameAccount()
    {
        _namedAt = null;
        var hasItsNick = Names.Equals(Nick, Config.LoginAccount);
        if (NamesAccount)
        {
            _namedAt = hasItsNick ? App.Clock.GetTimestamp() : null;
        }
        else if (Config.NickServCommand.Length == 0 && !hasItsNick && NickServPassword is { } password)
        {
            _ = WatchAsync(IdentifyAsync(Config.LoginAccount, password));
        }
    }

    /// <summary>The nick is known now, and only its password would be right.</summary>
    private void TellOnlyPassword(bool isLessPrivate)
    {
        if (isLessPrivate)
        {
            Trouble("Not logged in, because your password would go to this server without encryption. /login does it anyway");
        }
        else if (!Names.Equals(Nick, Config.LoginAccount))
        {
            Trouble($"Not logged in, because NickServ here only takes the password of the nick that you have, and that is {Nick}. Change it with /nick {Config.LoginAccount}, and then type /login");
        }
        else if (NickServPassword is { } password)
        {
            _ = WatchAsync(IdentifyAsync(Config.LoginAccount, password));
        }
    }

    /// <summary>NickServ refused the password after the name of the account. Some only know it alone, so it gets that once.</summary>
    private bool AnswerWithoutAccount(string address)
    {
        if (_namedAt is not { } at)
        {
            return false;
        }

        _namedAt = null;
        if (address != _nickServ || App.Clock.GetElapsedTime(at) > TimeSpan.FromMinutes(1) || _irc?.IsLessPrivate != false || Account is not null
            || (Config.NickServAddress.Length > 0 && Config.NickServAddress != address) || !Names.Equals(Nick, Config.LoginAccount) || NickServPassword is not { } password)
        {
            return false;
        }

        _ = WatchAsync(IdentifyAsync(Config.LoginAccount, password));
        return true;
    }
}
