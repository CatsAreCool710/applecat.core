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

/// <summary>The help for every command, by category, and for topics. It is written in Data/help.md.</summary>
public static partial class Help
{
    private const string Topics = "Topics";

    public static ImmutableArray<HelpCategory> Categories { get; } = Read();

    /// <summary>The help without what makes no sense in this program.</summary>
    public static ImmutableArray<HelpCategory> Offered(ChatApp app) =>
        [.. Categories.Select(c => c with
        {
            Sections = [.. c.Sections.Where(s => s.Command is null || Needs.WhyNot(app, s.Name) is null)
                .Select(s => s with { SeeAlso = [.. s.SeeAlso.Where(o => Needs.WhyNot(app, o) is null)] })],
        })];

    /// <summary>The topics that aren't about a single command.</summary>
    public static ImmutableArray<HelpSection> AllTopics { get; } = [.. Categories.Where(c => c.Name == Topics).SelectMany(c => c.Sections)];

    /// <summary>What there is about a command, or null.</summary>
    public static HelpSection? For(Command command) =>
        Categories.Where(c => c.Name != Topics).SelectMany(c => c.Sections).FirstOrDefault(s => s.Command == command);

    public static HelpSection? Topic(string name) => AllTopics.FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static ImmutableArray<HelpCategory> Read()
    {
        using var file = new StreamReader(typeof(Help).Assembly.GetManifestResourceStream("help.md")!);
        var categories = ImmutableArray.CreateBuilder<HelpCategory>();
        foreach (var part in ("\n" + file.ReadToEnd().ReplaceLineEndings("\n")).Split("\n# ", StringSplitOptions.RemoveEmptyEntries))
        {
            var sections = part.Split("\n## ");
            var (name, intro, _, _) = Take(sections[0]);
            categories.Add(new HelpCategory(name, intro, [.. sections.Skip(1).Select(s => Section(s, name == Topics))]));
        }

        return categories.DrainToImmutable();
    }

    private static HelpSection Section(string text, bool isTopic)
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
    [System.Text.RegularExpressions.GeneratedRegex(@"\b[A-Z]:\\(?:Users\\ann\\)?(\S+)")]
    private static partial System.Text.RegularExpressions.Regex Paths();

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
                examples.Add(new HelpExample(OperatingSystem.IsWindows() ? line[3..end] : Paths().Replace(line[3..end], m => "/home/ann/" + m.Groups[1].Value.Replace('\\', '/')), line[(end + 3)..]));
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
