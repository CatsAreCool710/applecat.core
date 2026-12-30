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

using System.Collections.Frozen;

namespace AppleCat.Core;

/// <summary>The commands whose first word says what to do, as in /network add, and which words those are.</summary>
internal static class Verbs
{
    private static readonly FrozenDictionary<string, string[]> Known = new Dictionary<string, string[]>
    {
        ["mentions"] = ["goto"],
        ["network"] = ["list", "add", "modify", "remove", "connect", "disconnect", "move", "next", "previous", "register", "verify", "set"],
        ["server"] = ["list", "add", "modify", "remove", "connect", "disconnect"],
        ["channel"] = ["list", "add", "modify", "remove"],
        ["backup"] = ["create", "restore"],
        ["bookmarks"] = ["goto", "copy", "note", "remove"],
        ["bouncer"] = ["list", "use", "add", "modify", "remove", "on", "off", "import", "login", "logout", "trust", "commands", "away", "channel", "certificate", "users", "user", "notice", "status"],
        ["certificate"] = ["make", "add", "trust"],
        ["colortheme"] = ["show", "day", "night", "save", "add", "export", "remove"],
        ["dcc"] = ["chat", "send", "get", "close", "show", "trust", "list", "clear"],
        ["dnd"] = ["on", "off", "until", "hours", "allow", "deny", "list"],
        ["exceptions"] = ["list", "add", "remove"],
        ["invites"] = ["list", "add", "remove"],
        ["format"] = ["list", .. Commands.FormatNames],
        ["history"] = ["list", "open", "repair"],
        ["layout"] = ["save", "load", "remove", "reset", "list"],
        ["log"] = ["on", "off", "where", "file", "list", "open", "close"],
        ["own_sounds"] = ["add", "play", "remove", "rename"],
        ["notifications"] = ["status", "test"],
        ["plugin"] = ["new", "check", .. Extensions],
        ["rawlog"] = ["open", "close"],
        ["requests"] = ["accept", "refuse", "ignore"],
        ["script"] = ["edit", "new", "check", "test", .. Extensions],
        ["schedule"] = ["list", "edit", "move", "remove", "send"],
        ["scrollback"] = ["goto", "unread", "home", "end", "older", "clear"],
        ["soundprofile"] = ["save", "rename", "remove"],
        ["soundtheme"] = ["add", "remove", "new", "check", "pack", "save", "play"],
        ["url"] = ["copy", "goto"],
        ["buffer"] = ["new", "close", "status", "add", "remove", "item", "talk", "next_channel", "previous_channel", "protect", "name", "level", "hidelevel", "server", "number", "move", "order", "beside", "below", "next_split", "previous_split", "swap_splits", "close_split", "split_size", "grid", "row_size", "goto", "last", "next", "previous", "active", "list"],
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private static string[] Extensions => ["watch", "list", "load", "unload", "reload", "about", "help", "find", "install", "refresh", "update", "news", "page", "remove", "cleanup", "pack", "folder"];

    /// <summary>What can come first after a command, or nothing when it has no such words.</summary>
    public static IReadOnlyList<string> Of(string command) => Known.GetValueOrDefault(command, []);

    /// <summary>Those that make sense in this program.</summary>
    internal static IEnumerable<string> Of(string command, ChatApp app) => Of(command).Where(v => Needs.WhyNot(app, command, v) is null);
}
