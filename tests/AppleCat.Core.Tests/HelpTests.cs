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

namespace AppleCat.Core.Tests;

/// <summary>The help for commands and topics.</summary>
public class HelpTests
{
    [Fact]
    public void Every_command_has_help_with_an_example()
    {
        var missing = string.Join("\n", Commands.All.Where(c => Help.For(c) is not { Examples.Length: > 0 }).Select(c => $"{c.Name} {c.Usage}: {c.About}"));
        Assert.True(missing.Length == 0, missing);
        var sections = Help.Categories.SelectMany(c => c.Sections).ToList();
        Assert.Empty(sections.Where(s => s.Command is null && !Help.AllTopics.Contains(s)).Select(s => s.Name));
        Assert.Empty(sections.Except(Help.AllTopics).GroupBy(s => s.Name).Where(g => g.Count() > 1).Select(g => g.Key));
        Assert.All(Help.Categories, c => Assert.NotEmpty(c.Sections));

        // Each leads on to others, and those are there.
        Assert.All(sections, s => Assert.NotEmpty(s.SeeAlso));
        Assert.Empty(sections.SelectMany(s => s.SeeAlso.Where(o => (o == s.Name && s.Command is not null) || (Commands.All.All(c => c.Name != o) && Help.Topic(o) is null)).Select(o => $"{s.Name}: {o}")));
    }

    [Fact]
    public void Every_example_is_a_command_there_is() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        foreach (var section in Help.Categories.SelectMany(c => c.Sections))
        {
            foreach (var example in section.Examples)
            {
                var name = example.Text[1..].TrimStart('^').Split(' ')[0];
                Assert.True(example.Text[0] == '/' && (Commands.Find(t.App, name) is not null || Commands.All.Any(c => c.Name == name)), example.Text);
                Assert.True(section.Command is null || section.Command.Name == name, $"{example.Text} is under {section.Name}");
            }
        }

        // Settings that an example names are there.
        foreach (var name in Help.Categories.SelectMany(c => c.Sections).SelectMany(s => s.Examples).Select(e => e.Text.Split(' '))
            .Where(w => w[0] is "/set" or "/toggle" && w.Length > 1).Select(w => w.FirstOrDefault(x => x[0] is not ('/' or '-'))).Where(n => n is not (null or "speech")))
        {
            Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/set " + name), name);
        }
    });

    [Fact]
    public void Help_tells_about_commands_aliases_and_topics() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Task<bool> Type(string text) => Commands.TypedAsync(t.App, t.Network.Server, text);
        Assert.True(await Type("/help join"));
        Assert.StartsWith("! /join CHANNEL [KEY]. Joins a channel", t.Listener.Said[^1], StringComparison.Ordinal);
        Assert.Contains(t.Network.Server.Lines, l => l.Text == "/join #club secret: joins with the channel's key");
        Assert.EndsWith("See also /help part, cycle, list, invite, knock.", t.Listener.Said[^1], StringComparison.Ordinal);
        Assert.True(await Type("/help levels"));
        Assert.StartsWith("! Message levels. ", t.Listener.Said[^1], StringComparison.Ordinal);

        // All of it is read, however long it is.
        Assert.All(LevelText.Each, level => Assert.Contains(LevelText.Name(level) + ": ", t.Listener.Said[^1], StringComparison.Ordinal));
        Assert.All(LevelText.Each, level => Assert.Contains(t.Network.Server.Lines, l => l.Text.StartsWith(LevelText.Name(level) + ": ", StringComparison.Ordinal)));
        Assert.True(await Type("/help topics"));
        Assert.Contains("levels, variables, masks, times", t.Listener.Said[^1], StringComparison.Ordinal);

        // The command and the topic of that name.
        Assert.True(await Type("/help variables"));
        Assert.Contains(t.Network.Server.Lines, l => l.Text.StartsWith("Square brackets leave out", StringComparison.Ordinal));
        t.App.Settings.Aliases["id"] = "msg NickServ identify hunter2";
        Assert.True(await Type("/help id"));
        Assert.DoesNotContain(t.Listener.Said, s => s.Contains("hunter2", StringComparison.Ordinal));
        Assert.False(await Type("/help nothing"));
    });

    [Fact]
    public void Short_lists_are_read_and_long_ones_counted() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        async Task<string> Type(string text)
        {
            Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, text));
            return t.Listener.Said[^1];
        }

        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/network"));
        Assert.StartsWith("! 1 network. Net: ", t.Listener.Said[^1], StringComparison.Ordinal);
        Assert.StartsWith("! log_folder: ", await Type("/set log_folder"), StringComparison.Ordinal);
        Assert.EndsWith(" settings listed", await Type("/set _"), StringComparison.Ordinal);
    });

    [Fact]
    public void The_page_has_headings_and_hides_secrets() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.App.Settings.Aliases["id"] = "msg NickServ identify hunter2";
        t.App.Settings.Aliases["tag"] = "say <b>";
        var page = HelpPage.Document("Commands", HelpPage.Commands(t.App), "");
        Assert.Contains("<h2>Channels</h2>", page, StringComparison.Ordinal);
        Assert.Contains("<h3 id=\"join\">/join CHANNEL [KEY]</h3>", page, StringComparison.Ordinal);
        Assert.Contains("<h2>Aliases</h2>", page, StringComparison.Ordinal);
        Assert.Contains("say &lt;b&gt;", page, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", page, StringComparison.Ordinal);

        // It is well-formed, so any program can read it.
        _ = System.Xml.Linq.XElement.Parse("<div>" + HelpPage.Commands(t.App).Replace("&quot;", "\"", StringComparison.Ordinal) + "</div>");
    });
}
