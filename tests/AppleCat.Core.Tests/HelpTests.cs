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
    public void Each_link_on_a_commands_page_has_a_target() => OneThread.Run(async () =>
    {
        static void Check(string page)
        {
            var body = System.Xml.Linq.XElement.Parse("<div>" + page + "</div>");
            var targets = body.Descendants().Select(e => e.Attribute("id")?.Value).OfType<string>().ToHashSet(StringComparer.Ordinal);
            var links = body.Descendants("a").Select(a => a.Attribute("href")!.Value).ToList();
            Assert.NotEmpty(links);
            Assert.Empty(links.Where(l => !l.StartsWith('#') || !targets.Contains(l[1..])).Distinct());
        }

        foreach (var version in new[] { ClientVersion.Windows, ClientVersion.Linux, ClientVersion.Mac, ClientVersion.Terminal, ClientVersion.MacTerminal })
        {
            Check(HelpPage.Commands(version));
        }

        await using var t = new TestApp();
        var own = HelpPage.Commands(t.App);
        Check(own);
        Assert.Contains("href=\"#hilight\">/highlight</a>", own, StringComparison.Ordinal);
        t.App.Kind = ClientKind.Cli;
        Check(HelpPage.Commands(t.App));
    });

    [Fact]
    public void The_terminal_of_a_Mac_has_help_of_its_own()
    {
        var (linux, mac) = (HelpPage.Commands(ClientVersion.Terminal), HelpPage.Commands(ClientVersion.MacTerminal));
        Assert.Contains("Fenrir", linux, StringComparison.Ordinal);
        Assert.DoesNotContain("VoiceOver", linux, StringComparison.Ordinal);
        Assert.Contains("VoiceOver", mac, StringComparison.Ordinal);
        Assert.DoesNotMatch("Fenrir|Orca|Cthulhu|keyring|Command\\+", mac);
    }

    [Fact]
    public void The_buffer_help_explains_the_next_ten_where_there_are_windows()
    {
        static string Page(ClientVersion version) => System.Xml.Linq.XElement.Parse("<div>" + HelpPage.Commands(version) + "</div>").Value;
        Assert.DoesNotContain("keys_more_buffers", Page(ClientVersion.Terminal), StringComparison.Ordinal);
        foreach (var version in new[] { ClientVersion.Windows, ClientVersion.Linux, ClientVersion.Mac })
        {
            var page = Page(version);
            Assert.Contains(version == ClientVersion.Mac ? "Command+Option+1" : "Alt+Shift+1", page, StringComparison.Ordinal);
            Assert.Contains("keys_more_buffers", page, StringComparison.Ordinal);
            Assert.Contains("/21", page, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_choices_for_the_number_keys_match_the_system_the_help_is_for()
    {
        foreach (var version in new[] { ClientVersion.Windows, ClientVersion.Linux, ClientVersion.Mac })
        {
            var details = version.SettingDetails;
            var mac = version == ClientVersion.Mac;
            foreach (var name in new[] { "keys_conversations", "keys_more_buffers", "keys_messages", "keys_messages_other" })
            {
                var setting = Assert.Single(version.Settings, s => s.Name == name);
                Assert.Equal(mac, setting.Choices.Contains("ctrl_alt"));
                Assert.Equal(mac, details[("/set", name)].Any(s => s.Contains("ctrl_alt", StringComparison.Ordinal)));
            }

            Assert.Contains("It comes as " + (mac ? "ctrl_alt" : "alt_shift"), details[("/set", "keys_more_buffers")]);
        }
    }

    [Fact]
    public void Inline_commands_on_a_page_have_their_own_style()
    {
        foreach (var version in new[] { ClientVersion.Windows, ClientVersion.Linux, ClientVersion.Mac, ClientVersion.Terminal, ClientVersion.MacTerminal })
        {
            var page = HelpPage.Commands(version);
            var body = System.Xml.Linq.XElement.Parse("<div>" + page + "</div>");
            Assert.Contains(body.Descendants("p").SelectMany(p => p.Elements("code")), c => c.Value == "/set keep_left_channels");
            Assert.Contains(body.Descendants("li").SelectMany(p => p.Elements("code")), c => c.Value == "/help search");
            Assert.DoesNotContain(body.DescendantNodes().OfType<System.Xml.Linq.XText>(), t => t.Parent?.Name != "code" && t.Value.Contains('`'));
        }
    }

    [Theory]
    [InlineData("part", "/set keep_left_channels")]
    [InlineData("find", "/help search")]
    public void Help_reads_the_command_without_the_marks_around_it(string name, string example) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/help " + name));
        Assert.Contains(example, t.Listener.Said[^1], StringComparison.Ordinal);
        Assert.DoesNotContain('`', t.Listener.Said[^1]);
        Assert.Contains(t.Network.Server.Lines, l => l.Text.Contains(example, StringComparison.Ordinal));
        Assert.DoesNotContain(t.Network.Server.Lines, l => l.Text.Contains('`'));
    });

    [Fact]
    public void The_commands_page_explains_where_to_find_those_of_the_program() => OneThread.Run(async () =>
    {
        static void Check(string page, bool terminal)
        {
            var start = System.Xml.Linq.XElement.Parse("<div>" + page + "</div>").Elements("p").Select(p => p.Value);
            Assert.Contains(terminal ? "/bind -list has those of the terminal." : "Everything in the menus is a command too. /bind -list lists them.", start);
        }

        foreach (var version in new[] { ClientVersion.Windows, ClientVersion.Linux, ClientVersion.Mac, ClientVersion.Terminal, ClientVersion.MacTerminal })
        {
            Check(HelpPage.Commands(version), version.IsTerminal);
        }

        await using var t = new TestApp();
        Check(HelpPage.Commands(t.App), terminal: false);
        t.App.Kind = ClientKind.Cli;
        Check(HelpPage.Commands(t.App), terminal: true);
    });

    [Theory]
    [InlineData("0.1.0-dev.57", true)]
    [InlineData("0.1.0", false)]
    public void The_update_setting_starts_with_the_kind_of_build_installed(string build, bool dev)
    {
        Assert.Equal(dev, new Preferences().TakesDev(build));
        foreach (var version in new[] { ClientVersion.Windows, ClientVersion.Mac })
        {
            var body = System.Xml.Linq.XElement.Parse("<div>" + HelpPage.Settings(version, []) + "</div>");
            var setting = Assert.Single(body.Descendants("li"), e => e.Element("b")?.Value == "update_channel");
            Assert.Contains("It comes as the kind of build you installed", setting.Value, StringComparison.Ordinal);
            Assert.DoesNotContain("It comes as stable", setting.Value, StringComparison.Ordinal);
            Assert.DoesNotContain("It comes as dev", setting.Value, StringComparison.Ordinal);
        }
    }

    /// <summary>The page of settings says about each subject what /help does, and what it names leads somewhere.</summary>
    [Fact]
    public void The_page_of_settings_has_all_about_the_subjects()
    {
        foreach (var version in new[] { ClientVersion.Windows, ClientVersion.Mac, ClientVersion.Linux, ClientVersion.Terminal, ClientVersion.MacTerminal })
        {
            (string, string, string)[] own = version.IsTerminal ? [("terminal", "status_bar", "A status bar"), ("alerts", "notify_through", "What tells you"), ("alerts", "detect_front", "How it knows"), ("encryption", "secret_storage", "Where the key is")] : [];
            var body = System.Xml.Linq.XElement.Parse("<div>" + HelpPage.Settings(version, own, "../commands/") + "</div>");
            var commands = System.Xml.Linq.XElement.Parse("<div>" + HelpPage.Commands(version) + "</div>");
            static HashSet<string> Ids(System.Xml.Linq.XElement page) => [.. page.Descendants().Select(e => e.Attribute("id")?.Value).OfType<string>()];
            var (here, there) = (Ids(body), Ids(commands));
            Assert.Equal(here.Count, body.Descendants().Count(e => e.Attribute("id") is not null));
            var links = body.Descendants("a").Select(a => a.Attribute("href")!.Value).ToList();
            Assert.Equal("", string.Join(" ", links.Where(l => l[0] == '#' ? !here.Contains(l[1..]) : !there.Contains(l["../commands/#".Length..]))));
            Assert.Contains("../commands/#colortheme", links);
            var times = body.Elements().SkipWhile(e => e.Attribute("id")?.Value != "subject-timestamps").Skip(1).TakeWhile(e => e.Name != "h2").ToList();
            Assert.Contains(times, e => e.Value.Contains("/set timestamp_speech none: messages are spoken without the time", StringComparison.Ordinal));
            Assert.Contains(times, e => e.Name == "p" && e.Value.StartsWith("See also ", StringComparison.Ordinal) && e.Value.Contains("speech", StringComparison.Ordinal));
            Assert.Superset(new HashSet<string> { "setting-proxy_password", "setting-paste_key", "setting-upload_key" }, here);
            Assert.Equal(version == ClientVersion.Windows || version.IsTerminal, body.Descendants("li").Any(e => e.Attribute("id")?.Value == "setting-secret_storage" && e.Value.Contains("locked with a password of your own", StringComparison.Ordinal)));
            Assert.All(body.Elements("h2"), h => Assert.Contains(' ', h.Value));

            // Each name that is only a word has nothing to lead to.
            Assert.Equal("", string.Join(" ", body.Descendants().Where(e => e.Value.StartsWith("See also ", StringComparison.Ordinal) && !e.Elements("ul").Any())
                .SelectMany(e => e.Nodes().OfType<System.Xml.Linq.XText>()).Select(t => t.Value).Where(t => t is not ("See also " or ", "))));
        }
    }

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

    [Theory]
    [InlineData("desktop", "windows")]
    [InlineData("desktop", "linux")]
    [InlineData("desktop", "mac")]
    [InlineData("terminal", "windows")]
    [InlineData("terminal", "linux")]
    [InlineData("terminal", "mac")]
    public void Each_program_shows_only_what_it_has(string program, string system)
    {
        using var file = new StreamReader(typeof(Help).Assembly.GetManifestResourceStream("help.md")!);
        var lines = Help.Fitting(file.ReadToEnd(), program, system).Split('\n').Select((text, i) => $"{i + 1}: {text.TrimEnd('\r')}").ToList();
        string[] others =
        [
            "{desktop", "{terminal", "{windows", "{linux", "{mac",
            .. program == "terminal" ? [" menu", "Settings window", "page of Settings", "page in Settings", "in Settings", "Settings has", "dragging", "Ctrl+3", "opens a window", "opens the window", "in a window"] : (string[])["with `/set keep_history off`"],
            .. system == "windows" ? ["/home/", "/Users/", "ifconfig", "ip addr", "Option+"] : (string[])["On Windows", "ipconfig", "C:\\", "\\Users"],
            .. system switch { "mac" => (string[])["/home/", "ip addr", "Alt+", "Ctrl+F", "Ctrl+3"], "linux" => ["/Users/", "ifconfig", "Option+"], _ => [] },
        ];

        // Commands that a program doesn't have aren't shown at all, so their lines can say what they like.
        string[] left = ["## view", "## picture"];
        var isLeft = false;
        List<string> wrong = [];
        foreach (var line in lines)
        {
            var text = line[(line.IndexOf(' ', StringComparison.Ordinal) + 1)..];
            isLeft = text.StartsWith('#') ? program == "terminal" && left.Contains(text) : isLeft;
            wrong.AddRange(others.Where(o => !isLeft && text.Contains(o, StringComparison.Ordinal)).Select(o => $"{o} in {line}"));
            if (text.StartsWith("- ", StringComparison.Ordinal) && !text.Contains("`: ", StringComparison.Ordinal))
            {
                wrong.Add("No example: " + line);
            }
        }

        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    [Theory]
    [InlineData("windows", "%APPDATA%")]
    [InlineData("linux", "~/.config")]
    [InlineData("mac", "~/Library/Application Support")]
    public void Import_names_only_the_folder_for_this_system(string system, string expected)
    {
        string[] folders = ["%APPDATA%", "~/.config", "~/Library/Application Support"];
        foreach (var program in new[] { "desktop", "terminal" })
        {
            var help = Help.Read("help.md", program, system).SelectMany(c => c.Sections).Single(s => s.Name == "import");
            var text = string.Join(' ', help.Paragraphs);
            Assert.Equal(expected, Assert.Single(folders, folder => text.Contains(folder, StringComparison.Ordinal)));
        }
    }

    [Theory]
    [InlineData("mac", "Enter a name with Option+Return, then press Command+Delete or Command+Forward Delete")]
    [InlineData("linux", "Enter a name with Alt+Enter, then press Ctrl+Backspace or Ctrl+Delete")]
    [InlineData("windows", "Enter a name with Alt+Enter, then press Ctrl+Backspace or Ctrl+Delete")]
    public void Only_the_key_is_called_return(string system, string expected) =>
        Assert.Equal(expected, Help.Fitting("Enter a name with Alt+Enter, then press Ctrl+Backspace or Ctrl+Delete", "desktop", system));

    [Fact]
    public void Marks_leave_whole_sentences()
    {
        const string Text = "- `/x C:\\Files\\a.txt`: does it{desktop:, as {nick} in Ctrl+3 does}.{linux mac: Not there.}";
        Assert.Equal("- `/x C:\\Files\\a.txt`: does it, as {nick} in Ctrl+3 does.", Help.Fitting(Text, "desktop", "windows"));
        Assert.Equal("- `/x /home/ann/Files/a.txt`: does it. Not there.", Help.Fitting(Text, "terminal", "linux"));
        Assert.Equal("- `/x /Users/ann/Files/a.txt`: does it, as {nick} in Command+3 does. Not there.", Help.Fitting(Text, "desktop", "mac"));
        Assert.Equal("With Fenrir.", Help.Fitting("{terminal:With {linux:Fenrir}{mac:VoiceOver}.}", "terminal", "linux"));
        Assert.Equal("", Help.Fitting("{terminal:With {linux:Fenrir}{mac:VoiceOver}.}", "desktop", "mac"));
    }

    [Fact]
    public void The_terminal_has_an_example_for_every_command_too() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.App.Kind = ClientKind.Cli;
        Assert.Empty(Commands.All.Where(c => Help.For(c, t.App) is not { Examples.Length: > 0 }).Select(c => c.Name));
        Assert.Equal(Help.AllTopics.Select(x => x.Name), Help.AllTopics.Select(x => Help.Topic(x.Name, t.App)!.Name));
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/help backup"));
        Assert.DoesNotContain(t.Network.Server.Lines, l => l.Text.Contains("opens the window", StringComparison.Ordinal));
    });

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
            .Where(w => w[0] is "/set" or "/toggle" && w.Length > 1).Select(w => w.FirstOrDefault(x => x[0] is not ('/' or '-'))).Where(n => n is not (null or "speech") && !n.StartsWith("NowPlaying.", StringComparison.Ordinal)))
        {
            Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/set " + name), name);
        }
    });

    [Fact]
    public void The_example_of_a_received_message_goes_to_the_channel() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");
        await server.Send(":me!u@h JOIN #cats");
        await t.Until(() => t.Network.Find("#cats")?.IsIn == true, "in #cats");
        var cats = t.Conversation("#cats");
        var example = Assert.Single(Help.Categories.SelectMany(c => c.Sections).Single(s => s.Name == "recv").Examples,
            e => e.Text.Contains("PRIVMSG", StringComparison.Ordinal));
        Assert.True(await Commands.TypedAsync(t.App, cats, example.Text));
        await t.Until(() => t.App.Conversations.Any(c => c.Lines.Any(l => l.PlainText == "Hello")), "Hello");
        Assert.Contains(cats.Lines, l => l.PlainText == "Hello");
        Assert.Null(t.Network.Find("ann"));
    });

    [Fact]
    public void Help_tells_about_commands_aliases_and_topics() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Task<bool> Type(string text) => Commands.TypedAsync(t.App, t.Network.Server, text);
        Assert.True(await Type("/help join"));
        Assert.StartsWith("! /join [-window] CHANNEL [KEY]. Joins a channel", t.Listener.Said[^1], StringComparison.Ordinal);
        Assert.Contains(t.Network.Server.Lines, l => l.Text == "/join #club secret: joins with the channel's key");
        Assert.EndsWith("See also /help channel, part, cycle, list, invite, knock.", t.Listener.Said[^1], StringComparison.Ordinal);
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
        Assert.Contains("<h3 id=\"join\">/join [-window] CHANNEL [KEY]</h3>", page, StringComparison.Ordinal);
        Assert.Contains("<h2>Aliases</h2>", page, StringComparison.Ordinal);
        Assert.Contains("say &lt;b&gt;", page, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", page, StringComparison.Ordinal);

        // It is well-formed, so any program can read it.
        _ = System.Xml.Linq.XElement.Parse("<div>" + HelpPage.Commands(t.App).Replace("&quot;", "\"", StringComparison.Ordinal) + "</div>");
    });
}
