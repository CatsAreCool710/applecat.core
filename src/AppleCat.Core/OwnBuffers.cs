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

using System.Collections.Specialized;
using System.ComponentModel;

namespace AppleCat.Core;

/// <summary>A channel or private chat that is shown in a buffer of the user's.</summary>
public sealed class HeldPlace
{
    /// <summary>The network, by identifier.</summary>
    public string Network { get; set; } = "";

    /// <summary>The channel, or the nick of a private chat.</summary>
    public string Name { get; set; } = "";
}

/// <summary>
/// A buffer of the user's can show channels and private chats in place of their own places in the
/// list. Each of them stays what it was, with its people, topic, history and settings, and the
/// user is still at one of them: that is <see cref="ChatApp.Current"/>, and what they type goes
/// there. The buffer has the lines of all of them, by time.
/// </summary>
public sealed partial class Conversation
{
    private readonly List<Conversation> _parts = [];
    private readonly Dictionary<ChatLine, Conversation> _taken = [];
    private readonly Dictionary<Conversation, (NotifyCollectionChangedEventHandler Lines, PropertyChangedEventHandler Its, int Unread, int Mentions)> _watched = [];
    private Conversation? _holder;
    private Conversation? _lastPart;

    /// <summary>What it is shown in: itself, or the buffer of the user's that it was put in.</summary>
    public Conversation Buffer => _holder ?? this;

    /// <summary>It is shown in a buffer of the user's, and has no place of its own in the list.</summary>
    public bool IsPart => _holder is not null;

    /// <summary>The channels and private chats in this buffer that are open, in the order they were put there.</summary>
    public IReadOnlyList<Conversation> Parts => _parts;

    /// <summary>The one of them that the user typed to last, or itself when it has none.</summary>
    public Conversation Talk => _lastPart is { } last && _parts.Contains(last) ? last : _parts.FirstOrDefault() ?? this;

    /// <summary>Where typing goes, with the network when another part has the same name.</summary>
    public string TalkName => Kind != ConversationKind.Server && Buffer._parts.Exists(p => p != this && (Network.Names.Equals(Name, p.Name) || p.Network.Names.Equals(Name, p.Name)))
        ? $"{Title} on {Network.Title}" : Title;

    /// <summary>It is being closed, and no longer belongs in a buffer.</summary>
    internal bool IsClosing { get; set; }

    internal void TalkIs(Conversation part) => _lastPart = part;

    /// <summary>What its lines say they are from. With the network when the buffer has parts of several.</summary>
    private string PartName(Conversation part) =>
        part.Kind != ConversationKind.Server && _parts.Exists(p => p.Network != part.Network) ? $"{part.Title} on {part.Network.Title}" : part.Title;

    /// <summary>Gives it these parts, and lets go of others that it had.</summary>
    internal void SetParts(IReadOnlyList<Conversation> parts)
    {
        if (_parts.SequenceEqual(parts))
        {
            return;
        }

        foreach (var gone in _parts.Except(parts).ToList())
        {
            LetGo(gone);
        }

        var added = parts.Except(_parts).ToList();
        _parts.Clear();
        _parts.AddRange(parts);
        added.ForEach(TakeIn);
        NameLines();
        FindFirstUnread();
        TellTalkNames();
        OnPropertyChanged(nameof(Parts));
        OnPropertyChanged(nameof(Spoken));
    }

    private void NameLines()
    {
        foreach (var line in _taken.Keys.Where(l => l.From.Length > 0 && !_shownWith.ContainsKey(l)))
        {
            NameLine(line);
        }

        NameAfterParts();
    }

    /// <summary>One of the networks has another name now.</summary>
    internal void NetworkRenamed()
    {
        if (_parts.Count > 0)
        {
            NameLines();
            TellTalkNames();
            OnPropertyChanged(nameof(Spoken));
        }
    }

    private void TellTalkNames()
    {
        foreach (var part in _parts)
        {
            part.OnPropertyChanged(nameof(TalkName));
        }
    }

    private void TakeIn(Conversation part)
    {
        part._holder = this;
        NotifyCollectionChangedEventHandler lines = (_, e) => Follow(part, e);
        PropertyChangedEventHandler its = (_, e) => Follow(part, e.PropertyName);
        part.Lines.CollectionChanged += lines;
        part.PropertyChanged += its;
        _watched[part] = (lines, its, 0, 0);
        _names[part] = part.Name;
        foreach (var line in part.Lines)
        {
            Put(part, line, isNewest: false);
        }

        CountParts(part);
        part.OnPropertyChanged(nameof(Buffer));
    }

