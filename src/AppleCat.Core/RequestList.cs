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

/// <summary>The window with those whose private messages wait, on every network.</summary>
internal static class RequestList
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ChatApp, ListContent> Made = [];

    public static ListContent For(ChatApp app)
    {
        var list = Made.GetValue(app, Make);
        Fill(app, list);
        return list;
    }

    private static ListContent Make(ChatApp app)
    {
        void Each(IReadOnlyList<ListEntry> rows, Action<Waiting> work)
        {
            foreach (var row in rows)
            {
                work((Waiting)row.Tag!);
            }
        }

        var list = new ListContent("Message requests")
        {
            About = "Private messages from people you don't know wait here. Settings, Chats turns that on or off.",
            Empty = "Nobody is waiting",
            TakesSeveral = true,
            Buttons =
            [
                new("_Accept", rows => Each(rows, w => w.Network.Strangers.Accept(w.Nick))),
                new("_Refuse", rows => Each(rows, w => w.Network.Strangers.Refuse(w.Nick))),
                new("_Ignore", rows => Each(rows, w =>
                {
                    w.Network.Strangers.Refuse(w.Nick);
                    _ = w.Network.WatchAsync(Commands.DoAsync(app, w.Network.Server, "/ignore " + w.Nick));
                })),
                new("_Whois", rows => Each(rows, w => _ = w.Network.WatchAsync(w.Network.WhoisAsync(w.Nick)))),
            ],
        };
        app.RequestsChanged += () =>
        {
            if (list.IsOpen)
            {
                Fill(app, list);
            }
        };
        return list;
    }

    private static void Fill(ChatApp app, ListContent list)
    {
        var hasSeveral = app.Networks.Count > 1;
        list.Set(app.Networks.SelectMany(n => n.Strangers.Waiting.Select(h =>
            new ListEntry($"{n.Config.Id} {h.Nick}", Strangers.TextOf(h) + (hasSeveral ? $", {n.Title}" : "")) { Tag = new Waiting(n, h.Nick) })));
    }

    private sealed record Waiting(ChatNetwork Network, string Nick);
}
