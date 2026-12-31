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
using System.Net;
using System.Text;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace AppleCat.Core;

/// <summary>
/// Help as a page with headings: a level 2 heading for each category, and a level 3 heading for each
/// command. Every version of AppleCat, the help file and the website show the same.
/// </summary>
public static class HelpPage
{
    /// <summary>Every command of a version by category, and the short names that come with it.</summary>
    public static string Commands(ClientVersion version)
    {
        ArgumentNullException.ThrowIfNull(version);
        var page = ByCategory(version.Help, version.IsTerminal);
        Heading(page, 2, "Aliases");
        Paragraph(page, "Short names that come with AppleCat. $* is all that you type after one. /alias changes and removes them, and adds your own.");
        List(page, DefaultAliases.All.Select(a => ("/" + a.Key, a.Value)));
        return page.ToString();
    }

    /// <summary>Every command by category, and what the user's own copy has besides them.</summary>
    public static string Commands(ChatApp app)
    {
        ArgumentNullException.ThrowIfNull(app);
        var page = ByCategory(Help.Offered(app), Help.IsTerminal(app));
        var added = app.Extensions.Loaded.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
        if (added.Count > 0)
        {
            Heading(page, 2, "From scripts and plugins");
            foreach (var extension in added)
            {
                Heading(page, 3, extension.Name);
                Write(page, extension, 4);
            }
        }

        Heading(page, 2, "Aliases");
        Paragraph(page, "Names of your own for commands, those that came with AppleCat among them.");
        List(page, app.Settings.Aliases.OrderBy(a => a.Key, StringComparer.OrdinalIgnoreCase)
            .Select(a => ("/" + a.Key, Core.Commands.HasSecret(a.Value) ? "has a password in it" : a.Value)));
        return page.ToString();
    }

    /// <summary>How one script or plugin that is loaded is used: all that it adds, with its commands and settings one by one.</summary>
    /// <param name="where">Where the user is, for what the settings are now.</param>
    public static string Of(Extensions.Extension extension, Conversation? where)
    {
        ArgumentNullException.ThrowIfNull(extension);
        var page = new StringBuilder();
        Write(page, extension, 2);
        foreach (var setting in where is null ? [] : extension.OwnSettings)
        {
            var name = $"{extension.Name}.{setting.Name}";
            Heading(page, 2, name);
            foreach (var line in SettingHelp.For(extension.App, name, where!) ?? [])
            {
                Paragraph(page, line);
            }
        }

        return page.ToString();
    }

    private static void Write(StringBuilder page, Extensions.Extension extension, int level)
    {
        foreach (var line in Extensions.ExtensionHelp.Of(extension, null))
        {
            Paragraph(page, line);
        }

        foreach (var (command, _) in extension.Commands)
        {
            var section = Extensions.ExtensionHelp.OfCommand(extension, command);
            Heading(page, level, $"/{command.Name} {command.Usage}".TrimEnd());
            Paragraph(page, command.About);
            section?.Paragraphs.ToList().ForEach(p => Paragraph(page, p));
            List(page, (section?.Examples ?? []).Select(e => (e.Text, e.About)), hasCode: true);
        }
    }

    private static StringBuilder ByCategory(ImmutableArray<HelpCategory> categories, bool isTerminal)
    {
        var page = new StringBuilder();
        page.Append("<p>What is in square brackets can be left out. /help and a name, such as /help join, tells about one command.</p>");
        Paragraph(page, isTerminal ? "`/bind -list` has those of the terminal." : "Everything in the menus is a command too. `/bind -list` lists them.");
        var links = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var section in categories.SelectMany(c => c.Sections))
        {
            if (section.Command is { } command)
            {
                foreach (var name in command.Aliases.Prepend(command.Name))
                {
                    links[name] = $"<a href=\"#{Encode(command.Name)}\">/{Encode(name)}</a>";
                }
            }
            else
            {
                links.TryAdd(section.Name, $"<a href=\"#topic-{Encode(section.Name)}\">{Encode(section.Title)}</a>");
            }
        }

        foreach (var category in categories)
        {
            Heading(page, 2, category.Name);
            category.Paragraphs.ToList().ForEach(p => Paragraph(page, p));
            foreach (var section in category.Sections)
            {
                Write(page, section, links);
            }
        }

