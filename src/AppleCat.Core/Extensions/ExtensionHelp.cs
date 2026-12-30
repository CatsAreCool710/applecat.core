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

namespace AppleCat.Core.Extensions;

/// <summary>
/// The help of a script or plugin. Its commands, settings, texts to choose from and variables are known
/// from what it added. What it says beyond that is in <see cref="Extension.Help"/>.
/// </summary>
public static class ExtensionHelp
{
    /// <summary>What it wrote, for this program and system: about the whole, and by command and setting.</summary>
    private static (HelpSection Whole, ImmutableArray<HelpSection> Parts) Written(Extension of)
    {
        var (program, system) = Help.Here(of.App);
        var parts = ("\n" + Help.Fitting(of.Help.ReplaceLineEndings("\n"), program, system)).Split("\n## ");
        return (Help.Section("\n" + parts[0], isTopic: true), [.. parts.Skip(1).Select(p => Help.Section(p, isTopic: true))]);
    }

    /// <summary>What it wrote about a command, by its name, or about a setting.</summary>
    private static HelpSection? About(Extension of, string name) =>
        Written(of).Parts.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    internal static HelpSection? OfSetting(Extension of, ExtensionSetting setting) => About(of, setting.Name);

    internal static HelpSection? OfCommand(Extension of, Command command)
    {
        var written = About(of, "/" + command.Name);
        var forms = of.Commands.FirstOrDefault(c => c.Command.Name.Equals(command.Name, StringComparison.OrdinalIgnoreCase))?.Forms ?? [];
        if (forms.IsDefaultOrEmpty)
        {
            return written;
        }

        written ??= Help.Section($"/{command.Name}\n", isTopic: true);
        return written with { Paragraphs = [.. forms.Select(f => $"- {f.Text}: {f.About}"), .. written.Paragraphs] };
    }

    /// <summary>The script or plugin that a command is from, or null for one of AppleCat's.</summary>
    internal static Extension? OwnerOf(ChatApp app, Command command) =>
        app.Extensions.Commands.FirstOrDefault(c => c.Command.Name.Equals(command.Name, StringComparison.OrdinalIgnoreCase)) is { } first
            ? app.Extensions.Loaded.FirstOrDefault(e => e.Commands.Contains(first)) : null;

    /// <summary>What to type after /help for a name. A command comes first, so a plugin or script with the same name needs the word before it.</summary>
    internal static string Asked(ChatApp app, string name) =>
        app.Extensions.Find(name) is { } extension && Commands.Find(app, name) is not null ? $"{(extension.IsPlugin ? "plugin" : "script")} {extension.Name}" : name;

