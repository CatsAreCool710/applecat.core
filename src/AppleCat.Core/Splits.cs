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

/// <summary>One of the conversations that are beside each other, as it is saved.</summary>
public sealed class SplitPlace
{
    /// <summary>Its network, or empty for a window that the user made.</summary>
    public string Network { get; set; } = "";

    /// <summary>Its name, or empty for the network's own window.</summary>
    public string Name { get; set; } = "";

    /// <summary>How much room it has, compared with the others.</summary>
    public double Share { get; set; } = 1;

    /// <summary>The user is at this one.</summary>
    public bool IsOpen { get; set; }
}

/// <summary>Which conversations are beside each other. None when there is only one.</summary>
public sealed class SavedSplits
{
    public List<SplitPlace> Places { get; set; } = [];

    public bool IsBelow { get; set; }

    /// <summary>Three or four are in two rows.</summary>
    public bool IsGrid { get; set; }

    /// <summary>How much of the height the first row has then, in percent.</summary>
    public double FirstRow { get; set; } = 50;

    internal static SavedSplits Checked(SavedSplits? saved) => new()
    {
        Places = [.. (saved?.Places ?? []).Where(p => p is { Network: not null, Name: not null, Share: > 0 and < 1e6 }).Take(Splits.Most)],
        IsBelow = saved?.IsBelow ?? false,
        IsGrid = saved?.IsGrid ?? false,
        FirstRow = saved?.FirstRow is >= 10 and <= 90 ? saved.FirstRow : 50,
    };
}

/// <summary>A part of the window with a conversation in it. It stays the same one when it changes places or shows another.</summary>
public sealed class Split
{
    /// <summary>What is in it. Null only while there is one split and no network.</summary>
    public Conversation? Shown { get; internal set; }

    /// <summary>How much room it has, compared with the others.</summary>
    public double Share { get; internal set; } = 1;

    /// <summary>Its place among those that are there and those still to come back.</summary>
    internal int Order { get; set; }
}

/// <summary>
/// The conversations that the window with the list shows at once, beside each other or below each
/// other. The user is at one of them, and that is <see cref="ChatApp.Current"/>. The others are in
/// view, but count as in the background for speech, sounds and what is unread. A conversation is
/// only ever in one place: in a split, or in a window of its own.
/// </summary>
public sealed class Splits
{
    /// <summary>With more of them, there is no room to read.</summary>
    public const int Most = 4;

    private readonly ChatApp _app;
    private readonly List<Split> _all = [new()];

    /// <summary>Those from the last time or a layout whose conversation isn't there yet.</summary>
    private readonly List<(int Order, SplitPlace Place)> _waiting = [];

    internal Splits(ChatApp app)
    {
        _app = app;
        Here.Shown = app.Current is { } current && !app.HasOwnWindow(current) ? current.Buffer : null;
        Await(app.Settings.Splits);
        app.Windows.CollectionChanged += OnConversationsChanged;
        app.Networks.CollectionChanged += OnNetworksChanged;
        foreach (var network in app.Networks)
        {
            Watch(network);
        }

        Look();
    }

    /// <summary>
    /// Conversations are beside each other now, or no longer, or in another order, direction or size.
    /// When only the open conversation changed, that isn't told here but by <see cref="ChatApp.Current"/>.
    /// </summary>
    public event Action? Changed;

    /// <summary>From left to right or from top to bottom. There is always one.</summary>
    public IReadOnlyList<Split> All => _all;

    /// <summary>The place of the one that the user is at, or was before they went to a window of its own.</summary>
    public int At { get; private set; }

    public Split Here => _all[At];

    public bool IsSplit => _all.Count > 1;

    /// <summary>They are below each other, and not beside each other.</summary>
    public bool IsBelow { get; private set; }

    /// <summary>The user wants two rows as soon as there are enough of them.</summary>
    public bool WantsGrid { get; private set; }

    /// <summary>Three or four are in two rows, two beside each other in each. The last of three has a row for itself.</summary>
    public bool IsGrid => WantsGrid && _all.Count > 2;

