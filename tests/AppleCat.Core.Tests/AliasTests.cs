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

/// <summary>The aliases that AppleCat starts with, and the user's own.</summary>
public class AliasTests
{
    private static Task<bool> Type(TestApp t, string text) => Commands.TypedAsync(t.App, t.Network.Server, text);

    [Fact]
    public void An_alias_still_goes_first_for_a_typed_command() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.App.Settings.Aliases["clear"] = "/alias";
        Assert.True(await Type(t, "/clear"));
        Assert.NotEmpty(t.Network.Server.Lines);
        Assert.True(await Commands.RunOwnAsync(t.App, t.Network.Server, "clear", ""));
        Assert.Empty(t.Network.Server.Lines);
    });

    [Fact]
    public void Each_default_names_a_command_there_is()
    {
        Assert.Equal(DefaultAliases.All.Length, DefaultAliases.All.DistinctBy(a => a.Key).Count());
        Assert.All(DefaultAliases.All, a => Assert.Null(Commands.AliasProblem(a.Key)));
        OneThread.Run(async () =>
        {
            await using var t = new TestApp();
            Assert.All(DefaultAliases.All, a => Assert.NotNull(Commands.Find(t.App, a.Value[1..].Split(' ')[0])));

            // One that is a command already would hide it.
            Assert.All(DefaultAliases.All, a => Assert.Null(Commands.Find(t.App, a.Key)));
        });
    }

    [Fact]
    public void Defaults_can_be_changed_and_removed_and_brought_back() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var aliases = t.App.Settings.Aliases;
        Assert.Equal("/join $*", aliases["j"]);
        Assert.True(await Type(t, "/unalias j"));
        Assert.True(await Type(t, "/alias -ww"));
        Assert.True(await Type(t, "/alias remove t"));
        Assert.True(await Type(t, "/alias k me kicks $*"));
        Assert.False(await Type(t, "/j #a"));
        Assert.Equal("! There is no command j. To send it as a message, start with //", t.Listener.Said[^1]);

        // Loaded again, those that are gone stay gone.
        DefaultAliases.Offer(t.App.Settings);
        Assert.False(aliases.ContainsKey("j"));
        Assert.True(await Type(t, "/alias defaults"));
        Assert.Equal("! 3 aliases back", t.Listener.Said[^1]);
        Assert.Equal(("/join $*", "me kicks $*"), (aliases["j"], aliases["k"]));
        Assert.True(await Type(t, "/alias defaults"));
        Assert.False(await Type(t, "/alias a/b x"));
        Assert.True(await Type(t, "/alias"));
        Assert.Contains(t.Network.Server.Lines, l => l.Text == "/k: me kicks $*, yours");
        Assert.Contains(t.Network.Server.Lines, l => l.Text == "/j: /join $*");
    });

    [Fact]
    public void Settings_from_before_get_them_beside_the_users_own() => OneThread.Run(async () =>
    {
        var settings = new Settings { Networks = [new NetworkConfig { Name = "Net", Host = "irc.test", Nick = "me" }] };
        settings.Aliases["J"] = "/join #home";
        await using var t = new TestApp(settings: settings);
        Assert.Equal("/join #home", t.App.Settings.Aliases["J"]);
        Assert.False(t.App.Settings.Aliases.ContainsKey("j"));
        Assert.True(t.App.Settings.Aliases.ContainsKey("ww"));
    });

    [Theory]
    [InlineData("/buffer server")]
    [InlineData("/atag")]
    public void The_network_of_a_buffer_has_a_short_command(string command) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Assert.True(await Commands.TypedAsync(t.App, t.App.Current!, "/buffer new notices NOTICES"));
        Assert.True(await Commands.TypedAsync(t.App, t.App.Current!, $"{command} {t.Network.Title}"), t.App.Announcer.Last);
        Assert.Contains(t.Network.Title, t.App.Announcer.Last, StringComparison.Ordinal);
        Assert.False(await Commands.TypedAsync(t.App, t.App.Current!, command + " nowhere"));
    });

    [Fact]
    public void They_work_where_commands_do() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Assert.Equal("/join #a key", DefaultAliases.InFull(t.App.Settings, "/j #a key"));
        Assert.Equal("/zzz #a", DefaultAliases.InFull(t.App.Settings, "/zzz #a"));
        Assert.Equal(["level"], Completion.Start(t.Network.Server, "/w lev", 6)!.Choices);

        // Logging in on connecting goes out before joining, also by a short name.
        Assert.Equal(2, ChatNetwork.FirstOwnCommand(t.App, ["/m NickServ identify pw", "/m Q hi", "/wait 3"]));
        Assert.True(Commands.HasSecret(t.App, t.Network.Server, "/m NickServ identify hunter2"));
    });
}
