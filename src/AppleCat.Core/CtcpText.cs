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
using AppleCat.Irc.Protocol;

namespace AppleCat.Core;

/// <summary>The CTCP replies that the user sets, as text and by command.</summary>
public static class CtcpText
{
    public static ImmutableDictionary<string, string> None { get; } = ImmutableDictionary.Create<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>TIME tells where someone lives and USERINFO who they are, so those are for the user to turn on.</summary>
    public static ImmutableDictionary<string, string> Usual { get; } = None.Add("VERSION", "AppleCat $J").Add("PING", CtcpReplies.Asked);

    /// <summary>The setting that has a reply, such as ctcp_version_reply.</summary>
#pragma warning disable CA1308 // The names of settings are in small letters.
    public static string SettingOf(string name) => $"ctcp_{name?.ToLowerInvariant()}_reply";
#pragma warning restore CA1308

    /// <summary>One reply on each line, after its name.</summary>
    public static string Write(ImmutableDictionary<string, string> replies) =>
        string.Join(Environment.NewLine, replies.OrderBy(r => r.Key, StringComparer.Ordinal).Select(r => $"{r.Key} {r.Value}".TrimEnd()));

    public static ImmutableDictionary<string, string> Read(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Checked(text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(l => CommandCall.Split(l.Trim())).Select(l => KeyValuePair.Create(l.First, l.After)));
    }

    /// <summary>Only names that can be asked for, in capitals, whatever a file says.</summary>
    internal static ImmutableDictionary<string, string> Checked(IEnumerable<KeyValuePair<string, string>> replies) =>
        None.SetItems(replies.Where(r => CtcpReplies.IsName(r.Key)).Select(r => KeyValuePair.Create(r.Key.ToUpperInvariant(), r.Value ?? "")));
}

public static partial class Commands
{
    private static IEnumerable<Command> ReplyCommands() =>
    [
        new("ctcpreplies", "[-network] [NAME [REPLY]]", "Sets what is sent when someone's program asks yours something. A - before the name takes it off the list", CtcpReply),
        new("variables", "[TEXT]", "Lists what can be in replies, messages and aliases, such as $N for your nick", c =>
        {
            var all = c.App.AllVariables.Where(v => v.Name.Contains(c.Rest.TrimStart('$'), StringComparison.OrdinalIgnoreCase) || v.About.Contains(c.Rest, StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var one in all)
            {
                var value = Variables.ValueOf(one.Name, c.Network, c.Conversation) is { Length: > 0 } text ? Wording.Shorten(text) : "nothing";
                Show(c, $"${one.Name}: {one.About}{(one.NeedsPlace ? ", not in CTCP replies" : "")}. Now {value}");
            }

            return Answer(c, Wording.Count(all.Count, "variable", "variables") + " listed");
        }),
    ];

    private static Task<bool> CtcpReply(CommandCall c)
    {
        var (first, after) = CommandCall.Split(c.Rest);
        var isNetwork = first.Equals("-network", StringComparison.OrdinalIgnoreCase);
        var (name, text) = isNetwork ? CommandCall.Split(after) : (first, after);
        var replies = isNetwork ? c.Network.Config.CtcpReplies : c.App.Preferences.CtcpReplies;
        var place = isNetwork ? " on " + c.Network.Title : "";
        static string Told(string text) => text.Length > 0 ? text : "no reply";
        if (name.Length == 0)
        {
            foreach (var (known, reply) in replies.OrderBy(r => r.Key, StringComparer.Ordinal))
            {
                Show(c, $"CTCP {known}: {Told(reply)}");
            }

            return Answer(c, replies.IsEmpty ? $"No CTCP replies{place}" : $"{Wording.Count(replies.Count, "CTCP reply", "CTCP replies")} listed{place}");
        }

        var isRemoval = name[0] == '-';
        name = (isRemoval ? name[1..] : name).ToUpperInvariant();
        if (!CtcpReplies.IsName(name))
        {
            return Problem(c, $"{name} can't be the name of a CTCP request");
        }

        if (isRemoval ? !replies.ContainsKey(name) : text.Length == 0)
        {
            return replies.TryGetValue(name, out var now) ? Answer(c, $"CTCP {name}{place}: {Told(now)}") : Problem(c, $"There is no reply to CTCP {name}{place}");
        }

        replies = isRemoval ? replies.Remove(name) : replies.SetItem(name, text);
        if (isNetwork)
        {
            c.Network.Config.CtcpReplies = replies;
        }
        else
        {
            c.App.Preferences.CtcpReplies = replies;
        }

        c.App.SaveSoon();
        return Answer(c, isRemoval ? $"CTCP {name}{place} is no longer answered by a text of its own" : $"CTCP {name}{place}: {text}");
    }
}
