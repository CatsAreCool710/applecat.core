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

/// <summary>Commands with a ^ in front, and commands that run others.</summary>
public class HushedTests
{
    private static Task<bool> Type(TestApp t, Conversation here, string text) => Commands.TypedAsync(t.App, here, text);

    [Fact]
    public void Canceling_a_paste_says_the_total_just_once() => OneThread.Run(async () =>
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(ModelTests.Noon);
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config("#a"), clock: clock, pace: Irc.Net.SendPace.Usual) { Server = server };
        t.App.Preferences.SoundSwitches[SoundEvent.SendFailed] = true;
        await t.App.StartAsync();
        await server.Accept("echo-message");
        await server.Expect("JOIN");
        await server.Send(":me!u@h JOIN #a", ":s 366 me #a :End");
        await t.Until(() => t.Conversation("#a").IsIn, "joined");
        var here = t.Conversation("#a");
        t.App.Current = here;
        for (var i = 0; i < 12; i++)
        {
            Assert.True(await Type(t, here, $"paste {i}"));
        }

        await t.Until(() => here.Lines.Count(l => l.SendState == SendState.Sending) == 12, "the paste");
        t.Listener.Take();
        Assert.True(await Type(t, here, "/cancel"));
        await server.Send(":ann!u@h PRIVMSG #a :after cancel");
        await t.Until(() => here.Lines.Any(l => l.Text == "after cancel"), "after the cancellations");
        clock.Advance(TimeSpan.FromSeconds(1));
        t.App.Tick();
        var failed = here.Lines.Count(l => l.SendState == SendState.Failed);
        Assert.InRange(failed, 2, 12);
        var summary = $"{failed} messages not sent in #a";
        Assert.Equal("! " + summary, Assert.Single(t.Listener.Said, s => s.Contains("not sent", StringComparison.OrdinalIgnoreCase)));
        Assert.Single(here.Lines, l => l.Text == summary);
        Assert.Single(t.Sounds, sound => sound == SoundEvent.SendFailed);
    });

    [Theory]
    [InlineData(1, false)]
    [InlineData(6, true)]
    [InlineData(12, false)]
    public void Failures_of_a_paste_are_spoken_together_after_the_reason(int count, bool lost) => OneThread.Run(async () =>
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(ModelTests.Noon);
        await using var t = ModelTests.InChannel(out var channel, clock);
        t.App.Preferences.SoundSwitches[SoundEvent.SendFailed] = true;
        for (var i = 0; i < count; i++)
        {
            t.Network.Handle(new Irc.Session.MessageQueuedEvent(i, "#a", $"piece {i}", Irc.Session.MessageKind.Message));
        }

        for (var i = 0; i < count; i++)
        {
            t.Network.Handle(new Irc.Session.SendFailedEvent(i, "#a", $"piece {i}", "Canceled", false));
        }

        if (lost)
        {
            t.Network.Handle(new Irc.Net.DisconnectedEvent(Irc.Net.DisconnectReason.Lost, "", null, null));
        }

        clock.Advance(TimeSpan.FromSeconds(1));
        t.App.Tick();
        Assert.Equal(count, channel.Lines.Count(l => l.SendState == SendState.Failed));
        var report = count == 1 ? "Not sent: me: piece 0, Canceled" : $"{count} messages not sent in #a";
        Assert.Equal(lost ? [$"{t.Network.SpokenName}: Connection lost", report] : [report], t.Listener.Take());
        Assert.Equal(1, t.Sounds.Count(e => e == SoundEvent.SendFailed));
    });

    [Theory]
    [InlineData("batch echo-message")]
    [InlineData("batch")]
    public void Nothing_of_a_hidden_command_is_shown_or_said(string capabilities) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config();
        config.CommandsOnConnect = ["/^msg NickServ first", "/^ns second", "/msg NickServ third"];
        await using var t = new TestApp(config) { Server = server };
        var echoes = capabilities.Contains("echo", StringComparison.Ordinal);
        async Task Sent(string text)
        {
            var line = await server.Expect("PRIVMSG");
            Assert.EndsWith(text, line, StringComparison.Ordinal);
            if (echoes)
            {
                await server.Send($":me!u@h {line}");
            }
        }

        await t.App.StartAsync();
        await server.Accept(capabilities);
        await Sent("first");
        await Sent("second");
        await Sent("third");
        var here = t.Network.Server;
        t.App.Current = here;
        List<ChatLine> All() => [.. t.Network.Conversations.Append(here).Distinct().SelectMany(c => c.Lines)];
        await t.Until(() => t.Network.IsConnected && (!echoes || All().Exists(l => l.Text == "third")), "connected");
        Assert.DoesNotContain(All(), l => l.Text is "first" or "second");

        t.Listener.Take();
        var count = All().Count;
        Assert.True(await Type(t, here, "/^msg bot hello"));
        await Sent("hello");
        await server.Send(":bot!u@h PRIVMSG me :answer");
        await t.Until(() => All().Exists(l => l.Text == "answer"), "the answer");
        Assert.DoesNotContain(All(), l => l.Text == "hello");
        Assert.DoesNotContain(t.Listener.Take(), s => s.Contains("hello", StringComparison.Ordinal));

        // The same words again, without it, are shown.
        Assert.True(await Type(t, here, "/msg bot hello"));
        await Sent("hello");
        await t.Until(() => All().Exists(l => l is { Text: "hello", IsOwn: true }), "the message");
        Assert.True(count > 0);
    });

    [Fact]
    public void What_goes_wrong_is_told_anyway() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var here = t.Network.Server;
        t.App.Current = here;
        var count = here.Lines.Count;
        Assert.True(await Type(t, here, "/^echo psst"));
        Assert.True(await Type(t, here, "/^set"));
        t.App.Settings.Aliases["both"] = "/echo one ; /^echo two";
        Assert.True(await Type(t, here, "/^both"));
        Assert.Equal((count, 0), (here.Lines.Count, t.Listener.Take().Length));
        Assert.True(await Type(t, here, "/both"));
        Assert.Equal("one", here.Lines[^1].Text);

        Assert.False(await Type(t, here, "/^network connect Nowhere"));
        Assert.False(await Type(t, here, "/^nothing"));
        Assert.StartsWith("There is no command nothing", here.Lines[^1].Text, StringComparison.Ordinal);
        Assert.Equal(["one", "There is no network Nowhere", "There is no command nothing. To send it as a message, start with //"],
            here.Lines.Skip(count).Where(l => l.Kind == LineKind.Info).Select(l => l.Text));
        Assert.False(await Type(t, here, "/^msg ann hi"));
        Assert.Equal("Not connected", here.Lines[^1].Text);
    });

    [Fact]
    public void A_hidden_command_is_known_as_the_command_it_is() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var here = t.Network.Server;
        Assert.True(Commands.HasSecret(t.App, here, "/^msg NickServ identify hunter2"));
        Assert.True(Commands.HasSecret("/^msg NickServ identify hunter2"));
        Assert.True(Commands.HasSecret("^ns identify hunter2"));
        Assert.False(Commands.HasSecret(t.App, here, "/^msg ann hi"));

        // Bots of channels want a password too.
        Assert.True(Commands.HasSecret(t.App, here, "/msg bot op hunter2"));
        Assert.True(Commands.HasSecret("msg bot invite #cats hunter2 ; /wait 2"));
        Assert.False(Commands.HasSecret(t.App, here, "/msg bot op"));
        Assert.False(Commands.HasSecret(t.App, here, "/msg bot invite #cats"));
        Assert.True(Commands.HasSecret(t.App, here, "/channel add -botcmd 'msg bot op hunter2' #cats Net"));
        Assert.True(await Type(t, here, "/channel add -botcmd 'msg bot op hunter2' #cats Net"));
        Assert.True(await Type(t, here, "/channel list"));
        Assert.DoesNotContain(here.Lines, l => l.Text.Contains("hunter2", StringComparison.Ordinal));

        string Tab(string typed)
        {
            var found = Completion.Start(here, typed, typed.Length)!;
            found.Move(1);
            return found.Text;
        }

        Assert.Equal("/^whois ", Tab("/^whoi"));
        Assert.Equal("/^network modify ", Tab("/^network mod"));
        Assert.Null(Completion.Suggest(here, "/^", 2));
        Assert.Equal(["/^msg bot hi", "/wait 2", "/join #a"], NetworkDraft.ReadCommands("/^msg bot hi; wait 2000; join #a"));
    });

    [Fact]
    public void Runs_a_command_in_every_place_of_a_kind() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.Network.OpenChat("ann");
        t.Network.OpenChat("bob");
        Assert.True(await Type(t, t.Network.Server, "/foreach query /echo This is $C"));
        Assert.Equal(["This is ann", "This is bob"], t.Network.Conversations.Where(c => c.IsPrivate).Select(c => c.Lines[^1].Text));
        Assert.True(await Type(t, t.Network.Server, "/close ann"));
        Assert.Null(t.Network.Find("ann"));
        Assert.False(await Type(t, t.Network.Server, "/foreach dog /echo hi"));
        Assert.False(await Type(t, t.Network.Server, "/foreach channel /echo hi"));

        var file = Path.Combine(Path.GetTempPath(), $"applecat-{Guid.NewGuid():N}.txt");
        try
        {
            await File.WriteAllLinesAsync(file, Enumerable.Range(1, 250).Select(i => $"line {i}"), TestContext.Current.CancellationToken);
            Assert.True(await Type(t, t.Network.Server, $"/cat {file}"));
            Assert.StartsWith("Those are the first 200 lines", t.Network.Server.Lines[^1].Text, StringComparison.Ordinal);
            Assert.True(await Type(t, t.Network.Server, $"/cat -all {file}"));
            Assert.Equal("line 250", t.Network.Server.Lines[^1].Text);
        }
        finally
        {
            File.Delete(file);
        }

        Assert.False(await Type(t, t.Network.Server, "/cat nothing-here.txt"));
        Assert.True(await Type(t, t.Network.Server, "/rmrejoins"));
        Assert.True(await Type(t, t.Network.Server, "/beep"));
    });
}
