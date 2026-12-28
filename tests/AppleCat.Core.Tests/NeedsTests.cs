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
        var known = Commands.All.Select(c => c.Name).Concat(Options.Program.Select(o => o.Name)).Concat(Options.Here.Select(o => o.Name)).Concat(Options.Network.Select(o => o.Name)).ToHashSet();
        Assert.Equal([], Needs.Names.Except(known));
    }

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
        Assert.DoesNotContain(Commands.Names(t.App), n => n is "view" or "picture");
        Assert.DoesNotContain(Options.Offered(t.App), o => o.Name is "zoom" or "link_pictures" or "update_check");
        Assert.Contains(Options.Offered(t.App), o => o.Name == "theme");
        Assert.DoesNotContain(Help.Offered(t.App).SelectMany(c => c.Sections), s => s.Name == "view" || s.SeeAlso.Contains("view"));
        Assert.DoesNotContain("/view", HelpPage.Commands(t.App), StringComparison.Ordinal);
        Assert.DoesNotContain("pictures", CommandCompletion.After(t.Network.Server, ["chanset"], "") ?? []);

        Assert.Equal("/view is only for an AppleCat with windows", await Say("/view"));
        Assert.Equal("/view is only for an AppleCat with windows", await Say("/help view"));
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
}