    internal static IEnumerable<string> Lines(HelpSection? section) => section is null ? [] :
        section.Paragraphs.Select(p => (p.StartsWith("- ", StringComparison.Ordinal) ? p[2..] : p).Replace("`", "", StringComparison.Ordinal))
            .Concat(section.Examples.Select((e, i) => $"{(i == 0 ? "For example, " : "")}{e.Text}: {e.About.Replace("`", "", StringComparison.Ordinal)}"));

    /// <summary>Everything about it, for /help and its name.</summary>
    internal static IReadOnlyList<string> Of(Extension of, Conversation? where)
    {
        var info = of.App.Extensions.InfoOf(of.Name, of.IsPlugin);
        var kind = of.IsPlugin ? "plugin" : "script";
        var written = Written(of).Whole;
        var here = (where is null ? of.ConversationSettings : of.SettingsOf(where)).Select(s => (Name: $"{of.Name}.{s.Name}", s.Label)).ToList();
        var texts = of.OwnSettings.Where(s => s.HasVariables).ToList();
        var lines = new List<string> { $"{of.Name}{(info.Version.Length > 0 ? " " + info.Version : "")}, a {kind}{(info.About.Length > 0 ? ": " + info.About.TrimEnd('.') : "")}" };
        lines.AddRange(Lines(written));
        if (of.Commands.Count > 0)
        {
            lines.Add("Its commands. /help and the name of one tells more");
            lines.AddRange(of.Commands.Select(c => $"{$"/{c.Command.Name} {c.Command.Usage}".TrimEnd()}: {c.Command.About}"));
        }

        if (of.OwnSettings.Count > 0)
        {
            lines.Add("Its settings. /help and the name of one tells more, and /set NAME VALUE changes it");
            lines.AddRange(of.OwnSettings.Select(s => $"{of.Name}.{s.Name}: {s.Label}"));
        }

        if (here.Count > 0)
        {
            lines.Add("Its settings for this buffer, which /chanset NAME VALUE changes");
            lines.AddRange(here.Select(s => $"{s.Name}: {s.Label}"));
        }

        if (texts.Count > 0)
        {
            lines.Add($"What it says is up to you, in {Wording.And([.. texts.Select(s => $"{of.Name}.{s.Name}")])}. {Writing}");
            if (texts.Find(t => !t.Presets.IsEmpty) is { } offers)
            {
                lines.Add(Choosing($"/set -preset {of.Name}.{offers.Name}"));
            }
        }

        if (of.Variables.Count > 0)
        {
            lines.Add(Variables(of));
        }

        lines.Add($"/{kind} about {of.Name} tells what else it does and uses");
        if (!written.SeeAlso.IsEmpty)
        {
            lines.Add($"See also /help {string.Join(", ", written.SeeAlso.Select(o => Asked(of.App, o)))}");
        }

        return lines;
    }

    private const string Writing = "Write a text of your own with variables in it, which are filled in, such as $N for your nick. A part in square brackets is left out when its variable is empty, and /me in front makes it an action";

    private static string Choosing(string command) => $"{command} lists texts to choose from, with what each says now, and {command} 2 takes the second";

    private static string Variables(Extension of) =>
        $"Its variables are {string.Join(", ", of.Variables.Select(v => "$" + v.Name))}. In aliases, messages and other places they begin with ${of.VariableSpace}., such as ${of.VariableSpace}.{of.Variables[0].Name}. "
            + $"/variables {of.VariableSpace}. lists them, with what each is now";

    /// <summary>What there is to say about a setting besides what it can be and how it is.</summary>
    internal static IEnumerable<string> Details(Extension of, ExtensionSetting setting, string command) =>
    [
        .. setting.Choices.Zip(setting.ChoiceLabels).Where(c => !c.First.Equals(c.Second, StringComparison.OrdinalIgnoreCase)).Select(c => $"{c.First}: {c.Second}"),
        .. setting.Kind == ExtensionSettingKind.Lines ? (string[])["Write ; between them when you set all of them at once, and \\; for a ; in one"] : [],
        .. setting.HasVariables ? (string[])[Writing] : [],
        .. setting.Presets.IsEmpty ? (string[])[] : [Choosing($"{command} -preset {of.Name}.{setting.Name}")],
        .. setting.HasVariables && of.Variables.Count > 0 ? (string[])[Variables(of)] : [],
    ];

    /// <summary>
    /// What has no help: a command, or a text to type that has none to choose from, without an example, a choice that nothing explains,
    /// and a part about something that it doesn't have.
    /// </summary>
    public static IReadOnlyList<string> Missing(Extension of)
    {
        ArgumentNullException.ThrowIfNull(of);
        var (whole, parts) = Written(of);
        var settings = of.OwnSettings.Concat(of.ConversationSettings).ToList();
        var prefix = of.Name + ".";
        var examples = parts.Prepend(whole).SelectMany(p => p.Examples).Select(e => e.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Where(words => words.Length > 1 && words[0].Equals("/set", StringComparison.OrdinalIgnoreCase))
            .Select(words => words.Skip(1).FirstOrDefault(w => !w.StartsWith('-'))).OfType<string>()
            .Where(name => name.Length > prefix.Length && name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase);
        var known = of.Commands.Select(c => "/" + c.Command.Name).Concat(settings.Select(s => s.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return
        [
            .. of.Commands.Where(c => OfCommand(of, c.Command)?.Examples is not { Length: > 0 }).Select(c => $"The help has no example for /{c.Command.Name}"),
            .. settings.Where(s => s.Kind is ExtensionSettingKind.Text or ExtensionSettingKind.Lines && s.Presets.IsEmpty && !s.Label.Contains("such as", StringComparison.Ordinal)
                && OfSetting(of, s)?.Examples is not { Length: > 0 }).Select(s => $"The help has no example for the setting {s.Name}"),
            .. settings.Where(s => s.Kind == ExtensionSettingKind.Choice).SelectMany(s => s.Choices.Where((c, i) => !(s.ChoiceLabels.Length > i && s.ChoiceLabels[i].Length > 0)
                && OfSetting(of, s)?.Paragraphs.Any(p => p.Contains(c, StringComparison.OrdinalIgnoreCase)) != true).Select(c => $"The help doesn't say what {c} is for the setting {s.Name}")),
            .. examples.Where(name => !settings.Any(s => s.Name.Equals(name[prefix.Length..], StringComparison.OrdinalIgnoreCase)))
                .Select(name => $"The help uses /set {name}, but it has no such setting"),
            .. parts.Where(p => !known.Contains(p.Name)).Select(p => $"The help tells about {p.Name}, which it doesn't have"),
        ];
    }
}
