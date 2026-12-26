// AppleCat, an accessible IRC client for Windows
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

    /// <summary>Whether there is an account to log in to, apart from what a bouncer does.</summary>
    public bool HasLogin => Config is { Login: not LoginKind.None, Bouncer: BouncerKind.None };

    /// <summary>Logs in now: with these, or as this network's settings say. Says what came of it.</summary>
    public async Task<bool> LogInAsync(string? account = null, string? password = null)
    {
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
            if (account is null && Config is { Login: LoginKind.NickServ, Bouncer: BouncerKind.None } && App.Secrets.Find(Model.Secrets.Account(Config.Id)) is { Length: > 0 } saved)
            {
                return await IdentifyAsync(Config.Account, saved);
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
                // Then NickServ has to do.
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

        return await IdentifyAsync(details.Account, details.Password!);

        bool Failed(string text)
        {
            App.Announcer.Answer(text);
            Tell(null, LineKind.Error, Levels.ClientError, text, isSaid: false, place: App.Preferences.ErrorsGo);
            return false;
        }
    }

    private async Task<bool> IdentifyAsync(string account, string password)
    {
        _identifiedAt = App.Clock.GetTimestamp();
        return await SendAsync("PRIVMSG", NickServName, Identify(account, password, Nick));
    }

    /// <summary>DALnet only takes passwords that go to its services by their whole name.</summary>
    private string NickServName => Config.Host.EndsWith("dal.net", StringComparison.OrdinalIgnoreCase) ? NickServ + "@services.dal.net" : NickServ;

    /// <summary>What to tell NickServ. Some know the account only by the nick that asks, so leave that out.</summary>
    private static string Identify(string account, string password, string nick) =>
        "IDENTIFY " + (account.Length == 0 || account.Equals(nick, StringComparison.OrdinalIgnoreCase) ? "" : account.Trim() + " ") + OneLine(password);

    /// <summary>The line that logs in through NickServ on connecting, if that is wanted.</summary>
    private string? IdentifyLine() =>
        Config is { Login: LoginKind.NickServ, Bouncer: BouncerKind.None } && App.Secrets.Find(Model.Secrets.Account(Config.Id)) is { Length: > 0 } password
            ? $"PRIVMSG {NickServName} :{Identify(Config.Account, password, Config.Nick.Trim())}" : null;

    private void ForgetNickServ()
    {
        _nickServ = null;
        _identifiedAt = null;
        _answered = 0;
    }

    /// <summary>Someone wrote to us. If that is NickServ asking who we are, tell it again.</summary>
    private void AnswerNickServ(MessageEvent e)
    {
        if (e.IsOwn || e.IsHistory || e.Conversation is not { } name || !e.Sender.Name.Equals(NickServ, StringComparison.OrdinalIgnoreCase) || Rules.IsChannel(name))
        {
            return;
        }

        var address = $"{e.Sender.User}@{e.Sender.Host}";
        _nickServ ??= address;
        if (Remarks.FromService(e.Sender.Name, Irc.Text.FormattedText.Strip(e.Text)) != SoundEvent.Identify
            || !HasLogin || !Config.AnswersNickServ || Config.Login == LoginKind.Certificate || Account is not null || _answered >= MostAnswers
            || (_identifiedAt is { } at && App.Clock.GetElapsedTime(at) < AnswerGap))
        {
            return;
        }

        // Services aren't in channels, and don't move. Whoever does is a person with that nick.
        if (address != _nickServ || Conversations.Any(c => c.FindPerson(e.Sender.Name) is not null))
        {
            Trouble($"Someone who calls themselves {e.Sender.Name}, at {address}, asked for your password. They don't look like the real one, so they got nothing");
            return;
        }

        _answered++;
        _identifiedAt = App.Clock.GetTimestamp();
        const string Text = "NickServ asked, so logging in again";
        Tell(null, LineKind.Info, Levels.ClientNotice, Text, e, isSaid: false);
        App.Announcer.Connection(this, Text);
        _ = WatchAsync(LogInAsync());
    }

    // ---- What came while we were gone.

    private static readonly TimeSpan ReplayMayStartWithin = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan ReplayIsOverAfter = TimeSpan.FromSeconds(4);
    private Replay? _replay;

    /// <summary>Counts a message from before we connected.</summary>
    private void Replayed(Conversation where, ChatLine line)
    {
        if (_replay is { } replay && !App.IsLoadingOlder && !line.IsOwn && line.Time > replay.Since)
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
            var text = $"You missed {Wording.Count(replay.Messages, "message", "messages")} in {Wording.Count(replay.Places.Count, "conversation", "conversations")}"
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
