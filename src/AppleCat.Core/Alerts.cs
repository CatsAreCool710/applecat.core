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

namespace AppleCat.Core;

/// <summary>What a notification is about.</summary>
public enum AlertKind
{
    Mention,
    PrivateMessage,

    /// <summary>Any other message, in a conversation that the user wants to know everything of.</summary>
    Message,
    Reaction,
    Friend,
    Kick,
    Connection,
    Login,
    File,

    /// <summary>An error from a server, or trouble with a connection.</summary>
    Error,

    /// <summary>A script or plugin wants to tell something.</summary>
    Script,

    /// <summary>The user tries out how one comes. It goes where a private message would, whatever holds those back.</summary>
    Test,
}

/// <summary>
/// Something that the user may want to know while doing something else.
/// <paramref name="IsSeen"/> is for what is on screen already, and
/// <paramref name="IsSpoken"/> for what a screen reader has just read.
/// </summary>
public sealed record Alert(AlertKind Kind, Conversation Conversation, ChatLine Line, bool IsSeen, bool IsSpoken = false)
{
    /// <summary>It can be answered right there.</summary>
    public bool CanReply => Kind is AlertKind.Mention or AlertKind.PrivateMessage or AlertKind.Message && Conversation.IsTalk && Line.IsChat
        && (!Line.IsEncrypted || Conversation.Network.Preferences.NotifiesEncrypted);

    /// <summary>It can be taken out of the list of notifications.</summary>
    public bool IsOver => Kind != AlertKind.Test && (Conversation.IsClosed || (Conversation.IsTalk
        ? (Conversation.Unread == 0 && Kind != AlertKind.Reaction) || Conversation.Network.App.Sees(Conversation)
        : Conversation.Network.App.IsActive));

    public string Title => Kind switch
    {
        AlertKind.Mention or AlertKind.Message when Line.IsChat && !Conversation.IsPrivate => $"{Wording.Shorten(Line.Sender)} in {Conversation.Title}",
        AlertKind.Mention or AlertKind.PrivateMessage or AlertKind.Message when Line.Sender.Length > 0 => Wording.Shorten(Line.Sender),
        AlertKind.Test => "AppleCat",
        _ => Conversation.Title,
    };

    public string Text =>
        (Line.IsEncrypted && !Conversation.Network.Preferences.NotifiesEncrypted ? "Encrypted message" : Wording.Shorten(Line.PlainText, 200)) is { Length: > 0 } text
            ? text : "Empty message";

    /// <summary>Answers it from outside the window, where nothing is a command.</summary>
    public async Task<bool> ReplyAsync(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var network = Conversation.Network;
        var app = network.App;
        var where = Conversation;
        Conversation Open() => where.IsPrivate ? network.OpenChat(where.Name) : network.OpenLeft(where.Name);
        if (text.Trim().Length == 0)
        {
            if (!where.IsClosed)
            {
                where.MarkAllRead();
            }

            return false;
        }

        if (where.IsClosed && app.Networks.Contains(network))
        {
            where = Open();
        }

        if (app.Networks.Contains(network) && await app.AsUserAsync(() => where.IsPrivate ? network.SayAsync(where, text)
            : network.SayAsync(where, Replies.Write(where, Line, text), replyTo: Line.MessageId)))
        {
            if (!where.IsClosed)
            {
                where.MarkAllRead();
            }

            return true;
        }

        // It was typed outside the message box, and would be gone.
        if (!app.Networks.Contains(network))
        {
            var answer = $"Not sent to {where.SpokenTitle}, because {network.Title} was removed: {text}";
            if ((app.Current?.Network ?? app.Networks.FirstOrDefault()) is { } other)
            {
                app.Reply(other.Server, answer);
            }
            else
            {
                app.Announcer.Say(answer);
            }

            return false;
        }

        if (where.IsClosed)
        {
            where = Open();
        }

        where.Give(text);
        app.Announcer.Say($"What you wrote is in the message box of {where.SpokenTitle}");
        return false;
    }
}

