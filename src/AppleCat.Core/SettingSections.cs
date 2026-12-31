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

namespace AppleCat.Core;

/// <summary>A part of the settings that belongs together, and can be put back on its own.</summary>
/// <param name="Name">What /set -section calls it.</param>
/// <param name="About">What it is about, for a list.</param>
/// <param name="Settings">The names in it. One that ends in * is the beginning of names.</param>
public sealed record SettingSection(string Name, string About, ImmutableArray<string> Settings)
{
    /// <summary>How well a name fits: in full best, then the longest beginning. 0 if it doesn't.</summary>
    internal int Fit(string setting) => Settings.Max(s => s == setting ? int.MaxValue
        : s[^1] == '*' && setting.StartsWith(s[..^1], StringComparison.Ordinal) ? s.Length : 0);
}

/// <summary>Which settings of the program belong together.</summary>
public static class SettingSections
{
    /// <summary>All of them, in the order to list them in.</summary>
    public static ImmutableArray<SettingSection> All { get; } =
    [
        new("voice", "The fallback voice, for when no screen reader runs", ["voice*", "speech_fallback_voice"]),
        new("speech_busy", "Reading less in busy channels", ["speech_summary", "speech_busy_*"]),
        new("speech_background", "What is spoken while AppleCat isn't in front", ["speech_background*", "speech_locked", "notify_in_front"]),
        new("speech_scripts", "What scripts and plugins may speak", ["speech_scripts*"]),
        new("speech_formats", "How things are worded when they are spoken", ["speech_format.*"]),
        new("missed", "What happened while you were away or not connected", ["speech_missed", "missed_*", "sound_missed*"]),
        new("typing", "Who is typing", ["speech_typing*", "show_typing", "typing_names", "send_typing", "sound_typing_background"]),
        new("speech", "What is spoken", ["speech", "speech_*"]),
        new("timestamps", "Times of messages", ["timestamp*", "show_days", "answer_indent"]),
        new("list_formats", "The custom layout of the message list", ["list_format.*"]),
        new("reading_formats", "How the message list reads a message", ["read_format.*"]),
        new("reconnecting", "Lost connections", ["reconnect_*", "rejoin_channels", "ping_*"]),
        new("sending", "How fast many messages go out", ["send_delay", "send_at_once"]),
        new("proxy", "The proxy for all networks", ["proxy*"]),
        new("networks", "The list of networks", ["networks_used_only"]),
        new("bouncers", "Bouncers", ["show_bouncers", "bouncer_add_networks"]),
        new("connection", "Connecting", ["connect_*", "ip_version", "ipv4_fallback", "local_address"]),
        new("link_guard", "Warnings about links", ["link_guard", "link_trusted", "link_unwanted", "link_mail"]),
        new("link_previews", "Titles and pictures of links", ["link_titles", "link_picture*", "link_cards"]),
        new("spam", "Spam", ["spam_*", "scam_warnings"]),
        new("auto_ignore", "Ignoring people who flood you", ["autoignore_*"]),
        new("friends", "When friends come and go", ["notify_friends*", "notify_check_time", "notify_whois_time", "speech_friends"]),
        new("strangers", "First messages of people you don't know", ["hold_strangers*"]),
        new("server_notices", "What the server says", ["notices_*", "show_greeting", "show_motd", "show_capabilities", "show_server_support"]),
        new("routing", "Which window something goes to", ["activity_levels", "autocreate_query_level", "window_*", "route_*", "hide_levels", "use_status_window", "autoclose_windows", "print_active_channel"]),
        new("traffic", "Joins, parts, quits and other changes in channels", ["fold_netsplits", "group_traffic", "smart_filter*", "show_away", "show_away_message", "speech_away*", "show_hosts", "list_channel_modes", "show_joins_once", "show_quit_once", "show_own_nickchange_once", "show_away_once", "show_own_away_once", "show_modes_in_words", "show_extended_join", "show_account_notify", "netsplit_max_nicks", "netjoin_max_nicks", "notice_channel_context"]),
        new("joining", "Joining and leaving channels", ["autojoin_joined", "join_on_invite", "join_auto_chans_on_invite", "channels_rejoin_unavailable", "invite_ask", "show_topic_on_join", "names_on_join*", "channel_sync", "channel_max_who_sync", "account_max_chase", "focus_joined", "rejoin_after_kick", "keep_left_channels"]),
        new("queries", "When private chats open and close", ["autocreate_own_query", "autofocus_query", "autoclose_query", "query_track_nick_changes"]),
        new("mentions", "What counts as a mention of you", ["nick_at_start_only", "highlight_*"]),
        new("number_keys", "What the number keys do", ["keys_*"]),
        new("scrolling", "Moving in the messages and between buffers, and the mouse", ["open_at_unread", "buffer_after_close", "close_joined", "close_key", "scroll_*", "mouse_*", "nick_click", "list_newest"]),
        new("colors", "Colors", ["color.*", "nick_colors", "activity_colors", "role_colors", "event_colors", "theme", "accent", "colortheme_*"]),
        new("text_sizes", "Text sizes and spacing", ["zoom", "font", "window_font", "message_size", "box_size", "tree_size", "nicklist_size", "line_height", "message_spacing"]),
        new("nick_list", "The nick list, and the columns of /names", ["nicklist_*", "show_nicklist", "names_*", "dim_away", "nick_cards", "nick_shapes"]),
        new("formatting", "Bold, colors and the like in messages", ["show_formatting", "show_colors", "emphasis*", "format_*", "fit_art", "color_emoji", "large_emoji", "mark_found"]),
        new("copying", "How messages are copied", ["copy_format*"]),
        new("accessibility", "Making it easier to see and use", ["full_contrast", "high_contrast", "bold_text", "large_targets", "thick_focus", "flash_window", "caps_lock_check", "sound_captions"]),
        new("message_list", "How messages look", ["message_*", "density", "compact_window", "fold_messages", "nick_brackets", "show_nickmode_empty", "nick_column", "icons", "avatars", "network_icons"]),
        new("effects", "Pictures behind messages, moving pictures and a see-through window", ["background_*", "window_opacity", "animations"]),
        new("window", "The window itself", ["color_title_bar", "icon_menu_buffers", "graphics_acceleration", "show_conversations", "show_topicbar", "show_statusbar", "lag_min_show", "conversation_tabs", "tree_*", "hide_lists_when_narrow", "topic_lines", "show_menubar", "keep_dialog_sizes", "always_on_top", "keep_awake", "taskbar_count", "flash_taskbar", "confirm_exit", "keep_running"]),
        new("event_sounds", "The sound of each event", ["sound.*", "sound_file.*"]),
        new("sound_flood", "What happens when many sounds come at once", ["sound_limit", "sound_flood*", "sound_important", "sound_quiet_floods", "alert_flood"]),
        new("person_sounds", "Sounds for people", ["person_sounds*"]),
        new("sounds", "Which sounds play, and when", ["sound*"]),
        new("reminders", "Being reminded of mentions you haven't read", ["remind*"]),
        new("notifications", "Notifications, and what is told of other places", ["notifications", "notify_*"]),
        new("do_not_disturb", "Do not disturb", ["dnd*"]),
        new("filters", "Words that hide or silence a message", ["filters", "speech_filters"]),
        new("programs", "Programs that /exec runs", ["exec_*"]),
        new("away", "Being away", ["away_*", "autoaway_*", "auto_away*", "back_*"]),
        new("pastes", "Long texts", ["paste_*", "split_line_*"]),
        new("spelling", "The spelling check", ["spelling*"]),
        new("replies", "Replies", ["reply_*"]),
        new("suggestions", "Suggestions, Tab and emoji", ["suggestion*", "tab_completion", "nick_suffix", "emoji_*"]),
        new("messages", "What is said when you quit, part or kick, and to questions", ["quit_message", "part_message", "kick_message", "ctcp_*"]),
        new("nick", "Your nick, logins, ignoring and bans", ["usual_nick", "alternate_nick", "absent_nicks", "offer_login", "ignore_on_server", "ban_type", "kick_first_on_kickban", "auto_whowas", "whois_hide_safe_channel_id", "knockout_time", "max_wildcard_modes", "wall_format", "usermode", "opermode"]),
        new("writing", "The message box", ["send_on_enter", "box_lines*", "nick_button", "cmdchars", "window_number_commands", "help_window", "sent_history_apart", "read_receipts"]),
        new("uploads", "Uploads", ["upload_*"]),
        new("files", "Sending and getting files", ["file_*"]),
        new("encryption", "Encrypted chats and saved passwords", ["keep_encrypted", "notify_encrypted", "scripts_read_encrypted", "otr_*", "fish_*", "speech_encrypted"]),
        new("logs", "Log files", ["log*"]),
        new("updates", "Updates", ["update_*", "show_whats_new"]),
        new("history", "What is kept", ["keep_*", "history_*", "event_days", "scrollback_lines"]),
    ];

