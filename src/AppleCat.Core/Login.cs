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

using AppleCat.Irc.Sasl;
using AppleCat.Irc.Session;

namespace AppleCat.Core;

/// <summary>Logging in after connecting, and answering NickServ when it asks for that.</summary>
public sealed partial class ChatNetwork
{
    private const string NickServ = "NickServ";
    private const int MostAnswers = 3;
    private static readonly TimeSpan AnswerGap = TimeSpan.FromSeconds(30);

    /// <summary>When NickServ was last told who we are, and how often it was because it asked.</summary>
    private long? _identifiedAt;
    private int _answered;

    /// <summary>The address of the first NickServ on this connection. Another one may be somebody else.</summary>
    private string? _nickServ;

    /// <summary>When NickServ last got the password on this connection, whoever sent it.</summary>
    private long? _toldNickServAt;

    /// <summary>Whether there is an account to log in to, apart from what a bouncer does.</summary>
    public bool HasLogin => Config is { Login: not LoginKind.None, Bouncer: BouncerKind.None };

    /// <summary>Logs in now: with these, or as this network's settings say. Says what came of it.</summary>
    public Task<bool> LogInAsync(string? account = null, string? password = null) => LogInAsync(account, password, mayTellNickServ: true);

    private async Task<bool> LogInAsync(string? account, string? password, bool mayTellNickServ)
    {
        _newPassword = null;
        if (!IsConnected || _irc is not { } irc)
        {
            return Failed("Not connected");
        }

        LoginDetails? details;
        try
        {
            details = account is not null ? new LoginDetails { Account = account, Password = password, Device = null } : HasLogin ? BuildSettings(null).Login : null;
        }
        catch (Exception e) when (e is System.Security.Cryptography.CryptographicException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            return Failed(e.Message);
        }

        if (details is null)
        {
            if (account is null && Config is { Login: LoginKind.NickServ, Bouncer: BouncerKind.None } && App.Secrets.Find(Core.Secrets.Account(Config.Id)) is { Length: > 0 } saved)
            {
                return mayTellNickServ ? await IdentifyAsync(Config.Account, saved) : NotKnown();
            }

            return Failed(Config.Bouncer == BouncerKind.None
                ? "No login is set for this network. Type /login ACCOUNT PASSWORD, or edit the network"
                : "The bouncer logs in to this network. To do that yourself, type /login ACCOUNT PASSWORD");
        }

        // ZNC has logins too, but those are for ZNC itself.
        if (Config.Bouncer != BouncerKind.Znc)
        {
            try
            {
                var before = Account;
                await irc.LogInAsync(details);
                if (before is not null && Names.Equals(before, details.Account))
                {
                    // Nothing changed that would be told of.
                    App.Announcer.Answer($"Logged in as {before}");
                }

                return true;
            }
            catch (RequestFailedException e) when (e.Code == "UNSUPPORTED" && details.Password is not null)
            {
                // Then NickServ has to do, which would see the password itself.
                if (Config.KnownLoginMethod is not null && details.Account.Equals(Config.LoginAccount, StringComparison.OrdinalIgnoreCase))
                {
                    return Failed(Wording.WantsPassword);
                }
            }
            catch (RequestFailedException e) when (e.Code == "LOGIN_FAILED")
            {
                return false;
            }
            catch (RequestFailedException e)
            {
                return Failed("Not logged in: " + e.Message);
            }
            catch (InvalidOperationException)
            {
                return Failed("Not connected");
            }
        }

        return mayTellNickServ ? await IdentifyAsync(details.Account, details.Password!) : NotKnown();

        // Anyone can take the nick while the services are away, so the first time is up to the user.
        bool NotKnown() => Failed($"NickServ at {_nickServ} asks you to log in. AppleCat hasn't logged in with it before, so it got nothing. If it is the real one, type /login");

        bool Failed(string text)
        {
            App.Announcer.Answer(text);
            Tell(null, LineKind.Error, Levels.ClientError, text, isSaid: false, place: Preferences.ErrorsGo);
            return false;
        }
    }

