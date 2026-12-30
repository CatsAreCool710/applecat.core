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
using AppleCat.Irc.Session;

namespace AppleCat.Core;

/// <summary>What came of making an account.</summary>
/// <param name="IsDone">The account is there, and we are logged in to it.</param>
/// <param name="NeedsCode">A code was sent to the user, who has to give it back.</param>
/// <param name="Text">What the server said.</param>
public sealed record AccountAnswer(bool IsDone, bool NeedsCode, string Text)
{
    /// <summary>NickServ was asked, and says itself what came of it.</summary>
    public bool IsAsked { get; init; }
}

/// <summary>Making an account with the server itself. Other networks have NickServ for that.</summary>
public sealed partial class ChatNetwork
{
    /// <summary>What servers answer when no account is made. Some of these words are used for other commands too.</summary>
    private static readonly string[] RegisterProblems =
    [
        "ACCOUNT_EXISTS", "BAD_ACCOUNT_NAME", "ACCOUNT_NAME_MUST_BE_NICK", "NEED_NICK", "ALREADY_AUTHENTICATED", "WEAK_PASSWORD", "UNACCEPTABLE_PASSWORD",
        "INVALID_EMAIL", "UNACCEPTABLE_EMAIL", "INVALID_CODE", "COMPLETE_CONNECTION_REQUIRED", "TEMPORARILY_UNAVAILABLE", "INVALID_PARAMS", "DISALLOWED",
        "INVALID_PASSWORD", "INVALID_USERNAME", "ALREADY_REGISTERED", "USERNAME_EXISTS", "UNKNOWN_ERROR",
    ];

    private const int LongestPassword = 300;

    private TaskCompletionSource<AccountAnswer>? _registering;

    /// <summary>The account that it is about, or * for that of our nick.</summary>
    private string _registeringWhat = "*";

    /// <summary>An account that waits for its code, with the password it was made with.</summary>
    private (string Account, string Password)? _unverified;

    /// <summary>The account that waits for the code which the user was sent, or null.</summary>
    public string? Unverified => _unverified?.Account;

    /// <summary>What is wrong with a password for a new account, or null.</summary>
    public static string? WhyNotPassword(string password)
    {
        ArgumentNullException.ThrowIfNull(password);
        return password.Length == 0 ? "Type a password"
            : password.Any(char.IsWhiteSpace) ? "A password can't have spaces in it" : password.Length > LongestPassword ? "That password is too long" : null;
    }

    /// <summary>Makes an account as this network does it, with the server or NickServ, and logs in to it from then on. NickServ makes that of our nick.</summary>
    public async Task<AccountAnswer> RegisterAsync(string account, string email, string password)
    {
        if (!MakesAccounts)
        {
            return await AskNickServForAccountAsync(email, password)
                ? new AccountAnswer(false, false, "Sent. NickServ answers with a notice, which says what to do next") { IsAsked = true } : new AccountAnswer(false, false, "There is no connection");
        }

        var answer = await MakeAccountAsync(account, email, password);
        _unverified = answer.NeedsCode ? (account, password) : null;
        if (answer.IsDone)
        {
            KeepLogin(account, password);
        }

        return answer;
    }

    /// <summary>Gives back the code for the account that waits for it. A wrong one can be tried again.</summary>
    public async Task<AccountAnswer> FinishAccountAsync(string code)
    {
        if (_unverified is not var (account, password))
        {
            return new AccountAnswer(false, false, "No account waits for a code");
        }

        var answer = await VerifyAccountAsync(account, code);
        if (!answer.IsDone)
        {
            return answer with { NeedsCode = true };
        }

        _unverified = null;
        KeepLogin(account, password);
        return answer;
    }

    /// <summary>The server makes accounts itself.</summary>
    public bool MakesAccounts => Can("draft/account-registration");

    /// <summary>Makes an account. Without a name it is that of our nick.</summary>
    public Task<AccountAnswer> MakeAccountAsync(string account, string email, string password) =>
        AskForAccountAsync("REGISTER", OrStar(account), OrStar(email), password);

    /// <summary>Gives back the code that was sent for an account.</summary>
    public Task<AccountAnswer> VerifyAccountAsync(string account, string code) => AskForAccountAsync("VERIFY", OrStar(account), code);

