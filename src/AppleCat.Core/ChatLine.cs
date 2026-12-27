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
using CommunityToolkit.Mvvm.ComponentModel;

namespace AppleCat.Core;

/// <summary>What sort of line one is.</summary>
public enum LineKind
{
    Message,
    Action,
    Notice,

    /// <summary>Someone came or went, or changed nick.</summary>
    Traffic,

    /// <summary>Something about the channel changed.</summary>
    Channel,

    /// <summary>Information, from the server or from AppleCat.</summary>
    Info,

    /// <summary>Something went wrong.</summary>
    Error,

    /// <summary>A new day.</summary>
    Day,
}

/// <summary>What became of a message of ours.</summary>
public enum SendState
{
    /// <summary>Sent, or not ours.</summary>
    Done,
    Sending,
    Failed,

    /// <summary>The connection was lost before anyone could tell.</summary>
    Unknown,
}

/// <summary>One reaction, and who gave it.</summary>
public sealed record Reaction(string Text, ImmutableArray<string> Nicks);

/// <summary>The conversation a line belongs to, by name, since it may not be open.</summary>
public sealed record LineSource(ChatNetwork Network, string Conversation);

/// <summary>One line in a conversation. What it says can change: it can fail, be deleted or be reacted to.</summary>
public sealed class ChatLine : ObservableObject
{
    private readonly Wording _wording;

    internal ChatLine(Wording wording) => _wording = wording;

    public required DateTimeOffset Time { get; set; }

    public required LineKind Kind { get; init; }

    /// <summary>What it is about.</summary>
    public Levels Level { get; init; }

    /// <summary>Where it is from, when it isn't shown there: a channel, or a network.</summary>
    public string From { get; internal set; } = "";

    /// <summary>The conversation it belongs to, when it was put somewhere else. Answers go there.</summary>
    public LineSource? Source { get; internal set; }

    /// <summary>When it got here by our own clock. Null for one that is from before.</summary>
    public DateTimeOffset? ArrivedAt { get; internal set; }

    /// <summary>Who sent it, or empty.</summary>
    public string Sender { get; init; } = "";

    /// <summary>The sign of the sender's status when they said it, such as "@", or empty.</summary>
    public string SenderStatus { get; init; } = "";

    /// <summary>The text, with its formatting characters.</summary>
    public required string Text
    {
        get;

        // Characters that turn the direction around can make a link look like it goes somewhere else.
        init => field = value.AsSpan().ContainsAny('\u202D', '\u202E')
            ? value.Replace("\u202D", "", StringComparison.Ordinal).Replace("\u202E", "", StringComparison.Ordinal) : value;
    }

    /// <summary>The text in columns, for a font whose letters are all as wide, or null for one without columns.</summary>
    public string? LaidText { get; init; }

    public string? MessageId { get; set; }

    public string? ReplyTo { get; init; }

    /// <summary>Who and what it replies to, when known.</summary>
    public ChatLine? RepliesTo
    {
        get;
        set
        {
            field = value;
            _shownText = value is null ? null : Replies.WithoutQuote(Text, value);
            (_spoken, _listed) = (null, null);
        }
    }

    private string? _shownText;

    /// <summary>The text with its formatting, without a quote of the message it answers when that is known.</summary>
    public string ShownText => _shownText ?? Text;

    /// <summary>The same without formatting.</summary>
    public string ShownPlainText => IsDeleted ? "" : _shownText is null ? PlainText : Irc.Text.FormattedText.Strip(_shownText);

    public bool IsOwn { get; init; }

    public bool IsMention { get; init; }

    public bool IsHistory { get; init; }

    public long? SendId { get; init; }

    /// <summary>The network that <see cref="SendId"/> is from. Others count the same numbers.</summary>
    internal ChatNetwork? SentBy { get; init; }

    /// <summary>The status needed to see it, such as "@".</summary>
    public string OnlyFor { get; init; } = "";

    public bool IsPrivateInChannel { get; init; }

    /// <summary>It came or went encrypted.</summary>
    public bool IsEncrypted { get; init; }

    /// <summary>The conversation is encrypted, but this wasn't. Anyone on the network could read it, or have written it.</summary>
    public bool IsNotEncrypted { get; init; }

    /// <summary>It is from an encrypted conversation.</summary>
    internal bool IsSecret => IsEncrypted || IsNotEncrypted || IsCopyOfSecret;

    /// <summary>A command listed something that was encrypted.</summary>
    internal bool IsCopyOfSecret { get; set; }

    public bool IsFromBot { get; init; }

    /// <summary>The sender runs the network.</summary>
    public bool IsFromServerOperator { get; init; }

    /// <summary>What the sender is there, such as "op" or "bot", or nothing.</summary>
    public string Role => Wording.Role(SenderStatus, IsFromBot, IsFromServerOperator);

    /// <summary>The same, one by one.</summary>
    public ImmutableArray<RoleMark> Roles => RoleMark.Of(SenderStatus, IsFromServerOperator, IsFromBot);

