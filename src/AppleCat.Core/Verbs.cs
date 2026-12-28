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
using System.Globalization;

namespace AppleCat.Core;

/// <summary>
/// The commands whose first word says what to do, as in /network add. That word can have a dash
/// before it, as in /network -add, and other usual words for the same thing work too. Commands that
/// take a text first, such as /alias, know such words only with the dash.
/// </summary>
internal static class Verbs
{
    private static readonly FrozenDictionary<string, string[]> Known = new Dictionary<string, string[]>
    {
        ["network"] = ["list", "add", "modify", "remove", "connect", "disconnect", "move", "next", "previous", "set"],
        ["server"] = ["list", "add", "modify", "remove", "connect", "disconnect"],
        ["channel"] = ["list", "add", "modify", "remove"],
        ["bookmarks"] = ["goto", "note", "remove"],
        ["bouncer"] = ["list", "use", "add", "change", "remove", "on", "off", "import", "login", "logout", "trust", "commands", "away", "channel", "certificate", "users", "user", "notice", "status"],
        ["certificate"] = ["make", "add", "trust"],
        ["colortheme"] = ["save", "add", "export", "remove"],
        ["dcc"] = ["chat", "send", "get", "close", "list", "clear"],
        ["dnd"] = ["on", "off", "until", "hours", "allow", "deny", "list"],
        ["layout"] = ["save", "load", "remove", "reset", "list"],
        ["log"] = ["on", "off", "where", "file", "list", "open", "close"],
        ["own_sounds"] = ["add", "play", "remove", "rename"],
        ["plugin"] = [.. Extensions],
        ["rawlog"] = ["open", "close"],
        ["requests"] = ["accept", "refuse", "ignore"],
        ["script"] = ["edit", .. Extensions],
        ["scrollback"] = ["goto", "unread", "home", "end", "older", "clear"],
        ["soundprofile"] = ["save", "remove"],
        ["soundtheme"] = ["add", "remove", "new", "check", "pack", "play"],
        ["window"] = ["new", "close", "name", "level", "hidelevel", "server", "number", "move", "goto", "last", "next", "previous", "active", "list"],
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private static string[] Extensions => ["new", "check", "watch", "list", "load", "unload", "reload", "about", "find", "install", "refresh", "update", "news", "remove", "pack", "folder"];

    /// <summary>What add, remove and list with a dash are for the commands without such words. {0} is what comes after.</summary>
    private static readonly FrozenDictionary<string, (string Add, string Remove, string List)> Dashed = new Dictionary<string, (string, string, string)>
    {
        ["alias"] = ("alias {0}", "unalias {0}", "alias"),
        ["bookmarks"] = ("bookmarks {0}", "bookmarks remove {0}", "bookmarks"),
        ["colortheme"] = ("colortheme add {0}", "colortheme remove {0}", "colortheme"),
        ["filter"] = ("filter {0}", "filter -{0}", "filter"),
        ["friend"] = ("friend {0}", "unfriend {0}", "friend"),
        ["hilight"] = ("hilight {0}", "hilight -{0}", "hilight"),
        ["ignore"] = ("ignore {0}", "unignore {0}", "ignore"),
        ["own_sounds"] = ("own_sounds add {0}", "own_sounds remove {0}", "own_sounds"),
        ["personsound"] = ("personsound {0}", "personsound {0} off", "personsound"),
        ["soundprofile"] = ("soundprofile save {0}", "soundprofile remove {0}", "soundprofile"),
        ["soundtheme"] = ("soundtheme add {0}", "soundtheme remove {0}", "soundtheme"),
        ["speechfilter"] = ("speechfilter {0}", "speechfilter -{0}", "speechfilter"),
        ["speechignore"] = ("speechignore {0}", "speechunignore {0}", "speechignore"),
        ["timer"] = ("timer {0}", "timer {0} off", "timer"),
        ["bind"] = ("bind {0}", "bind -delete {0}", "bind"),
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private static readonly string[][] Same = [["add", "create"], ["modify", "change", "edit"], ["remove", "delete", "del", "rm"], ["previous", "prev"], ["list", "ls"]];

    /// <summary>What can come first after a command, or nothing when it has no such words.</summary>
    public static IReadOnlyList<string> Of(string command) => Known.GetValueOrDefault(command, []);

    /// <summary>The words that can come first with a dash.</summary>
    public static IEnumerable<string> WithDash(string command) =>
        Of(command).Concat(Dashed.ContainsKey(command) ? ["list", "add", "modify", "remove"] : []).Distinct().Select(v => "-" + v);

    /// <summary>A command as AppleCat itself has it: /alias -remove cats is /unalias cats.</summary>
    /// <param name="command">Its name, not a short one.</param>
    public static (string Command, string Typed) Read(string command, string typed)
    {
        var (first, rest) = CommandCall.Split(typed.TrimStart());
        if (first.StartsWith('-') && first.Length > 2 && Dashed.TryGetValue(command, out var ways) && Meant(["list", "add", "modify", "remove"], first) is { } verb
            && Meant(Of(command), first) is null && !(verb == "list" && command == "bind"))
        {
            // Changing is adding again. One that is only for here has that word in front.
            var isHere = rest.StartsWith("here ", StringComparison.OrdinalIgnoreCase) && command.EndsWith("filter", StringComparison.OrdinalIgnoreCase);
            var form = verb == "list" ? ways.List : verb == "remove" ? ways.Remove : ways.Add;
            if (verb != "list" && rest.Length == 0)
            {
                return (command, "");
            }

            var (name, after) = CommandCall.Split(string.Format(CultureInfo.InvariantCulture, form, isHere ? rest[5..].TrimStart() : rest));
            return (name, isHere ? "here " + after : after);
        }

        return (command, Plain(command, typed));
    }

    /// <summary>What was typed after a command, with its first word as the command knows it.</summary>
    public static string Plain(string command, string typed)
    {
        if (Of(command) is not { Count: > 0 } verbs)
        {
            return typed;
        }

        var (first, rest) = CommandCall.Split(typed.TrimStart());
        return Meant(verbs, first, command is "network" or "server" or "channel") is { } verb ? rest.Length > 0 ? $"{verb} {rest}" : verb : typed;
    }

    /// <param name="takesOthers">Whether other words for the same count without a dash too. They could be the start of a text elsewhere.</param>
    private static string? Meant(IReadOnlyList<string> verbs, string word, bool takesOthers = false)
    {
        var plain = word.TrimStart('-');
        bool Is(string verb, string text) => verb.Equals(text, StringComparison.OrdinalIgnoreCase);
        return plain.Length == 0 || word.Length - plain.Length > 2 ? null
            : verbs.FirstOrDefault(v => Is(v, plain))
            ?? ((takesOthers || plain != word) && Same.FirstOrDefault(s => s.Any(w => Is(w, plain))) is { } others ? verbs.FirstOrDefault(others.Contains) : null);
    }
}
