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

using System.Text;
using AppleCat.Core;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace AppleCat.Site;

/// <summary>One page of the guides.</summary>
/// <param name="Name">Its name in links.</param>
/// <param name="Body">What is under the heading of the page, given how a link to another page is written.</param>
internal sealed record Guide(string Name, string Title, bool IsReference, Func<Func<string, string>, string> Body)
{
    private const string Web = ".web.md";
    private const string Repository = "https://github.com/CatsAreCool710/";
    private static readonly MarkdownPipeline _pipeline = new MarkdownPipelineBuilder().UseAutoIdentifiers().UsePipeTables().DisableHtml().Build();

    /// <summary>
    /// The guides that are written by hand, in the order of their file names, and those that the program
    /// knows itself. One in a file that ends in .web.md is about other systems, so it is only for the web.
    /// </summary>
    public static List<Guide> ReadAll(string folder, string scripting, bool isForWeb)
    {
        var all = Directory.GetFiles(folder, "*.md").Where(f => isForWeb || !f.EndsWith(Web, StringComparison.Ordinal)).Order(StringComparer.Ordinal).Select(f => Of(Path.GetFileName(f).Replace(Web, ".md", StringComparison.Ordinal)[..^3].TrimStart("0123456789-".ToCharArray()), f)).ToList();
        all.Add(new Guide("commands", "Commands", true, _ => HelpPage.Commands(null)));
        all.Add(new Guide("settings", "Settings", true, _ => Settings()));
        all.Add(new Guide("variables", "Variables", true, _ => VariablesPage()));
        all.Add(Of("scripting", scripting) with { IsReference = true });

        // A link to nothing is found here and not by whoever follows it.
        foreach (var guide in all)
        {
            guide.Body(name => all.Any(g => g.Name == name) ? name : throw new InvalidDataException($"{guide.Name} has a link to {name}, which isn't there."));
        }

        return all;
    }

    private static Guide Of(string name, string file)
    {
        var text = File.ReadAllText(file);
        if (Markdown.Parse(text, _pipeline) is not [HeadingBlock { Level: 1, Inline.FirstChild: LiteralInline title }, ..])
        {
            throw new InvalidDataException($"{file} doesn't start with a heading.");
        }

        return new Guide(name, title.Content.ToString(), name == "keys", link =>
        {
            // Parsed anew each time, because links are changed in it.
            var page = Markdown.Parse(text, _pipeline);
            page.RemoveAt(0);
            foreach (var one in page.Descendants<LinkInline>().Where(l => l.Url is { Length: > 0 } url && !url.StartsWith('#') && !url.Contains(':', StringComparison.Ordinal)))
            {
                // Between repositories, or to a file that isn't a guide.
                one.Url = one.Url!.StartsWith("../", StringComparison.Ordinal) ? Repository + one.Url.TrimStart('.', '/') : link(one.Url);
            }

            return page.ToHtml(_pipeline);
        });
    }

    private static string Settings()
    {
        static IEnumerable<(string, IEnumerable<(string, string)>)> Sections<T>(string? title, IEnumerable<NamedSetting<T>> settings) => settings
            .GroupBy(s => s.Section).Select(g => (title ?? (g.Key.Length > 0 ? g.Key : "General"),
                g.Select(s => (s.Name, s.About + (s.IsSwitch ? " (on or off)" : s.Choices.Length > 0 ? $" ({string.Join(", ", s.Choices)})" : "")))));
        return HelpPage.Lists(
            "Everything in the Settings window has a name here. /set NAME shows one, /set NAME VALUE changes it, and /set -default NAME puts it back as it was at first.",
            Sections(null, Options.Program)
                .Concat(Sections("For a network, with /network set", Options.Network.Select(s => s with { Section = "" })))
                .Concat(Sections("For a conversation, with /chanset", Options.Here.Select(s => s with { Section = "" }))));
    }

    private static string VariablesPage() => HelpPage.Lists(
        "These are filled in where they are in an alias, a keyboard shortcut's command, a default message, a CTCP reply, a command on connecting, or a script. "
            + "Square brackets leave out a part when its variable is empty. /variables shows what each is now. Plugins and scripts can add more.",
        [("Everywhere", Variables.All.Where(v => !v.NeedsPlace).Select(v => ("$" + v.Name, v.About))),
            ("Not in CTCP replies", Variables.All.Where(v => v.NeedsPlace).Select(v => ("$" + v.Name, v.About))),
            ("In aliases", [("$*", "All that is typed after the alias"), ("$0", "The first word of it, and $1 the second"), ("$1-", "Everything from the second word on")])]);
}
