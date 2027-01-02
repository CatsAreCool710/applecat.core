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

namespace AppleCat.Core;

/// <summary>Something to type, and what it does.</summary>
public sealed record HelpExample(string Text, string About);

/// <summary>What there is to know about a command, or a topic that is about several.</summary>
/// <param name="Name">What to type after /help.</param>
/// <param name="Title">The same for a command, and for a topic its heading.</param>
public sealed record HelpSection(string Name, string Title, ImmutableArray<string> Paragraphs, ImmutableArray<HelpExample> Examples)
{
    /// <summary>The command it is about, or null for a topic.</summary>
    public Command? Command { get; init; }

    /// <summary>Other commands and topics that help here, by what to type after /help.</summary>
    public ImmutableArray<string> SeeAlso { get; init; } = [];
}

/// <summary>Commands that belong together.</summary>
public sealed record HelpCategory(string Name, ImmutableArray<string> Paragraphs, ImmutableArray<HelpSection> Sections);

/// <summary>
/// The help for every command, by category, and for topics. It is written in Data/help.md. What is only
/// for some programs or systems is in braces there, such as {desktop: Settings has it too.} or
/// {linux mac:a signal}, and only they show it: desktop and terminal, windows, linux and mac.
/// </summary>
public static partial class Help
{
    private const string Topics = "Topics";

    [GeneratedRegex("`([^`]+)`")]
    internal static partial Regex InlineCode();

    internal static string Plain(string text) => InlineCode().Replace(text, "$1");

    /// <summary>For a program with windows, on this system.</summary>
    public static ImmutableArray<HelpCategory> Categories => For(isTerminal: false);

    private static readonly ConcurrentDictionary<(string Program, string System), ImmutableArray<HelpCategory>> _read = [];

    private static ImmutableArray<HelpCategory> For(bool isTerminal) =>
        _read.GetOrAdd(Here(isTerminal), static of => Read("help.md", of.Program, of.System));

    private static string ThisSystem => Needs.IsWindows() ? "windows" : Needs.IsMac() ? "mac" : "linux";

    internal static bool IsTerminal(ChatApp? app) => app is { Kind: ClientKind.Cli } || (app?.Client is { } client && !client.Can(ClientAbility.Windows));

    /// <summary>Which program and system texts are for.</summary>
    internal static (string Program, string System) Here(ChatApp? app) => Here(IsTerminal(app));

    internal static (string Program, string System) Here(bool isTerminal) => (isTerminal ? "terminal" : "desktop", ThisSystem);

    /// <summary>Before there is an interface, nothing is known to be missing.</summary>
    private static ImmutableArray<HelpCategory> For(ChatApp? app) => For(IsTerminal(app));

    /// <summary>The help without what makes no sense in this program.</summary>
    public static ImmutableArray<HelpCategory> Offered(ChatApp app) => [.. Offered(For(app), app.Client is { } client ? client.Can : null), SettingHelp.Category(app)];

    internal static ImmutableArray<HelpCategory> Offered(bool isTerminal, Func<ClientAbility, bool> can) => Offered(For(isTerminal), can);

    private static ImmutableArray<HelpCategory> Offered(ImmutableArray<HelpCategory> all, Func<ClientAbility, bool>? can) =>
        [.. all.Select(c => c with
        {
            Sections = [.. c.Sections.Where(s => s.Command is null || Needs.WhyNot(can, s.Name) is null)
                .Select(s => s with { SeeAlso = [.. s.SeeAlso.Where(o => Needs.WhyNot(can, o) is null)] })],
        })];

    /// <summary>The topics that aren't about a single command.</summary>
    public static ImmutableArray<HelpSection> AllTopics => [.. Categories.Where(c => c.Name == Topics).SelectMany(c => c.Sections)];

    /// <summary>What there is about a command, or null.</summary>
    /// <param name="app">The program that shows it, or null for one with windows.</param>
    public static HelpSection? For(Command command, ChatApp? app = null) =>
        For(app).Where(c => c.Name != Topics).SelectMany(c => c.Sections).FirstOrDefault(s => s.Command == command);

    public static HelpSection? Topic(string name, ChatApp? app = null) =>
        TopicsOf(app).FirstOrDefault(t => t.Name.Equals(_otherNames.GetValueOrDefault(name, name), StringComparison.OrdinalIgnoreCase));

    /// <summary>The topics of a program. Some are only about the terminal.</summary>
    internal static IEnumerable<HelpSection> TopicsOf(ChatApp? app) => For(app).Where(c => c.Name == Topics).SelectMany(c => c.Sections);