    private static string OrStar(string text) => text.Length == 0 ? "*" : text;

    private async Task<AccountAnswer> AskForAccountAsync(string command, params string[] words)
    {
        var answer = new TaskCompletionSource<AccountAnswer>();
        _registering?.TrySetCanceled();
        (_registering, _registeringWhat) = (answer, words[0]);
        try
        {
            return await SendAsync(command, words) ? await answer.Task.WaitAsync(TimeSpan.FromSeconds(60), App.Clock)
                : new AccountAnswer(false, false, "There is no connection");
        }
        catch (Exception e) when (e is TimeoutException or OperationCanceledException)
        {
            return new AccountAnswer(false, false, "The server didn't answer");
        }
        finally
        {
            if (_registering == answer)
            {
                _registering = null;
            }
        }
    }

    /// <summary>The password of an account that is being made with NickServ. It is kept once we are in.</summary>
    private (string Password, string Nick, long At)? _newPassword;

    /// <summary>Has NickServ make an account for our nick. What NickServ says about it arrives as a notice.</summary>
    public Task<bool> AskNickServForAccountAsync(string email, string password)
    {
        _newPassword = (password, Nick, App.Clock.GetTimestamp());
        return SendAsync("PRIVMSG", NickServName, $"REGISTER {password} {email}".TrimEnd());
    }

    /// <summary>A login with a password that was typed says nothing about the one of a new account.</summary>
    private void ForgetNewPassword(IrcMessage message)
    {
        var text = string.Join(' ', message.Parameters.Skip(message.Command.Equals("PRIVMSG", StringComparison.OrdinalIgnoreCase) ? 1 : 0));
        if (message.Command.ToUpperInvariant() is "PRIVMSG" or "NS" or "NICKSERV" or "AUTHSERV"
            && CommandCall.Split(text).First.ToUpperInvariant() is "IDENTIFY" or "LOGIN" or "AUTH" or "ID")
        {
            (_newPassword, _offered) = (null, null);
        }
    }

    /// <summary>Logs in to an account whenever the network connects.</summary>
    public void KeepLogin(string account, string password)
    {
        // The better way where the server has it, and nobody can listen.
        (Config.Account, Config.Login, Config.KnownLogin) = (account, OffersSasl && IsConnectionEncrypted ? LoginKind.Password : LoginKind.NickServ, "");
        App.Secrets.Keep(Core.Secrets.Account(Config.Id), password);
        App.SaveSoon();
        RefreshSettings();
    }

    private void LoggedIn(string account)
    {
        // NickServ may have refused it, and then a login that works is with another password.
        var made = _newPassword;
        _newPassword = null;
        if (_offered is { } offered && Names.Equals(account, offered.Nick))
        {
            _offered = null;
            KeepOffered(offered, account);
        }

        if (made is var (password, nick, at) && Names.Equals(account, nick) && App.Clock.GetElapsedTime(at) < TimeSpan.FromMinutes(10))
        {
            KeepLogin(account, password);
            Tell(null, LineKind.Info, Levels.ClientNotice, $"The account {account} is yours, and AppleCat logs in to it from now on");
        }
    }

    /// <summary>Whether that is what a window waits for.</summary>
    private bool TakeAccountAnswer(IrcEvent e) => _registering is { } waiting && e switch
    {
        AccountCreatedEvent made => waiting.TrySetResult(new AccountAnswer(!made.NeedsVerification, made.NeedsVerification, made.Text)),
        ServerReplyEvent { Severity: ReplySeverity.Error } no when RegisterProblems.Contains(no.Code, StringComparer.OrdinalIgnoreCase) && IsAboutAccount(no) => waiting.TrySetResult(new AccountAnswer(false, false, no.Text)),
        _ => false,
    };

    /// <summary>The library doesn't say which command was refused, but the answer names what it was about: here an account, and otherwise a channel or a person.</summary>
    private bool IsAboutAccount(ServerReplyEvent no) => no.Context is not [var about, ..] || about == "*" || Names.Equals(about, _registeringWhat) || (_registeringWhat == "*" && Names.Equals(about, Nick));
}
