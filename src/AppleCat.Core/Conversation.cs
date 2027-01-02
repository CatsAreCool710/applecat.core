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
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using AppleCat.Irc.Session;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AppleCat.Core;

public enum ConversationKind
{
    /// <summary>The network itself.</summary>
    Server,
    Channel,

    /// <summary>One other person.</summary>
    Chat,

    /// <summary>One other person, straight to their computer.</summary>
    Direct,

    /// <summary>A window that the user made, for lines of some levels.</summary>
    Window,
}

/// <summary>Someone in a channel.</summary>
public sealed class Person(ChannelMember member, Conversation where) : ObservableObject
{
    public ChannelMember Member { get; private set; } = member;

    public string Nick => Member.User.Nick;

    public string Status => Member.Status;

    public bool IsAway => Member.User.IsAway;

    public string Spoken => Wording.Person(Member, where.Network.ServerTime, where.Network.App.Preferences.ReadsRolesFirst);

    /// <summary>"away for 2 hours", or empty when they are here.</summary>
    public string Away => IsAway ? Wording.Away(Member.User.Away, where.Network.ServerTime) : "";

    /// <summary>It is worded another way now.</summary>
    public void Reword() => OnPropertyChanged("");

    internal void Update(ChannelMember member)
    {
        if (Member != member)
        {
            Member = member;
            OnPropertyChanged("");
        }
    }

    /// <summary>What is above them in the nick list, such as "Ops, 3", or empty for all but the first of a role.</summary>
    public string Heading { get; private set; } = "";

    internal void Head(string heading)
    {
        if (Heading != heading)
        {
            Heading = heading;
            OnPropertyChanged("");
        }
    }

    public override string ToString() => Spoken;
}

/// <summary>A channel, a private chat or the network itself, with its messages.</summary>
public sealed partial class Conversation : ObservableObject
{
    private readonly Dictionary<string, ChatLine> _byId = [];
    private readonly Dictionary<long, ChatLine> _bySendId = [];

    /// <summary>Lines on their way to the server that were cleared from the screen. They must not come back when they arrive.</summary>
    private readonly Dictionary<long, ChatLine> _clearedWaiting = [];
    private readonly HashSet<ChatLine> _replayed = [];
    private readonly HashSet<ChatLine> _unreadLines = [];

    /// <summary>The newest of our lines that a window took. The server's history has them too.</summary>
    private readonly Queue<ChatLine> _elsewhere = [];
    private readonly Dictionary<string, (TypingState State, long At)> _typing;
    private readonly Dictionary<string, DateTimeOffset> _spoke;
    private ChatLine? _firstUnread;
    private ChatLine? _newMessages;

    internal Conversation(ChatNetwork network, string name, ConversationKind kind, WindowConfig? window = null)
    {
        _network = network;
        _name = name;
        Window = window;
        Kind = kind;
        _typing = new(network.Names);
        _spoke = new(network.Names);
        _held = new(network.Names);
        _isGrouping = network.Preferences.GroupsTraffic;
        Lines.CollectionChanged += (_, e) => Link(e);
        _order = network.App.Preferences.PeopleOrder;
        People.CollectionChanged += (_, _) => HeadPeople();
    }

    /// <summary>The network it is on. For a window of the user's, the one that commands there go to.</summary>
    [ObservableProperty]
    private ChatNetwork _network;

    public ConversationKind Kind { get; }

    /// <summary>What is saved about a window of the user's.</summary>
    public WindowConfig? Window { get; }

    /// <summary>A channel or a chat: somewhere to say things.</summary>
    public bool IsTalk => Kind is ConversationKind.Channel or ConversationKind.Chat or ConversationKind.Direct;

    /// <summary>The conversation or the network it belongs to was closed.</summary>
    public bool IsClosed => Kind == ConversationKind.Window ? !Network.App.Windows.Contains(this)
        : !Network.App.Networks.Contains(Network) || !Network.Conversations.Contains(this);

    /// <summary>With one other person, through the server or straight.</summary>
    public bool IsPrivate => Kind is ConversationKind.Chat or ConversationKind.Direct;

    /// <summary>The nick of the other person, when it is with one.</summary>
    public string Nick => Kind == ConversationKind.Direct ? Name[DirectChats.Sign.Length..] : IsPrivate ? Name : "";

    /// <summary>Its name, or the network's for the network itself.</summary>
    public string Title => Kind == ConversationKind.Server ? Network.Title : Kind == ConversationKind.Direct ? $"{Nick} (direct)" : Name;

    /// <summary>Its title to be spoken, as words if the user wants that.</summary>
    public string SpokenTitle => Kind == ConversationKind.Server ? $"{Network.SpokenName} status" : Kind == ConversationKind.Channel && Network.App.Preferences.SpeaksPlainNames
        && Title.TrimStart('#', '&', '+', '!').Replace('_', ' ').Trim() is { Length: > 0 } words ? words : Title;

    /// <summary>The lines it takes besides its own.</summary>
    public Levels Levels
    {
        get => Window?.Levels ?? Config?.Levels ?? (Kind == ConversationKind.Server ? Levels.All : Network.App.Preferences.DefaultLevels);
        set
        {
            if (Window is not null)
            {
                Window.Levels = value;
            }
            else
            {
                Remember().Levels = value;
            }

            Network.App.SaveSoon();
        }
    }

    /// <summary>Levels that aren't shown here, besides those hidden everywhere.</summary>
    public Levels Hidden
    {
        get => Window?.Hidden ?? Config?.Hidden ?? Levels.None;
        set
        {
            if (Window is not null)
            {
                Window.Hidden = value;
            }
            else
            {
                Remember().Hidden = value;
            }

            Network.App.SaveSoon();
        }
    }

    /// <summary>Whether the list of buffers has it, by what the user wants to see there.</summary>
    public bool IsInList => Network.App.Preferences.TreeFilter == TreeFilter.All || Kind is ConversationKind.Server or ConversationKind.Window || Unread > 0 || IsPinned
        || Network.App.IsAt(this) || Network.App.Splits.Of(this) is not null;

    /// <summary>How many people there are, such as "52 people, 3 ops".</summary>
    public string PeopleCount => Wording.Count(People.Count, "person", "people")
        + (People.Count(p => p.Status.Length > 0 && p.Status[0] != '+') is > 0 and var ops ? $", {Wording.Count(ops, "op", "ops")}" : "");

    /// <summary>The pictures of links are shown here.</summary>
    public bool ShowsPictures
    {
        get => Config?.ShowsPictures ?? Network.App.Preferences.ShowsLinkPictures;
        set => Remember().ShowsPictures = Own(value, Network.App.Preferences.ShowsLinkPictures);
    }

