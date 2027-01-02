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
using AppleCat.Core.Extensions;
using Microsoft.Extensions.Time.Testing;

namespace AppleCat.Core.Tests;

/// <summary>What a command answers can be read on the screen, and isn't only spoken.</summary>
public sealed class AnswerTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("applecat-tests-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>One that does nothing by itself, for the test to use as a plugin would.</summary>
    private static Extension Loaded(TestApp t)
    {
        Directory.CreateDirectory(t.App.Extensions.ScriptFolder);
        File.WriteAllText(Path.Combine(t.App.Extensions.ScriptFolder, "tester.js"), "// For tests");
        Assert.Null(t.App.Extensions.Load("tester", isPlugin: false));
        return t.App.Extensions.Loaded.Single();
    }

    [Theory]
    [InlineData("/network connect", "/network ")]
    [InlineData("/network disconnect", "/network ")]
    [InlineData("/unalias", "/unalias NAME")]
    [InlineData("/goto", "/goto NAME")]
    [InlineData("/soundprofile remove", "/soundprofile ")]
    [InlineData("/soundprofile remove Default", "can't be removed")]
    [InlineData("/soundprofile save", "/soundprofile ")]
    [InlineData("/colortheme save", "/colortheme ")]
    [InlineData("/colortheme add", "/colortheme ")]
    [InlineData("/colortheme export", "/colortheme ")]
    [InlineData("/unfriend zed", "zed isn't a friend")]
    [InlineData("/unbridge zed", "zed isn't marked as a relay bot")]
    [InlineData("/network disconnect Net", "Net isn't connected")]
    [InlineData("/set density custom", "message_spacing")]
    [InlineData("/part #nope", "You aren't in #nope")]
    public void A_command_says_what_was_missing(string text, string expected) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var here = t.App.Current = t.Network.Server;
        Assert.False(await Commands.TypedAsync(t.App, here, text));
        Assert.Contains(expected, here.Lines[^1].Text, StringComparison.Ordinal);
        Assert.Contains(expected, t.Listener.Said[^1], StringComparison.Ordinal);
    });

    [Fact]
    public void A_timer_replacing_another_says_so() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var here = t.App.Current = t.Network.Server;
        Assert.True(await Commands.TypedAsync(t.App, here, "/timer Tea 1 60 echo one"));
        Assert.Equal("Tea is started", here.Lines[^1].Text);
        Assert.True(await Commands.TypedAsync(t.App, here, "/timer tea 1 30 echo two"));
        Assert.Equal("tea is started in place of the one before", here.Lines[^1].Text);
        Assert.Single(t.App.Timers);
    });

    [Fact]
    public void An_answer_is_a_line_where_the_command_was_typed() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: _folder);
        var here = t.App.Current = t.Network.Server;
        var its = Loaded(t);
        its.AddCommand("mine", "", "Tells only you", c => c.TellAsync("/me hears $N"));
        its.AddCommand("said", "", "Answers as older plugins do", c =>
        {
            c.App.Announcer.Answer("Nothing is playing");
            return Task.FromResult(false);
        });
        its.AddCommand("many", "", "Lists some", c =>
        {
            c.Show("One");
            c.Show("Two");
            c.App.Announcer.Answer("2 listed");
            return Task.FromResult(true);
        });

        async Task<string[]> Lines(string command)
        {
            var before = here.Lines.Count;
            await Commands.TypedAsync(t.App, here, command);
            return [.. here.Lines.Skip(before).Where(l => l.Kind != LineKind.Day).Select(l => l.Text)];
        }

        Assert.Equal(["me hears me"], await Lines("/mine -me"));
        Assert.Equal("me hears me", t.App.Announcer.Last);
        Assert.Equal(["Nothing is playing"], await Lines("/said"));
        Assert.Equal("Nothing is playing", t.App.Announcer.Last);

        // How many there were can be read again too.
        Assert.Equal(["One", "Two", "2 listed"], await Lines("/many"));
        Assert.Equal("2 listed", t.App.Announcer.Last);

        // What a window says isn't about the command that opened it.
        t.App.WindowAsked += (_, _, _) => t.App.Announcer.Answer("31 found");
        Assert.Empty(await Lines("/search cats"));
        t.App.HasDialog = true;
        Assert.Empty(await Lines("/said"));
    });

    [Fact]
    public void Links_and_kept_buffers_are_read_out_as_other_lists_are() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var here = t.App.Current = t.Network.Server;
        here.Lines.Add(new ChatLine(t.App.Wording) { Kind = LineKind.Message, Level = Levels.Public, Sender = "ann", Text = "see https://example.org/cats", Time = t.App.Clock.GetUtcNow() });
        await Commands.TypedAsync(t.App, here, "/urls");
        Assert.Equal("1 link. 1. ann: https://example.org/cats.", t.App.Announcer.Last);
        await Commands.TypedAsync(t.App, here, "/set speech_list count");
        await Commands.TypedAsync(t.App, here, "/url -all");
        Assert.Equal("1 link listed", t.App.Announcer.Last);

        // The terminal has no such setting, so the one of the window version doesn't count there.
        t.App.Client = new InTerminal();
        await Commands.TypedAsync(t.App, here, "/urls");
        Assert.Equal("1 link. 1. ann: https://example.org/cats.", t.App.Announcer.Last);
    });

    private sealed class InTerminal : IClientActions
    {
        public IReadOnlyList<ClientAction> Actions => [];

        public string Input { get; set; } = "";

        public string? Bind(string action, string? keys) => null;

        public bool Can(ClientAbility ability) => ability != ClientAbility.Windows;
    }

    [Theory]
    [InlineData("-clear sounds", "sounds", "off")]
    [InlineData("-clear notifications", "notifications", "off")]
    [InlineData("-default protected", "protected", "off")]
    [InlineData("-default join_on_connect", "join_on_connect", "off")]
    public void A_setting_of_a_channel_can_be_put_back(string typed, string name, string expected) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var channel = t.App.Current = t.Network.Open("#a", ConversationKind.Channel);
        channel.IsProtected = true;
        Assert.True(await Commands.TypedAsync(t.App, channel, "/chanset " + typed), t.App.Announcer.Last);
        Assert.Equal(expected, Options.Here.Single(o => o.Name == name).Read(channel));
        Assert.Contains(name, CommandCompletion.After(channel, ["chanset", "-default"], "") ?? []);
    });

    [Fact]
    public void A_setting_of_a_network_can_be_turned_off_by_clearing_it() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/network set -clear log"), t.App.Announcer.Last);
        Assert.Equal("off", Options.Network.Single(o => o.Name == "log").Read(t.Network.Config));
    });

    [Fact]
    public void A_plugin_can_look_up_its_variables_before_they_are_filled_in() => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var t = new TestApp(clock: clock, folder: _folder);
        t.App.Current = t.Network.Server;
        var its = Loaded(t);
        var (heat, asked, isStuck) = ("", new List<string>(), false);
        its.AddVariable("heat", "how hot it is", () => heat);
        its.AddVariable("other", "something else", () => "x");
        its.OnVariablesWanted(async names =>
        {
            asked.Add(string.Join(' ', names));
            await (isStuck ? Task.Delay(Timeout.Infinite) : Task.Delay(1));
            heat = "50 degrees";
        });
        var full = $"${its.VariableSpace}.heat";

        Assert.True(await t.App.TellAsync(t.App.Current, $"It is {full} on ${{{its.VariableSpace}.nothing}} $time", isOnlyForUser: true));
        Assert.StartsWith("It is 50 degrees on ", t.App.Current.Lines[^1].Text, StringComparison.Ordinal);
        Assert.Equal(["heat"], asked);

        // Only when they are in it.
        await t.App.TellAsync(t.App.Current, "It is $time", isOnlyForUser: true);
        Assert.Single(asked);

        heat = "";
        t.App.Settings.Aliases["warm"] = $"echo {full}";
        await Commands.TypedAsync(t.App, t.App.Current, "/warm");
        Assert.Equal("50 degrees", t.App.Current.Lines[^1].Text);
        heat = "";
        await Commands.KeyedAsync(t.App, t.App.Current, $"/echo now {full}");
        Assert.Equal("now 50 degrees", t.App.Current.Lines[^1].Text);

        // One that never ends is waited for only so long.
        isStuck = true;
        var late = Commands.KeyedAsync(t.App, t.App.Current, $"/echo then {full}");
        Assert.False(late.IsCompleted);
        clock.Advance(TimeSpan.FromSeconds(11));
        await late;
        Assert.Equal("then 50 degrees", t.App.Current.Lines[^1].Text);
    });

    [Fact]
    public void What_a_plugin_offers_for_the_status_bar_is_there_when_it_is_turned_on() => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var t = new TestApp(clock: clock, folder: _folder);
        t.App.Current = t.Network.Server;
        var its = Loaded(t);
        var track = "Song";
        its.AddVariable("track", "what plays", () => track);
        its.OfferStatus("What is playing", "Playing $track", TimeSpan.FromSeconds(5), fill => Task.FromResult(track.Length > 0 ? fill() : null));
        async Task Pass()
        {
            clock.Advance(TimeSpan.FromSeconds(6));
            t.App.Tick();
            await Task.Yield();
        }

        await Pass();
        Assert.Empty(t.App.Extensions.StatusTexts);

        // It doesn't wait for the next time to look.
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/set tester.statusbar on"));
        Assert.Equal(["Playing Song"], t.App.Extensions.StatusTexts);
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/set tester.statusbar_format $track plays"));
        Assert.Equal(["Song plays"], t.App.Extensions.StatusTexts);
        track = "";
        await Pass();
        Assert.Empty(t.App.Extensions.StatusTexts);

        // The menu has it too.
        track = "Song";
        var action = Assert.Single(t.App.Extensions.Actions, a => a.Group == "Status bar");
        action.Run();
        Assert.Equal("What is playing in the status bar: off", t.App.Announcer.Last);
        Assert.Empty(t.App.Extensions.StatusTexts);
    });
}
