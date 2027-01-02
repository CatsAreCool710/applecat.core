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

using AppleCat.Core;
using AppleCat.Irc.Net;
using AppleCat.Irc.Session;

namespace AppleCat.Core.Tests;

public sealed class StartOptionsTests
{
    private static StartOptions Read(params string[] args) => StartOptions.Read(args, a => a.StartsWith("irc", StringComparison.Ordinal) && a.Contains("://", StringComparison.Ordinal) ? a : null, "--own");

    [Fact]
    public void Options_are_read_in_every_form()
    {
        var read = Read("--connect", "Stormux", "--join=stormux", "-n", "ann", "--command", "/away lunch", "--command", "me waves", "--no-connect", "--no-scripts", "--background", "--own");
        Assert.Equal(("Stormux", "stormux", "ann"), (read.Connect, read.Channel, read.Nick));
        Assert.Equal(["/away lunch", "/me waves"], read.Commands);
        Assert.True(read is { StaysOffline: true, LeavesExtensions: true, IsQuiet: true, IsTemporary: false, Folder: null, HasWishes: true });
        Assert.Equal(["--own"], read.Own);
        Assert.Equal("irc.example.org:6697", Read("-c", "irc.example.org:6697").Connect);
        Assert.True(Read("--quiet").IsQuiet);
        Assert.True(Read("--quit").Quits);
        Assert.True(Read("--temp").IsTemporary);
        Assert.False(Read().HasWishes);
        Assert.All(["-h", "-?", "--help"], a => Assert.True(Read("--quiet", a, "--what").AsksForHelp));
        Assert.All(["-v", "--version"], a => Assert.True(Read(a).AsksForVersion));
        Assert.True(Path.IsPathFullyQualified(Read("--data", "here").Folder!));
    }

    [Fact]
    public void Nothing_after_a_link_is_an_option()
    {
        var read = Read("--quiet", "irc://irc.example.org/cats", "--command", "/quit", "--no-such", "ircs://irc.example.org");
        Assert.Equal(["irc://irc.example.org/cats", "ircs://irc.example.org"], read.Items);
        Assert.Empty(read.Commands);

        // Neither after a link that can't be read, however it was put on the command line.
        read = Read("irc:x\" y", "--command", "/quit");
        Assert.Empty(read.Items);
        Assert.Empty(read.Commands);
    }

    [Theory]
    [InlineData("--connect")]
    [InlineData("--connect", "--join", "cats")]
    [InlineData("--connect=")]
    [InlineData("--connect", "a", "-c", "b")]
    [InlineData("--join", "a,b")]
    [InlineData("--join", "a b")]
    [InlineData("--nick", "two words")]
    [InlineData("--nick", "1st")]
    [InlineData("--command", "/say a\nQUIT")]
    [InlineData("--temp=yes")]
    [InlineData("--temp", "--data", "somewhere")]
    [InlineData("--what")]
    [InlineData("what")]
    public void What_is_wrong_is_said(params string[] args) => Assert.EndsWith(".", Assert.Throws<FormatException>(() => Read(args)).Message, StringComparison.Ordinal);

    [Fact]
    public void A_running_program_gets_only_what_it_can_do()
    {
        var text = Read("--connect", "Example Net", "--join", "#cats", "--nick", "ann", "--command", "/say \"hi\"", "--data", "x", "--no-scripts").ToText();
        Assert.DoesNotContain('\n', text);
        var read = StartOptions.FromText(text)!;
        Assert.Equal(("Example Net", "#cats", "ann", "/say \"hi\""), (read.Connect, read.Channel, read.Nick, Assert.Single(read.Commands)));
        Assert.True(read is { Folder: null, LeavesExtensions: true, StaysOffline: false });
        Assert.Null(StartOptions.FromText("irc://irc.example.org/cats"));
        Assert.Null(StartOptions.FromText("--start {"));
    }