    /// <summary>What a section is about. Nothing for one of a script or plugin.</summary>
    public static string AboutOf(string name) => All.FirstOrDefault(s => s.Name == name)?.About ?? (name == "terminal" ? "What only the terminal has" : "");

    /// <summary>Those that have something in them that isn't as AppleCat came.</summary>
    public static IReadOnlyList<string> Changed(ChatApp app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return [.. In(app).Where(s => !Reset(app, app.Preferences.Copy(), s).IsEmpty)];
    }

    /// <summary>The sections that there are here, with those of the scripts and plugins.</summary>
    public static IReadOnlyList<string> In(ChatApp app)
    {
        var there = Options.Offered(app).Select(o => o.Section).Where(s => s.Length > 0).Distinct().ToList();
        return [.. All.Select(s => s.Name).Where(there.Contains), .. there.Where(t => All.All(s => s.Name != t))];
    }

    /// <summary>The section that a setting is in.</summary>
    internal static string? Of(string setting) => All.MaxBy(s => s.Fit(setting)) is { } best && best.Fit(setting) > 0 ? best.Name : null;

    /// <summary>The section of settings that only one system has. What tells of messages is with the notifications.</summary>
    internal static string OfSystem(string section) => section == "alerts" ? "notifications" : section;

    /// <summary>
    /// Puts every setting of a section back to how AppleCat came, and gives those that this
    /// changed. Passwords and keys stay. What uses the settings has to be told of it.
    /// </summary>
    public static ImmutableArray<NamedSetting<Preferences>> Reset(ChatApp app, Preferences preferences, string section)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(preferences);
        var usual = new Preferences();
        var all = Options.Offered(app).Where(o => o.Section == section && !o.IsSecret).Select(o => (Setting: o, Before: o.Read(preferences), Came: o.Read(usual))).Where(o => o.Before != o.Came).ToList();

        // One can be in the way of another, as keys that two of them have changed for each other.
        const string Nothing = "none";
        foreach (var (setting, _, _) in all.Where(o => o.Setting.Write(preferences, o.Came) is not null && o.Setting.Choices.Contains(Nothing)).ToList())
        {
            _ = setting.Write(preferences, Nothing);
        }

        var changed = ImmutableArray.CreateBuilder<NamedSetting<Preferences>>();
        foreach (var (setting, before, came) in all)
        {
            _ = setting.Write(preferences, came);
            if (setting.Read(preferences) != before)
            {
                changed.Add(setting);
            }
        }

        return changed.ToImmutable();
    }
}