    /// <summary>The file with the picture behind its messages. Empty is for none, and null puts back the one in the settings.</summary>
    [System.Diagnostics.CodeAnalysis.AllowNull]
    public string BackgroundPicture
    {
        get => Config?.BackgroundPicture ?? Network.App.Preferences.BackgroundPicture;
        set
        {
            if (value is not null || Config is not null)
            {
                Remember().BackgroundPicture = value;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>It has a choice of its own about that picture.</summary>
    public bool HasOwnBackground => Config?.BackgroundPicture is not null;

    /// <summary>The number that the user gave it, or 0.</summary>
    public int Number
    {
        get => Window?.Number ?? Config?.Number ?? 0;
        internal set
        {
            if (Window is not null)
            {
                Window.Number = value;
            }
            else if (value != 0 || Config is not null)
            {
                Remember().Number = value;
            }
        }
    }

    internal bool Hides(Levels level) => (((HiddenElsewhere & ~Shown) | Hidden) & level) != Levels.None;

    /// <summary>What the settings or the network hide, unless it is shown here all the same.</summary>
    public Levels HiddenElsewhere
    {
        get
        {
            var everywhere = Network.App.Preferences.HiddenLevels;
            return Window is null ? (everywhere & ~Network.Config.Shown) | Network.Config.Hidden : everywhere;
        }
    }

    /// <summary>Levels that are shown here although they are hidden elsewhere.</summary>
    public Levels Shown
    {
        get => Window?.Shown ?? Config?.Shown ?? Levels.None;
        set
        {
            if (Window is not null)
            {
                Window.Shown = value;
            }
            else
            {
                Remember().Shown = value;
            }

            Network.App.SaveSoon();
        }
    }

    /// <summary>All levels that aren't shown here, wherever that was chosen. What is as elsewhere goes on following it.</summary>
    public Levels AllHidden
    {
        get => (HiddenElsewhere & ~Shown) | Hidden;
        set
        {
            var elsewhere = HiddenElsewhere;
            (Hidden, Shown) = (value & ~elsewhere, elsewhere & ~value);
        }
    }

    /// <summary>
    /// The line of the message list that was selected last, also when AppleCat was closed since. Null
    /// when there is none, or it is further back than the lines that are loaded.
    /// </summary>
    public ChatLine? Place
    {
        get
        {
            if (_place is null && Config is { PlaceTime: { } time } config)
            {
                // The history file has no more than milliseconds.
                var at = time.ToUnixTimeMilliseconds();

                // Lines that aren't kept, such as "Not connected", are gone. What was before one stands in.
                _place = Find(config.PlaceId) ?? Lines.LastOrDefault(l => !l.IsSeparator && l.Time.ToUnixTimeMilliseconds() <= at);
            }

            return _place;
        }

        set
        {
            _place = value;
            if (Window is null && (value is not null || Config?.PlaceTime is not null))
            {
                (Remember().PlaceTime, Remember().PlaceId) = (value?.Time, value?.MessageId);
                Network.App.SaveSometime();
            }
        }
    }

    private ChatLine? _place;

    internal bool MutesSounds => SoundsMutedUntil is not null || (Window is null && Network.Config.MutesSounds);

    internal bool MutesNotifications => NotificationsMutedUntil is not null || (Window is null && Network.Config.MutesNotifications);

    /// <summary>Words that count as a mention here, besides those of the network and everywhere.</summary>
    public IReadOnlyList<string> MentionWords
    {
        get => Config?.MentionWords ?? [];
        set
        {
            Remember().MentionWords = [.. value];
            Network.App.SaveSoon();
        }
    }

    /// <summary>Whether such a line counts as unread here. A window made for some lines counts all of those.</summary>
    internal bool HasActivity(Levels level) =>
        ((Network.App.Preferences.ActivityLevels | (Kind == ConversationKind.Window ? Levels : Levels.None)) & level) != Levels.None;

    /// <summary>It is in the list of conversations. A bouncer itself is only while there is a reason to see it.</summary>
    [ObservableProperty]
    private bool _isListed = true;

    [ObservableProperty]
    private string _name;

    /// <summary>In the channel now, or for a chat, connected.</summary>
    [ObservableProperty]
    private bool _isIn;

    [ObservableProperty]
    private string _topic = "";

    [ObservableProperty]
    private int _unread;

    [ObservableProperty]
    private int _mentions;

    private readonly List<string> _waiting = [];

    /// <summary>Text for the message box, kept apart from what the user is writing.</summary>
    public IReadOnlyList<string> Waiting => _waiting;

    /// <summary>A reply, link or other text is ready for the box of this conversation.</summary>
    public event Action? TextWaiting;

    /// <summary>Adds text after what is already in the message box, even if it isn't open yet.</summary>
    public void Give(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > 0)
        {
            _waiting.Add(text);
            Network.App.Given(this);
            TextWaiting?.Invoke();
            Network.App.SaveSoon();
        }
    }

    /// <summary>What to append to the message box, once.</summary>
    public string TakeWaiting()
    {
        var text = string.Join(' ', _waiting);
        _waiting.Clear();
        return text;
    }

    internal string WithWaiting(string draft) => _waiting.Count == 0 ? draft
        : draft.Length == 0 ? string.Join(' ', _waiting) : string.Join(' ', _waiting.Prepend(draft));

    /// <summary>What the message box holds while another conversation is open.</summary>
    public string Draft { get; set; } = "";

    /// <summary>No part of the name of a command in it was pasted, so it can be sent without asking.</summary>
    public bool IsDraftTyped { get; set; }

    /// <summary>When this was opened, or the program started.</summary>
    internal DateTimeOffset OpenedAt { get; init; }

    /// <summary>The message being replied to.</summary>
    [ObservableProperty]
    private ChatLine? _replyingTo;

    /// <summary>Who is typing, in words, or empty.</summary>
    [ObservableProperty]
    private string _typingText = "";

    /// <summary>The other person in a chat is online, when known.</summary>
    [ObservableProperty]
    private bool? _isOnline;

    public ObservableCollection<ChatLine> Lines { get; } = [];

    /// <summary>Everyone in the channel: highest status first, then by nick.</summary>
    public ObservableCollection<Person> People { get; } = [];

    /// <summary>What was sent from the message box, oldest first.</summary>
    public List<string> Sent { get; } = [];

    /// <summary>Its messages from the history file are in.</summary>
    internal Task Loading { get; set; } = Task.CompletedTask;

    /// <summary>The oldest message from the history file, to go on from.</summary>
    internal StoredLine? OldestStored { get; set; }

    internal bool HasAllStored { get; set; }

    /// <summary>What was looked for last, and the line it was found in.</summary>
    internal (string Text, ChatLine? At)? Search { get; set; }

    /// <summary>What to mark in the messages. Null when nothing is looked for, and after it was put away.</summary>
    public FoundWords? Found
    {
        get;
        internal set => SetProperty(ref field, value);
    }

    /// <summary>Every message in it gets a notification, not only mentions.</summary>
    public bool NotifiesAll
    {
        get => IsTalk && Config?.NotifiesAll == true;
        set
        {
            Remember().NotifiesAll = value;
            Network.App.SaveSoon();
        }
    }

    public TypingNews Typing
    {
        get => Config?.Typing ?? TypingNews.Usual;
        set
        {
            if (value == TypingNews.Usual)
            {
                TypingSound = TypingSpeech = null;
            }
            else if (value != Typing)
            {
                Remember().Typing = value;
                Network.App.SaveSoon();
            }
        }
    }

    /// <summary>From where typing there has its sound, or null for as everywhere else.</summary>
    public TypingFrom? TypingSound
    {
        get => Config?.TypingSound;
        set
        {
            if (value != TypingSound)
            {
                Remember().TypingSound = value;
                Network.App.SaveSoon();
            }
        }
    }

    /// <summary>From where typing there is spoken, or null for as everywhere else.</summary>
    public TypingFrom? TypingSpeech
    {
        get => Config?.TypingSpeech;
        set
        {
            if (value != TypingSpeech)
            {
                Remember().TypingSpeech = value;
                Network.App.SaveSoon();
            }
        }
    }

    /// <summary>Typing there has its sound while another program is in front too.</summary>
    public bool PlaysTypingInBackground
    {
        get => Config?.PlaysTypingInBackground ?? Network.App.Preferences.PlaysTypingInBackground;
        set
        {
            if (value != PlaysTypingInBackground)
            {
                Remember().PlaysTypingInBackground = Own(value, Network.App.Preferences.PlaysTypingInBackground);
                Network.App.SaveSoon();
            }
        }
    }

    /// <summary>Typing there is spoken while another program is in front too.</summary>
    public bool SpeaksTypingInBackground
    {
        get => Config?.SpeaksTypingInBackground ?? Network.Preferences.SpeaksTypingInBackground;
        set
        {
            if (value != SpeaksTypingInBackground)
            {
                Remember().SpeaksTypingInBackground = Own(value, Network.Preferences.SpeaksTypingInBackground);
                Network.App.SaveSoon();
            }
        }
    }

    internal bool HasTypingSound => IsTypingFrom(TypingSound ?? Network.App.Preferences.TypingSound);

    internal bool HasTypingSpeech => IsTypingFrom(TypingSpeech ?? Network.Preferences.TypingSpeech);

    private bool IsTypingFrom(TypingFrom from) => from switch
    {
        TypingFrom.Off => false,
        TypingFrom.All => true,
        TypingFrom.Private when IsPrivate => true,
        _ => Network.App.IsAt(this),
    };

    /// <summary>What is said when someone types there. It has the place, unless that is all that is open.</summary>
    public string TypingNotice(string nick) => Network.App.Announcer.TypingNotice(this, nick);

    /// <summary>Comings and goings of those who haven't said anything lately are hidden.</summary>
    public bool HidesIdleTraffic
    {
        get => Config?.HidesIdleTraffic ?? Network.Preferences.HidesIdleTraffic;
        set
        {
            if (value != HidesIdleTraffic)
            {
                Remember().HidesIdleTraffic = Own(value, Network.Preferences.HidesIdleTraffic);
                Network.App.SaveSoon();
            }
        }
    }

    /// <summary>Who goes away and comes back is told there.</summary>
    public bool ShowsAway
    {
        get => Config?.ShowsAway ?? Network.Preferences.ShowsAway;
        set
        {
            if (value != ShowsAway)
            {
                Remember().ShowsAway = Own(value, Network.Preferences.ShowsAway);
                Network.App.SaveSoon();
            }
        }
    }

    /// <summary>That is spoken while the program is in front.</summary>
    public bool SpeaksAway
    {
        get => Config?.SpeaksAway ?? Network.Preferences.SpeaksAway;
        set
        {
            if (value != SpeaksAway)
            {
                Remember().SpeaksAway = Own(value, Network.Preferences.SpeaksAway);
                Network.App.SaveSoon();
            }
        }
    }

    /// <summary>That is spoken while another program is in front.</summary>
    public bool SpeaksAwayInBackground
    {
        get => Config?.SpeaksAwayInBackground ?? Network.Preferences.SpeaksAwayInBackground;
        set
        {
            if (value != SpeaksAwayInBackground)
            {
                Remember().SpeaksAwayInBackground = Own(value, Network.Preferences.SpeaksAwayInBackground);
                Network.App.SaveSoon();
            }
        }
    }

    /// <summary>The user was in it before, so going there isn't opening it.</summary>
    internal bool WasShown { get; set; }

    /// <summary>It was chosen for this channel, so it is told there also while another buffer is open.</summary>
    internal bool AlwaysShowsAway => Config?.ShowsAway == true;

    internal bool SpeaksAwayNow => Network.App.IsActive ? SpeaksAway : SpeaksAwayInBackground;

    /// <summary>This channel is told when the user goes away with /away, and when they are back.</summary>
    public bool TellsAway
    {
        get => Kind == ConversationKind.Channel && Config?.TellsAway == true;
        set
        {
            if (Kind == ConversationKind.Channel && value != TellsAway)
            {
                Remember().TellsAway = value;
                Network.App.SaveSoon();
            }
        }
    }

    /// <summary>What is said in it goes to a text file.</summary>
    public bool IsLogged
    {
        get => IsTalk && (Config?.Logs ?? LogsByDefault);
        set
        {
            Remember().Logs = Own(value, LogsByDefault);
            Network.App.SaveSoon();
        }
    }

    /// <summary>The text file it goes to, by the same rules as <see cref="Preferences.LogName"/>, or null for the usual one.</summary>
    public string? LogName
    {
        get => Config?.LogName ?? Network.Config.LogName;
        set
        {
            Remember().LogName = value;
            Network.App.SaveSoon();
        }
    }

    /// <summary>What is said in it is kept in the message history.</summary>
    public bool IsKept
    {
        get => IsTalk && (Config?.KeepsHistory ?? KeptByDefault);
        set
        {
            Remember().KeepsHistory = Own(value, KeptByDefault);
            Network.App.SaveSoon();
        }
    }

    private bool LogsByDefault => Network.Config.Logs ?? Network.App.Preferences.WritesLogs;

    private bool KeptByDefault => Network.Config.KeepsHistory ?? Network.App.Preferences.KeepsHistory;

    /// <summary>The server has nothing older.</summary>
    internal bool HasAllFromServer { get; set; }

    /// <summary>What was said while we were away is here, so new messages come right after it.</summary>
    internal bool IsCaughtUp { get; set; }

    /// <summary>Everything until a time is here.</summary>
    internal void CaughtUpTo(DateTimeOffset time)
    {
        // A line from the future would hide what is said until then.
        var now = Network.ServerTime;
        time = time > now.AddMinutes(5) ? now : time;
        if (IsTalk && Remember() is var config && !(config.CaughtUpTo >= time))
        {
            config.CaughtUpTo = time;
            Network.App.SaveSometime();
        }
    }

    /// <summary>What is said there is encrypted.</summary>
    public bool IsEncrypted => Kind == ConversationKind.Direct ? Network.App.DirectChats.With(Network, Nick) is { State: DirectChatState.Open, IsSecure: true } : IsTalk && Network.Encrypts(Name);

    /// <summary>It is encrypted, or shows lines of conversations that are.</summary>
    internal bool HasSecrets => IsEncrypted || (!IsTalk && Lines.Any(l => l.IsSecret));

    /// <summary>In a private chat, since when the other is away and why, or null when they aren't as far as we know.</summary>
    public AwayInfo? Away
    {
        get;
        internal set
        {
            if (field != value)
            {
                field = value;
                OnPropertyChanged(nameof(Away));
                OnPropertyChanged(nameof(Spoken));
            }
        }
    }

    /// <summary>How far it is encrypted, in words, or empty.</summary>
    public string Encryption => !IsTalk ? "" : Network.Otr.StateOf(Name) switch
    {
        OtrState.On when Network.Otr.KeyOf(Name) is { IsVerified: true } => "encrypted and verified",
        OtrState.On => "encrypted, not verified",
        OtrState.Ended => "Off-the-Record ended",
        _ => IsEncrypted ? "encrypted" : "",
    };

    /// <summary>What it is in the conversation list, in words.</summary>
    public string Spoken
    {
        get
        {
            var text = NamesNetwork ? $"{SpokenTitle} on {Network.SpokenName}" : SpokenTitle;
            text += Kind switch
            {
                ConversationKind.Server => ", " + Wording.State(Network.State).ToLowerInvariant(),
                ConversationKind.Channel when !IsIn => ", not joined",
                ConversationKind.Direct when !IsIn => ", ended",
                ConversationKind.Chat when IsOnline == false => ", offline",
                ConversationKind.Chat when Away is not null => ", " + Wording.Away(Away, Network.ServerTime),
                ConversationKind.Window when Window!.IsStatus => _parts.Count == 0 ? ""
                    : ": " + Wording.Names([.. _parts.Select(p => p.Network.IsConnected ? p.TalkName : $"{p.TalkName}, {Wording.State(p.Network.State).ToLowerInvariant()}")]),
                ConversationKind.Window when _parts.Count > 0 && !Window!.IsFromTalk => ": " + Wording.Names([.. _parts.Select(p => p.TalkName)]),
                _ => "",
            };
            if (Encryption is { Length: > 0 } encryption)
            {
                text += ", " + encryption;
            }

            if (IsPinned)
            {
                text += ", pinned";
            }

            if (Mentions > 0)
            {
                text += ", " + Wording.Count(Mentions, "mention", "mentions");
            }

            return Unread > 0 ? $"{text}, {Unread} unread" : text;
        }
    }

    /// <summary>Whether it is spoken, apart from its sounds and notifications. Mentions are either way.</summary>
    public bool Speaks
    {
        get => Rules?.IsOn ?? NetworkRules?.IsOn ?? true;
        set => Change(r => r.IsOn = Own(value, NetworkRules?.IsOn ?? true));
    }

    /// <summary>Why it isn't spoken at all apart from mentions, in words for /debug speech, or null when it is.</summary>
    internal string? WhyNotSpeaks => Speaks ? null : $"speech is off for {(Rules?.IsOn is null ? "its network" : "this buffer")}";

    /// <summary>Whether it is spoken while another conversation is open.</summary>
    public bool SpeaksWhenNotOpen
    {
        get => IsAskedWhenNotOpen ?? Kind switch
        {
            ConversationKind.Channel => Network.App.Preferences.SpeaksOtherChannels,
            ConversationKind.Server => Network.Preferences.SpeaksServerWindows,
            _ => false,
        };
        set => Change(r => r.WhenNotOpen = value);
    }

    /// <summary>The same as far as it was chosen for it or its network, and null when it wasn't.</summary>
    internal bool? IsAskedWhenNotOpen => Rules?.WhenNotOpen ?? (Kind == ConversationKind.Server ? null : NetworkRules?.WhenNotOpen);

    /// <summary>Whether mentions are spoken here.</summary>
    public bool SpeaksMentions
    {
        get => Rules?.Mentions ?? Network.Preferences.SpeaksMentions;
        set => Change(r => r.Mentions = Own(value, Network.Preferences.SpeaksMentions));
    }

    /// <summary>Whether what the user writes here is spoken.</summary>
    public bool SpeaksOwn
    {
        get => Rules?.Own ?? Network.Preferences.SpeaksOwnMessages;
        set => Change(r => r.Own = Own(value, Network.Preferences.SpeaksOwnMessages));
    }

    /// <summary>Which formatting of messages is spoken here.</summary>
    public SpeechFormatting SpokenFormatting
    {
        get => Rules?.Formatting ?? Network.Preferences.SpokenFormatting;
        set
        {
            Change(r => r.Formatting = value);
            RefreshFormatting();
        }
    }

    private SpeechFormatting? _readAs;

    internal void RefreshFormatting()
    {
        var now = SpokenFormatting;
        if (_readAs == now)
        {
            return;
        }

        _readAs = now;
        foreach (var line in Lines.Where(l => l.IsChat && l.SpokenFormatting != now))
        {
            line.SpokenFormatting = now;
            line.Changed();
        }
    }

    /// <summary>Whether messages are counted here instead of read when many come at once.</summary>
    public bool SumsUp
    {
        get => Rules?.Summary ?? Network.Preferences.SumsUpBusyChannels;
        set => Change(r => r.Summary = Own(value, Network.Preferences.SumsUpBusyChannels));
    }

    /// <summary>Everything, only mentions, or nothing, when that was chosen here.</summary>
    public SpokenHere Speech
    {
        get => (Rules?.IsOn, Rules?.Mentions) switch
        {
            (null, null) => SpokenHere.Default,
            _ when Speaks => SpokenHere.All,
            _ => SpeaksMentions ? SpokenHere.Mentions : SpokenHere.Nothing,
        };
        set => Change(r => (r.IsOn, r.Mentions) = value switch
        {
            SpokenHere.All => (true, true),
            SpokenHere.Mentions => (false, true),
            SpokenHere.Nothing => (false, false),
            _ => ((bool?)null, (bool?)null),
        });
    }

    /// <summary>Whether it is still spoken while another program is in front, when that is on in the settings.</summary>
    public bool SpeaksInBackground
    {
        get => Rules?.InBackground ?? NetworkRules?.InBackground ?? true;
        set => Change(r => r.InBackground = Own(value, NetworkRules?.InBackground ?? true));
    }

    private SpeechRules? Rules => Window is not null ? Window.Spoken : Config?.Spoken;

    private SpeechRules? NetworkRules => Window is null ? Network.Config.Spoken : null;

    /// <summary>Removes one choice of this buffer so it follows the network and later changes to the settings.</summary>
    internal string? PutBack(NamedSetting<Conversation> setting)
    {
        if (setting.Owner is { } owner)
        {
            return owner.Extension.Change(owner.Setting, this, owner.Setting.Usual);
        }

        switch (setting.Name)
        {
            case "speech_formatting":
                Change(r => r.Formatting = null);
                RefreshFormatting();
                return null;
            case "speech_not_open":
                Change(r => r.WhenNotOpen = null);
                return null;
            case "levels" when Window is null:
                Remember().Levels = null;
                return null;
            case "smart_filter":
                Remember().HidesIdleTraffic = null;
                return null;
            case "show_away" when Kind == ConversationKind.Channel:
                Remember().ShowsAway = null;
                return null;
            case "speech_away" when Kind == ConversationKind.Channel:
                Remember().SpeaksAway = null;
                return null;
            case "speech_away_background" when Kind == ConversationKind.Channel:
                Remember().SpeaksAwayInBackground = null;
                return null;
            case "speech_typing_background" when IsTalk:
                Remember().SpeaksTypingInBackground = null;
                return null;
            case "sound_typing_background" when IsTalk:
                Remember().PlaysTypingInBackground = null;
                return null;
        }

        // Use the same changes as when typed, including their checks and notices.
        var value = setting.Name switch
        {
            "speech" or "background_picture" or "speech_typing" or "sound_typing" => "default",
            "speech_own" => OnOff(Network.Preferences.SpeaksOwnMessages),
            "speech_summary" => OnOff(Network.Preferences.SumsUpBusyChannels),
            "speech_background" => OnOff(NetworkRules?.InBackground ?? true),
            "typing" => "usual",
            "sounds" or "notifications" => "on",
            "join_on_connect" => OnOff(Network.App.Preferences.KeepsJoined),
            "muted" or "protected" or "notify_all" or "away_announce" or "pinned" => "off",
            "speech_levels" => LevelText.Write(Network.SpokenLevels),
            "levels" => "NONE",
            "hide_levels" => LevelText.Write(HiddenElsewhere),
            "pictures" => OnOff(Network.App.Preferences.ShowsLinkPictures),
            "number" => "0",
            "history" => OnOff(KeptByDefault),
            "log" => OnOff(LogsByDefault),
            _ => "",
        };
        return setting.Write(this, value);

        static string OnOff(bool on) => on ? "on" : "off";
    }

    /// <summary>What is as it would be anyway goes on following the network and the settings.</summary>
    private static bool? Own(bool value, bool inherited) => value == inherited ? null : value;

    private void Change(Action<SpeechRules> change)
    {
        change(Window?.Spoken ?? Remember().Spoken);
        Network.App.SaveSoon();
        OnPropertyChanged(nameof(Speaks));
    }

    /// <summary>Whether it is spoken, in words.</summary>
    public string SpeechText => $"{SpokenTitle}: speech {(Speaks ? "on" : "off")}";

    /// <summary>When we came into the channel.</summary>
    internal long? EnteredAt { get; set; }

    /// <summary>Who is there is known since then.</summary>
    internal bool KnowsPeople { get; set; }

    /// <summary>The user and host that a private chat came from last, in this session, and the account when the server tells it.</summary>
    internal (string Address, string? Account)? CameFrom { get; set; }

    /// <summary>What comes now is what a server tells everyone who joins.</summary>
    internal bool IsNew => EnteredAt is { } at && Network.App.Clock.GetElapsedTime(at) < TimeSpan.FromSeconds(30);

    /// <summary>We are coming in, and the server tells the topic without being asked.</summary>
    internal bool IsEntering => IsNew && !KnowsPeople;

    /// <summary>Who set the topic and when, in words, as told on coming in.</summary>
    internal string TopicSetBy { get; set; } = "";

    /// <summary>The topic with its colors and the like, to change only a part of it.</summary>
    public string FormattedTopic
    {
        get => Irc.Text.FormattedText.Strip(field) == Topic ? field : Topic;
        internal set;
    } = "";

    /// <summary>Nothing of it is heard, mentions included.</summary>
    public bool IsMuted
    {
        get => Window?.IsMuted ?? Config?.IsMuted ?? false;
        set
        {
            if (IsMuted != value)
            {
                MutedUntil = value ? DoNotDisturb.Always : null;
            }
        }
    }

    /// <summary>Nothing of it is heard until then, or null when it is heard.</summary>
    public DateTimeOffset? MutedUntil
    {
        get => IsMuted ? Ending ?? DoNotDisturb.Always : null;
        set
        {
            if (MutedUntil == value)
            {
                return;
            }

            var ends = value == DoNotDisturb.Always ? null : value;
            if (Window is not null)
            {
                (Window.IsMuted, Window.MutedUntil) = (value is not null, ends);
            }
            else
            {
                (Remember().IsMuted, Remember().MutedUntil) = (value is not null, ends);
                Network.Shared.Changed(Remember());
            }

            Network.App.SaveSoon();
            OnPropertyChanged(nameof(IsMuted));
        }
    }

    /// <summary>When being muted ends, if it does by itself.</summary>
    private DateTimeOffset? Ending => Window is null ? Config?.MutedUntil : Window.MutedUntil;

    /// <summary>Whether this channel is joined when AppleCat connects.</summary>
    public bool JoinsOnConnect
    {
        get => Kind == ConversationKind.Channel && Network.JoinsOnConnect(this);
        set
        {
            if (Kind == ConversationKind.Channel)
            {
                Network.SetJoinsOnConnect(this, value);
            }
        }
    }

    /// <summary>Lets it be heard again when its time has come.</summary>
    internal void EndMute()
    {
        if (IsMuted && Ending is { } end && end <= Network.App.Clock.GetUtcNow())
        {
            MutedUntil = null;
            Network.App.Announcer.Personal(Network, $"{Title} no longer muted");
        }
    }

    /// <summary>Its sounds are off until then, or null when they aren't.</summary>
    public DateTimeOffset? SoundsMutedUntil
    {
        get => (Window is null ? Config?.SoundsMutedUntil : Window.SoundsMutedUntil) is { } until && until > Network.App.Clock.GetUtcNow() ? until : null;
        set
        {
            if (Window is not null)
            {
                Window.SoundsMutedUntil = value;
            }
            else if (value is not null || Config is not null)
            {
                Remember().SoundsMutedUntil = value;
            }

            Network.App.SaveSoon();
            OnPropertyChanged();
        }
    }

    /// <summary>Its notifications are off until then, or null when they aren't.</summary>
    public DateTimeOffset? NotificationsMutedUntil
    {
        get => (Window is null ? Config?.NotificationsMutedUntil : Window.NotificationsMutedUntil) is { } until && until > Network.App.Clock.GetUtcNow() ? until : null;
        set
        {
            if (Window is not null)
            {
                Window.NotificationsMutedUntil = value;
            }
            else if (value is not null || Config is not null)
            {
                Remember().NotificationsMutedUntil = value;
            }

            Network.App.SaveSoon();
            OnPropertyChanged();
        }
    }

    /// <summary>Texts that hide what others say here, unless it mentions the user.</summary>
    public IReadOnlyList<string> Filters
    {
        get => Config?.Filters ?? [];
        set
        {
            Remember().Filters = [.. value];
            Network.App.SaveSoon();
        }
    }

    /// <summary>Texts that keep what others say here from being spoken, unless it mentions the user.</summary>
    public IReadOnlyList<string> SpeechFilters
    {
        get => Config?.SpeechFilters ?? [];
        set
        {
            Remember().SpeechFilters = [.. value];
            Network.App.SaveSoon();
        }
    }

    /// <summary>
    /// The levels of lines that are spoken here. Those that were never changed here are as they are
    /// everywhere.
    /// </summary>
    public Levels SpokenLevels
    {
        get => (Network.SpokenLevels | (Config?.AlsoSpoken ?? Levels.None)) & ~(Config?.Unspoken ?? Levels.None);
        set
        {
            var usual = Network.SpokenLevels;
            var config = Remember();
            (config.AlsoSpoken, config.Unspoken) = (value & ~usual, usual & ~value);
            Network.App.SaveSoon();
        }
    }

    /// <summary>Whether someone's message is hidden by a filter.</summary>
    internal bool FiltersOut(string text, bool isMention) =>
        Core.Filters.Fits(Network.App.Preferences.Filters, text) || Core.Filters.Fits(Network.Config.Filters, text)
        || (!isMention && Kind == ConversationKind.Channel && Core.Filters.Fits(Filters, text));

    /// <summary>It is above the others of its network.</summary>
    public bool IsPinned
    {
        get => Config?.IsPinned ?? false;
        set
        {
            if (IsTalk && IsPinned != value)
            {
                Network.SetPinned(Remember(), value);
                Network.Shared.Changed(Remember());
            }
        }
    }

    internal void PinChanged() => OnPropertyChanged(nameof(Spoken));

    internal void NoticesChanged() => OnPropertyChanged(nameof(IsMuted));

    /// <summary>The first line that wasn't read when it was opened, or null.</summary>
    public ChatLine? FirstUnread
    {
        get => _firstUnread;
        private set
        {
            if (_firstUnread != value)
            {
                _firstUnread = value;
                PlaceNewMessages();
                OnPropertyChanged(nameof(FirstUnread));
            }
        }
    }

    /// <summary>Moves the separator to just above the first unread line, or takes it away.</summary>
    private void PlaceNewMessages()
    {
        if (_newMessages is { } old)
        {
            _newMessages = null;
            Lines.Remove(old);
        }

        if (_firstUnread is { } first && Lines.IndexOf(first) is >= 0 and var index)
        {
            _newMessages = Network.NewLine(LineKind.NewMessages, Levels.None, "New messages", first.Time);
            Lines.Insert(index, _newMessages);
        }
    }

    internal ConversationConfig? Config => Kind == ConversationKind.Window ? null : Network.Config.Conversations.Find(c => Network.Names.Equals(c.Name, Name));

    internal ConversationConfig Remember()
    {
        if (Config is { } known)
        {
            return known;
        }

        var made = new ConversationConfig { Name = Name };
        Network.Config.Conversations.Add(made);
        return made;
    }

    /// <summary>The name the channel took already had a buffer that was left open.</summary>
    internal void TakeEarlierLines(Conversation earlier)
    {
        var index = 0;
        foreach (var line in earlier.Lines)
        {
            if (line.IsSeparator || (line.MessageId is { } id && !_byId.TryAdd(id, line)))
            {
                continue;
            }

            if (line.SendId is { } sent)
            {
                _bySendId[sent] = line;
            }

            foreach (var one in line.Group)
            {
                if (one.MessageId is { } its)
                {
                    _byId.TryAdd(its, one);
                }
            }

            Lines.Insert(index++, line);
        }

        RefreshDays();
    }

    public ChatLine? Find(string? messageId) => messageId is null ? null : _byId.GetValueOrDefault(messageId);

    /// <summary>
    /// Another message has that number now. Each connection counts from one again, so a line from the last one would
    /// be taken for it.
    /// </summary>
    internal void ForgetSent(long sendId, ChatNetwork network)
    {
        if (_bySendId.TryGetValue(sendId, out var line) && line.SentBy == network)
        {
            _bySendId.Remove(sendId);
        }

        if (_clearedWaiting.TryGetValue(sendId, out var cleared) && cleared.SentBy == network)
        {
            _clearedWaiting.Remove(sendId);
        }
    }

    /// <summary>A line goes. Its number can be that of a newer one by now.</summary>
    private void ForgetSent(ChatLine line)
    {
        if (line.SendId is { } sendId && _bySendId.GetValueOrDefault(sendId) == line)
        {
            _bySendId.Remove(sendId);
        }
    }

    internal ChatLine? FindSent(long sendId) => _bySendId.GetValueOrDefault(sendId) ?? _clearedWaiting.GetValueOrDefault(sendId);

    internal IEnumerable<ChatLine> WaitingForEcho => _bySendId.Values.Concat(_clearedWaiting.Values).Where(l => l.SendState == SendState.Sending);

    /// <summary>
    /// Puts a line where its time says, and returns false when it was there already. Lines that
    /// just happened go at the end, whatever the clocks say.
    /// </summary>
    /// <param name="line">The line.</param>
    /// <param name="isByTime">It goes where its time says though it isn't from before: it was held back.</param>
    internal bool Add(ChatLine line, bool isByTime = false)
    {
        if (line.MessageId is { } id)
        {
            if (!_byId.TryAdd(id, line))
            {
                return false;
            }
        }
        else if (line.IsHistory && line.Kind is not (LineKind.Info or LineKind.Error) && FindSame(line) is { } same)
        {
            _replayed.Add(same);
            return false;
        }

        if (line.SendId is { } sendId)
        {
            _bySendId[sendId] = line;
        }

        if (line.IsHistory)
        {
            // Somebody who says the same twice said it twice.
            _replayed.Add(line);
        }

        line.ArrivedAt ??= line.IsHistory ? null : Network.App.Clock.GetUtcNow();
        var index = line.IsHistory || isByTime ? PlaceOf(line.Time) : Lines.Count;
        AddDay(ref index, line);
        if (!Gather(line, ref index))
        {
            Lines.Insert(index, line);
        }

        _lastPlace = index;
        line.RepliesTo ??= Find(line.ReplyTo);
        if (!line.IsHistory && !(line.IsSecret && Network.App.HidesFromScripts))
        {
            Network.App.Extensions.OnLine(this, line);
        }

        return true;
    }

    /// <summary>
    /// Puts a join, part or quit in one line with those just above it, once there are three. False when
    /// it is to have a line of its own.
    /// </summary>
    private bool Gather(ChatLine line, ref int index)
    {
        if (!Network.Preferences.GroupsTraffic || !line.CanGroup || index == 0 || !Lines[index - 1].CanGroup)
        {
            return false;
        }

        var last = Lines[index - 1];
        if (!last.Group.IsEmpty)
        {
            last.ShowGroup(last.Group.Add(line));
            index--;
            return true;
        }

        // The line that the user is at doesn't go from under them.
        if (index < 2 || !Lines[index - 2].CanGroup || !Lines[index - 2].Group.IsEmpty || _place == last)
        {
            return false;
        }

        var first = Lines[index - 2];
        Lines.RemoveAt(index - 1);
        first.ShowGroup([first, last, line]);
        FirstUnread = FirstUnread == last ? first : FirstUnread;
        index -= 2;
        return true;
    }

    /// <summary>Shows every line of a group by itself, and leaves them so. Returns how many there are, 0 when it isn't a group.</summary>
    public int ShowEach(ChatLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var each = line.Group;
        if (each.IsEmpty)
        {
            return 0;
        }

        Spread(line);
        foreach (var one in each)
        {
            one.IsApart = true;
        }

        return each.Length;
    }

    private void Spread(ChatLine line)
    {
        var each = line.Group;
        line.ShowGroup([]);
        var index = Lines.IndexOf(line);
        foreach (var one in each.Where(l => l != line))
        {
            Lines.Insert(++index, one);
        }
    }

    private bool _isGrouping;

    /// <summary>Groups joins, parts and quits, or shows each, after the setting changed.</summary>
    internal void RefreshGroups()
    {
        // A buffer with channels in it has the lines as those have them.
        if (_isGrouping == Network.Preferences.GroupsTraffic || _parts.Count > 0)
        {
            return;
        }

        _isGrouping = !_isGrouping;
        foreach (var group in Lines.Where(l => !l.Group.IsEmpty).ToList())
        {
            Spread(group);
        }

        for (var i = 1; _isGrouping && i < Lines.Count; i++)
        {
            var line = Lines[i];
            if (line.CanGroup && line != _place && line != FirstUnread && Lines[i - 1].CanGroup)
            {
                Lines.RemoveAt(i);
                if (Gather(line, ref i))
                {
                    continue;
                }

                Lines.Insert(i, line);
            }
        }
    }

    /// <summary>Where the last line went. Older ones are loaded in order, so the next is likely to belong right after it.</summary>
    private int _lastPlace;

    private int PlaceOf(DateTimeOffset time)
    {
        var index = _lastPlace + 1;
        if (index < Lines.Count && Lines[index - 1].Time <= time && Lines[index].Time > time)
        {
            return index;
        }

        if (Lines.Count == 0 || Lines[0].Time > time)
        {
            return 0;
        }

        index = Lines.Count;
        while (Lines[index - 1].Time > time)
        {
            index--;
        }

        return index;
    }

    /// <summary>The server confirmed a message of ours. Returns false when it was here already.</summary>
    internal bool Confirm(ChatLine line, DateTimeOffset time, string? messageId)
    {
        if (line.SendId is { } sendId && _clearedWaiting.Remove(sendId))
        {
            line.Confirm(time, messageId);
            return true;
        }

        if (messageId is not null && !_byId.TryAdd(messageId, line) && _byId[messageId] != line)
        {
            // It came as history first, after a reconnect.
            Lines.Remove(line);
            return false;
        }

        line.Confirm(time, messageId);
        if (_place == line)
        {
            // The server's time and name are what it can be found by later.
            Place = line;
        }

        return true;
    }

    /// <summary>Tells lines which one is above them. The first has none, so lines that went aren't kept.</summary>
    private void Link(NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems is not null)
        {
            foreach (ChatLine line in e.NewItems)
            {
                if (line.IsChat)
                {
                    line.SpokenFormatting = SpokenFormatting;
                }
            }
        }

        if (IsPart)
        {
            // In the buffer that it is shown in, others can be above.
            return;
        }

        var at = e.Action switch
        {
            NotifyCollectionChangedAction.Add => e.NewStartingIndex,
            NotifyCollectionChangedAction.Remove => e.OldStartingIndex,
            _ => Lines.Count,
        };
        for (var i = at; i <= at + 1 && i < Lines.Count; i++)
        {
            Lines[i].Follow(i > 0 ? Lines[i - 1] : null);
        }
    }

    /// <summary>Remembers when someone said something, to know whose coming and going matters.</summary>
    internal void Spoke(string nick, DateTimeOffset time)
    {
        if (_spoke.Count > 1000)
        {
            var old = time - TimeSpan.FromHours(24);
            foreach (var gone in _spoke.Where(s => s.Value < old).Select(s => s.Key).ToList())
            {
                _spoke.Remove(gone);
            }

            if (_order == PeopleOrder.Spoke)
            {
                Sort();
            }
        }

        _spoke[nick] = _spoke.TryGetValue(nick, out var last) && last > time ? last : time;
        MoveUp(nick);
    }

    /// <summary>Joins of people who hadn't said anything, with their changes of nick since. They show when they do.</summary>
    private readonly Dictionary<string, List<ChatLine>> _held;

    /// <summary>Keeps what the smart filter left out, in case that person says something soon.</summary>
    internal void Hold(string nick, ChatLine line)
    {
        if (line.Level == Levels.Joins)
        {
            if (_held.Count >= 1000)
            {
                _held.Clear();
            }

            _held[nick] = [line];
        }
        else if (line.Level == Levels.Nicks && _held.TryGetValue(nick, out var lines) && lines.Count < 20)
        {
            lines.Add(line);
        }
        else if (line.Level != Levels.Nicks)
        {
            _held.Remove(nick);
        }
    }

    /// <summary>What was held of someone who now says something, if they came not long before.</summary>
    internal IReadOnlyList<ChatLine> TakeHeld(string nick, DateTimeOffset now, TimeSpan within) =>
        _held.Remove(nick, out var lines) && now - lines[0].Time <= within ? lines : [];

    /// <summary>They are called something else now.</summary>
    internal void SpokeAs(string from, string to)
    {
        if (_held.Remove(from, out var held))
        {
            _held[to] = held;
        }

        if (_spoke.Remove(from, out var time))
        {
            _spoke[to] = time;
        }
    }

    internal bool HasSpoken(string nick, DateTimeOffset until, TimeSpan within) => _spoke.TryGetValue(nick, out var last) && until - last <= within;

    /// <summary>Older lines are being loaded, for as long as what this returns isn't disposed. Nothing is taken off the top meanwhile.</summary>
    internal IDisposable StayWhole()
    {
        _loads++;
        return new Load(this);
    }

    internal bool IsStayingWhole => _loads > 0;

    private int _loads;

    private sealed class Load(Conversation where) : IDisposable
    {
        public void Dispose() => where._loads--;
    }

    /// <summary>
    /// Takes lines off the top when there are too many. Not while someone reads there. After years
    /// of them were loaded that is a lot, so the rest go with the next messages.
    /// </summary>
    internal void Trim()
    {
        for (var i = 0; i < 1000 && Lines.Count > Network.App.Preferences.ScrollbackLines; i++)
        {
            var line = Lines[0];
            Lines.RemoveAt(0);
            if (line.MessageId is { } id)
            {
                _byId.Remove(id);
            }

            ForgetSent(line);

            foreach (var one in line.Group)
            {
                _replayed.Remove(one);
                _unreadLines.Remove(one);
                if (one.MessageId is { } its)
                {
                    _byId.Remove(its);
                }
            }

            _replayed.Remove(line);
            _unreadLines.Remove(line);
            _place = _place == line ? null : _place;
            FirstUnread = FirstUnread == line ? Lines.FirstOrDefault(l => !l.IsSeparator) : FirstUnread;
            HasAllStored = false;
            HasAllFromServer = false;
            OldestStored = new StoredLine(Lines[0].Time, LineKind.Message, "", "") { Id = long.MaxValue };
        }
    }

    internal long ForgotThrough { get; private set; }

    /// <summary>Leave newer messages and anything that has not made it to disk in place.</summary>
    internal void ClearThrough(long lastId)
    {
        ForgotThrough = Math.Max(ForgotThrough, lastId);
        bool Removed(ChatLine line) => line.StoredId is { IsCompletedSuccessfully: true, Result: > 0 } row && row.Result <= lastId;

        foreach (var group in Lines.Where(l => !l.Group.IsEmpty && l.Group.Any(Removed)).ToList())
        {
            Spread(group);
        }

        var first = FirstUnread;
        var replaceFirst = first is not null && Removed(first);
        if (replaceFirst)
        {
            FirstUnread = null;
        }

        if (Place is { } place && Removed(place))
        {
            Place = null;
        }

        if (ReplyingTo is { } reply && Removed(reply))
        {
            ReplyingTo = null;
        }

        var needsDay = false;
        for (var i = Lines.Count - 1; i >= 0; i--)
        {
            var line = Lines[i];
            if (line.Kind == LineKind.Day)
            {
                if (!needsDay)
                {
                    Lines.RemoveAt(i);
                }

                needsDay = false;
                continue;
            }

            if (!Removed(line))
            {
                if (line.RepliesTo is { } original && Removed(original))
                {
                    line.RepliesTo = null;
                    line.Changed();
                }

                needsDay |= !line.IsSeparator;
                continue;
            }

            Lines.RemoveAt(i);
            if (line.MessageId is { } id)
            {
                _byId.Remove(id);
            }

            ForgetSent(line);

            _replayed.Remove(line);
            _unreadLines.Remove(line);
        }

        if (replaceFirst)
        {
            FirstUnread = Lines.FirstOrDefault(l => _unreadLines.Contains(l) || l.Group.Any(_unreadLines.Contains));
        }

        Unread = Math.Min(Unread, _unreadLines.Count);
        Mentions = Math.Min(Mentions, _unreadLines.Count(l => l.IsMention || (l.IsChat && (l.Level & (Levels.Msgs | Levels.DccMsgs)) != Levels.None)));
        _hasMention &= _unreadLines.Any(l => l.IsMention);
        _wasMissedSeen |= Unread == 0;
        if (OldestStored?.Id <= lastId)
        {
            OldestStored = null;
            HasAllStored = false;
        }

        OnPropertyChanged(nameof(Spoken));
    }

    /// <summary>Clears what is on screen. The history file keeps it.</summary>
    internal void Clear()
    {
        FirstUnread = null;
        ReplyingTo = null;
        Place = null;

        // Asking for older messages brings them back.
        OldestStored = null;
        HasAllStored = false;
        HasAllFromServer = false;
        foreach (var line in Lines.Where(l => l.SendState == SendState.Sending))
        {
            _clearedWaiting[line.SendId ?? 0] = line;
        }

        Lines.Clear();
        _byId.Clear();
        _bySendId.Clear();
        _unreadLines.Clear();
        _replayed.Clear();
    }

    /// <summary>A line that was cleared while it waited couldn't be sent, so it is needed after all.</summary>
    internal void BringBack(ChatLine line)
    {
        if (line.SendId is { } sendId && _clearedWaiting.Remove(sendId))
        {
            Add(line);
        }
    }

    /// <summary>Before something is replayed anew, which can match any line again.</summary>
    internal void ForgetReplayed() => _replayed.Clear();

    /// <summary>The newest message known before a time, to ask the server for what came after it.</summary>
    internal HistoryPoint? NewestBefore(DateTimeOffset time)
    {
        var elsewhere = _elsewhere.Where(l => l.Time < time).MaxBy(l => l.Time);
        for (var i = Lines.Count - 1; i >= 0; i--)
        {
            var line = Lines[i];
            if (line.IsChat && line.SendState == SendState.Done && line.Time < time && (line.MessageId is not null || !line.IsOwn))
            {
                line = elsewhere?.Time > line.Time ? elsewhere : line;
                return new HistoryPoint(line.Time, line.MessageId);
            }
        }

        return elsewhere is null ? null : new HistoryPoint(elsewhere.Time, elsewhere.MessageId);
    }

    internal void WentElsewhere(ChatLine line)
    {
        _elsewhere.Enqueue(line);
        if (_elsewhere.Count > 500)
        {
            _elsewhere.Dequeue();
        }
    }

    /// <summary>True for a line from the history that a window showed when it was said.</summary>
    internal bool WasElsewhere(ChatLine line) => _elsewhere.Any(l => line.MessageId is { } id && l.MessageId is not null
        ? l.MessageId == id : l.Time == line.Time && l.Sender == line.Sender && l.Text == line.Text);

    // ---- Reading.

    internal void CountUnread(ChatLine line)
    {
        _unreadLines.Add(line);
        Unread++;
        if (line.IsMention || (line.IsChat && (line.Level & (Levels.Msgs | Levels.DccMsgs)) != Levels.None))
        {
            Mentions++;
            _hasMention |= line.IsMention;
        }

        if (line.IsChat)
        {
            // After it was read, the next one begins anew. History can come later than what is newer.
            var isMore = MissedCount > 0 && !_wasMissedSeen;
            (MissedSince, MissedUntil, MissedCount) = isMore
                ? (line.Time < MissedSince ? line.Time : MissedSince, line.Time > MissedUntil ? line.Time : MissedUntil, MissedCount + 1) : (line.Time, line.Time, 1);
            _wasMissedSeen = false;
        }

        MissedFrom(line);
        OnPropertyChanged(nameof(Spoken));
    }

    private bool _wasMissedSeen;

    /// <summary>How many messages were missed the last time, which is still known after they are read.</summary>
    public int MissedCount { get; private set; }

    /// <summary>When the first of them came.</summary>
    public DateTimeOffset MissedSince { get; private set; }

    /// <summary>When the last of them came.</summary>
    public DateTimeOffset MissedUntil { get; private set; }

    /// <summary>Marks where the lines that were missed start.</summary>
    internal void MissedFrom(ChatLine line) => MissedFromShown(line.ShownIn ?? line);

    private void MissedFromShown(ChatLine line) => FirstUnread = FirstUnread is { } first && first.Time <= line.Time ? first : line;

    /// <summary>Everything up to a time was read, here or on another device.</summary>
    internal void ReadUpTo(DateTimeOffset time)
    {
        var config = Remember();
        if (config.ReadUpTo >= time)
        {
            return;
        }

        config.ReadUpTo = time;
        Network.App.SaveSoon();
        var rest = Lines.Where(l => l.IsChat && !l.IsOwn && l.Time > time).ToList();
        if (FirstUnread?.Time <= time)
        {
            FirstUnread = rest.FirstOrDefault();
        }

        _unreadLines.RemoveWhere(l => l.Time <= time);
        Unread = Math.Min(Unread, rest.Count);
        _wasMissedSeen |= Unread == 0;
        Mentions = Math.Min(Mentions, IsPrivate ? rest.Count : rest.Count(l => l.IsMention));
        _hasMention &= rest.Exists(l => l.IsMention);
        OnPropertyChanged(nameof(Spoken));
    }

    /// <summary>It was opened, or the window came to the front with it open.</summary>
    public void MarkAllRead()
    {
        foreach (var part in _parts)
        {
            part.MarkAllRead();
        }

        _unreadLines.Clear();
        Unread = 0;
        Mentions = 0;
        _hasMention = false;
        _wasMissedSeen = true;
        OnPropertyChanged(nameof(Spoken));
        if (Kind == ConversationKind.Window)
        {
            return;
        }

        var newest = Lines.LastOrDefault(l => l.IsChat && l.SendState == SendState.Done);
        if (newest is not null)
        {
            // One with a time that is still to come would make everything until then count as read.
            var upTo = newest.Time > Network.ServerTime.AddMinutes(5) ? Network.ServerTime : newest.Time;
            if (!(Config?.ReadUpTo >= upTo))
            {
                Remember().ReadUpTo = upTo;
                Network.App.SaveSoon();
                Network.TellRead(this, upTo);
            }
        }
    }

    /// <summary>It was left, so the next unread line starts anew.</summary>
    internal void ForgetFirstUnread() => FirstUnread = null;

    // ---- People.

    public Person? FindPerson(string nick) => People.FirstOrDefault(p => Network.Names.Equals(p.Nick, nick));

    internal void SetPeople(IEnumerable<ChannelMember> members)
    {
        var now = members.DistinctBy(m => m.User.Nick, Network.Names).ToDictionary(m => m.User.Nick, Network.Names);
        for (var i = People.Count - 1; i >= 0; i--)
        {
            if (now.Remove(People[i].Nick, out var member) && member.Status == People[i].Status)
            {
                People[i].Update(member);
            }
            else
            {
                if (member is not null)
                {
                    now[member.User.Nick] = member;
                }

                People.RemoveAt(i);
            }
        }

        _isFilling = true;
        try
        {
            Fill(now);
        }
        finally
        {
            _isFilling = false;
            HeadPeople();
        }
    }

    private void Fill(Dictionary<string, ChannelMember> now)
    {
        if (People.Count == 0)
        {
            foreach (var member in now.Values.Order(Comparer<ChannelMember>.Create(Compare)))
            {
                People.Add(new Person(member, this));
            }

            return;
        }

        foreach (var member in now.Values)
        {
            PutIn(new Person(member, this));
        }
    }

    internal void SetPerson(ChannelMember member)
    {
        if (FindPerson(member.User.Nick) is not { } known)
        {
            PutIn(new Person(member, this));
        }
        else if (known.Status == member.Status && known.Nick == member.User.Nick)
        {
            known.Update(member);
        }
        else
        {
            People.Remove(known);
            known.Update(member);
            PutIn(known);
        }
    }

    /// <summary>The last list of bans, quiets and the like that was asked for, by its mode.</summary>
    internal Dictionary<char, ImmutableArray<ChannelListEntry>> Listings { get; } = [];

    /// <summary>The same as the user saw them last, for commands that take a number of theirs.</summary>
    internal Dictionary<char, IReadOnlyList<ChannelListEntry>> Numbered { get; } = [];

    /// <summary>What a window asked for and waits for: a list by its mode, or \0 for the modes.</summary>
    internal HashSet<char> Asked { get; } = [];

    private ImmutableArray<Irc.Protocol.ModeChange> _modes = [];

    /// <summary>The server has said which modes the channel has. Until it was asked, nobody knows.</summary>
    public bool KnowsModes { get; private set; }

    /// <summary>The channel's modes or one of its lists arrived.</summary>
    public event Action? RulesChanged;

    /// <summary>The modes that are on, without their values: one of them is the key.</summary>
    public string ModeText => _modes.IsEmpty ? "" : "+" + string.Concat(_modes.Select(m => m.Mode));

    public bool HasMode(char mode) => _modes.Any(m => m.Mode == mode);

    /// <summary>What goes with a mode, such as the key for 'k', or null.</summary>
    public string? ModeValue(char mode) => _modes.FirstOrDefault(m => m.Mode == mode)?.Value;

    /// <summary>One of the channel's lists as it was last told, such as 'b' for the bans.</summary>
    public IReadOnlyList<string> ListOf(char mode) => [.. EntriesOf(mode).Select(e => e.Mask)];

    /// <summary>The same with who added each and when, where the server tells.</summary>
    public IReadOnlyList<ChannelListEntry> EntriesOf(char mode) => Listings.TryGetValue(mode, out var entries) ? entries : [];

    /// <summary>The user can change things in this channel.</summary>
    public bool IsOperator => FindPerson(Network.Nick)?.Status.AsSpan().ContainsAny("~&!@%") == true;

    /// <summary>Someone changed modes, so what is known of them changes too.</summary>
    internal void ChangeModes(ImmutableArray<Irc.Protocol.ModeChange> changes)
    {
        if (!KnowsModes || !changes.Any(c => c.Kind is Irc.Protocol.ModeKind.Switch or Irc.Protocol.ModeKind.Setting))
        {
            return;
        }

        foreach (var change in changes.Where(c => c.Kind is Irc.Protocol.ModeKind.Switch or Irc.Protocol.ModeKind.Setting))
        {
            _modes = _modes.RemoveAll(m => m.Mode == change.Mode);
            if (change.IsAdded)
            {
                _modes = _modes.Add(change);
            }
        }

        RulesChanged?.Invoke();
    }

    /// <summary>The user, or a script, asked for the modes, so the answer is a line in the list.</summary>
    internal bool WantsModes { get; set; }

    /// <summary>
    /// Returns whether to tell them. Not when a window had asked, and not when nobody had: bouncers
    /// ask for themselves after a join, and pass the answer on.
    /// </summary>
    internal bool TakeModes(ImmutableArray<Irc.Protocol.ModeChange> modes)
    {
        _modes = modes;
        KnowsModes = true;
        var isTold = !Asked.Remove('\0') && WantsModes;
        WantsModes &= !isTold;
        RulesChanged?.Invoke();
        return isTold;
    }

    internal bool TakeList(char mode, ImmutableArray<ChannelListEntry> entries)
    {
        Listings[mode] = entries;
        var wasAsked = Asked.Remove(mode);
        if (!wasAsked)
        {
            // It is shown with numbers now, and those stay until the next one is.
            Numbered[mode] = entries;
        }

        RulesChanged?.Invoke();
        return wasAsked;
    }

    /// <summary>Who left lately, so that a ban can still be made or lifted by their address.</summary>
    internal UserInfo? FindGone(string nick) => _gone.LastOrDefault(u => Network.Names.Equals(u.Nick, nick));

    private readonly Queue<UserInfo> _gone = [];

    internal void RemovePerson(string nick)
    {
        if (FindPerson(nick) is { } person)
        {
            _gone.Enqueue(person.Member.User);
            if (_gone.Count > 200)
            {
                _gone.Dequeue();
            }

            People.Remove(person);
        }

        StopTyping(nick);
    }

    internal void RenamePerson(string from, string to)
    {
        if (FindPerson(from) is { } person)
        {
            People.Remove(person);
            if (_spoke.TryGetValue(from, out var spoke))
            {
                // Their place goes by it.
                _spoke[to] = spoke;
            }

            person.Update(person.Member with { User = person.Member.User with { Nick = to } });
            PutIn(person);
        }

        StopTyping(from);
    }

    private void PutIn(Person person)
    {
        int low = 0, high = People.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (Compare(People[middle].Member, person.Member) < 0)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        People.Insert(low, person);
    }

    private PeopleOrder _order;
    private bool _isFilling;

    private int RankOf(ChannelMember member) =>
        member.Status.Length > 0 && Network.Rules.StatusSymbols.IndexOf(member.Status[0], StringComparison.Ordinal) is >= 0 and var i ? i : Network.Rules.StatusSymbols.Length;

    private int Compare(ChannelMember a, ChannelMember b)
    {
        var first = _order switch
        {
            PeopleOrder.Role => RankOf(a).CompareTo(RankOf(b)),
            PeopleOrder.Spoke => _spoke.GetValueOrDefault(b.User.Nick).CompareTo(_spoke.GetValueOrDefault(a.User.Nick)),
            _ => 0,
        };
        return first != 0 ? first : string.Compare(a.User.Nick, b.User.Nick, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The settings may want another order, or other headings.</summary>
    internal void OrderPeople()
    {
        var order = Network.App.Preferences.PeopleOrder;
        if (_order != order)
        {
            _order = order;
            Sort();
        }

        HeadPeople();
    }

    private void Sort()
    {
        List<Person> wanted = [.. People.OrderBy(p => p.Member, Comparer<ChannelMember>.Create(Compare))];
        if (wanted.SequenceEqual(People))
        {
            return;
        }

        _isFilling = true;
        People.Clear();
        wanted.ForEach(People.Add);
        _isFilling = false;
    }

    /// <summary>Someone said something, so they are first when the list goes by that.</summary>
    private void MoveUp(string nick)
    {
        if (_order != PeopleOrder.Spoke || FindPerson(nick) is not { } person)
        {
            return;
        }

        var from = People.IndexOf(person);
        var to = 0;
        while (to < from && Compare(People[to].Member, person.Member) < 0)
        {
            to++;
        }

        if (to != from)
        {
            People.Move(from, to);
        }
    }

    /// <summary>Puts the name of each role above the first who has it.</summary>
    private void HeadPeople()
    {
        if (_isFilling)
        {
            return;
        }

        var has = _order == PeopleOrder.Role && Network.App.Preferences.HasRoleHeadings;
        if (!has && !_hasHeadings)
        {
            return;
        }

        _hasHeadings = has;
        var counts = has ? People.CountBy(p => RankOf(p.Member)).ToDictionary() : [];
        var last = -1;
        foreach (var person in People)
        {
            var rank = has ? RankOf(person.Member) : -1;
            person.Head(rank == last ? "" : $"{Wording.RoleHeading(person.Status)}, {counts[rank]}");
            last = rank;
        }
    }

    private bool _hasHeadings;

    // ---- Typing.

    /// <summary>Returns true when they weren't typing before.</summary>
    internal bool SetTyping(string nick, TypingState state)
    {
        var isNew = false;
        if (state == TypingState.Done)
        {
            _typing.Remove(nick);
        }
        else
        {
            isNew = !_typing.ContainsKey(nick);
            _typing[nick] = (state, Network.App.Clock.GetTimestamp());
        }

        TellTyping();
        return isNew;
    }

    internal void StopTyping(string? nick)
    {
        if (nick is null)
        {
            _typing.Clear();
        }
        else if (!_typing.Remove(nick))
        {
            return;
        }

        TellTyping();
    }

    internal void Tick()
    {
        if (_typing.Count == 0)
        {
            return;
        }

        foreach (var (nick, (state, at)) in _typing.ToList())
        {
            if (Network.App.Clock.GetElapsedTime(at).TotalSeconds > (state == TypingState.Active ? 6 : 30))
            {
                _typing.Remove(nick);
            }
        }

        TellTyping();
    }

    /// <summary>The newest message that the other one was told is read.</summary>
    internal string? ToldRead { get; set; }

    /// <summary>The newest message of ours that the other one has read, if they say so.</summary>
    private ChatLine? _readLine;

    internal void WasReadUpTo(ChatLine line)
    {
        if (_readLine is { } before)
        {
            if (before.Time >= line.Time)
            {
                return;
            }

            before.IsRead = false;
        }

        _readLine = line;
        line.IsRead = true;
    }

    internal void TellTyping()
    {
        var nicks = _typing.Keys.Order(StringComparer.OrdinalIgnoreCase).ToList();
        TypingText = nicks.Count == 0 || !Network.App.Preferences.ShowsTyping ? ""
            : Network.App.Preferences.MostTypingNames is > 0 and var most && nicks.Count > most ? $"{Wording.Count(nicks.Count, "person is", "people are")} typing"
            : $"{Wording.And(nicks)} {(nicks.Count == 1 ? "is" : "are")} typing";
    }

    // ---- Details.

    /// <summary>
    /// A message of ours that the server has, and that has no identifier here yet: nobody could say
    /// whether it arrived, or this server doesn't confirm any.
    /// </summary>
    internal ChatLine? FindUnconfirmed(ChatLine line) => Find(line.MessageId) is not null ? null : Lines.FirstOrDefault(l => l is { IsOwn: true, MessageId: null }
        && !l.IsImported && (l.SendState == SendState.Unknown || (l.SendState == SendState.Done && line.MessageId is not null)) && l.Kind == line.Kind && l.Text == line.Text
        && (l.Time - line.Time).Duration() < TimeSpan.FromMinutes(10));

    /// <summary>The line from before the last start that says that this message may not have been sent.</summary>
    internal ChatLine? FindUnsure(ChatLine line) => Lines.FirstOrDefault(l => l is { IsOwn: true, Kind: LineKind.Error, KeptAt: not null, MessageId: null }
        && (l.Time - line.Time).Duration() < TimeSpan.FromMinutes(10) && l.Text == StoredLine.MaybeSent + line.Text);

    /// <summary>Those outside the buffer that the server might have in this page.</summary>
    internal List<StoredLine>? EarlierImports { get; set; }

    /// <summary>A log may have only the minute. Each server message uses one copy, even without an id.</summary>
    internal bool MatchesImport(ChatLine line)
    {
        if (Find(line.MessageId) is not null)
        {
            return false;
        }

        bool Same(DateTimeOffset time, LineKind kind, string sender, string text) =>
            kind == line.Kind && (time.ToUnixTimeSeconds() == line.Time.ToUnixTimeSeconds()
                || (time.Second == 0 && time.ToUnixTimeSeconds() / 60 == line.Time.ToUnixTimeSeconds() / 60))
            && Network.Names.Equals(sender, line.Sender) && text.Trim() == line.PlainText.Trim();

        void Correct(StoredLine record) => Network.App.History.Confirm(Network.Config.Id, Network.HistoryKey(Name), record, line.Time, line.MessageId);

        foreach (var other in Lines)
        {
            if (other is { IsImported: true, MessageId: null, IsDeleted: false } && !_replayed.Contains(other)
                && Same(other.Time, other.Kind, other.Sender, other.PlainText))
            {
                _replayed.Add(other);
                Correct(StoredLine.Of(other));
                Confirm(other, line.Time, line.MessageId);
                return true;
            }
        }

        if (EarlierImports?.Find(l => Same(l.Time, l.Kind, l.Sender, Irc.Text.FormattedText.Strip(l.Text))) is { } earlier)
        {
            EarlierImports.Remove(earlier);
            Correct(earlier);
            line.IsImported = true;
            line.StoredId = Task.FromResult(earlier.Id);
        }

        return false;
    }

    /// <summary>Whether something that is played again is here from when it happened.</summary>
    internal bool HasSame(ChatLine line) => FindSame(line) is not null;

    /// <summary>A replayed message without an identifier, that we have from when it was sent.</summary>
    private ChatLine? FindSame(ChatLine line)
    {
        // All of them, as they aren't in order when the server's clock and this computer's differ.
        for (var i = Lines.Count - 1; i >= 0; i--)
        {
            var other = Lines[i];
            if (!other.Group.IsEmpty
                && other.Group.FirstOrDefault(l => (l.Time - line.Time).Duration() <= TimeSpan.FromSeconds(5) && l.Kind == line.Kind && l.OwnText == line.Text && !_replayed.Contains(l)) is { } grouped)
            {
                return grouped;
            }

            // The time of our own that no echo confirmed is a guess when this computer's clock is wrong.
            var most = TimeSpan.FromSeconds(other is { IsOwn: true, MessageId: null } && !Network.Can("echo-message") ? 600 : 5);
            if ((other.Time - line.Time).Duration() <= most && other.Kind == line.Kind
                && other.Text == line.Text && Network.Names.Equals(other.Sender, line.Sender) && !_replayed.Contains(other))
            {
                return other;
            }
        }

        return null;
    }

    /// <summary>Puts in the lines for new days, or takes them out, after the setting changed.</summary>
    internal void RefreshDays()
    {
        for (var i = Lines.Count - 1; i >= 0; i--)
        {
            if (Lines[i].Kind == LineKind.Day)
            {
                Lines.RemoveAt(i);
            }
        }

        for (var i = 0; i < Lines.Count; i++)
        {
            AddDay(ref i, Lines[i]);
        }
    }

    /// <summary>
    /// Where someone at a line stays while older ones load above it. A date at the top stays there,
    /// with older lines of its day coming in under it, so that is no place to stay.
    /// </summary>
    public ChatLine? StayingAt(ChatLine? line) => line is { IsSeparator: true } separator
        ? Lines.SkipWhile(l => l != separator).FirstOrDefault(l => !l.IsSeparator) ?? separator : line;

    private void AddDay(ref int index, ChatLine line)
    {
        if (!Network.App.Preferences.ShowsDays)
        {
            return;
        }

        static DateTime DayOf(ChatLine l) => l.Time.ToLocalTime().Date;

        // At midnight, so that what comes late goes below it. The first and last days there are have none in every time zone.
        ChatLine Day(ChatLine of) => Network.NewLine(LineKind.Day, Levels.None, Wording.Day(of.Time),
            DayOf(of) is { Year: > 1 and < 9999 } day ? new DateTimeOffset(day) : of.Time);

        var before = index > 0 ? Lines[index - 1] : null;
        if (before is null || DayOf(before) != DayOf(line))
        {
            if (index < Lines.Count && Lines[index].Kind == LineKind.Day && DayOf(Lines[index]) == DayOf(line))
            {
                // The day is there already, just below.
                index++;
            }
            else
            {
                Lines.Insert(index++, Day(line));
            }
        }

        if (index < Lines.Count && Lines[index].Kind != LineKind.Day && DayOf(Lines[index]) != DayOf(line))
        {
            Lines.Insert(index, Day(Lines[index]));
        }
    }

    partial void OnIsInChanged(bool value) => OnPropertyChanged(nameof(Spoken));

    partial void OnIsOnlineChanged(bool? value) => OnPropertyChanged(nameof(Spoken));

    partial void OnNameChanged(string value) => OnPropertyChanged(nameof(Spoken));

    internal void StateChanged() => OnPropertyChanged(nameof(Spoken));
}