    /// <summary>The login from the settings worked, so the next one doesn't have to be less safe.</summary>
    private void LearnLogin(LoginSucceededEvent e)
    {
        if (Config is not { Login: LoginKind.Password, Bouncer: BouncerKind.None } || !e.Account.Equals(Config.LoginAccount, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var known = e.Method.StartsWith("SCRAM", StringComparison.OrdinalIgnoreCase) ? $"{e.Method} {Config.Host.Trim()} {Config.LoginAccount}" : "";
        if (known != Config.KnownLogin)
        {
            Config.KnownLogin = known;
            App.SaveSoon();
            RefreshSettings();
        }
    }

    private async Task<bool> IdentifyAsync(string account, string password)
    {
        _identifiedAt = _toldNickServAt = App.Clock.GetTimestamp();
        if (ProvesPassword)
        {
            _proving = (account.Length > 0 ? account.Trim() : Nick, OneLine(password), App.Clock.GetTimestamp());
            return await SendAsync("PRIVMSG", Q, "CHALLENGE");
        }

        return await SendAsync("PRIVMSG", NickServName, Identify(account, password, Nick));
    }

    /// <summary>DALnet only takes passwords that go to its services by their whole name.</summary>
    private string NickServName => Config.NickServName.Length > 0 ? Config.NickServName : Config.Host.EndsWith("dal.net", StringComparison.OrdinalIgnoreCase) ? NickServ + "@services.dal.net" : NickServ;

    /// <summary>What to tell NickServ. Some know the account only by the nick that asks, so leave that out.</summary>
    private string Identify(string account, string password, string nick) => Config.NickServCommand.Length > 0
        ? NetworkEdits.FillLogin(Config.NickServCommand, account.Length > 0 ? account.Trim() : nick, OneLine(password), nick) :
        "IDENTIFY " + (account.Length == 0 || account.Equals(nick, StringComparison.OrdinalIgnoreCase) ? "" : account.Trim() + " ") + OneLine(password);

    /// <summary>The line that logs in through NickServ on connecting, if that is wanted.</summary>
    private string? IdentifyLine() =>
        Config is { Login: LoginKind.NickServ, Bouncer: BouncerKind.None } && !ProvesPassword && App.Secrets.Find(Core.Secrets.Account(Config.Id)) is { Length: > 0 } password
            ? $"PRIVMSG {NickServName} :{Identify(Config.Account, password, Config.Nick.Trim())}" : null;

    /// <summary>NickServ asked, and there is no login. One question on each connection.</summary>
    private async Task OfferLoginAsync(string address)
    {
        if (_hasOfferedLogin || !App.Preferences.OffersLogin || Config.Bouncer != BouncerKind.None || Account is not null || App.Client is not { } client)
        {
            return;
        }

        _hasOfferedLogin = true;
        var answers = await client.AskAsync(new Question($"Log in to {Title}",
            $"NickServ at {address} says that the nick {Nick} belongs to an account. If it is yours, type its password.",
            [
                new("password", "Password") { Kind = Extensions.ExtensionSettingKind.Secret },
                new("keep", "Log in with it each time I connect", "off") { Kind = Extensions.ExtensionSettingKind.Switch },
            ])
        { Yes = "Log in" });
        if (answers is not [{ Length: > 0 } password, var keep] || !IsConnected || _nickServ != address)
        {
            return;
        }

        if (keep == "on")
        {
            // The better way where the server has it, and nobody can listen.
            Config.Login = _capabilities.Contains("sasl") && Config.UseTls ? LoginKind.Password : LoginKind.NickServ;
            (Config.Account, Config.KnownLogin) = (Nick, "");
            App.Secrets.Keep(Core.Secrets.Account(Config.Id), password);
            App.SaveSoon();
        }

        await IdentifyAsync(Nick, password);
    }

    private bool _hasOfferedLogin;

    // ---- QuakeNet, whose Q takes a proof of the password in place of the password.

    private const string Q = "Q@CServe.quakenet.org";

    /// <summary>What to prove, and until when Q may ask for it.</summary>
    private (string Account, string Password, long At)? _proving;

    private bool ProvesPassword => Config is { NickServCommand: "", NickServName: "" }
        && (Config.Host.EndsWith(".quakenet.org", StringComparison.OrdinalIgnoreCase) || Rules.NetworkName?.Equals("QuakeNet", StringComparison.OrdinalIgnoreCase) == true);

    /// <summary>Q sent something to work the proof out from.</summary>
    private bool AnswerChallenge(MessageEvent e)
    {
        if (_proving is not var (account, password, at) || e.IsHistory || e.Kind != MessageKind.Notice
            || !e.Sender.Name.Equals("Q", StringComparison.OrdinalIgnoreCase) || e.Sender.Host?.Equals("CServe.quakenet.org", StringComparison.OrdinalIgnoreCase) != true
            || e.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries) is not ["CHALLENGE", var challenge, .. var methods])
        {
            return false;
        }

        _proving = null;
        if (App.Clock.GetElapsedTime(at) > TimeSpan.FromMinutes(1))
        {
            return false;
        }

        if (!methods.Contains(ChallengeAuth.Method, StringComparer.OrdinalIgnoreCase))
        {
            Trouble("Q has no way to log in that AppleCat knows. The password wasn't sent");
            return true;
        }

        _ = SendAsync("PRIVMSG", Q, $"CHALLENGEAUTH {account} {ChallengeAuth.Answer(account, password, challenge)} {ChallengeAuth.Method}");
        return true;
    }

    private void ForgetNickServ()
    {
        _hasOfferedLogin = false;
        _proving = null;
        _newPassword = null;
        _nickServ = null;
        _identifiedAt = null;
        _answered = 0;
        _toldNickServAt = IdentifyLine() is null ? null : App.Clock.GetTimestamp();
    }

    /// <summary>A login just worked. If NickServ did that, it is the real one, and is known by its address from now on.</summary>
    private void NickServWasRight()
    {
        if (_nickServ is { } address && _toldNickServAt is { } at && App.Clock.GetElapsedTime(at) < TimeSpan.FromMinutes(1) && Config.NickServAddress != address)
        {
            Config.NickServAddress = address;
            App.SaveSoon();
        }
    }

    /// <summary>Someone wrote to us. If that is NickServ asking who we are, tell it again.</summary>
    private void AnswerNickServ(MessageEvent e)
    {
        if (AnswerChallenge(e))
        {
            return;
        }

        if (e.IsOwn || e.IsHistory || e.Conversation is not { } name || !e.Sender.Name.Equals(NickServName.Split('@')[0], StringComparison.OrdinalIgnoreCase) || Rules.IsChannel(name))
        {
            return;
        }

        var address = $"{e.Sender.User}@{e.Sender.Host}";
        _nickServ ??= address;
        var remark = Remarks.FromService(e.Sender.Name, Irc.Text.FormattedText.Strip(e.Text));
        if (remark == SoundEvent.Identified && address == _nickServ)
        {
            NickServWasRight();
        }

        if (remark == SoundEvent.Identify && !HasLogin)
        {
            if (address == _nickServ && !Conversations.Any(c => c.FindPerson(e.Sender.Name) is not null))
            {
                _ = WatchAsync(OfferLoginAsync(address));
            }

            return;
        }

        if (remark != SoundEvent.Identify
            || !HasLogin || !Config.AnswersNickServ || Config.Login is LoginKind.Certificate or LoginKind.Key || Account is not null || _answered >= MostAnswers
            || (_identifiedAt is { } at && App.Clock.GetElapsedTime(at) < AnswerGap))
        {
            return;
        }

        // Services aren't in channels, and don't move. Whoever does is a person with that nick.
        if (address != _nickServ || Conversations.Any(c => c.FindPerson(e.Sender.Name) is not null))
        {
            Trouble($"Someone who calls themselves {e.Sender.Name}, at {address}, asked for your password, but isn't the NickServ seen before. Nothing was sent");
            return;
        }

        _answered++;
        _identifiedAt = App.Clock.GetTimestamp();
        if (_irc?.IsLessPrivate == true)
        {
            Trouble("NickServ asks you to log in. Your password would go to this server without encryption, so it wasn't sent. /login does it anyway");
            return;
        }

        var isKnown = address == Config.NickServAddress;
        if (isKnown)
        {
            const string Text = "NickServ asked, so logging in again";
            Tell(null, LineKind.Info, Levels.ClientNotice, Text, e, isSaid: false);
            App.Announcer.Connection(this, Text);
        }

        _ = WatchAsync(LogInAsync(null, null, mayTellNickServ: isKnown));
    }

    // ---- What came while we were gone.

    private static readonly TimeSpan ReplayMayStartWithin = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan ReplayIsOverAfter = TimeSpan.FromSeconds(4);
    private Replay? _replay;

    /// <summary>Counts a message from before we connected.</summary>
    private void Replayed(Conversation where, ChatLine line)
    {
        if (_replay is { } replay && !where.IsStayingWhole && !line.IsOwn && line.Time > replay.Since)
        {
            replay.Messages++;
            replay.Mentions += line.IsMention ? 1 : 0;
            replay.Places.Add(where);
            replay.LastAt = App.Clock.GetTimestamp();
        }
    }

    /// <summary>Says how much came, once no more does.</summary>
    private void EndReplay()
    {
        if (_replay is not { } replay
            || App.Clock.GetElapsedTime(replay.LastAt) < (replay.Messages > 0 ? ReplayIsOverAfter : ReplayMayStartWithin))
        {
            return;
        }

        _replay = null;
        if (replay.Messages > 0)
        {
            var text = $"You missed {Wording.Count(replay.Messages, "message", "messages")} in {Wording.Count(replay.Places.Count, "buffer", "buffers")}"
                + (replay.Mentions > 0 ? $", with {Wording.Count(replay.Mentions, "mention", "mentions")}" : "");
            Tell(null, LineKind.Info, Levels.ClientNotice, text, isSaid: false);
            App.Announcer.Connection(this, char.ToLowerInvariant(text[0]) + text[1..]);
        }
    }

    private sealed class Replay
    {
        /// <summary>When we were last there.</summary>
        public required DateTimeOffset Since { get; init; }

        public int Messages { get; set; }

        public int Mentions { get; set; }

        public HashSet<Conversation> Places { get; } = [];

        public long LastAt { get; set; }
    }
}
