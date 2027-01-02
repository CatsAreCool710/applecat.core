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

/// <summary>
/// One of the versions of AppleCat, to write about its commands and settings without running it, as
/// the website does for all of them.
/// </summary>
public sealed class ClientVersion
{
    private readonly string _system;
    private readonly ClientAbility[] _lacks;

    private ClientVersion(string system, bool isTerminal, params ClientAbility[] lacks) => (_system, IsTerminal, _lacks) = (system, isTerminal, lacks);

    public static ClientVersion Windows { get; } = new("windows", isTerminal: false);

    public static ClientVersion Mac { get; } = new("mac", isTerminal: false);

    /// <summary>The one for the desktop. The package manager updates it.</summary>
    public static ClientVersion Linux { get; } = new("linux", isTerminal: false, ClientAbility.Updates);

    public static ClientVersion Terminal { get; } = new("linux", isTerminal: true, Enum.GetValues<ClientAbility>());

    /// <summary>The one for the terminal of a Mac.</summary>
    public static ClientVersion MacTerminal { get; } = new("mac", isTerminal: true, Enum.GetValues<ClientAbility>());

    public bool IsTerminal { get; }

    public bool IsMac => _system == "mac";

    /// <summary>The settings of the program that this version has, by the names they have there.</summary>
    public ImmutableArray<NamedSetting<Preferences>> Settings => Of(() => Needs.In(Can, Options.ToWriteAbout(_system == "windows")));

    public ImmutableArray<NamedSetting<NetworkConfig>> NetworkSettings => Of(() => Needs.In(Can, Options.Network));

    /// <summary>What one buffer can have of its own.</summary>
    public ImmutableArray<NamedSetting<Conversation>> BufferSettings => Of(() => Needs.In(Can, Options.Here));

    /// <summary>The help with every command that this version has.</summary>
    internal ImmutableArray<HelpCategory> Help => Of(() => Core.Help.Offered(IsTerminal, Can));

    /// <summary>What /help says about each setting besides what it is, by the command that changes it and its name.</summary>
    internal IReadOnlyDictionary<(string Command, string Name), IReadOnlyList<string>> SettingDetails => Of(() =>
    {
        var of = (IsTerminal ? "terminal" : "desktop", _system);
        var all = new Dictionary<(string, string), IReadOnlyList<string>>();
        void Add<T>(string command, IEnumerable<NamedSetting<T>> settings, T? usual) where T : class
        {
            foreach (var setting in settings)
            {
                all[(command, setting.Name)] = SettingHelp.WithExamples(setting, command, of);
                if (usual is not null && !setting.IsSecret && setting.Read(usual) is { Length: > 0 } came)
                {
                    var first = setting.Name == "update_channel" ? "the kind of build you installed" : came;
                    all[(command, setting.Name)] = [.. all[(command, setting.Name)], $"It comes as {first}"];
                }
            }
        }

        Add("/set", Needs.In(Can, Options.ToWriteAbout(_system == "windows")), new Preferences());
        Add("/network set", Needs.In(Can, Options.Network), new NetworkConfig());
        Add("/chanset", Needs.In(Can, Options.Here), null);
        return all;
    });

    /// <summary>What is written about a section of the settings, with examples and what else to read.</summary>
    internal HelpSection? Subject(string subject) => Of(() => SettingHelp.WrittenSubject(subject, (IsTerminal ? "terminal" : "desktop", _system)));

    /// <summary>What else to read about each setting that /set changes, by its name.</summary>
    internal IReadOnlyDictionary<string, ImmutableArray<string>> SeeAlso => Of(() =>
        Needs.In(Can, Options.ToWriteAbout(_system == "windows")).ToDictionary(s => s.Name, s => SettingHelp.SeeAlsoOf(s, "/set", (IsTerminal ? "terminal" : "desktop", _system))));

    /// <summary>What is written about a setting that only one system has, by its name.</summary>
    internal HelpSection? OwnSetting(string name) => Of(() => SettingHelp.WrittenSetting(name, (IsTerminal ? "terminal" : "desktop", _system)));

    /// <summary>Whether this version has the command or setting at all.</summary>
    internal bool Has(string name) => Of(() => Needs.WhyNot(Can, name) is null);

    private bool Can(ClientAbility ability) => !_lacks.Contains(ability);

    /// <summary>Has something read as if this were the system it is for.</summary>
    private T Of<T>(Func<T> read)
    {
        var (isWindows, isMac, isLinux, isInTerminal) = (Needs.IsWindows, Needs.IsMac, Needs.IsLinux, Shortcuts.ReadsInTerminal);
        try
        {
            (Needs.IsWindows, Needs.IsMac, Needs.IsLinux) = (() => _system == "windows", () => _system == "mac", () => _system == "linux");
            Shortcuts.ReadsInTerminal = IsTerminal;
            return read();
        }
        finally
        {
            (Needs.IsWindows, Needs.IsMac, Needs.IsLinux, Shortcuts.ReadsInTerminal) = (isWindows, isMac, isLinux, isInTerminal);
        }
    }
}
