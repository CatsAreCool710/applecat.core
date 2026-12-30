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

/// <summary>What a command can get to outside AppleCat and the networks that it is connected to.</summary>
[Flags]
public enum CommandReach
{
    Nothing = 0,
    Files = 1,
    Web = 2,
    Programs = 4,

    /// <summary>Other servers than those of the user's networks.</summary>
    Servers = 8,

    /// <summary>It runs what nobody can tell beforehand, such as another script.</summary>
    Unknown = 16,
}

public static partial class Commands
{
    // Every command is in one of these, so that whoever makes a new one decides. A test looks after that.
    private static readonly (CommandReach Reach, string Names)[] Reaching =
    [
        (CommandReach.Files, "backup cat colortheme dcc export import import_log log own_sounds personsound portable_copy rawlog soundtheme xdcc"),
        (CommandReach.Files | CommandReach.Web, "paste upload"),
        (CommandReach.Web, "dns picture title update url"),
        (CommandReach.Programs, "exec"),
        (CommandReach.Servers, "bouncer connect network server"),
        (CommandReach.Unknown, "eval plugin script"),
    ];

    /// <summary>These stay within AppleCat and its networks. What a command runs that takes others, such as /timer, is looked at by itself.</summary>
    private const string Within = """
        help join part close reopen query goto buffer msg me notice say reply react view cancel topic names cycle detach knock invite kick bans quiets exceptions op deop halfop dehalfop
        voice devoice mode list whois whowas ctcp ping version time who slap bridge unbridge requests friend unfriend nick away awaylist back awaytell disconnect reconnect lag setname
        lusers motd cap again alias unalias raw debugreport search clear ftts speech login profile spam typing bitlbee bot soundprofile colors certificate bouncerserv znc debug recv
        setkey delkey otr keys history deletehistory copy resend unfold mentions urls gsearch channel ban unban kickban mute unmute knockout umode ignore unignore speechignore
        speechunignore wait amsg ame allchan foreach allserv timer schedule echo speak hilight dehilight last catchup unread missed bookmark bookmarks layout count unreact redact pin unpin
        invites nctcp playback controlpanel kline gline zline dline eline qline shun format find lastlog scrollback set toggle chanset input bind markread wii describe onotice wall anick
        aaway partall rmreconns rmrejoins save beep spell hush filter speechfilter sounds notifications alerts nick_color dnd quit exit
        admin info rules map links stats uptime userhost ison silence accept monitor register verify persistence metadata oper kill gzline tempshun wallops globops locops operwall sajoin
        sapart sanick samode rehash sconnect squit trace servlist squery die restart
        ctcpreplies variables ns cs ms hs bs as x3 finger userinfo clientinfo source
        """;

    /// <summary>These stay within AppleCat, but would end a trial.</summary>
    private static readonly FrozenSet<string> Ending = new[] { "quit", "exit" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenDictionary<string, CommandReach> Reaches =
        Reaching.Append((CommandReach.Nothing, Within)).SelectMany(r => CommandCall.Words(r.Item2).Select(n => KeyValuePair.Create(n, r.Item1))).ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    /// <summary>What one of AppleCat's commands reaches, by any of its names, or null for one that nobody has decided about, or that a script or plugin has.</summary>
    public static CommandReach? ReachOf(string name) =>
        Reaches.TryGetValue(ByName.GetValueOrDefault(name)?.Name ?? name, out var reach) ? reach : null;

    /// <summary>Whether a script that is tried out may use a command. It touches nothing real, so whatever reaches out is not for it.</summary>
    internal static bool IsForTrial(string name) =>
        !ByName.ContainsKey(name) || (!Ending.Contains(name) && ReachOf(name) is CommandReach.Nothing) || name.Equals("eval", StringComparison.OrdinalIgnoreCase);
}
