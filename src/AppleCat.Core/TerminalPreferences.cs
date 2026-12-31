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
using System.Text.Json;

namespace AppleCat.Core;

/// <summary>
/// The terminal shares its settings with the desktop version, but what is good to look at, listen to
/// and move in is another matter there. It begins with what the desktop has, and what the user
/// changes in the terminal stays there. Networks, people, history and the like are always shared.
/// </summary>
internal sealed class TerminalPreferences
{
    private const string Prefix = "terminal.";
    private const string Theme = Prefix + "colortheme";

    /// <summary>All of these are about how things look or are spoken.</summary>
    private static readonly string[] Sections =
        ["speech_formats", "voice", "timestamps", "colors", "accessibility", "message_list", "list_formats", "reading_formats", "formatting", "nick_list", "scrolling"];

    private static readonly string[] Names =
    [
        "show_typing", "typing_names", "notify_in_front", "notify_spoken", "print_active_channel", "focus_joined", "autofocus_query",
        "tab_completion", "scrollback_lines", "keep_awake", "confirm_exit", "lag_min_show", "show_whats_new",
    ];

    /// <summary>The first says the same as timestamp_list, and the others are about messages and servers.</summary>
    private static readonly string[] Shared = ["timestamps", "timestamp_own_clock", "speech_filters", "colortheme_day", "colortheme_night"];

    private readonly ImmutableArray<(NamedSetting<Preferences> Setting, string OfDesktop)> _own;
    private readonly string _themeOfDesktop;

    private TerminalPreferences(Preferences preferences, IEnumerable<NamedSetting<Preferences>> ofSystem)
    {
        _own = [.. Options.Program.Concat(ofSystem.Where(s => s.Name.StartsWith("speech", StringComparison.Ordinal))).Where(IsOwn).Select(s => (s, s.Read(preferences)))];
        _themeOfDesktop = ThemeOf(preferences);
    }

    internal IEnumerable<NamedSetting<Preferences>> Own => _own.Select(o => o.Setting);

    private static bool IsOwn(NamedSetting<Preferences> setting) => !Shared.Contains(setting.Name) && !Needs.OnlyWithWindows(setting.Name)
        && (Sections.Contains(setting.Section) || Names.Contains(setting.Name) || setting.Name.StartsWith("speech", StringComparison.Ordinal));

    /// <summary>Uses what the terminal has, and remembers what the desktop has.</summary>
    /// <param name="ofSystem">Those that only this system has.</param>
    public static TerminalPreferences Use(Preferences preferences, IEnumerable<NamedSetting<Preferences>> ofSystem)
    {
        var its = new TerminalPreferences(preferences, ofSystem);
        if (preferences.OfSystem.TryGetValue(Theme, out var theme))
        {
            UseTheme(preferences, theme);
        }

        foreach (var setting in its.Own)
        {
            if (preferences.OfSystem.TryGetValue(Prefix + setting.Name, out var value))
            {
                // One that isn't known anymore stays as the desktop has it.
                _ = setting.Write(preferences, value);
            }
        }

        return its;
    }

    /// <summary>For the file: the desktop has its own again, and what the terminal has is beside it.</summary>
    public void Separate(Preferences saved)
    {
        // All are read before any is written, since some change others.
        var values = _own.Select(o => o.Setting.Read(saved)).ToList();
        Keep(saved, Theme, ThemeOf(saved), _themeOfDesktop);
        UseTheme(saved, _themeOfDesktop);
        foreach (var ((setting, ofDesktop), value) in _own.Zip(values))
        {
            _ = setting.Write(saved, ofDesktop);
            Keep(saved, Prefix + setting.Name, value, ofDesktop);
        }
    }

    private static void Keep(Preferences saved, string key, string value, string ofDesktop)
    {
        if (value != ofDesktop || saved.OfSystem.ContainsKey(key))
        {
            saved.OfSystem[key] = value;
        }
    }

    /// <summary>The whole theme, as in the settings, since its file can go away. Empty is the usual colors.</summary>
    private static string ThemeOf(Preferences preferences) => preferences.ColorTheme is { } theme ? JsonSerializer.Serialize(theme, SettingsJson.Default.ColorTheme) : "";

    private static void UseTheme(Preferences preferences, string theme)
    {
        try
        {
            preferences.ColorTheme = theme.Length == 0 ? null : JsonSerializer.Deserialize(theme, SettingsJson.Default.ColorTheme);
        }
        catch (JsonException)
        {
            // Changed by hand. The one of the desktop will do.
        }
    }
}
