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

    /// <summary>What came since the conversation was last read starts below it.</summary>
    NewMessages,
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

    /// <summary>The row in the history once it is written, or zero if it was not kept.</summary>
    internal Task<long>? StoredId { get; set; }

    /// <summary>What AppleCat itself says to the user, to show it as any other line.</summary>
    public static ChatLine Saying(Wording wording, string text, DateTimeOffset time) => new(wording) { Kind = LineKind.Info, Level = Levels.ClientCrap, Text = text, Time = time };

    /// <summary>What a command answers or lists, such as /help and /names.</summary>
    public bool IsAnswer => this is { Kind: LineKind.Info, Level: Levels.ClientCrap or Levels.Crap };

    public required DateTimeOffset Time { get; set; }

    public required LineKind Kind { get; init; }

    /// <summary>What it is about.</summary>
    public Levels Level { get; init; }

    /// <summary>Where it is from, when it isn't shown there: a channel, or a network.</summary>
    public string From
    {
        get;

        internal set
        {
            if (field != value)
            {
                field = value;

                // It is part of what is read for the row, which may have been read before.
                Changed();
            }
        }
    } = "";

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
        get => _groupText ?? _text;

        init => _text = TextOf(value);
    }

    // Characters that turn the direction around can make a link look like it goes somewhere else.
    private static string TextOf(string value) => value.AsSpan().ContainsAny('\u202D', '\u202E')
        ? value.Replace("\u202D", "", StringComparison.Ordinal).Replace("\u202E", "", StringComparison.Ordinal) : value;

    private string _text = "";
    private string? _groupText;

    /// <summary>The joins, parts and quits that are shown as this one line, itself among them, or none.</summary>
    public ImmutableArray<ChatLine> Group { get; private set; } = [];

    /// <summary>The line that this one is shown in, when it isn't one of its own.</summary>
    internal ChatLine? ShownIn { get; private set; }

    /// <summary>The user wanted to see it by itself.</summary>
    internal bool IsApart { get; set; }

    /// <summary>It is one of the lines that many of come together, and that few read one by one.</summary>
    internal bool CanGroup => Kind == LineKind.Traffic && Level is Levels.Joins or Levels.Parts or Levels.Quits && !IsApart
        && !_text.StartsWith("Netsplit", StringComparison.Ordinal) && !_text.StartsWith("You ", StringComparison.Ordinal);

    /// <summary>Shows these as this one line, or this one by itself again when there are none.</summary>
    internal void ShowGroup(ImmutableArray<ChatLine> lines)
    {
        foreach (var line in Group)
        {
            line.ShownIn = null;
        }

        Group = lines;
        foreach (var line in lines)
        {
            line.ShownIn = line == this ? null : this;
        }

        _groupText = lines.IsEmpty ? null : Wording.Grouped(lines.Select(l => l.Level));
        _plainText = null;
        Changed();
    }

    /// <summary>What it says by itself, also while it stands for others too.</summary>
    internal string OwnText => _text;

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
    public string ShownText
    {
        get
        {
            var text = _shownText ?? Text;
            if (!IsChat)
            {
                return text;
            }

            var how = _wording.EmphasisNow;
            if (!ReferenceEquals(_emphasized.From, text) || _emphasized.How != how)
            {
                _emphasized = (text, how, _wording.Emphasized(text, NicksInIt));
            }

            return _emphasized.To;
        }
    }

    private (string? From, int How, string To) _emphasized = (null, 0, "");

    /// <summary>Words such as _ann_ in it that are the nicks of people there, and not underlined.</summary>
    internal ImmutableArray<string> NicksInIt { get; init; } = [];

    /// <summary>Only the start of it is in the list, because it is long.</summary>
    public bool IsFolded => !_isUnfolded && IsChat && !IsDeleted && _wording.FoldsAt is > 0 and var most && ShownPlainText.Length > most;

    /// <summary>What the list has of the text now, with its formatting.</summary>
    public string VisibleText => IsFolded ? Wording.StartOf(ShownText, _wording.FoldsAt) : ShownText;

    private bool _isUnfolded;

    /// <summary>Shows all of a long message.</summary>
    public void Unfold()
    {
        if (IsFolded)
        {
            _isUnfolded = true;
            Changed();
        }
    }

    /// <summary>The same without formatting.</summary>
    public string ShownPlainText => IsDeleted ? "" : ShownText is var shown && ReferenceEquals(shown, Text) ? PlainText : Irc.Text.FormattedText.Strip(shown);

    /// <summary>It is only a few emoji, which can be shown larger.</summary>
    public bool HasOnlyEmoji => IsChat && EmojiText.IsOnly(ShownPlainText);

    public bool IsOwn { get; init; }

    public bool IsMention { get; init; }

    public bool IsHistory { get; init; }

    internal bool IsImported { get; set; }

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

    /// <summary>What else a script or plugin says the sender is, such as "subscriber".</summary>
    public ImmutableArray<string> OtherRoles { get; init; } = [];

    /// <summary>What a script or plugin says about the message, such as "first message", or empty.</summary>
    public string Note { get; init; } = "";

    /// <summary>What the sender is there, such as "op" or "bot", or nothing.</summary>
    public string Role => string.Join(", ", Roles.Select(r => r.Name));

    /// <summary>The same, one by one.</summary>
    public ImmutableArray<RoleMark> Roles => [.. RoleMark.Of(SenderStatus, IsFromServerOperator, IsFromBot), .. OtherRoles.Select(r => new RoleMark(Core.Role.Other, "", r))];

    /// <summary>The line in the parts and the order that the user's list formats give it.</summary>
    public ImmutableArray<FormatPiece> Pieces => _wording.Pieces(this);

    /// <summary>Why it isn't spoken whatever the settings of its buffer say, in words for /debug speech, or null.</summary>
    internal string? WhyUnspoken { get; set; }

    /// <summary>The bridge that passed it on from another chat, or empty. The sender isn't on the network then.</summary>
    public string RelayedBy { get; init; } = "";

    public SendState SendState { get; private set; }

    /// <summary>When this line of ours was kept, before the server gave it a time of its own.</summary>
    internal DateTimeOffset? KeptAt { get; set; }

    /// <summary>It was kept as one that may not have been sent.</summary>
    internal bool IsKeptAsUnsure { get; set; }

    /// <summary>It is the newest message of ours that the other one in a private chat has read.</summary>
    public bool IsRead
    {
        get;
        internal set
        {
            if (field != value)
            {
                field = value;
                Changed();
            }
        }
    }

    /// <summary>Why it failed.</summary>
    public string Trouble { get; private set; } = "";

    public bool IsDeleted { get; private set; }

    public ImmutableArray<Reaction> Reactions { get; private set; } = [];

    /// <summary>What its link goes to, if that was looked up.</summary>
    public LinkPreview? Preview
    {
        get;
        internal set
        {
            field = value;
            Changed();
        }
    }

    /// <summary>The pictures of its other links, when those are shown too.</summary>
    public ImmutableArray<LinkPreview> MorePictures
    {
        get;
        internal set
        {
            field = value;
            Changed();
        }
    } = [];

    /// <summary>It only divides the lines around it, such as a new day. It is no message, and doesn't count as one.</summary>
    public bool IsSeparator => Kind is LineKind.Day or LineKind.NewMessages;

    /// <summary>The line above it, or null for the first.</summary>
    public ChatLine? Previous { get; private set; }

    /// <summary>One of every two lines, for those who want a background for these. It stays the same whatever comes before.</summary>
    public bool IsShaded { get; private set; }

    /// <summary>The same nick goes on, so that it needn't be shown again.</summary>
    public bool IsContinued => Kind == LineKind.Message && RepliesTo is null && Previous is { Kind: LineKind.Message } p
        && p.Sender == Sender && p.From == From && p.RelayedBy == RelayedBy && p.OnlyFor == OnlyFor
        && p.IsPrivateInChannel == IsPrivateInChannel && p.IsNotEncrypted == IsNotEncrypted && (Time - p.Time).Duration() < TimeSpan.FromMinutes(5);

    /// <summary>The line above it shows the same time.</summary>
    public bool HasTimeOfPrevious => Previous is { } p && ShownTime.Length > 0 && p.ShownTime == ShownTime;

    /// <summary>True for something a person said.</summary>
    public bool IsChat => Kind is LineKind.Message or LineKind.Action or LineKind.Notice;

    /// <summary>The text without formatting.</summary>
    public string PlainText => _plainText ??= IsDeleted ? "" : Irc.Text.FormattedText.Strip(Text);

    private string? _plainText;

    internal SpeechFormatting? SpokenFormatting { get; set; }

    /// <summary>The whole line in words, as it is spoken when it arrives.</summary>
    public string Spoken => _spoken ??= _wording.Line(this);

    private string? _spoken;

    /// <summary>The whole line in words, as it reads in the list.</summary>
    public string Listed => _listed ??= _wording.Listed(this);

    private string? _listed;

    /// <summary>The time as it is shown, or empty.</summary>
    public string ShownTime => _wording.Time(this);

    internal void SetSendState(SendState state, string trouble = "")
    {
        SendState = state;
        Trouble = trouble;
        Changed();
    }

    /// <summary>The server can take formatting out or change words before passing a message on.</summary>
    internal void Correct(string text)
    {
        if (IsSecret || _text.AsSpan().TrimEnd(' ').SequenceEqual(text.AsSpan().TrimEnd(' ')))
        {
            return;
        }

        _text = TextOf(text);
        _plainText = null;
        _shownText = RepliesTo is null ? null : Replies.WithoutQuote(Text, RepliesTo);
        Preview = null;
        MorePictures = [];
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

    /// <summary>Tells the window to read everything again. Also used when the settings change.</summary>
    internal void Changed()
    {
        _spoken = null;
        _listed = null;
        OnPropertyChanged("");
    }

    /// <summary>What a screen reader reads for its row.</summary>
    public override string ToString() => Listed;
}
