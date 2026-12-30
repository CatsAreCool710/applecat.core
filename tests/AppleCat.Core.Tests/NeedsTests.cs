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

/// <summary>Commands and settings that make no sense without windows.</summary>
public sealed class NeedsTests
{
    [Fact]
    public void Everything_in_the_table_is_there()
    {
        var known = Commands.All.Select(c => c.Name).Concat(Options.Program.Select(o => o.Name)).Concat(Options.Here.Select(o => o.Name)).Concat(Options.Network.Select(o => o.Name)).Append(ChatApp.PasswordStorageName).ToHashSet();
        Assert.Equal([], Needs.Names.Except(known));
    }

    [Fact]
    public void Settings_are_called_what_fits_the_system() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.App.Client = new ExtensionWindowTests.Program();
        async Task<string> Say(string line)
        {
            _ = await Commands.TypedAsync(t.App, t.Network.Server, line);
            return t.Network.Server.Lines[^1].Text;
        }

        Assert.Empty(SettingWords.Settings.Except(Options.Program.Select(o => o.Name)));
        try
        {
            (Needs.IsWindows, Needs.IsLinux, Needs.IsMac) = (() => false, () => false, () => true);
            var names = Options.Offered(t.App).Select(o => o.Name).ToList();
            Assert.Contains("dock_count", names);
            Assert.DoesNotContain("taskbar_count", names);
            Assert.Equal(["dock_count"], SettingSections.In(t.App).SelectMany(s => Options.Offered(t.App).Where(o => o.Section == s)).Select(o => o.Name).Where(n => n.EndsWith("_count", StringComparison.Ordinal) && n.StartsWith("dock", StringComparison.Ordinal)));

            // Both names change the same, and what is said has the one that fits.
            Assert.Equal("dock_count: off", await Say("/set dock_count off"));
            Assert.False(t.App.Preferences.ShowsWaitingOnTaskbar);
            Assert.Equal("dock_count: on", await Say("/set taskbar_count on"));
            _ = await Say("/toggle taskbar_count");
            Assert.False(t.App.Preferences.ShowsWaitingOnTaskbar);
            Assert.Equal("dock_count is on or off", await Say("/set taskbar_count perhaps"));
            _ = await Say("/set -default taskbar_count");
            Assert.True(t.App.Preferences.ShowsWaitingOnTaskbar);
            Assert.All(Options.Offered(t.App), o => Assert.DoesNotMatch(@"taskbar|Ctrl|\bAlt\b", o.About));
            Assert.Contains("Command", Options.Offered(t.App).Single(o => o.Name == "mouse_zoom").About, StringComparison.Ordinal);
            foreach (var name in new[] { "send_on_enter", "suggestion_enter", "fold_messages", "nick_click" })
            {
                var about = Options.Offered(t.App).Single(o => o.Name == name).About;
                Assert.Contains("Return", about, StringComparison.Ordinal);
                Assert.DoesNotContain("Enter", about, StringComparison.Ordinal);
            }

            (Needs.IsLinux, Needs.IsMac) = (() => true, () => false);
            Assert.All(Options.Offered(t.App), o => Assert.DoesNotContain("on the taskbar", o.About, StringComparison.Ordinal));
            Assert.Contains("Ctrl", Options.Offered(t.App).Single(o => o.Name == "mouse_zoom").About, StringComparison.Ordinal);
            Assert.Equal("taskbar_count: off", await Say("/set taskbar_count off"));
        }
        finally
        {
            (Needs.IsWindows, Needs.IsLinux, Needs.IsMac) = (OperatingSystem.IsWindows, OperatingSystem.IsLinux, OperatingSystem.IsMacOS);
        }