    /// <summary>The line in the parts and the order that the user's list formats give it.</summary>
    public ImmutableArray<FormatPiece> Pieces => _wording.Pieces(this);

    /// <summary>The user doesn't want to hear who wrote it.</summary>
    internal bool IsUnspoken { get; init; }

    /// <summary>The bridge that passed it on from another chat, or empty. The sender isn't on the network then.</summary>
    public string RelayedBy { get; init; } = "";

    public SendState SendState { get; private set; }

    /// <summary>Why it failed.</summary>
    public string Trouble { get; private set; } = "";

    public bool IsDeleted { get; private set; }

    public ImmutableArray<Reaction> Reactions { get; private set; } = [];

    /// <summary>The first line that wasn't read when the conversation was opened.</summary>
    public bool IsFirstUnread { get; private set; }

    /// <summary>The line above it, or null for the first.</summary>
    public ChatLine? Previous { get; private set; }

    /// <summary>One of every two lines, for those who want a background for these. It stays the same whatever comes before.</summary>
    public bool IsShaded { get; private set; }

    /// <summary>The same nick goes on, so that it needn't be shown again.</summary>
    public bool IsContinued => Kind == LineKind.Message && !IsFirstUnread && RepliesTo is null && Previous is { Kind: LineKind.Message } p
        && p.Sender == Sender && p.From == From && p.RelayedBy == RelayedBy && p.OnlyFor == OnlyFor
        && p.IsPrivateInChannel == IsPrivateInChannel && p.IsNotEncrypted == IsNotEncrypted && (Time - p.Time).Duration() < TimeSpan.FromMinutes(5);

    /// <summary>The line above it shows the same time.</summary>
    public bool HasTimeOfPrevious => !IsFirstUnread && Previous is { } p && ShownTime.Length > 0 && p.ShownTime == ShownTime;

    /// <summary>True for something a person said.</summary>
    public bool IsChat => Kind is LineKind.Message or LineKind.Action or LineKind.Notice;

    /// <summary>The text without formatting.</summary>
    public string PlainText => _plainText ??= IsDeleted ? "" : Irc.Text.FormattedText.Strip(Text);

    private string? _plainText;

    /// <summary>The whole line in words, as it is spoken when it arrives.</summary>
    public string Spoken => _spoken ??= _wording.Line(this);

    private string? _spoken;

    /// <summary>The whole line in words, as it reads in the list.</summary>
    public string Listed => _listed ??= _wording.Listed(this);

    private string? _listed;

    /// <summary>The line without its time, to find it by its first letters.</summary>
    public string Searched => _wording.Line(this, TimePlace.None);

    /// <summary>The time as it is shown, or empty.</summary>
    public string ShownTime => _wording.Time(this);

    internal void SetSendState(SendState state, string trouble = "")
    {
        SendState = state;
        Trouble = trouble;
        Changed();
    }

    internal void Confirm(DateTimeOffset time, string? messageId)
    {
        Time = time;
        MessageId = messageId;
        SetSendState(SendState.Done);
    }

    internal void Delete()
    {
        IsDeleted = true;
        _plainText = null;
        Changed();
    }

    internal void React(string nick, string reaction, bool isAdded, IEqualityComparer<string> names)
    {
        var index = Reactions.IndexOf(Reactions.FirstOrDefault(r => r.Text == reaction)!);
        var nicks = index < 0 ? [] : Reactions[index].Nicks;
        if (nicks.Contains(nick, names) == isAdded)
        {
            return;
        }

        nicks = isAdded ? nicks.Add(nick) : nicks.RemoveAll(n => names.Equals(n, nick));
        Reactions = (index, nicks.IsEmpty) switch
        {
            ( < 0, _) => Reactions.Add(new Reaction(reaction, nicks)),
            (_, true) => Reactions.RemoveAt(index),
            _ => Reactions.SetItem(index, new Reaction(reaction, nicks)),
        };
        Changed();
    }

    /// <summary>Another line is above it now.</summary>
    internal void Follow(ChatLine? previous)
    {
        if (Previous != previous)
        {
            IsShaded = Previous is null && previous is not null ? !previous.IsShaded : IsShaded;
            Previous = previous;
            OnPropertyChanged(nameof(Previous));
        }
    }

    internal void MarkFirstUnread(bool isFirst)
    {
        if (IsFirstUnread != isFirst)
        {
            IsFirstUnread = isFirst;
            OnPropertyChanged(nameof(IsFirstUnread));
        }
    }

    /// <summary>Tells the window to read everything again. Also used when the settings change.</summary>
    internal void Changed()
    {
        _spoken = null;
        _listed = null;
        OnPropertyChanged("");
    }

    /// <summary>What a screen reader reads for its row.</summary>
    public override string ToString() => $"{(IsFirstUnread ? "New messages, " : "")}{Listed}{(IsMention ? ", mention" : "")}";
}
