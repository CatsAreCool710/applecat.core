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
/// What a setting is called and how it is explained where the usual words don't fit, such as on a
/// Mac, which has a Dock and no taskbar. The usual name goes on working there, but isn't listed.
/// </summary>
internal static class SettingWords
{
    private const string Linux = "linux";
    private const string Mac = "mac";

    /// <param name="Name">What it is called there, or null for the usual name.</param>
    private sealed record Other(string Setting, string System, string? Name, string About);

    private static readonly Other[] All =
    [
        new("taskbar_count", Linux, null, "The program's icon in the dock or panel shows how many mentions and private messages wait"),
        new("flash_taskbar", Linux, null, "The program's icon in the dock or panel asks for attention"),
        new("taskbar_count", Mac, "dock_count", "The program's icon in the Dock shows how many mentions and private messages wait"),
        new("flash_taskbar", Mac, "dock_bounce", "The program's icon in the Dock bounces"),
        new("speech_fallback_voice", Linux, null, "Speaks with the fallback voice, which is that of Speech Dispatcher, when no screen reader is running"),
        new("speech_fallback_voice", Mac, null, "Speaks with the fallback voice, one of the Mac's own, when VoiceOver isn't running"),
        new("voice", Linux, null, "Which voice of Speech Dispatcher the fallback voice is, or nothing for the usual one"),
        new("voice", Mac, null, "Which of the Mac's voices the fallback voice is, or nothing for the usual one"),
    ];

    /// <summary>The settings that have another name on a system, with that name.</summary>
    internal static IEnumerable<(string Name, string Here)> Renamed(string system) => All.Where(o => o.System == system && o.Name is not null).Select(o => (o.Setting, o.Name!));

    /// <summary>Every name that a setting has only on some systems.</summary>
    internal static IEnumerable<string> Names => All.Select(o => o.Name).OfType<string>();

    internal static IEnumerable<string> Settings => All.Select(o => o.Setting);

    /// <summary>What is said in another way where there are no windows.</summary>
    private static readonly FrozenDictionary<string, string> Terminal = new Dictionary<string, string>
    {
        ["timestamp_list"] = "Where the time is in a line that you read with Alt+Up and Alt+Down",
        ["timestamp_skip_answers"] = "Shows and reads what commands answer, such as /help and /names, without the time",
        ["autofocus_query"] = "Goes to a private chat that opens because someone writes to you, or because you use /msg. Not while something is in the line you type in",
        ["activity_colors"] = "Colors for buffers with new messages, private messages and mentions, in the status bar and the list of buffers",
    }.ToFrozenDictionary();

    internal static IEnumerable<string> InTerminalNames => Terminal.Keys;

    /// <summary>A setting as it is in a terminal, where what is on the screen is also what gets read.</summary>
    internal static NamedSetting<T> InTerminal<T>(NamedSetting<T> setting) =>
        setting is NamedSetting<Preferences> { Name: "timestamps" } ? (NamedSetting<T>)(object)Options.TerminalTimestamps
        : typeof(T) == typeof(Preferences) && Terminal.TryGetValue(setting.Name, out var about) ? setting with { About = about } : setting;

    /// <summary>A setting as this system calls it. Done twice, it stays the same.</summary>
    internal static NamedSetting<T> Here<T>(NamedSetting<T> setting)
    {
        var system = Needs.IsMac() ? Mac : Needs.IsLinux() ? Linux : "";

        // The site builds the help for all systems on one machine.
        if ((setting.Name is "keys_conversations" or "keys_more_buffers" or "keys_messages" or "keys_messages_other")
            && setting.Choices.Contains(Options.NameOf(NumberKeys.CtrlAlt)) != (system == Mac))
        {
            setting = setting with { Choices = Options.NumberKeyChoices(system == Mac) };
        }

        var other = Array.Find(All, o => o.Setting == setting.Name && o.System == system);
        var about = Help.KeysOf(other?.About ?? setting.About, system);
        if (system == Mac && setting.Name is "send_on_enter" or "suggestion_enter" or "fold_messages" or "nick_click")
        {
            about = about.Replace("Enter", "Return", StringComparison.Ordinal);
        }

        if (other?.Name is not { } name)
        {
            return about == setting.About ? setting : setting with { About = about };
        }

        return setting with
        {
            Name = name,
            About = about,
            OldNames = setting.OldNames.Add(setting.Name),
            Write = (on, value) => setting.Write(on, value)?.Replace(setting.Name, name, StringComparison.Ordinal),
        };
    }
}