        // Its old name works, but nothing lists it.
        Assert.Equal("speech_fallback_voice: on", await Say("/set speech_windows_voice on"));
        Assert.True(t.App.Preferences.UsesWindowsVoice);
        Assert.DoesNotContain(CommandCompletion.After(t.Network.Server, ["set"], "") ?? [], n => n == "speech_windows_voice");
    });

    [Theory]
    [InlineData("keys_conversations")]
    [InlineData("keys_more_buffers")]
    [InlineData("keys_messages")]
    [InlineData("keys_messages_other")]
    [InlineData("nicklist_roles")]
    public void Keys_and_roles_for_windows_are_left_out_of_the_terminal(string name) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.App.Client = new ExtensionWindowTests.Program();
        Assert.Contains(Options.Offered(t.App), o => o.Name == name);
        t.App.Client = new ExtensionWindowTests.Program { HasWindows = false };
        Assert.DoesNotContain(Options.Offered(t.App), o => o.Name == name);
        Assert.DoesNotContain(name, CommandCompletion.After(t.Network.Server, ["set"], "") ?? []);
        Assert.False(await Commands.TypedAsync(t.App, t.Network.Server, "/set " + name));
        Assert.Equal(name + " is only for an AppleCat with windows", t.Network.Server.Lines[^1].Text);
        Assert.Contains(Options.Offered(t.App), o => o.Name == "sound_captions");
    });

    [Fact]
    public void A_terminal_leaves_out_what_needs_windows() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        async Task<string> Say(string line, bool isDone = false)
        {
            Assert.Equal(isDone, await Commands.TypedAsync(t.App, t.Network.Server, line));
            return t.Network.Server.Lines[^1].Text;
        }

        // With windows there is everything, and so there is before anyone says what there is.
        Assert.Contains("view", Commands.Names(t.App));
        t.App.Client = new ExtensionWindowTests.Program();
        Assert.Contains("view", Commands.Names(t.App));
        Assert.Contains(Options.Offered(t.App), o => o.Name == "zoom");

        t.App.Client = new ExtensionWindowTests.Program { HasWindows = false };
        Assert.Contains("view", Commands.Names(t.App));
        Assert.DoesNotContain("picture", Commands.Names(t.App));
        Assert.DoesNotContain(Options.Offered(t.App), o => o.Name is "zoom" or "link_pictures" or "update_check" or "speech_suggestions");
        Assert.Contains(Options.Offered(t.App), o => o.Name == "theme");
        Assert.Contains(Help.Offered(t.App).SelectMany(c => c.Sections), s => s.Name == "view");
        Assert.DoesNotContain(Help.Offered(t.App).SelectMany(c => c.Sections), s => s.Name == "picture" || s.SeeAlso.Contains("picture"));
        Assert.Contains("/view", HelpPage.Commands(t.App), StringComparison.Ordinal);
        Assert.DoesNotContain("/picture", HelpPage.Commands(t.App), StringComparison.Ordinal);
        Assert.DoesNotContain("pictures", CommandCompletion.After(t.Network.Server, ["chanset"], "") ?? []);

        Assert.Equal("No message", await Say("/view"));
        Assert.Equal("/picture is only for an AppleCat that shows pictures", await Say("/help picture"));
        Assert.Equal("/picture is only for an AppleCat that shows pictures", await Say("/picture"));
        var before = t.App.Preferences.TextScale;
        Assert.Equal("zoom is only for an AppleCat with windows", await Say("/set zoom 150"));
        Assert.Equal("zoom is only for an AppleCat with windows", await Say("/set -default zoom"));
        Assert.Equal("format_bar is only for an AppleCat with windows", await Say("/toggle format_bar"));
        Assert.Equal("There is no setting mouse_", await Say("/set mouse_"));
        Assert.Equal((before, true), (t.App.Preferences.TextScale, t.App.Preferences.ShowsFormatBar));

        // Only Windows has a copy that runs from its own folder, whatever kind of program this is.
        try
        {
            t.App.Client = new ExtensionWindowTests.Program();
            Needs.IsWindows = () => true;
            Assert.Contains("portable_copy", Commands.Names(t.App));
            Needs.IsWindows = () => false;
            Assert.DoesNotContain("portable_copy", Commands.Names(t.App));
            Assert.DoesNotContain("portable_copy", HelpPage.Commands(t.App), StringComparison.Ordinal);
            Assert.Equal("/portable_copy is only for Windows", await Say("/portable_copy E:\\AppleCat"));

            // On Linux only the desktop can keep a window on top.
            Needs.IsLinux = () => false;
            Assert.Contains(Options.Offered(t.App), o => o.Name == "always_on_top");
            Needs.IsLinux = () => true;
            Assert.DoesNotContain(Options.Offered(t.App), o => o.Name == "always_on_top");
            Assert.StartsWith("always_on_top isn't possible on Linux", await Say("/set always_on_top on"), StringComparison.Ordinal);
            Assert.False(t.App.Preferences.StaysOnTop);
        }
        finally
        {
            Needs.IsLinux = OperatingSystem.IsLinux;
            Needs.IsWindows = OperatingSystem.IsWindows;
        }

        // A name of the user's own is theirs.
        t.App.Settings.Aliases["view"] = "/set theme";
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/view"));
    });

    [Fact]
    public void A_terminal_can_view_a_message_and_read_how_to_do_it() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.App.Kind = ClientKind.Cli;
        t.App.Client = new ExtensionWindowTests.Program { HasWindows = false };
        var chat = t.Network.OpenChat("ann");
        var now = t.App.Clock.GetUtcNow();
        chat.Lines.Add(new(t.App.Wording) { Kind = LineKind.Message, Time = now, Sender = "ann", Text = "first" });
        chat.Lines.Add(new(t.App.Wording) { Kind = LineKind.Message, Time = now, Sender = "ann", Text = "last" });
        var requests = new List<(WindowRequest, Conversation, string)>();
        t.App.WindowAsked += (what, where, text) => requests.Add((what, where, text));
        Assert.True(await Commands.TypedAsync(t.App, chat, "/view"));
        Assert.True(await Commands.TypedAsync(t.App, chat, "/view 2"));
        Assert.Equal([(WindowRequest.View, chat, "1"), (WindowRequest.View, chat, "2")], requests);
        Assert.Contains("view", CommandCompletion.After(chat, ["help"], "") ?? []);
        Assert.DoesNotContain("picture", CommandCompletion.After(chat, ["help"], "") ?? []);
        Assert.True(await Commands.TypedAsync(t.App, chat, "/help view"));
        var help = Assert.Single(Help.Offered(t.App).SelectMany(c => c.Sections), s => s.Name == "view");
        Assert.Contains("formatting", help.Examples[0].About, StringComparison.Ordinal);
        Assert.DoesNotContain("window", help.Examples[0].About, StringComparison.Ordinal);
    });

    [Fact]
    public void A_terminal_splits_its_screen_in_its_own_way() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        string[] ofWindows = ["swap_splits", "split_size", "grid", "row_size"];
        IReadOnlyList<string> Words() => [.. CommandCompletion.After(t.Network.Server, ["buffer"], "") ?? []];
        string Told() => string.Join('\n', Help.Topic("splits", t.App)!.Examples);
        t.App.Client = new ExtensionWindowTests.Program();
        Assert.Empty(ofWindows.Except(Words()));
        Assert.Contains("/buffer grid", Told(), StringComparison.Ordinal);
        Assert.DoesNotContain("unsplit", Told(), StringComparison.Ordinal);

        t.App.Client = new ExtensionWindowTests.Program { HasWindows = false };
        Assert.Empty(ofWindows.Intersect(Words()));
        Assert.Contains("beside", Words());
        Assert.Contains("/buffer unsplit", Told(), StringComparison.Ordinal);
        Assert.All(ofWindows, w => Assert.DoesNotContain(w, Told(), StringComparison.Ordinal));
        Assert.False(await Commands.TypedAsync(t.App, t.Network.Server, "/buffer GRID on"));
        Assert.Equal("/buffer grid is only for an AppleCat with windows", t.Network.Server.Lines[^1].Text);
        Assert.False(t.App.Splits.IsGrid);
    });

    [Fact]
    public void Each_version_can_be_written_about_without_running_it()
    {
        var (windows, mac, linux, terminal) = (HelpPage.Commands(ClientVersion.Windows), HelpPage.Commands(ClientVersion.Mac), HelpPage.Commands(ClientVersion.Linux), HelpPage.Commands(ClientVersion.Terminal));
        Assert.Contains("id=\"portable_copy\"", windows, StringComparison.Ordinal);
        Assert.All([mac, linux, terminal], p => Assert.DoesNotContain("portable_copy", p, StringComparison.Ordinal));
        Assert.All([windows, mac], p => Assert.Contains("id=\"update\"", p, StringComparison.Ordinal));
        Assert.All([linux, terminal], p => Assert.DoesNotContain("id=\"update\"", p, StringComparison.Ordinal));
        Assert.All([windows, mac, linux, terminal], p => Assert.Contains("id=\"view\"", p, StringComparison.Ordinal));
        Assert.All([windows, mac, linux], p => Assert.Contains("id=\"picture\"", p, StringComparison.Ordinal));
        Assert.DoesNotContain("id=\"picture\"", terminal, StringComparison.Ordinal);
        Assert.All([windows, mac, linux, terminal], p => Assert.Contains("<b>/wc</b>", p, StringComparison.Ordinal));

        Assert.Contains(ClientVersion.Mac.Settings, s => s.Name == "dock_count");
        Assert.Contains(ClientVersion.Windows.Settings, s => s.Name == "taskbar_count");
        Assert.DoesNotContain(ClientVersion.Terminal.Settings, s => s.Name is "taskbar_count" or "zoom");
        Assert.NotEmpty(ClientVersion.Terminal.NetworkSettings);
        Assert.NotEmpty(ClientVersion.Terminal.BufferSettings);

        // It leaves nothing behind for those who ask next.
        Assert.Equal(OperatingSystem.IsWindows(), Needs.IsWindows());
    }
}