    private void LetGo(Conversation part)
    {
        if (_watched.Remove(part, out var watched))
        {
            part.Lines.CollectionChanged -= watched.Lines;
            part.PropertyChanged -= watched.Its;
            (Unread, Mentions) = (Math.Max(0, Unread - watched.Unread), Math.Max(0, Mentions - watched.Mentions));
        }

        TakeOut(part);
        part._holder = null;
        _names.Remove(part);

        // What was above a line there can be another than what was above it here.
        for (var i = 0; i < part.Lines.Count; i++)
        {
            part.Lines[i].Follow(i > 0 ? part.Lines[i - 1] : null);
        }

        part.OnPropertyChanged(nameof(Buffer));
        part.OnPropertyChanged(nameof(TalkName));
    }

    private void Follow(Conversation part, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            TakeOut(part);
            return;
        }

        foreach (var line in e.OldItems?.OfType<ChatLine>() ?? [])
        {
            TakeOut(line);
        }

        foreach (var line in e.NewItems?.OfType<ChatLine>() ?? [])
        {
            Put(part, line, isNewest: !line.IsHistory && line == part.Lines[^1]);
        }
    }

    private void Follow(Conversation part, string? what)
    {
        switch (what)
        {
            case nameof(Unread) or nameof(Mentions):
                CountParts(part);
                break;
            case nameof(FirstUnread):
                FindFirstUnread();
                break;
            case nameof(Spoken) when Window!.IsStatus:
                // One of the networks was connected or lost.
                OnPropertyChanged(nameof(Spoken));
                break;
            case nameof(Name):
                var before = _names.GetValueOrDefault(part, "");
                Window!.Places.Find(p => p.Network == part.Network.Config.Id && part.Network.Names.Equals(p.Name, before))?.Name = part.Name;
                var now = new LineSource(part.Network, part.Name);
                foreach (var line in _taken.Where(t => t.Value == part).Select(t => t.Key))
                {
                    if (line.From.Length > 0)
                    {
                        NameLine(ShownFor(line));
                    }

                    // An answer to it goes to where it is called now.
                    if (line.Source is { } source && source.Network == part.Network && part.Network.Names.Equals(source.Conversation, before))
                    {
                        line.Source = now;
                    }
                }

                _names[part] = part.Name;
                NameAfterParts();
                TellTalkNames();
                OnPropertyChanged(nameof(Spoken));
                break;
        }
    }

    /// <summary>What each part was called before it was called something else.</summary>
    private readonly Dictionary<Conversation, string> _names = [];

    /// <summary>Puts a line of a part where its time says. What just happened goes at the end, whatever the clocks say.</summary>
    private void Put(Conversation part, ChatLine line, bool isNewest)
    {
        if (line.IsSeparator || !_taken.TryAdd(line, part))
        {
            return;
        }

        line.From = isNewest && part == Talk && part.IsTalk && !Network.App.Preferences.NamesActiveChannel ? "" : PartName(part);
        line.Source ??= new LineSource(part.Network, part.Name);
        if (line.MessageId is { } id)
        {
            _byId.TryAdd(id, line);
        }

        if (ShowWith(part, line, isNewest))
        {
            return;
        }

        var index = isNewest ? Lines.Count : PlaceOf(line.Time);
        AddDay(ref index, line);
        Lines.Insert(index, line);
        _lastPlace = index;
    }

    private void TakeOut(Conversation part)
    {
        foreach (var line in _taken.Where(t => t.Value == part).Select(t => t.Key).ToList())
        {
            TakeOut(line);
            if (line.Source is { } source && source.Network == part.Network && part.Network.Names.Equals(source.Conversation, part.Name))
            {
                (line.Source, line.From) = (null, "");
            }
        }

        RefreshDays();
    }

    private void TakeOut(ChatLine line)
    {
        if (!_taken.ContainsKey(line))
        {
            return;
        }

        var hasPlace = HadPlace(line);
        _taken.Remove(line);

        if (line.MessageId is { } id && _byId.GetValueOrDefault(id) == line)
        {
            _byId.Remove(id);
        }

        _place = _place == line ? null : _place;
        if (hasPlace)
        {
            Lines.Remove(line);
            ShowWithout(line);
        }
    }

    private void CountParts(Conversation part)
    {
        if (_watched.TryGetValue(part, out var before))
        {
            _watched[part] = before with { Unread = part.Unread, Mentions = part.Mentions };
            (Unread, Mentions) = (Math.Max(0, Unread + part.Unread - before.Unread), Math.Max(0, Mentions + part.Mentions - before.Mentions));
            _hasMention = Mentions > 0 && (_hasMention || part._hasMention);
            OnPropertyChanged(nameof(Spoken));
        }
    }

    /// <summary>The first unread line of all of them.</summary>
    private void FindFirstUnread() => FirstUnread = _parts.Select(p => p.FirstUnread).OfType<ChatLine>().Select(ShownFor).MinBy(l => l.Time);
}

