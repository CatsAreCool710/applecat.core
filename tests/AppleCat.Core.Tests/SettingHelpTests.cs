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

using System.Text.RegularExpressions;
using Microsoft.Extensions.Time.Testing;

namespace AppleCat.Core.Tests;

public sealed class SettingHelpTests
{
    private static readonly (string, string)[] _programs = [("desktop", "windows"), ("desktop", "linux"), ("terminal", "linux"), ("desktop", "mac")];

    private static async Task<List<string>> Ask(TestApp t, string text)
    {
        var before = t.Network.Server.Lines.Count;
        await Commands.TypedAsync(t.App, t.Network.Server, text);
        return [.. t.Network.Server.Lines.Skip(before).Where(l => l.Kind != LineKind.Day).Select(l => l.PlainText)];
    }

    [Fact]
    public void A_number_in_a_script_has_an_example_with_its_original_value() => OneThread.Run(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("applecat-setting-");
        try
        {
            await using var t = new TestApp(folder: folder.FullName);
            var all = t.App.Extensions;
            Directory.CreateDirectory(all.ScriptFolder);
            await File.WriteAllTextAsync(all.ScriptPath("sample"), """
                applecat.setting("times", { about: "How often", default: 2, least: 1, most: 9 });
                applecat.conversationSetting("size", { about: "How big", default: 3, least: 1, most: 9 });
                """, TestContext.Current.CancellationToken);
            Assert.Null(all.Load("sample", isPlugin: false));
            var here = t.Network.OpenChat("ann");
            t.App.Current = here;
            Assert.True(await Commands.TypedAsync(t.App, here, "/set sample.times 5"));
            Assert.True(await Commands.TypedAsync(t.App, here, "/chanset sample.size 6"));
            Assert.Contains("For example, /set sample.times 2", await Ask(t, "/help sample.times"));
            Assert.Contains("For example, /set sample.size 3", SettingHelp.For(t.App, "sample.size", here)!);
            Assert.Contains("For example, /chanset sample.size 3", SettingHelp.For(t.App, "sample.size", here, "chanset")!);
            Assert.True(await Commands.TypedAsync(t.App, here, "/set sample.size 3"));
            Assert.Equal("3", Options.For(here).First(o => o.Name == "sample.size").Read(here));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    });