        return page;
    }

    /// <summary>Keyboard shortcuts or anything else that is a name and what it does, by category.</summary>
    public static string Lists(string? intro, IEnumerable<(string Category, IEnumerable<(string Name, string About)> Entries)> categories)
    {
        ArgumentNullException.ThrowIfNull(categories);
        var page = new StringBuilder();
        if (intro is not null)
        {
            Paragraph(page, intro);
        }

        foreach (var (category, entries) in categories)
        {
            var all = entries.ToList();
            if (all.Count > 0)
            {
                Heading(page, 2, category);
                List(page, all);
            }
        }

        return page.ToString();
    }

    /// <summary>Every setting of a version by section, with what /help says about it.</summary>
    /// <param name="own">Settings that only this version has: the section, the name and what it is.</param>
    /// <param name="commands">The address of the page with the commands, for links to it. Without one there are only links within this page.</param>
    public static string Settings(ClientVersion version, IEnumerable<(string Section, string Name, string About)> own, string? commands = null)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(own);
        var page = new StringBuilder();
        Paragraph(page, (version.IsTerminal ? "" : "Everything in the Settings window has a name here. ")
            + "/set NAME shows one, /set NAME VALUE changes it, and /set -default NAME puts it back as it was at first. /help NAME tells what is here, also with the name of a subject, such as /help timestamps.");
        var (details, seeAlso) = (version.SettingDetails, version.SeeAlso);
        var sections = version.Settings.Select(s => (s.Section, s.Name, s.About)).Concat(own.Select(s => (Section: SettingSections.OfSystem(s.Section), s.Name, s.About))).GroupBy(s => s.Section).ToList();

        // What a name in "See also" leads to: a subject or setting here, or a command or topic on the other page.
        var links = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in sections.Select(s => s.Key).Where(k => k.Length > 0))
        {
            links[name] = $"<a href=\"#subject-{Encode(name)}\">{Encode(name)}</a>";
        }

        foreach (var (_, name, _) in sections.SelectMany(s => s))
        {
            links.TryAdd(name, $"<a href=\"#setting-{Encode(name)}\">{Encode(name)}</a>");
        }

        foreach (var section in commands is null ? [] : version.Help.SelectMany(c => c.Sections))
        {
            foreach (var name in section.Command is { } command ? command.Aliases.Prepend(command.Name) : [section.Name])
            {
                links.TryAdd(name, section.Command is { } its ? $"<a href=\"{Encode(commands!)}#{Encode(its.Name)}\">/{Encode(name)}</a>"
                    : $"<a href=\"{Encode(commands!)}#topic-{Encode(section.Name)}\">{Encode(section.Title)}</a>");
            }
        }

        string Others(IEnumerable<string> names) => string.Join(", ", names.Where(version.Has).Distinct().Select(n => links.GetValueOrDefault(n) ?? Encode(n)));
        void Add(string title, string? subject, string command, IEnumerable<(string Name, string About)> settings)
        {
            Heading(page, 2, title, subject is null ? null : "subject-" + subject);
            if (subject is not null)
            {
                var written = version.Subject(subject);
                (written?.Paragraphs ?? []).ToList().ForEach(p => Paragraph(page, p));
                List(page, (written?.Examples ?? []).Select(e => (e.Text, e.About)), hasCode: true);
                if (Others((written?.SeeAlso ?? []).Concat(SettingHelp.Near(subject, sections.Select(s => s.Key)))) is { Length: > 0 } others)
                {
                    page.Append("<p>See also ").Append(others).Append("</p>\n");
                }
            }

            page.Append("<ul>\n");
            foreach (var (name, what) in settings)
            {
                var more = details.GetValueOrDefault((command, name))?.Select(Inline).ToList() ?? [];

                // What only one system has isn't known here, but something can be written about it.
                var its = subject is not null && !seeAlso.ContainsKey(name) ? version.OwnSetting(name) : null;
                more.AddRange((its?.Paragraphs ?? []).Concat((its?.Examples ?? []).Select(e => $"{e.Text}: {e.About}")).Select(Inline));
                if (subject is not null && Others(seeAlso.GetValueOrDefault(name, its?.SeeAlso ?? [])) is { Length: > 0 } others)
                {
                    more.Add("See also " + others);
                }

                page.Append(subject is null ? "<li>" : $"<li id=\"setting-{Encode(name)}\">").Append("<b>").Append(Encode(name)).Append("</b>: ").Append(Inline(what));
                if (more.Count > 0)
                {
                    page.Append("\n<ul>\n");
                    more.ForEach(m => page.Append("<li>").Append(m).Append("</li>\n"));
                    page.Append("</ul>\n");
                }

                page.Append("</li>\n");
            }

            page.Append("</ul>\n");
        }

        foreach (var section in sections)
        {
            var about = SettingSections.AboutOf(section.Key);
            Add(section.Key.Length == 0 ? "General" : about.Length > 0 ? $"{section.Key}: {about}" : section.Key, section.Key, "/set", section.Select(s => (s.Name, s.About)));
        }

        Add("For a network, with /network set", null, "/network set", version.NetworkSettings.Select(s => (s.Name, s.About)));
        Add("For a buffer, with /chanset", null, "/chanset", version.BufferSettings.Select(s => (s.Name, s.About)));
        return page.ToString();
    }

    private static readonly MarkdownPipeline _markdown = new MarkdownPipelineBuilder().DisableHtml().Build();

    /// <summary>A text in Markdown, such as what changed. It can come from elsewhere, so HTML in it stays text, and it gets to nothing but websites that the user opens.</summary>
    public static string OfMarkdown(string text)
    {
        var page = Markdown.Parse(text, _markdown);
        TakeOut(page, static address => Uri.TryCreate(address, UriKind.Absolute, out var to) && to.Scheme is "https" or "http");
        return page.ToHtml(_markdown);
    }

    /// <summary>
    /// Makes words of the pictures in a text, which a page would get from anywhere as soon as it opens, and of the links
    /// that aren't wanted, such as javascript: or one to a file.
    /// </summary>
    /// <param name="isWanted">Whether a link to an address stays one.</param>
    public static void TakeOut(MarkdownDocument page, Func<string?, bool> isWanted)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(isWanted);
        foreach (var link in page.Descendants<LinkInline>().Where(l => l.IsImage || !isWanted(l.Url)).ToList())
        {
            link.ReplaceBy(new ContainerInline());
        }

        foreach (var link in page.Descendants<AutolinkInline>().Where(l => l.IsEmail || !isWanted(l.Url)).ToList())
        {
            link.ReplaceBy(new LiteralInline(link.Url));
        }
    }

    /// <summary>A whole page around what the others write.</summary>
    /// <param name="style">The colors and sizes, as CSS.</param>
    public static string Document(string title, string body, string style) =>
        $"""
        <!DOCTYPE html>
        <html lang="en">
        <head>
        <meta charset="utf-8">
        <meta http-equiv="X-UA-Compatible" content="IE=edge">
        <title>{Encode(title)}</title>
        <style>{style}</style>
        </head>
        <body>
        <h1>{Encode(title)}</h1>
        {body}
        </body>
        </html>
        """;

    private static void Write(StringBuilder page, HelpSection section, Dictionary<string, string> links)
    {
        if (section.Command is { } command)
        {
            Heading(page, 3, $"/{command.Name} {command.Usage}".TrimEnd(), command.Name);
            Paragraph(page, command.About + ".");
            if (command.Aliases.Length > 0)
            {
                Paragraph(page, $"Also /{string.Join(", /", command.Aliases)}.");
            }
        }
        else
        {
            Heading(page, 3, section.Title, "topic-" + section.Name);
        }

        section.Paragraphs.ToList().ForEach(p => Paragraph(page, p));
        List(page, section.Examples.Select(e => (e.Text, e.About)), hasCode: true);
        if (!section.SeeAlso.IsEmpty)
        {
            page.Append("<p>See also ").AppendJoin(", ", section.SeeAlso.Select(n => links.GetValueOrDefault(n) ?? Encode(n))).Append("</p>\n");
        }
    }

    private static void Heading(StringBuilder page, int level, string text, string? id = null) =>
        page.Append(CultureInfo.InvariantCulture, $"<h{level}{(id is null ? "" : $" id=\"{Encode(id)}\"")}>{Encode(text)}</h{level}>\n");

    private static string Inline(string text) => Help.InlineCode().Replace(Encode(text), "<code>$1</code>");

    private static void Paragraph(StringBuilder page, string text) => page.Append("<p>").Append(Inline(text)).Append("</p>\n");

    private static void List(StringBuilder page, IEnumerable<(string Name, string About)> entries, bool hasCode = false)
    {
        var all = entries.ToList();
        if (all.Count == 0)
        {
            return;
        }

        page.Append("<ul>\n");
        all.ForEach(e => page.Append("<li><b>").Append(Encode(e.Name)).Append("</b>: ").Append(hasCode ? Inline(e.About) : Encode(e.About)).Append("</li>\n"));
        page.Append("</ul>\n");
    }

    private static string Encode(string text) => WebUtility.HtmlEncode(text);
}