    /// <summary>How much of the height the first of two rows has, in percent.</summary>
    public double FirstRow { get; private set; } = 50;

    /// <summary>Puts them in two rows, or beside or below each other again.</summary>
    public void Arrange(bool isGrid)
    {
        WantsGrid = isGrid;
        Even();
        Settle();
        Changed?.Invoke();
    }

    /// <summary>Gives the first of two rows so many percent of the height, from 10 to 90.</summary>
    public void ResizeRows(double percent, bool isTold = true)
    {
        FirstRow = Math.Clamp(percent, 10, 90);
        Keep();
        if (isTold)
        {
            Changed?.Invoke();
        }
    }

    /// <summary>In two rows, those above each other are as wide as each other.</summary>
    private void Even()
    {
        for (var i = 2; i < _all.Count && IsGrid; i++)
        {
            _all[i].Share = _all[i - 2].Share;
        }
    }

    /// <summary>The split that a conversation is in, or null.</summary>
    public Split? Of(Conversation? conversation) => conversation is null ? null : _all.Find(s => s.Shown == conversation.Buffer);

    /// <summary>How much of the room one has, in percent.</summary>
    public int PercentOf(Split split)
    {
        ArgumentNullException.ThrowIfNull(split);
        if (IsGrid)
        {
            // Of the width of its row.
            var at = _all.IndexOf(split);
            return (at ^ 1) < _all.Count ? (int)Math.Round(100 * split.Share / (split.Share + _all[at ^ 1].Share)) : 100;
        }

        return (int)Math.Round(100 * split.Share / _all.Sum(s => s.Share));
    }

