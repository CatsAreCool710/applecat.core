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

/// <summary>
/// Where a conversation goes when it is dragged to a place in the list: its new place among those it
/// can change places with, and at which edge of which conversation a line shows that.
/// </summary>
public sealed record ListPlace(int To, Conversation Beside, bool IsAfter);

/// <summary>
/// The order of the conversations in the list, made by hand. Networks change places with networks,
/// and take their conversations along. The conversations of a network change places among themselves:
/// the pinned ones, which are always above, and the others. The user's own windows are a group too.
/// Until something is moved, a network's channels come first and then its private chats, by name.
/// Numbers go along, also those that conversations keep. Nothing of this goes to a bouncer.
/// </summary>
public sealed class ListOrder(ChatApp app)
{
    /// <summary>Those that a conversation can change places with, and itself, in their order. Only what the list shows.</summary>
    public IReadOnlyList<Conversation> Around(Conversation conversation)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        return conversation.Kind switch
        {
            ConversationKind.Server => [.. app.Networks.Where(n => n == conversation.Network || Rows(n).Any()).Select(n => n.Server)],
            ConversationKind.Window => [.. app.Windows.Where(w => !w.IsStatus && w.IsListed)],
            _ => [.. conversation.Network.Conversations.Where(c => c.IsTalk && c.IsListed && c.IsPinned == conversation.IsPinned)],
        };
    }

    /// <summary>What the list shows of a network. Its Status window can be closed, and channels can be in other buffers.</summary>
    private static IEnumerable<Conversation> Rows(ChatNetwork network) => network.IsListed ? network.Conversations.Where(c => c.IsListed) : [];

    /// <summary>Moves one so many places down, or up when negative, as far as it can go. False when it is there already.</summary>
    public bool Step(Conversation conversation, int by) => Move(conversation, Around(conversation).ToList().IndexOf(conversation) + by);

    /// <summary>Moves one to a place among those around it, from 0 on. False when it is there already.</summary>
    public bool Move(Conversation conversation, int to)
    {
        var around = Around(conversation).ToList();
        var from = around.IndexOf(conversation);
        to = Math.Clamp(to, 0, Math.Max(0, around.Count - 1));
        if (from < 0 || from == to)
        {
            return false;
        }

        if (conversation.Kind == ConversationKind.Server)
        {
            // Those that aren't in use are in the list of networks too.
            return app.MoveNetwork(conversation.Network, app.Networks.IndexOf(around[to].Network) - app.Networks.IndexOf(conversation.Network));
        }

        var numbers = NumbersOf(around, Math.Min(from, to), Math.Max(from, to));
        if (conversation.Kind == ConversationKind.Window)
        {
            // Among all of them, also those that have no row.
            var all = app.Settings.Windows;
            var place = all.IndexOf(around[to].Window!);
            app.Windows.Move(app.Windows.IndexOf(conversation), app.Windows.IndexOf(around[to]));
            all.Remove(conversation.Window!);
            all.Insert(place, conversation.Window!);
        }
        else
        {
            Arrange(conversation, around, from, to);
        }

        around.RemoveAt(from);
        around.Insert(to, conversation);
        foreach (var (index, number) in numbers)
        {
            around[index].Number = number;
        }

        app.SaveSoon();
        return true;
    }

    /// <summary>Puts a network's conversations in the order of their names again. False when none was moved. The pinned ones stay.</summary>
    public bool SortByName(ChatNetwork network)
    {
        ArgumentNullException.ThrowIfNull(network);
        var moved = network.Config.Conversations.FindAll(c => c.ListPlace != 0);
        moved.ForEach(c => c.ListPlace = 0);
        network.SortConversations();
        app.SaveSoon();
        return moved.Count > 0;
    }

    /// <summary>
    /// Where one that is dragged would land. Over a group that it can't be in, it goes to the end of
    /// its own that is nearest. Null when it would stay where it is, or has no place there at all.
    /// </summary>
    /// <param name="dragged">The one that is dragged.</param>
    /// <param name="over">The one that the mouse is over.</param>
    /// <param name="isAfter">The mouse is over its second half.</param>
    public ListPlace? PlaceAt(Conversation dragged, Conversation over, bool isAfter)
    {
        ArgumentNullException.ThrowIfNull(dragged);
        ArgumentNullException.ThrowIfNull(over);
        var around = Around(dragged).ToList();
        var from = around.IndexOf(dragged);
        if (dragged.Kind == ConversationKind.Server)
        {
            // Below its first row is below all of its conversations.
            isAfter |= over != Rows(over.Network).FirstOrDefault();
            over = over.Kind == ConversationKind.Window ? around[^1] : over.Network.Server;
        }
        else if (over.Kind == ConversationKind.Window != (dragged.Kind == ConversationKind.Window) || (dragged.IsTalk && over.Network != dragged.Network))
        {
            return null;
        }

        var at = around.IndexOf(over);
        if (at < 0)
        {
            // Above are the network itself and the pinned ones. Below those are the others.
            isAfter = dragged.IsPinned && over.Kind != ConversationKind.Server;
            at = isAfter ? around.Count - 1 : 0;
        }

        var gap = at + (isAfter ? 1 : 0);
        var to = gap > from ? gap - 1 : gap;
        if (from < 0 || to == from)
        {
            return null;
        }

        var beside = around[to];
        var isBelow = to > from;
        if (beside.Kind == ConversationKind.Server)
        {
            beside = (isBelow ? Rows(beside.Network).LastOrDefault() : Rows(beside.Network).FirstOrDefault()) ?? beside;
        }

        return new(to, beside, isBelow);
    }

    /// <summary>What to say once it was moved: its name and number.</summary>
    public string Describe(Conversation conversation)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        return $"{conversation.Title}, {app.Numbered.ToList().IndexOf(conversation) + 1}";
    }

    /// <summary>
    /// The numbers from one place in a group to another, when some of them are kept: they stay in
    /// that order there, whoever is in it then. None when all just follow the list.
    /// </summary>
    private List<(int Index, int Number)> NumbersOf(List<Conversation> around, int first, int last)
    {
        var indexes = Enumerable.Range(first, last - first + 1).ToList();
        if (indexes.TrueForAll(i => around[i].Number == 0))
        {
            return [];
        }

        var numbered = app.Numbered.ToList();
        return [.. indexes.Zip(indexes.Select(i => numbered.IndexOf(around[i]) + 1).Order())];
    }

    /// <summary>Gives everything in the group its place. Those that aren't open keep theirs behind the one that they were behind.</summary>
    private static void Arrange(Conversation conversation, List<Conversation> around, int from, int to)
    {
        var network = conversation.Network;
        var isPinned = conversation.IsPinned;
        int PlaceOf(ConversationConfig c) => isPinned ? c.PinPlace : c.ListPlace;
        var own = around.Select(c => c.Remember()).ToList();
        var all = own.ToList();
        foreach (var closed in network.Config.Conversations.Where(c => c.IsPinned == isPinned && PlaceOf(c) > 0 && !own.Contains(c)).OrderBy(PlaceOf).ToList())
        {
            all.Insert(all.FindLastIndex(c => PlaceOf(c) > 0 && PlaceOf(c) <= PlaceOf(closed)) + 1, closed);
        }

        all.Remove(own[from]);
        all.Insert(all.IndexOf(own[to]) + (to > from ? 1 : 0), own[from]);
        foreach (var (index, config) in all.Index())
        {
            if (isPinned)
            {
                config.PinPlace = index + 1;
            }
            else
            {
                config.ListPlace = index + 1;
            }
        }

        network.Conversations.Move(network.Conversations.IndexOf(conversation), network.Conversations.IndexOf(around[to]));
    }
}