public sealed partial class ChatApp
{
    private long? _remindedAt;
    private int _reminded;

    /// <summary>Tells of something if the user wants to know of its kind, there and now.</summary>
    internal void Alert(AlertKind kind, Conversation where, ChatLine line, bool isSpoken = false, string? from = null)
    {
        var p = where.Network.Preferences;
        var isWanted = kind switch
        {
            AlertKind.Message => where.NotifiesAll && !line.IsOwn,
            AlertKind.Reaction => p.NotifiesReactions,
            AlertKind.Friend => p.NotifiesFriends || p.NotifiesFriendsGone,
            AlertKind.Kick => p.NotifiesKicks,
            AlertKind.Mention => p.NotifiesMentions,
            AlertKind.PrivateMessage => p.NotifiesPrivateMessages,
            AlertKind.Login => p.NotifiesFailedLogins,
            AlertKind.File => p.NotifiesFiles,
            AlertKind.Error => p.NotifiesErrors,

            // One that is lost, or there again.
            AlertKind.Connection => line.Kind == LineKind.Error ? p.NotifiesConnection : p.NotifiesReconnects,
            _ => true,
        };
        if (isWanted && !where.IsMuted && !IsQuiet && !where.MutesNotifications
            && !(p.QuietStopsNotifications && Quiet.Holds(from ?? line.Sender, from is not null || kind == AlertKind.PrivateMessage || (line.Level & (Levels.Msgs | Levels.DccMsgs)) != Levels.None)))
        {
            var alert = new Alert(kind, where, line, Sees(where), isSpoken && Announcer.IsHeard);
            Notify(Alerted, listener => listener(alert));
        }
    }

    /// <summary>The same about something that nobody said.</summary>
    internal void Alert(AlertKind kind, Conversation where, string text, bool isProblem = false) =>
        Alert(kind, where, where.Network.NewLine(isProblem ? LineKind.Error : LineKind.Info, Levels.ClientNotice, text, Clock.GetUtcNow()));

    /// <summary>How long a test waits, so that the user can go to another program.</summary>
    internal static readonly TimeSpan TestAlertAfter = TimeSpan.FromSeconds(5);

    private (long From, ChatNetwork Network)? _testAlert;

    /// <summary>Lets a notification come in a few seconds, to see and hear how it does. False when they are turned off.</summary>
    public bool TryNotification(ChatNetwork network)
    {
        ArgumentNullException.ThrowIfNull(network);
        _testAlert = Preferences.ShowsNotifications ? (Clock.GetTimestamp(), network) : null;
        return _testAlert is not null;
    }

    private void TellTest()
    {
        if (_testAlert is { } test && Clock.GetElapsedTime(test.From) >= TestAlertAfter)
        {
            _testAlert = null;
            var alert = new Alert(AlertKind.Test, test.Network.Server,
                test.Network.NewLine(LineKind.Info, Levels.ClientNotice, "This is a test notification", Clock.GetUtcNow()), IsSeen: false);
            Notify(Alerted, listener => listener(alert));
        }
    }

    /// <summary>Sounds again while a mention or private message waits, for who missed it the first time.</summary>
    private void Remind()
    {
        if (Preferences.RemindMinutes > 0 && !IsActive && (Preferences.RemindTimes == 0 || _reminded < Preferences.RemindTimes) && _remindedAt is { } at && Clock.GetElapsedTime(at) >= TimeSpan.FromMinutes(Preferences.RemindMinutes)
            && Networks.SelectMany(n => n.Conversations).Any(c => c is { Mentions: > 0, IsMuted: false, MutesSounds: false }))
        {
            _remindedAt = Clock.GetTimestamp();
            _reminded++;
            Sound(Sounds.IsOn(Preferences, SoundEvent.Reminder) ? SoundEvent.Reminder : SoundEvent.Mention, null);
        }
    }
}
