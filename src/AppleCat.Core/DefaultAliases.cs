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
using System.Collections.Immutable;

namespace AppleCat.Core;

/// <summary>
/// The short names for commands that AppleCat starts with. They are aliases like the user's own, so
/// each can be changed or removed, and "/alias defaults" brings back the ones that are gone.
/// </summary>
public static class DefaultAliases
{
    /// <summary>Each name and what it stands for, in the order to list them in.</summary>
    public static ImmutableArray<KeyValuePair<string, string>> All { get; } =
    [
        new("j", "/join $*"), new("p", "/part $*"), new("leave", "/part $*"), new("hop", "/halfop $*"), new("dehop", "/dehalfop $*"),
        new("m", "/msg $*"), new("tell", "/msg $*"), new("q", "/query $*"), new("chat", "/query $*"), new("r", "/reply $*"), new("action", "/describe $*"),
        new("t", "/topic $*"), new("n", "/names $*"), new("nicks", "/names $*"), new("k", "/kick $*"), new("kb", "/kickban $*"), new("ub", "/unban $*"),
        new("wi", "/whois $*"), new("ww", "/whowas $*"), new("ver", "/version $*"), new("wallchops", "/onotice $*"),
        new("window", "/buffer $*"), new("w", "/buffer $*"), new("win", "/buffer $*"), new("wc", "/buffer close $*"), new("wn", "/buffer new $*"), new("wl", "/buffer list"), new("wg", "/buffer goto $*"), new("atag", "/buffer server $*"), new("g", "/goto $*"), new("switch", "/goto $*"), new("sb", "/scrollback $*"),
        new("c", "/clear $*"), new("mr", "/markread $*"), new("bye", "/quit $*"), new("signoff", "/quit $*"),
        new("cp", "/controlpanel $*"), new("awayfor", "/away -time $*"), new("shelp", "/raw HELP $*"), new("sv", "/say AppleCat $J"),
        new("load", "/script load $*"), new("unload", "/script unload $*"), new("ts", "/allchan /topic"), new("levels", "/help levels"),
        new("unquery", "/close $*"), new("unnotify", "/unfriend $*"), new("unsilence", "/silence -$*"),
    ];

    private static readonly FrozenDictionary<string, string> _texts = All.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether an alias is one of these, as it came.</summary>
    public static bool Has(string name, string text) => _texts.TryGetValue(name, out var known) && known == text;

    /// <summary>Adds the ones that weren't there before, and never one that the user removed.</summary>
    internal static void Offer(Settings settings)
    {
        settings.AliasesOffered ??= [];

        // What came with AppleCat before follows its new name. What the user made of it stays.
        foreach (var name in settings.Aliases.Where(a => a.Value == "/window $*" && Has(a.Key, "/buffer $*")).Select(a => a.Key).ToList())
        {
            settings.Aliases[name] = "/buffer $*";
        }

        foreach (var (name, text) in All.Where(a => !settings.AliasesOffered.Contains(a.Key)))
        {
            settings.AliasesOffered.Add(name);
            Add(settings.Aliases, name, text);
        }
    }

    /// <summary>Brings back those that are gone, and gives how many. Those that the user changed stay so.</summary>
    public static int Restore(IDictionary<string, string> aliases)
    {
        ArgumentNullException.ThrowIfNull(aliases);
        return All.Count(a => Add(aliases, a.Key, a.Value));
    }

    private static bool Add(IDictionary<string, string> aliases, string name, string text)
    {
        if (aliases.Keys.Any(k => k.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        aliases[name] = text;
        return true;
    }

    /// <summary>
    /// What a line with an alias that only names another command says in full, such as "/join #a" for
    /// "/j #a". Any other line stays as it is.
    /// </summary>
    internal static string InFull(Settings settings, string line)
    {
        var text = line.Trim();
        var mark = text.StartsWith("/^", StringComparison.Ordinal) ? "/^" : "/";
        return text.StartsWith('/') && CommandCall.Split(text[mark.Length..]) is var (name, rest) && NamedBy(settings, name) is { } command ? $"{mark}{command} {rest}".TrimEnd() : line;
    }

    /// <summary>The command that an alias only gives another name, or null.</summary>
    internal static string? NamedBy(Settings settings, string name) =>
        settings.Aliases.FirstOrDefault(a => a.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value?.TrimStart('/').Split(' ') is [{ Length: > 0 } command, "$*"]
            && command.All(char.IsAsciiLetterOrDigit) ? command : null;
}