    /// <summary>What to say about where a conversation is: "#cats, 2 of 3".</summary>
    public string Describe(Conversation conversation)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        return $"{conversation.Title}, {_all.FindIndex(s => s.Shown == conversation.Buffer) + 1} of {_all.Count}";
    }

    /// <summary>What to say about all of them: "#cats beside #dogs", or below when they are below each other.</summary>
    public string DescribeAll() => IsGrid ? string.Join(", above ", _all.Select(s => s.Shown?.Title).Chunk(2).Select(row => string.Join(" beside ", row)))
        : string.Join(IsBelow ? " above " : " beside ", _all.Select(s => s.Shown?.Title));

    /// <summary>
    /// Opens a conversation beside or below the one that is open, and goes to it. The open one itself
    /// gets the one that was open before it at its side. One that is in a split already stays there,
    /// and only the direction changes, which all of them share.
    /// </summary>
    /// <returns>Why it can't be done, or null.</returns>
    public string? Open(Conversation conversation, bool isBelow)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        conversation = conversation.Buffer;
        if (Of(conversation) is null || !IsSplit)
        {
            if (_all.Count >= Most)
            {
                return $"No more than {Most} buffers fit in the window";
            }

            // The one that the user is at stays the same split, so that nothing they are in goes away.
            var isHere = Of(conversation) is not null;
            var added = isHere ? Another(conversation) : conversation;
            if (added is null || (!isHere && Here.Shown is null))
            {
                return "There is no other buffer to show with it";
            }

            _all.Insert(isHere ? At : At + 1, new Split { Shown = added, Share = _all.Average(s => s.Share) });
            At++;
        }

        IsBelow = isBelow;
        Even();
        _app.TakeOwnWindow(conversation);
        Settle();
        _app.Current = conversation;
        Changed?.Invoke();
        return null;
    }

    /// <summary>Takes a conversation out of the window. It stays open in the list. False when it isn't beside another.</summary>
    public bool Close(Conversation conversation)
    {
        if (!IsSplit || Of(conversation) is not { } split)
        {
            return false;
        }

        Remove(split);
        Even();
        Settle();
        if (_app.Current?.Buffer == conversation)
        {
            _app.Current = Here.Shown;
        }

        Changed?.Invoke();
        return true;
    }

    /// <summary>The conversation so many splits on, going round at the ends. Null when there is only one.</summary>
    public Conversation? Neighbor(int step) => IsSplit ? _all[(((At + step) % _all.Count) + _all.Count) % _all.Count].Shown : null;

    /// <summary>Lets the one that the user is at change places with the next, or with the one before when it is the last. False when there is only one.</summary>
    public bool Swap()
    {
        if (!IsSplit)
        {
            return false;
        }

        var to = At + 1 < _all.Count ? At + 1 : At - 1;
        (_all[At], _all[to]) = (_all[to], _all[At]);
        At = to;
        Even();
        Settle();
        Changed?.Invoke();
        return true;
    }

    /// <summary>Gives one so many percent of the room, from 10 on. The others share the rest as they did. Gives what it has then.</summary>
    public int Resize(Split split, int percent)
    {
        ArgumentNullException.ThrowIfNull(split);
        if (IsGrid && _all.Contains(split))
        {
            percent = Math.Clamp(percent, 10, 90);
            var column = _all.IndexOf(split) % 2;
            foreach (var (at, each) in _all.Index())
            {
                each.Share = at % 2 == column ? percent : 100 - percent;
            }

            Keep();
            Changed?.Invoke();
        }
        else if (IsSplit && _all.Contains(split))
        {
            percent = Math.Clamp(percent, 10, 100 - (10 * (_all.Count - 1)));
            var others = _all.Where(s => s != split).ToList();
            var sum = others.Sum(s => s.Share);
            others.ForEach(s => s.Share = s.Share / sum * (100 - percent));
            split.Share = percent;
            Keep();
            Changed?.Invoke();
        }

        return PercentOf(split);
    }

    /// <summary>Notes how much room each has, after the user moved what is between them.</summary>
    public void Resize(IReadOnlyList<double> shares)
    {
        ArgumentNullException.ThrowIfNull(shares);
        if (shares.Count == _all.Count && shares.All(s => s > 0))
        {
            foreach (var (split, share) in _all.Zip(shares))
            {
                split.Share = share;
            }

            Keep();
        }
    }

    /// <summary>A program put another conversation in the one split that there is, without the user going there.</summary>
    public void Put(Conversation? conversation)
    {
        if (!IsSplit)
        {
            Here.Shown = conversation?.Buffer;
        }
    }

    /// <summary>Another conversation is open now. It is in its split, or comes in place of the one that the user was at.</summary>
    internal void Follow(Conversation? next)
    {
        if (next is not null && _app.HasOwnWindow(next))
        {
            return;
        }

        if (Of(next) is { } its)
        {
            At = _all.IndexOf(its);
        }
        else if (next is not null || !IsSplit)
        {
            Here.Shown = next;
        }

        Look();
        Keep();
    }

    /// <summary>A conversation gets a window of its own, so it is no longer here.</summary>
    /// <summary>Shows another in the place of one, without moving any.</summary>
    internal void Replace(Conversation conversation, Conversation other)
    {
        if (_all.Find(s => s.Shown == conversation) is { } split)
        {
            split.Shown = other;
            Changed?.Invoke();
        }
    }

    internal void Leave(Conversation conversation)
    {
        if (IsSplit && Of(conversation) is { } split)
        {
            Remove(split);
            Even();
            Settle();
            Changed?.Invoke();
        }
    }

    internal SavedSplits Save() => !IsSplit && _waiting.Count == 0 ? new() { IsGrid = WantsGrid, FirstRow = FirstRow } : new()
    {
        IsBelow = IsBelow,
        IsGrid = WantsGrid,
        FirstRow = FirstRow,
        Places = [.. _all.Where(s => s.Shown is not null).Select(s =>
        {
            var (network, name) = ChatApp.NamesOf(s.Shown!);
            return (s.Order, Place: new SplitPlace { Network = network, Name = name, Share = s.Share, IsOpen = s == Here });
        }).Concat(_waiting).OrderBy(p => p.Order).Select(p => p.Place)],
    };

    /// <summary>Puts them as they were when a layout was saved.</summary>
    internal void Use(SavedSplits saved)
    {
        var here = Here;
        _all.Clear();
        _all.Add(here);
        At = 0;
        Await(saved);
        if (saved.Places.Find(p => p.IsOpen) is { } open && Find(open) is { } wanted && !_app.HasOwnWindow(wanted))
        {
            _app.Current = wanted;
        }

        Look();
        Keep();
        Changed?.Invoke();
    }

    /// <summary>Notes what is where, by the names that everything has now.</summary>
    internal void Keep()
    {
        _app.Settings.Splits = Save();
        _app.SaveSometime();
    }

    private void Await(SavedSplits saved)
    {
        _waiting.Clear();
        (IsBelow, WantsGrid, FirstRow) = (saved.IsBelow, saved.IsGrid, saved.FirstRow);
        var open = Math.Max(0, saved.Places.FindIndex(p => p.IsOpen));
        Here.Order = open;
        foreach (var (index, place) in saved.Places.Index())
        {
            if (index == open)
            {
                Here.Share = place.Share;
            }
            else
            {
                _waiting.Add((index, new() { Network = place.Network, Name = place.Name, Share = place.Share }));
            }
        }
    }

    /// <summary>The user arranged them, so nothing is to come back any more.</summary>
    private void Settle()
    {
        _waiting.Clear();
        foreach (var (index, split) in _all.Index())
        {
            split.Order = index;
        }

        Keep();
    }

    private void Remove(Split split)
    {
        var at = _all.IndexOf(split);
        _all.RemoveAt(at);
        if (At > at || At == _all.Count)
        {
            At--;
        }
    }

    /// <summary>What goes beside a conversation when the user names no other.</summary>
    private Conversation? Another(Conversation than)
    {
        bool Fits(Conversation? c) => c is not null && c != than && Of(c) is null && !_app.HasOwnWindow(c);
        return Fits(_app.Previous?.Buffer) ? _app.Previous!.Buffer : Fits(than.Network.Server) && _app.Conversations.Contains(than.Network.Server) ? than.Network.Server : _app.Conversations.FirstOrDefault(Fits);
    }

    private Conversation? Find(SplitPlace place) => place.Network.Length == 0
        ? _app.Windows.FirstOrDefault(w => w.Name.Equals(place.Name, StringComparison.OrdinalIgnoreCase))
        : _app.Networks.FirstOrDefault(n => n.IsShown && n.Config.Id == place.Network) is not { } network ? null
        : place.Name.Length == 0 ? network.Server : network.Find(place.Name);

    /// <summary>Conversations came or went. Those that were beside each other are so again, and what is gone leaves no hole.</summary>
    private void Look()
    {
        var isChanged = false;
        if (IsSplit)
        {
            var all = _app.Conversations.ToHashSet();
            foreach (var gone in _all.Where(s => s.Shown is null || !all.Contains(s.Shown)).ToList())
            {
                if (IsSplit)
                {
                    Remove(gone);
                    isChanged = true;
                }
            }
        }

        foreach (var (order, place) in _waiting.ToList())
        {
            if (Here.Shown is not null && _all.Count < Most && Find(place) is { } back && Of(back) is null && !_app.HasOwnWindow(back))
            {
                var at = _all.Count(s => s.Order < order);
                _all.Insert(at, new Split { Shown = back, Share = place.Share, Order = order });
                At += at <= At ? 1 : 0;
                _waiting.Remove((order, place));
                isChanged = true;
            }
        }

        if (isChanged)
        {
            Even();
            Keep();
            Changed?.Invoke();
        }
    }

    private void Watch(ChatNetwork network)
    {
        network.Conversations.CollectionChanged += OnConversationsChanged;
        network.PropertyChanged += OnNetworkChanged;
    }

    private void OnNetworksChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action != NotifyCollectionChangedAction.Move)
        {
            foreach (var network in e.OldItems?.OfType<ChatNetwork>() ?? [])
            {
                network.Conversations.CollectionChanged -= OnConversationsChanged;
                network.PropertyChanged -= OnNetworkChanged;
            }

            foreach (var network in e.NewItems?.OfType<ChatNetwork>() ?? [])
            {
                Watch(network);
            }

            Look();
        }
    }

    private void OnConversationsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action != NotifyCollectionChangedAction.Move)
        {
            Look();
        }
    }

    private void OnNetworkChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ChatNetwork.IsShown))
        {
            Look();
        }
    }
}