    [Fact]
    public void Every_setting_tells_what_it_can_be_and_how_it_is() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var names = Options.Offered(t.App).Select(o => o.Name).Concat(Options.Network.Select(o => o.Name)).Concat(Options.Here.Select(o => o.Name)).Distinct().ToList();
        var wrong = names.Where(n => SettingHelp.For(t.App, n, t.Network.Server) is not { Count: >= 2 } lines || lines.Any(l => l.Contains("  ", StringComparison.Ordinal)));
        Assert.Empty(wrong);
    });

    /// <summary>One sentence is enough for something that is on or off, or a number. Not for a word to choose, or a text to type.</summary>
    [Fact]
    public void Every_choice_is_explained_and_every_text_has_an_example()
    {
        List<string> missing = [];
        foreach (var of in _programs)
        {
            void Check<T>(IEnumerable<NamedSetting<T>> settings, string command)
            {
                foreach (var setting in settings.Where(s => s.Choices is not (["on", "off"] or ["on", "off", "default"]) && !s.IsSwitch && s.Range is null && !s.IsSecret))
                {
                    var (paragraphs, examples) = SettingHelp.WrittenFor(setting, command, of);
                    var text = string.Join('\n', [setting.About, .. paragraphs, .. examples.Select(e => e.Text)]);
                    missing.AddRange(setting.IsFixed ? setting.Choices.Where(c => c != "default" && !Regex.IsMatch(text, $@"(?<!\w){Regex.Escape(c)}(?!\w)", RegexOptions.IgnoreCase)).Select(c => $"{command} {setting.Name} {c}")
                        : examples.Count == 0 && !setting.About.Contains("such as", StringComparison.Ordinal) ? [$"{command} {setting.Name}"] : []);
                }
            }

            // The choices for numbers depend on the system the help is for, including when built elsewhere.
            var version = of.Item2 switch { "mac" => ClientVersion.Mac, "windows" => ClientVersion.Windows, _ => ClientVersion.Linux };
            string[] common = ["alt", "ctrl", "alt_shift", "ctrl_shift", "none"];
            string[] expected = version == ClientVersion.Mac ? [.. common, "ctrl_alt"] : common;
            var numbers = version.Settings.Where(s => s.Name is "keys_conversations" or "keys_messages" or "keys_messages_other" or "keys_more_buffers").ToDictionary(s => s.Name);
            Assert.Equal(["keys_conversations", "keys_messages", "keys_messages_other", "keys_more_buffers"], numbers.Keys.Order(StringComparer.Ordinal));
            foreach (var setting in numbers.Values)
            {
                Assert.Equal(expected, setting.Choices);
                var (lines, _) = SettingHelp.WrittenFor(setting, "/set", of);
                Assert.Equal(version == ClientVersion.Mac, lines.Any(l => l.Contains("ctrl_alt", StringComparison.Ordinal)));
            }

            Check(Options.Program.Select(s => numbers.GetValueOrDefault(s.Name, s)), "/set");
            Check(Options.Network.Where(o => Options.Overridable.All(p => p.Name != o.Name)), "/network set");
            Check(Options.Here, "/chanset");
        }

        Assert.Equal("", string.Join("\n", missing.Distinct()));
    }

    [Fact]
    public void Nothing_is_written_about_settings_that_there_are_not()
    {
        var all = Options.Program.Select(o => o.Name).Concat(Options.Network.Select(o => o.Name)).Concat(Options.Here.Select(o => o.Name)).Append("paste_key").Append("upload_key").Append("proxy_password").Append(ChatApp.SecretStorageName).ToHashSet();
        foreach (var (program, system) in _programs)
        {
            var (subjects, settings) = SettingHelp.WrittenNames(program, system);
            Assert.Empty(subjects.Except(SettingSections.All.Select(s => s.Name)));
            Assert.All(settings.Select(n => n.Replace("/network set ", "", StringComparison.Ordinal).Replace("/chanset ", "", StringComparison.Ordinal)), n => Assert.True(n[^1] == '*' ? all.Any(a => a.StartsWith(n[..^1], StringComparison.Ordinal)) : all.Contains(n) || SettingWords.Names.Contains(n), n));
        }

        Assert.Empty(SettingHelp.OtherWords.Except(SettingSections.All.Select(s => s.Name)));
    }

    /// <summary>Those with a file that has to be there only have to be read.</summary>
    [Fact]
    public void Every_example_works() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var ann = t.Network.OpenChat("ann");
        List<string> wrong = [];
        foreach (var example in SettingHelp.AllExamples(t.App).Where(e => !Regex.IsMatch(e.Text, "sound_file|background_picture|soundprofile|paste_key|upload_key|secret_storage|exec_folder|log_folder|file_folder")))
        {
            t.Listener.Take();
            if (!await Commands.TypedAsync(t.App, ann, example.Text))
            {
                wrong.Add($"{example.Text}: {string.Join(" / ", t.Listener.Take())}");
            }
        }

        Assert.Equal("", string.Join("\n", wrong));
    });

    [Fact]
    public void The_example_of_keeping_your_nick_takes_the_away_nick_out() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var examples = SettingHelp.AllExamples(t.App).Where(e => e.Text.StartsWith("/set ", StringComparison.Ordinal)
            && e.Text.Contains("away_nick", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, examples.Count);
        foreach (var example in examples)
        {
            Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, example.Text));
            Assert.Equal(example == examples[0] ? "$N|away" : "", t.App.Preferences.AwayNick);
        }

        Assert.Equal("/set -clear away_nick", examples[1].Text);
    });

    [Fact]
    public void The_example_of_coming_back_uses_the_time_as_it_will_be_sent() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var t = new TestApp(server.Config(), clock: clock) { Server = server };
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");
        var example = Assert.Single(SettingHelp.AllExamples(t.App), e => e.Text.StartsWith("/set back_announce_text ", StringComparison.Ordinal));
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, example.Text));
        await server.Send(":s 306 me :You are away");
        await t.Until(() => t.Network.OwnAway is not null, "away");
        clock.Advance(TimeSpan.FromMinutes(125));
        var (text, isAction) = Variables.Compose(t.App.Preferences.BackNews, t.Network);
        Assert.True(isAction);
        Assert.Equal("is back after 2h 5m", text);
        Assert.Equal("ann " + text, example.About.Trim('"'));
    });

    [Fact]
    public void What_to_see_also_is_there() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Assert.All(SettingHelp.AllSeeAlso(t.App).Distinct(), n => Assert.True(Commands.Find(t.App, n) is not null || Help.Topic(n, t.App) is not null
            || SettingHelp.SubjectOf(t.App, n) is not null || SettingHelp.For(t.App, n, t.Network.Server) is not null, n));
    });

    [Fact]
    public void A_setting_is_told_about_with_its_values() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Assert.Equal(["speech_links: Links in messages: whole, only the site, or only the word link", "One of whole, site or word",
            "whole: the whole address", "site: only the site, such as example.org", "word: only the word link", "It is whole, as it came", "For example, /set speech_links site"],
            (await Ask(t, "/help speech_links")).Take(7));
        t.App.Preferences.ChatsCloseAfter = 5;
        var lines = await Ask(t, "/help set autoclose_query");
        Assert.Contains("A number from 0 to 525600", lines);
        Assert.Contains("It is 5, and came as 0", lines);
        Assert.Contains("See also /help queries", lines);
        lines = await Ask(t, "/help autofocus_query");
        Assert.Contains("On or off", lines);
        Assert.Contains("/set autofocus_query on turns it on", lines);
        Assert.Contains("A network can have its own, with /network set autofocus_query", lines);
        Assert.StartsWith("commands: What to do after connecting", (await Ask(t, "/help network commands"))[0], StringComparison.Ordinal);
        Assert.Contains("sound: a sound", await Ask(t, "/help chanset typing"));
    });

    [Theory]
    [InlineData("timestamps", "timestamps: Times of messages")]
    [InlineData("clock", "timestamps: Times of messages")]
    [InlineData("do not disturb", "do_not_disturb: Do not disturb")]
    [InlineData("notification", "notifications: Notifications, and what is told of other places")]
    public void A_subject_lists_its_settings(string word, string first) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var lines = await Ask(t, "/help " + word);
        Assert.Equal(first, lines[0]);
        Assert.True(lines.Count > 4);
        Assert.Contains(lines, l => l.StartsWith("/help and the name of one of these settings", StringComparison.Ordinal));
    });

    /// <summary>What it lists can be asked for, each of them.</summary>
    [Fact]
    public void The_topics_have_the_subjects_with_them() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var lines = await Ask(t, "/help topics");
        Assert.Equal(3, lines.Count);
        var names = lines.Take(2).SelectMany(l => l[(l.IndexOf(": ", StringComparison.Ordinal) + 2)..].Split(", ")).ToList();
        Assert.Contains("levels", names);
        Assert.Contains("timestamps", names);
        Assert.Equal(names.Distinct(StringComparer.OrdinalIgnoreCase), names);
        foreach (var name in names)
        {
            Assert.True(await Commands.TypedAsync(t.App, t.App.Current!, "/help " + name), name);
        }
    });

    [Fact]
    public void A_command_names_the_settings_of_its_subject() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var lines = await Ask(t, "/help speech");
        Assert.StartsWith("/speech", lines[0], StringComparison.Ordinal);
        Assert.Contains(lines, l => l.StartsWith("Settings for this: speech, ", StringComparison.Ordinal));
        Assert.Contains("There is a setting speech too. /help set speech tells about it", lines);
    });

    [Fact]
    public void What_has_no_help_leads_to_what_has_it_in_it() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        await Commands.TypedAsync(t.App, t.Network.Server, "/help netsplit_");
        Assert.Contains("netsplit_max_nicks", t.Listener.Take()[^1], StringComparison.Ordinal);
        await Commands.TypedAsync(t.App, t.Network.Server, "/help qwertyuiop");
        Assert.EndsWith("There is no command, setting or subject qwertyuiop", t.Listener.Take()[^1], StringComparison.Ordinal);
    });

    [Fact]
    public void Each_system_and_program_reads_what_is_for_it()
    {
        Assert.All(_programs, of => Assert.All(SettingHelp.AllText(of), l => Assert.DoesNotMatch(@"\{(desktop|terminal|windows|linux|mac)", l)));
        Assert.Contains(SettingHelp.AllText(("desktop", "mac")), l => l.Contains("Command+1", StringComparison.Ordinal));
        Assert.DoesNotContain(SettingHelp.AllText(("terminal", "linux")), l => l.Contains(@"C:\", StringComparison.Ordinal) || l.Contains("arrow keys choose", StringComparison.Ordinal));
    }
}
