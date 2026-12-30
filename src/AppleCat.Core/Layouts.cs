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

/// <summary>Where a conversation was when a layout was saved.</summary>
public sealed class LayoutPlace
{
    /// <summary>Its network, or empty for a window that the user made.</summary>
    public string Network { get; set; } = "";

    /// <summary>Its name, or empty for the network's own window.</summary>
    public string Name { get; set; } = "";

    public int Number { get; set; }

    public bool IsPinned { get; set; }

    public int PinPlace { get; set; }

    public int ListPlace { get; set; }
}

/// <summary>The numbers, pins and order of all conversations, the windows of their own, and those beside each other.</summary>
public sealed class SavedLayout
{
    public List<LayoutPlace> Places { get; set; } = [];

    public List<WindowPlace> OwnWindows { get; set; } = [];

    public SavedSplits Splits { get; set; } = new();
}

/// <summary>
/// The order of the conversations: moving one to another number, keeping every number as it is, and
/// layouts to change between. Pins that soju keeps the same everywhere are left to it, since a layout
/// is only for this program; the order among them is part of it.
/// </summary>
public sealed class Layouts(ChatApp app)
{
    private Dictionary<string, SavedLayout> All => app.Settings.Layouts;

    public IReadOnlyList<string> Names => [.. All.Keys.Order(StringComparer.CurrentCultureIgnoreCase)];

    /// <summary>One is about to be saved, or used: windows say where they are, or make room.</summary>
    public event Action<bool>? Starting;

    /// <summary>One is in use now.</summary>
    public event Action? Used;

    /// <summary>Whether saving a layout with this name would replace one.</summary>
    public bool Has(string name) => Find(name) is not null;

    private string? Find(string name) => All.Keys.FirstOrDefault(k => k.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Moves a conversation to another number. Those between the two places go one further, and
    /// all of them keep their numbers from then on. False when it is there already.
    /// </summary>
    public bool Move(Conversation conversation, int to)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        var all = app.Numbered.ToList();
        var from = all.IndexOf(conversation);
        to = Math.Clamp(to - 1, 0, 998);
        if (from < 0 || from == to)
        {
            return false;
        }

        if (to >= all.Count)
        {
            app.SetNumber(conversation, to + 1);
            return true;
        }

        all.RemoveAt(from);
        all.Insert(to, conversation);
        for (var i = Math.Min(from, to); i <= Math.Max(from, to); i++)
        {
            if (all[i] is { } one)
            {
                one.Number = i + 1;
            }
        }

        app.SaveSoon();
        return true;
    }

    /// <summary>Moves it past the next or previous conversation, round at the ends.</summary>
    public bool Step(Conversation conversation, int by)
    {
        var all = app.Numbered.ToList();
        var at = all.IndexOf(conversation);
        if (at < 0 || all.Count(c => c is not null) < 2)
        {
            return false;
        }

        do
        {
            at = (at + by + all.Count) % all.Count;
        }
        while (all[at] is null);
        return Move(conversation, at + 1);
    }

    /// <summary>Every conversation keeps the number that it has now, whatever opens or closes.</summary>
    public void KeepNumbers()
    {
        foreach (var (index, conversation) in app.Numbered.Index())
        {
            if (conversation is not null)
            {
                conversation.Number = index + 1;
            }
        }

        app.SaveSoon();
    }

    /// <summary>None has a number of its own, so that they follow the order of the list again.</summary>
    public void FreeNumbers()
    {
        foreach (var config in app.Settings.Networks)
        {
            config.Conversations.ForEach(c => c.Number = 0);
        }

        app.Settings.Windows.ForEach(w => w.Number = 0);
        app.SaveSoon();
    }

    public void Save(string name)
    {
        Starting?.Invoke(false);
        KeepNumbers();
        var layout = new SavedLayout
        {
            Places = [.. app.Conversations.Select(c =>
            {
                var (network, own) = ChatApp.NamesOf(c);
                return new LayoutPlace { Network = network, Name = own, Number = c.Number, IsPinned = c.IsPinned, PinPlace = c.Config?.PinPlace ?? 0, ListPlace = c.Config?.ListPlace ?? 0 };
            })],
            OwnWindows = [.. app.Settings.OwnWindows.Where(w => w.IsOpen).Select(w => w.Copy())],
            Splits = app.Splits.Save(),
        };
        name = name.Trim();
        All[Find(name) ?? name] = layout;
        app.SaveSoon();
    }

    /// <summary>Puts everything where it was when a layout was saved. What isn't open is remembered. False when there is none by that name.</summary>
    public bool Use(string name)
    {
        if (Find(name) is not { } known)
        {
            return false;
        }

        Starting?.Invoke(true);
        FreeNumbers();
        foreach (var place in All[known].Places)
        {
            Put(place);
        }

        foreach (var network in app.Networks)
        {
            network.SortConversations();
        }

        foreach (var place in app.Settings.OwnWindows)
        {
            place.IsOpen = false;
        }

        foreach (var place in All[known].OwnWindows)
        {
            app.Settings.OwnWindows.RemoveAll(w => w.OpenNetwork == place.OpenNetwork && w.OpenName.Equals(place.OpenName, StringComparison.OrdinalIgnoreCase));
            app.Settings.OwnWindows.Add(place.Copy());
        }

        app.Splits.Use(All[known].Splits);
        app.SaveSoon();
        Used?.Invoke();
        return true;
    }

    public bool Remove(string name)
    {
        var isKnown = Find(name) is { } known && All.Remove(known);
        app.SaveSoon();
        return isKnown;
    }

    private void Put(LayoutPlace place)
    {
        if (place.Network.Length == 0)
        {
            if (app.Settings.Windows.Find(w => w.Name.Equals(place.Name, StringComparison.OrdinalIgnoreCase)) is { } window)
            {
                window.Number = place.Number;
            }

            return;
        }

        if (app.Networks.FirstOrDefault(n => n.Config.Id == place.Network) is not { } network)
        {
            return;
        }

        if (place.Name.Length == 0)
        {
            network.Server.Number = place.Number;
            return;
        }

        var config = network.ConfigOf(place.Name);
        (config.Number, config.PinPlace, config.ListPlace) = (place.Number, place.PinPlace, place.ListPlace);
        network.SetPinned(config, network.TakesPinsFromBouncer ? config.IsPinned : place.IsPinned);
    }
}