public sealed partial class ChatApp
{
    /// <summary>Everything in <see cref="Conversations"/> and every channel and chat held inside a buffer. Use this to find where to write.</summary>
    public IEnumerable<Conversation> AllConversations => Conversations.SelectMany(c => c.Parts.Prepend(c));

    /// <summary>The user is at it, or at another one in the same buffer.</summary>
    public bool IsAt(Conversation conversation)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        return Current?.Buffer == conversation.Buffer;
    }

    /// <summary>Puts a channel or private chat in a buffer of the user's. False when it is there already or can't be.</summary>
    public bool Hold(Conversation buffer, Conversation part)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentNullException.ThrowIfNull(part);
        if (buffer.Window is not { IsStatus: false } config || !part.IsTalk || part.Buffer == buffer)
        {
            return false;
        }

        var before = part.Buffer;
        Forget(part);
        TakeOwnWindow(part);
        Splits.Leave(part);
        config.Places.Add(new HeldPlace { Network = part.Network.Config.Id, Name = part.Name });
        LookAtList();
        if (before != part)
        {
            CloseWhenEmpty(before);
        }

        if (Sees(buffer))
        {
            buffer.MarkAllRead();
        }

        SaveSoon();
        return true;
    }

    /// <summary>Gives a channel or private chat its own place in the list again. False when it had that.</summary>
    public bool Release(Conversation part)
    {
        ArgumentNullException.ThrowIfNull(part);
        if (!part.IsPart || part.Buffer.IsStatus)
        {
            return false;
        }

        // The user stays where they are, with what is left there. Only that is told, and once it is so.
        var buffer = part.Buffer;
        _isTakingOut = Current == part && buffer.Parts.Count > 1;
        Conversation? next = null;
        try
        {
            Forget(part);
            LookAtList();
            next = _isTakingOut ? buffer.Talk : null;
            CloseWhenEmpty(buffer);
        }
        finally
        {
            _isTakingOut = false;
        }

        Current = next ?? Current;
        SaveSoon();
        return true;
    }

    /// <summary>The open channel is being taken out of its buffer, and the user goes to another one in it.</summary>
    private bool _isTakingOut;

    private void Forget(Conversation part)
    {
        foreach (var window in Settings.Windows)
        {
            window.Places.RemoveAll(p => p.Network == part.Network.Config.Id && part.Network.Names.Equals(p.Name, part.Name));
        }
    }

    /// <summary>The next or previous channel or chat in the same buffer, going round at the ends. Null when there is no other.</summary>
    public Conversation? NeighborPart(int step)
    {
        if (Current is not { } current || current.Buffer.Parts is not { Count: > 1 } parts)
        {
            return null;
        }

        var fitting = parts.Where(p => p.Network == current.Network || current.Buffer.Window?.KeepsNetwork != true).ToList();
        var at = fitting.IndexOf(current);
        return fitting.Count < 2 ? null : fitting[(((at + step) % fitting.Count) + fitting.Count) % fitting.Count];
    }

    /// <summary>Finds what belongs in each of the user's buffers and is open now.</summary>
    private void LookAtParts()
    {
        // A buffer earlier in the list may be taking a channel from a later one.
        var windows = Windows.ToList();
        if (windows.Find(w => w.Window!.IsStatus) is { } status)
        {
            windows.Remove(status);
            status.SetParts([.. Networks.Where(n => n.IsListed).Select(n => n.Server)]);
        }

        foreach (var window in windows)
        {
            bool Stays(Conversation part) => window.Window!.Places.Exists(p =>
                p.Network == part.Network.Config.Id && part.Network.Names.Equals(p.Name, part.Name));
            if (window.Parts.Any(p => !Stays(p)))
            {
                window.SetParts([.. window.Parts.Where(Stays)]);
            }
        }

        foreach (var window in windows)
        {
            if (window.Window!.Places.Count == 0 && window.Parts.Count == 0)
            {
                continue;
            }

            window.SetParts([.. window.Window.Places
                .Select(p => Networks.FirstOrDefault(n => n.IsShown && n.Config.Id == p.Network)?.Find(p.Name))
                .OfType<Conversation>().Where(c => c is { IsTalk: true, IsClosing: false } && (!c.IsPart || c.Buffer == window)).Distinct()]);
        }

        if (Current is { Parts.Count: > 0 } open)
        {
            Current = open.Talk;
        }
    }
}
