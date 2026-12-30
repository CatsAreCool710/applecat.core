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

using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Text.RegularExpressions;
using AppleCat.Core.Extensions;

namespace AppleCat.Core;

/// <summary>
/// The help for every setting, and for subjects such as timestamps, which are the sections of the
/// settings. What values a setting takes, what it is and how it came is known from the setting.
/// Data/settings.md has what there is to say beyond that, and marks what is only for some programs
/// and systems as the help for commands does.
/// </summary>
public static partial class SettingHelp
{
    /// <summary>More settings than this that begin alike, such as the sound of each event, are told of as one.</summary>
    private const int MostAlike = 8;

    private sealed record Texts(ImmutableDictionary<string, HelpSection> Subjects, ImmutableDictionary<string, HelpSection> Settings);

    private static readonly ConcurrentDictionary<(string Program, string System), Texts> _read = [];

    /// <summary>Other words that people may type for a subject.</summary>
    private static readonly Dictionary<string, string> _otherWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["clock"] = "timestamps",
        ["sound"] = "sounds",
        ["theme"] = "colors",
        ["themes"] = "colors",
        ["color"] = "colors",
        ["colour"] = "colors",
        ["colours"] = "colors",
        ["tts"] = "voice",
        ["fallback_voice"] = "voice",
        ["speech_format"] = "speech_formats",
        ["dnd"] = "do_not_disturb",
        ["highlight"] = "mentions",
        ["highlights"] = "mentions",
        ["logging"] = "logs",
        ["log"] = "logs",
        ["previews"] = "link_previews",
        ["pictures"] = "link_previews",
        ["private_chats"] = "queries",
        ["query"] = "queries",
        ["font"] = "text_sizes",
        ["fonts"] = "text_sizes",
        ["size"] = "text_sizes",
        ["layout"] = "message_list",
        ["emoji"] = "suggestions",
        ["completion"] = "suggestions",
        ["tab"] = "suggestions",
        ["paste"] = "pastes",
        ["flood"] = "auto_ignore",
        ["upload"] = "uploads",
        ["update"] = "updates",
        ["filter"] = "filters",
        ["join"] = "joining",
        ["server"] = "connection",
        ["bouncer"] = "bouncers",
        ["ctcpreplies"] = "messages",
        ["ignore"] = "auto_ignore",
        ["exec"] = "programs",
        ["nicks"] = "nick_list",
        ["names"] = "nick_list",
        ["otr"] = "encryption",
        ["fish"] = "encryption",
    };

    /// <summary>Everything that is written, for one program and system.</summary>
    private static Texts Written(ChatApp? app) => Written(Help.Here(app));

    private static Texts Written((string Program, string System) of) => _read.GetOrAdd(of, static of =>
    {
        var categories = Help.Read("settings.md", of.Program, of.System, SettingWords.Renamed(of.System));
        ImmutableDictionary<string, HelpSection> Of(string category) =>
            categories.First(c => c.Name == category).Sections.ToImmutableDictionary(s => s.Name, s => s with { Paragraphs = [.. s.Paragraphs.Select(p => (p.StartsWith("- ", StringComparison.Ordinal) ? p[2..] : p).Replace("`", "", StringComparison.Ordinal))] });
        return new Texts(Of("Subjects"), Of("Settings"));
    });

    /// <summary>The names that something is written for, for finding those that no longer exist.</summary>
    internal static (IEnumerable<string> Subjects, IEnumerable<string> Settings) WrittenNames(string program, string system) =>
        Written((program, system)) is var texts ? (texts.Subjects.Keys, texts.Settings.Keys) : default;

    /// <summary>
    /// What is written about a setting: for this command alone where it means something else there,
    /// or for its name, or else about all that begin as it does, such as sound.*.
    /// </summary>
    private static HelpSection? WrittenAbout<T>(Texts texts, NamedSetting<T> setting, string command) =>
        setting.Owner is { } owner ? ExtensionHelp.OfSetting(owner.Extension, owner.Setting)
        : texts.Settings.GetValueOrDefault($"{command} {setting.Name}") ?? setting.OldNames.Prepend(setting.Name).Select(n => texts.Settings.GetValueOrDefault(n)).FirstOrDefault(s => s is not null)
        ?? texts.Settings.Where(s => s.Key[^1] == '*' && setting.Name.StartsWith(s.Key[..^1], StringComparison.Ordinal)).OrderByDescending(s => s.Key.Length).Select(s => s.Value).FirstOrDefault();

    // ---- For the tests: everything that is written, whatever setting it is for.

    internal static IEnumerable<string> OtherWords => _otherWords.Values;

    internal static (IReadOnlyList<string> Paragraphs, IReadOnlyList<HelpExample> Examples) WrittenFor<T>(NamedSetting<T> setting, string command, (string Program, string System) of) =>
        WrittenAbout(Written(of), setting, command) is { } written ? (written.Paragraphs, written.Examples) : ([], []);

    internal static IEnumerable<HelpExample> AllExamples(ChatApp app) => All(Written(app)).SelectMany(s => s.Examples);

    internal static IEnumerable<string> AllSeeAlso(ChatApp app) => All(Written(app)).SelectMany(s => s.SeeAlso);

    internal static IEnumerable<string> AllText((string Program, string System) of) =>
        All(Written(of)).SelectMany(s => s.Paragraphs.Concat(s.Examples.Select(e => $"{e.Text}: {e.About}")));

    private static IEnumerable<HelpSection> All(Texts texts) => texts.Subjects.Values.Concat(texts.Settings.Values);

    /// <summary>What it can be.</summary>
    /// <param name="command">What changes it, such as /set.</param>
    internal static string Values<T>(NamedSetting<T> setting, string command) =>
        setting.IsSecret ? "A password or key. It isn't shown"
        : setting.IsSwitch || setting.Choices is ["on", "off"] ? "On or off"
        : setting.Choices is ["on", "off", "default"] ? "On, off or default, which is as in the settings"
        : setting.Range is var (least, most) ? most == int.MaxValue ? $"A number from {least}" : $"A number from {least} to {most}"
        : setting.TakesLevels ? $"One or more levels, such as MSGS or JOINS. /help levels tells what they are. {command} -add {setting.Name} and -remove change single ones"
        : setting.Entries is not null ? $"A list. {command} -add {setting.Name} adds something to it, and -remove takes it out"
        : setting.Choices.IsEmpty ? ""
        : setting.IsFixed ? $"One of {Or(setting.Choices)}" : $"Such as {Or(setting.Choices)}";

    private static string Or(ImmutableArray<string> all) => all.Length == 1 ? all[0] : $"{string.Join(", ", all[..^1])} or {all[^1]}";

    /// <summary>What there is to say about a setting besides how it is now: for a list, or a page.</summary>
    internal static IEnumerable<string> Details<T>(NamedSetting<T> setting, string command, (string Program, string System) of) =>
        [Values(setting, command), .. WrittenAbout(Written(of), setting, command)?.Paragraphs ?? [],
            .. setting.Owner is { } owner ? ExtensionHelp.Details(owner.Extension, owner.Setting, command) : []];

    /// <summary>The same with the examples.</summary>
    internal static IReadOnlyList<string> WithExamples<T>(NamedSetting<T> setting, string command, (string Program, string System) of) =>
        [.. Details(setting, command, of).Where(d => d.Length > 0), .. (WrittenAbout(Written(of), setting, command)?.Examples ?? []).Select(e => $"{e.Text}: {e.About}")];

    internal static ImmutableArray<string> AboutSubject(string subject, (string Program, string System) of) => Written(of).Subjects.GetValueOrDefault(subject)?.Paragraphs ?? [];

    private static List<string> Describe<T>(ChatApp app, NamedSetting<T> setting, T? on, T usual, string command) where T : class
    {
        var written = WrittenAbout(Written(app), setting, command);
        var lines = new List<string> { $"{setting.Name}: {Help.Plain(setting.About)}" };
        lines.AddRange(Details(setting, command, Help.Here(app)).Select(Help.Plain));
        if (on is not null && !setting.IsSecret)
        {
            var (now, came) = (Commands.Shown(setting, on), setting.Usual ?? (setting.Read(usual) is { Length: > 0 } text ? text : "nothing"));
            lines.Add(now == came ? $"It is {now}, as it came" : on is Conversation || came == "nothing" ? $"It is {now}" : $"It is {now}, and came as {came}");
        }

        if (written is { Examples.Length: > 0 })
        {
            lines.AddRange(written.Examples.Select((e, i) => $"{(i == 0 ? "For example, " : "")}{e.Text}: {Help.Plain(e.About)}"));
        }
        else if (setting.Owner is { Setting: { Presets.IsEmpty: false } offers })
        {
            // One of its texts shows best how such a text is written. A short one, since some have everything.
            var preset = offers.Presets.Where(p => p.Value != offers.Usual && p.Value.Contains('$', StringComparison.Ordinal)).DefaultIfEmpty(offers.Presets[0]).MinBy(p => Math.Abs(p.Value.Length - 40));
            lines.Add($"For example, {command} {setting.Name} {preset.Value}: that is {preset.Name}, one of those texts");
        }
        else if (setting.Owner is { Setting: { Kind: ExtensionSettingKind.Number } number })
        {
            lines.Add($"For example, {command} {setting.Name} {number.Usual}");
        }
        else if (setting.IsSwitch)
        {
            var isOn = on is null ? setting.Read(usual) == "on" : setting.Read(on) == "on";
            lines.Add($"{command} {setting.Name} {(isOn ? "off" : "on")} turns it {(isOn ? "off" : "on")}");
        }
        else if (setting.IsFixed && on is not null && setting.Choices.FirstOrDefault(c => c != setting.Read(on)) is { } other)
        {
            lines.Add($"For example, {command} {setting.Name} {other}");
        }

        return lines;
    }

    private static NamedSetting<T>? Named<T>(IEnumerable<NamedSetting<T>> all, string name) =>
        all.FirstOrDefault(o => o.Name.Equals(name, StringComparison.OrdinalIgnoreCase) || o.OldNames.Contains(name, StringComparer.OrdinalIgnoreCase));

    /// <summary>What there is to say about a setting of the program, a network or a buffer, or null when there is none with that name here.</summary>
    /// <param name="where">Where the user is, for what is set there.</param>
    /// <param name="of">Whose setting it is, "network" or "chanset", or nothing for the first that there is.</param>
    public static IReadOnlyList<string>? For(ChatApp app, string name, Conversation where, string of = "")
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(where);
        var isBuffer = of.Equals("chanset", StringComparison.OrdinalIgnoreCase);
        var program = isBuffer || of.Equals("network", StringComparison.OrdinalIgnoreCase) ? null : Named(Options.Offered(app), name);
        var network = isBuffer ? null : Named(Needs.In(app, Options.Network), name);
        var buffer = Named(Needs.In(app, Options.For(where)), name);
        if (program is null && network is null && buffer is null)
        {
            return null;
        }

        var lines = program is not null ? Describe(app, program, app.Preferences, new Preferences(), "/set")
            : network is not null ? Describe(app, network, where.Network.Config, new NetworkConfig(), "/network set")
            : Describe(app, buffer!, where.IsTalk ? where : null, where, "/chanset");
        if (program is not null && network is not null)
        {
            lines.Add(Options.Overridable.Any(o => o.Name == network.Name || network.OldNames.Contains(o.Name)) ? $"A network can have its own, with /network set {network.Name}"
                : $"/network set {network.Name} is for one network: {network.About}");
        }

        if (buffer is not null && (program is not null || network is not null))
        {
            lines.Add($"/chanset {buffer.Name} is for one buffer: {buffer.About}");
        }

        var others = WrittenAboutAny(app, program, network, buffer)?.SeeAlso ?? [];
        if (program is { Section.Length: > 0 } && SettingSections.AboutOf(program.Section).Length > 0)
        {
            others = [.. others.Append(program.Section).Distinct()];
        }

        if ((program?.Owner ?? buffer?.Owner)?.Extension.Name is { } from)
        {
            others = [.. others.Append(from).Distinct()];
        }

        others = [.. others.Where(o => Needs.WhyNot(app, o) is null)];
        if (!others.IsEmpty)
        {
            lines.Add($"See also /help {string.Join(", ", others.Select(o => ExtensionHelp.Asked(app, o)))}");
        }

        return [.. lines.Where(l => l.Length > 0)];
    }

    /// <summary>The id that a setting has in the page of settings, looked for as <see cref="For"/> does, or null.</summary>
    internal static string? PlaceOf(ChatApp app, string name, Conversation where, string of = "")
    {
        var isBuffer = of.Equals("chanset", StringComparison.OrdinalIgnoreCase);
        var isNetwork = of.Equals("network", StringComparison.OrdinalIgnoreCase);
        return !isBuffer && !isNetwork && Named(Options.Offered(app), name) is { } program ? "set-" + program.Name
            : !isBuffer && Named(Needs.In(app, Options.Network), name) is { } network ? "network-" + network.Name
            : Named(Needs.In(app, Options.For(where)), name) is { } buffer ? "chanset-" + buffer.Name : null;
    }

    private static HelpSection? WrittenAboutAny(ChatApp app, NamedSetting<Preferences>? program, NamedSetting<NetworkConfig>? network, NamedSetting<Conversation>? buffer)
    {
        var texts = Written(app);
        return program is not null ? WrittenAbout(texts, program, "/set") : network is not null ? WrittenAbout(texts, network, "/network set") : WrittenAbout(texts, buffer!, "/chanset");
    }

    /// <summary>The subject that a word is about, or null.</summary>
    internal static string? SubjectOf(ChatApp app, string word)
    {
        word = word.Trim().Replace(' ', '_').Replace('-', '_');
        var there = SettingSections.In(app);
        string? Known(string name) => there.FirstOrDefault(s => s.Equals(name, StringComparison.OrdinalIgnoreCase));
        return word.Length == 0 ? null
            : Known(word) ?? (_otherWords.TryGetValue(word, out var other) ? Known(other) : null) ?? Known(word + "s") ?? (word.EndsWith('s') ? Known(word[..^1]) : null);
    }

    /// <summary>A subject with what is written about it, and its settings as what there is to type.</summary>
    internal static HelpSection Subject(ChatApp app, string subject)
    {
        var written = Written(app).Subjects.GetValueOrDefault(subject);
        var about = SettingSections.AboutOf(subject);
        var settings = Options.Offered(app).Where(o => o.Section == subject).ToList();
        var alike = settings.Where(o => o.Name.Contains('.', StringComparison.Ordinal) && about.Length > 0).GroupBy(o => o.Name[..o.Name.IndexOf('.', StringComparison.Ordinal)]).Where(g => g.Count() > MostAlike).ToDictionary(g => g.Key);
        var examples = ImmutableArray.CreateBuilder<HelpExample>();
        foreach (var setting in settings)
        {
            var start = setting.Name.IndexOf('.', StringComparison.Ordinal) is > 0 and var dot ? setting.Name[..dot] : "";
            if (!alike.TryGetValue(start, out var family))
            {
                examples.Add(new HelpExample(setting.Name, setting.About));
            }
            else if (family.First() == setting)
            {
                examples.Add(new HelpExample(start + ".NAME", $"There are {family.Count()} of them, such as {setting.Name}. {setting.About}. /set {start}. lists them all"));
            }
        }

        // Such as sound_flood with sounds, and the subject that this one is a part of.
        var first = subject.Split('_')[0].TrimEnd('s');
        var near = SettingSections.In(app).Where(s => s != subject && about.Length > 0 && s.Split('_')[0].TrimEnd('s') == first);
        return new HelpSection(subject, about.Length > 0 ? $"{subject}: {about}" : $"The settings of {subject}", written?.Paragraphs ?? [], examples.DrainToImmutable())
        {
            SeeAlso = [.. (written?.SeeAlso ?? []).Concat(near).Distinct().Where(o => Needs.WhyNot(app, o) is null)],
        };
    }

    /// <summary>All subjects, for the window with the help.</summary>
    internal static HelpCategory Category(ChatApp app) => new("Settings by subject",
        ["/help and the name of a subject or a setting tells about it, such as /help timestamps. /set NAME VALUE changes a setting."],
        [.. SettingSections.In(app).Select(s => Subject(app, s))]);

    /// <summary>What to offer after /help besides commands: the subjects and the settings.</summary>
    internal static IEnumerable<string> Names(ChatApp app) => SettingSections.In(app).Concat(Options.Offered(app).Select(o => o.Name));

    /// <summary>Commands, subjects and settings with a word in their name or in what they do, the names first.</summary>
    internal static IReadOnlyList<string> Find(ChatApp app, string word)
    {
        var all = Commands.Names(app).Select(n => (Name: n, About: Commands.Find(app, n)?.About ?? ""))
            .Concat(SettingSections.In(app).Select(s => (Name: s, About: SettingSections.AboutOf(s))))
            .Concat(Options.Offered(app).Select(o => (o.Name, o.About))).DistinctBy(o => o.Name).ToList();
        var inName = all.Where(o => o.Name.Contains(word, StringComparison.OrdinalIgnoreCase));
        return [.. inName.Concat(all.Where(o => Regex.IsMatch(o.About, $@"\b{Regex.Escape(word)}", RegexOptions.IgnoreCase))).Select(o => o.Name).Distinct()];
    }
}