    [Fact]
    public void Only_folders_for_one_time_are_deleted()
    {
        var folder = TemporaryData.Make();
        File.WriteAllText(Path.Combine(folder, "settings.json"), "{}");
        Assert.True(TemporaryData.IsOne(folder));
        Assert.False(TemporaryData.IsOne(""));
        Assert.Equal(folder, Read("--temp", "--data", folder).Folder);
        Assert.Null(TemporaryData.Delete(folder));
        Assert.False(Directory.Exists(folder));
        Assert.All([Path.GetTempPath(), Path.Combine(Path.GetTempPath(), "other"), Path.Combine(folder, "in"), Path.Combine(folder, "..")], f =>
        {
            Assert.False(TemporaryData.IsOne(f));
            Assert.Throws<ArgumentException>(() => TemporaryData.Delete(f));
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_first_nick_stays_and_a_later_one_is_for_now(bool isFirst) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config();
        config.Nick = isFirst ? "" : "me";
        await using var t = new TestApp(config) { Server = server };
        t.App.Take(Read("--nick", "ann"));
        Assert.Equal((isFirst ? "ann" : "me", isFirst), (t.Network.Config.Nick, t.App.Settings.IsSetUp));
        Assert.Equal("ann", t.Network.Nick);
        await t.App.StartAsync();
        await server.Accept(nick: "ann");
        Assert.Contains("NICK ann", server.Received);
    });

    [Fact]
    public void It_connects_joins_and_runs_commands() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config();
        config.ConnectAtStart = false;
        config.Conversations.Add(new() { Name = "#cats", SkipsJoin = true });
        config.Channels.Add(new() { Name = "#cats", Keeping = ChannelKeeping.Chosen });
        await using var t = new TestApp(config) { Server = server };
        await t.App.StartAsync();
        Assert.Equal(ConnectionState.Disconnected, t.Network.State);
        var follow = t.App.FollowAsync(Read("--connect", t.Network.Title.ToUpperInvariant(), "--join", "cats", "--command", "/say hello"));
        await server.Accept();
        await server.Expect("JOIN #cats");
        await server.Send(":me!u@h JOIN #cats", ":s 366 me #cats :End");
        Assert.Equal("PRIVMSG #cats hello", await server.Expect("PRIVMSG"));
        await follow;
        Assert.Equal("#cats", t.App.Current?.Name);
        Assert.False(t.Conversation("#cats").JoinsOnConnect);

        // Asked for once more while it runs.
        t.App.Current = t.Network.Server;
        await t.App.FollowAsync(Read("--connect", t.Network.Title, "--join", "#cats"), isRunning: true);
        Assert.Equal("#cats", t.App.Current?.Name);
        Assert.Single(t.App.Networks);
    });

    [Fact]
    public void A_nick_is_used_while_it_runs_too() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");

        var wishes = StartOptions.FromText(Read("--nick", "ann", "--no-connect", "--no-scripts").ToText())!;
        await t.App.FollowAsync(wishes, isRunning: true);
        await server.Expect("NICK ann");
        Assert.Contains(t.Listener.Said, s => s.Contains("running already, so --no-connect and --no-scripts weren't used", StringComparison.Ordinal));

        // One that is chosen in the settings later counts again.
        await t.Network.DisconnectAsync();
        t.Network.UseForNow("ann");
        var changed = t.Network.Config.Copy();
        changed.Nick = "bea";
        t.Network.Reconfigure(changed);
        Assert.Equal("bea", t.Network.Nick);
    });

    [Fact]
    public void Nothing_is_connected_to_or_loaded_when_asked() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        t.App.Take(Read("--no-connect", "--no-scripts"));
        await t.App.StartAsync();
        Assert.Equal(ConnectionState.Disconnected, t.Network.State);
        Assert.True(t.App.LeavesExtensions);
        await t.App.FollowAsync(Read("--connect", "nowhere"));
        Assert.Contains(t.Listener.Said, s => s.Contains("There is no network nowhere", StringComparison.Ordinal));

        // One that everyone's list has at first comes back when it was removed.
        Assert.Equal("irc.stormux.org", Commands.ServerFor(t.App, "stormux", out var at, out _)?.Config.Host);
        Assert.Null(at);
    });
}
