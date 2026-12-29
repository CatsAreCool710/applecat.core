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
using System.Globalization;

namespace AppleCat.Core.Extensions;

/// <summary>What a setting of a script or plugin is changed with.</summary>
public enum ExtensionSettingKind
{
    Text,

    /// <summary>A text that can have several lines.</summary>
    Lines,

    /// <summary>It is "on" or "off".</summary>
    Switch,

    /// <summary>One of <see cref="ExtensionSetting.Choices"/>.</summary>
    Choice,

    /// <summary>A whole number from <see cref="ExtensionSetting.Least"/> to <see cref="ExtensionSetting.Most"/>.</summary>
    Number,

    /// <summary>A password or key. It is kept as the user's own passwords are, and shown nowhere.</summary>
    Secret,
}

/// <summary>
/// A setting of a script or plugin. It is on a page of the extension's own in the settings, and
/// /set has it as the extension's name, a dot and <paramref name="Name"/>.
/// </summary>
/// <param name="Label">What it is called in the settings.</param>
/// <param name="Usual">The value it has until the user changes it.</param>
public sealed record ExtensionSetting(string Name, string Label, string Usual = "")
{
    public ExtensionSettingKind Kind { get; init; }

    /// <summary>The values that it can have.</summary>
    public ImmutableArray<string> Choices { get; init; } = [];

    /// <summary>What the choices are called in the settings, in the same order. Without them it is the values themselves.</summary>
    public ImmutableArray<string> ChoiceLabels { get; init; } = [];

    public int Least { get; init; }

    public int Most { get; init; } = int.MaxValue;

    /// <summary>The tab that it is on, for an extension with many settings.</summary>
    public string Tab { get; init; } = "";

    /// <summary>It is a text with variables such as $N in it. The settings show what it comes to, and list the variables.</summary>
    public bool HasVariables { get; init; }

    /// <summary>Texts to choose from, each with what it is called. Choosing one fills it in, and it can still be changed.</summary>
    public ImmutableArray<(string Name, string Value)> Presets { get; init; } = [];

    /// <summary>What is wrong with a value, or null.</summary>
    public Func<string, string?>? WhyNot { get; init; }

    /// <summary>The lines of a setting that has several, without those that are empty.</summary>
    internal static List<string> LinesOf(string value) => [.. value.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    /// <summary>The same as it is typed after a command, with ; between them.</summary>
    internal static string OnOneLine(string value) => string.Join("; ", LinesOf(value).Select(l => l.Replace(";", "\\;", StringComparison.Ordinal)));

    /// <summary>What was typed after a command, as it is kept.</summary>
    internal string Typed(string value) => Kind != ExtensionSettingKind.Lines ? value
        : string.Join('\n', LinesOf(value.Replace("\\;", "\u0001", StringComparison.Ordinal).Replace(';', '\n').Replace('\u0001', ';')));

    /// <summary>The least and most of a number.</summary>
    internal (int Least, int Most)? Range => Kind == ExtensionSettingKind.Number ? (Least, Most) : null;

    /// <summary>The value as it is kept, or what is wrong with it.</summary>
    internal (string Value, string? Problem) Take(string value)
    {
        if (Kind == ExtensionSettingKind.Number)
        {
            return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) && number >= Least && number <= Most
                ? (number.ToString(CultureInfo.InvariantCulture), WhyNot?.Invoke(value))
                : (value, Most == int.MaxValue ? $"a number from {Least}" : $"a number from {Least} to {Most}");
        }

        ImmutableArray<string> all = Kind == ExtensionSettingKind.Switch ? ["on", "off"] : Kind == ExtensionSettingKind.Choice ? Choices : [];
        return all.IsEmpty ? (value, WhyNot?.Invoke(value))
            : all.FirstOrDefault(c => c.Equals(value, StringComparison.OrdinalIgnoreCase)) is { } known ? (known, WhyNot?.Invoke(known))
            : (value, "one of " + string.Join(", ", all));
    }
}
