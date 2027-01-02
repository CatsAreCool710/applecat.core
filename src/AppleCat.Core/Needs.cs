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
/// What a command or setting needs from the program. In one that doesn't have it, the command or
/// setting isn't listed, completed or explained, and answers in one line when it is typed.
/// </summary>
public static class Needs
{
    /// <summary>Only on Windows. Elsewhere a package takes care of where a program is, and the menus are where the system has them.</summary>
    private static readonly string[] OnlyWindows = ["exec_shell", "portable_copy", "show_menubar"];

    /// <summary>On Linux the desktop decides these, and a program can't.</summary>
    private static readonly string[] NotOnLinux = ["always_on_top"];

    /// <summary>A Mac always draws with its graphics card.</summary>
    private static readonly string[] NotOnMac = ["graphics_acceleration", "secret_storage"];

    /// <summary>What /buffer does with splits in a window. In a terminal, the screen is split in a way of its own.</summary>
    private static readonly string[] SplitsInWindows = ["swap_splits", "split_size", "grid", "row_size"];

    /// <summary>What /colortheme does by the light or dark colors of a desktop, which a terminal doesn't know.</summary>
    private static readonly string[] ThemesOfDesktop = ["day", "night"];

    /// <summary>Commands and settings share no names, so one table does for both.</summary>
    private static readonly FrozenDictionary<string, ClientAbility> All = new Dictionary<ClientAbility, string>
    {
        [ClientAbility.Windows] =
            """
            format_preview format_bar conversation_tabs nick_cards avatars network_icons show_topicbar show_statusbar show_conversations show_nicklist
            tree_width nicklist_width compact_window density always_on_top keep_running flash_window icon_menu_buffers flash_taskbar taskbar_count thick_focus large_targets icons
            zoom font line_height message_spacing message_size box_size tree_size nicklist_size fit_art message_dividers message_shading full_contrast
            tree_side nicklist_side hide_lists_when_narrow tree_filter nicklist_headings nicklist_count box_lines box_lines_least topic_lines message_width
            nick_button link_cards keep_dialog_sizes
            window_font message_buttons background_picture background_strength graphics_acceleration
            mouse_zoom mouse_middle nick_click send_on_enter scroll_from_box scroll_jump_latest scroll_jump_unread list_newest open_at_unread close_joined close_key
            color_emoji large_emoji scroll_marks
            keys_conversations keys_more_buffers keys_messages keys_messages_other nicklist_roles
            keys_messages_once keys_messages_twice keys_messages_three_times keys_messages_other_once keys_messages_other_twice keys_messages_other_three_times
            suggestions speech_suggestions suggestion_keys suggestion_enter help_window spelling spelling_language spelling_words caps_lock_check
            speech_locked speech_list speech_list_lines away_on_lock use_status_window colortheme_day colortheme_night
            """,
        [ClientAbility.Pictures] = "picture link_pictures link_picture_width pictures animations",
        [ClientAbility.TitleBar] = "color_title_bar",
        [ClientAbility.SeeThrough] = "window_opacity",
        [ClientAbility.Updates] = "update update_check update_channel update_window",
    }.SelectMany(n => n.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(name => (name, n.Key))).ToFrozenDictionary(n => n.name, n => n.Key);

    private static readonly AsyncLocal<Func<bool>?> _isWindows = new(), _isLinux = new(), _isMac = new();

    /// <summary>Whether this is Windows. A test can say otherwise, for itself and not for those that run beside it.</summary>
    internal static Func<bool> IsWindows
    {
        get => _isWindows.Value ?? OperatingSystem.IsWindows;
        set => _isWindows.Value = value;
    }

    /// <summary>Whether this is Linux. A test can say otherwise.</summary>
    internal static Func<bool> IsLinux
    {
        get => _isLinux.Value ?? OperatingSystem.IsLinux;
        set => _isLinux.Value = value;
    }

    /// <summary>Whether this is a Mac. A test can say otherwise.</summary>
    internal static Func<bool> IsMac
    {
        get => _isMac.Value ?? OperatingSystem.IsMacOS;
        set => _isMac.Value = value;
    }

    /// <summary>Whether a terminal doesn't have it at all.</summary>
    internal static bool OnlyWithWindows(string name) => All.TryGetValue(name, out var ability) && ability is ClientAbility.Windows;

    internal static IEnumerable<string> Names => All.Keys.Concat(OnlyWindows).Concat(NotOnLinux).Concat(NotOnMac);

    /// <summary>Why a command or setting that comes with AppleCat isn't in this program, or null when it is.</summary>
    internal static string? WhyNot(ChatApp app, string name) => WhyNot(app.Client is { } client ? client.Can : null, name);

    /// <summary>Why a part of a command, such as grid of /buffer, isn't in this program, or null when it is.</summary>
    internal static string? WhyNot(ChatApp app, string command, string verb) =>
        (command switch { "buffer" => SplitsInWindows, "colortheme" => ThemesOfDesktop, _ => [] }).Contains(verb, StringComparer.OrdinalIgnoreCase) && app.Client is { } client && !client.Can(ClientAbility.Windows)
            ? $"/{command} {verb.ToLowerInvariant()} is only for an AppleCat with windows" : null;

    /// <param name="can">What the program can show, or null when that isn't known yet.</param>
    internal static string? WhyNot(Func<ClientAbility, bool>? can, string name)
    {
        if (OnlyWindows.Contains(name))
        {
            return IsWindows() ? null : $"{name} is only for Windows";
        }

        // Before there is an interface, nothing is known to be missing.
        if (can is null)
        {
            return null;
        }

        if (!All.TryGetValue(name, out var ability) || can(ability))
        {
            return NotOnLinux.Contains(name) && IsLinux() ? $"{name} isn't possible on Linux, where only the desktop can keep a window on top"
                : name == ChatApp.SecretStorageName ? IsMac() && can(ClientAbility.Windows) ? $"{name} isn't needed on a Mac, where the keychain has the key to your saved passwords" : null
                : NotOnMac.Contains(name) && IsMac() ? $"{name} isn't needed on a Mac, which always does that" : null;
        }

        return ability switch
        {
            ClientAbility.Pictures => $"{name} is only for an AppleCat that shows pictures",
            ClientAbility.Updates => $"{name} isn't needed here. AppleCat is updated with the other programs of this computer",
            ClientAbility.TitleBar or ClientAbility.SeeThrough when can(ClientAbility.Windows) => $"{name} isn't possible on this desktop",
            _ => $"{name} is only for an AppleCat with windows",
        };
    }

    /// <summary>The settings that this program has, by the names they have on this system.</summary>
    internal static ImmutableArray<NamedSetting<T>> In<T>(ChatApp app, ImmutableArray<NamedSetting<T>> settings) => In(app.Client is { } client ? client.Can : null, settings);

    internal static ImmutableArray<NamedSetting<T>> In<T>(Func<ClientAbility, bool>? can, ImmutableArray<NamedSetting<T>> settings) => [.. settings.Where(s => WhyNot(can, s.Name) is null).Select(SettingWords.Here).Select(s => can?.Invoke(ClientAbility.Windows) == false ? SettingWords.InTerminal(s) : s)];
}