    /// <summary>What else a topic may be asked for by.</summary>
    private static readonly Dictionary<string, string> _otherNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["screenreaders"] = "screen_readers",
        ["screenreader"] = "screen_readers",
        ["accessibility"] = "screen_readers",
        ["pagers"] = "pager",
    };

    /// <summary>What is only for some, such as {desktop: Settings has it too.} It can have the name of a variable within.</summary>
    [GeneratedRegex(@"\{(?<who>(?:desktop|terminal|windows|linux|mac)(?: (?:desktop|terminal|windows|linux|mac))*):(?<text>(?:[^{}]|\{[^{}]*\})*)\}")]
    private static partial Regex Marks();

    /// <summary>The text as this program shows it on this system, with its paths and the names of its keys.</summary>
    internal static string Fitting(string text, string program, string system)
    {
        // One can have others within.
        string Marked(string text) => Marks().Replace(text, m => m.Groups["who"].Value.Split(' ') is var who && (who.Contains(program) || who.Contains(system)) ? Marked(m.Groups["text"].Value) : "");
        text = Marked(text);
        text = text.Replace("{more_buffers}", system == "mac" && program != "terminal" ? "Ctrl+Alt+1 to Ctrl+Alt+0" : "Alt+Shift+1 to Alt+Shift+0", StringComparison.Ordinal);
        if (system == "windows")
        {
            return text;
        }

        text = Paths().Replace(text, m => (system == "mac" ? "/Users/ann/" : "/home/ann/") + m.Groups[1].Value.Replace('\\', '/'));
        return KeysOf(text, system);
    }

    /// <summary>A text with the names that keys have on a system.</summary>
    internal static string KeysOf(string text, string system) => system == "mac" ? Shortcuts.OnMac(text) : text;

    /// <param name="names">Names that are others on this system, with what they are here.</param>
    internal static ImmutableArray<HelpCategory> Read(string file, string program, string system, IEnumerable<(string Name, string Here)>? names = null)
    {
        using var reader = new StreamReader(typeof(Help).Assembly.GetManifestResourceStream(file)!);
        var text = Fitting(reader.ReadToEnd().ReplaceLineEndings("\n"), program, system);
        foreach (var (name, here) in names ?? [])
        {
            text = Regex.Replace(text, $@"\b{Regex.Escape(name)}\b", here);
        }

        var categories = ImmutableArray.CreateBuilder<HelpCategory>();
        foreach (var part in ("\n" + text).Split("\n# ", StringSplitOptions.RemoveEmptyEntries))
        {
            var sections = part.Split("\n## ");
            var (name, intro, _, _) = Take(sections[0]);
            categories.Add(new HelpCategory(name, intro, [.. sections.Skip(1).Select(s => Section(s, name == Topics))]));
        }

        return categories.DrainToImmutable();
    }

    internal static HelpSection Section(string text, bool isTopic)
    {
        var (head, paragraphs, examples, others) = Take(text);
        var colon = head.IndexOf(": ", StringComparison.Ordinal);
        var (name, title) = colon < 0 ? (head, head) : (head[..colon], head[(colon + 2)..]);
        return new HelpSection(name, title, paragraphs, examples)
        {
            Command = isTopic ? null : Commands.All.FirstOrDefault(c => c.Name == name),
            SeeAlso = others,
        };
    }

    /// <summary>A path as Windows has it, with what goes under someone's own folder elsewhere.</summary>
    [GeneratedRegex(@"\b[A-Z]:\\(?:Users\\ann\\)?([^\s`]+)")]
    private static partial Regex Paths();

    private static (string Head, ImmutableArray<string> Paragraphs, ImmutableArray<HelpExample> Examples, ImmutableArray<string> SeeAlso) Take(string text)
    {
        var lines = text.Split('\n', StringSplitOptions.TrimEntries);
        var paragraphs = ImmutableArray.CreateBuilder<string>();
        var examples = ImmutableArray.CreateBuilder<HelpExample>();
        ImmutableArray<string> others = [];
        foreach (var line in lines.Skip(1).Where(l => l.Length > 0))
        {
            var end = line.IndexOf("`: ", StringComparison.Ordinal);
            if (line.StartsWith("- `", StringComparison.Ordinal) && end > 0)
            {
                examples.Add(new HelpExample(line[3..end], line[(end + 3)..]));
            }
            else if (line.StartsWith("See: ", StringComparison.Ordinal))
            {
                others = [.. line[5..].Split(", ")];
            }
            else if (line == "{levels}")
            {
                // Written from the levels there are, so that none is missing.
                paragraphs.AddRange([.. LevelText.Each, Levels.NoAct, Levels.NoHilight, Levels.NoSpeech], l => $"{LevelText.Name(l)}: {LevelText.About(l)}");
            }
            else
            {
                paragraphs.Add(line);
            }
        }

        return (lines[0], paragraphs.DrainToImmutable(), examples.DrainToImmutable(), others);
    }

    private static void AddRange(this ImmutableArray<string>.Builder to, IEnumerable<Levels> levels, Func<Levels, string> write)
    {
        foreach (var level in levels)
        {
            to.Add(write(level));
        }
    }
}
