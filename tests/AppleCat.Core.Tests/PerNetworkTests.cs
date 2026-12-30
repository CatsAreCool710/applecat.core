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
using AppleCat.Irc.Protocol;
using AppleCat.Irc.Session;

namespace AppleCat.Core.Tests;

/// <summary>What a network, or a channel, has different from the rest, and what logs look like.</summary>
public sealed class PerNetworkTests : IDisposable
{
    private static readonly DateTimeOffset Noon = new(new DateTime(2026, 12, 26, 12, 0, 0, DateTimeKind.Local));
    private readonly string _folder = Directory.CreateTempSubdirectory("applecat-logs").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [InlineData("I need helpful cats", "*help*", true)]
    [InlineData("I need helpful cats", "help", false)]
    [InlineData("I need helpful cats", "help*", true)]
    [InlineData("I need helpful cats", "*help", false)]
    [InlineData("Is that so? Really?", "really?", true)]
    [InlineData("reallyx", "really?", false)]
    [InlineData("a Good Morning, all", "good morn*", true)]
    [InlineData("see #helpdesk", "#help*", true)]
    [InlineData("l'École est finie", "école", true)]
    [InlineData("chelp", "help*", false)]
    public void Highlight_words_can_have_wildcards(string text, string word, bool isIn) =>
        Assert.Equal(isIn, Mentions.IsIn(text, "", [word], CaseMapping.Rfc1459));

    [Theory]
    [InlineData("invited")]
    [InlineData("reacted x")]
    [InlineData("removed the reaction x")]
    public void Invitations_and_reactions_follow_the_network_choice_for_mentions(string action) => OneThread.Run(async () =>
    {
        await using var t = ModelTests.InChannel(out var a);
        var b = t.App.AddNetwork(new NetworkConfig { Name = "Other", Host = "other.test", Nick = "me", ConnectAtStart = false }).Open("#b", ConversationKind.Channel);
        b.IsIn = true;
        Assert.True(await Commands.TypedAsync(t.App, a, "/network set speech_mentions off"));
        Assert.True(await Commands.TypedAsync(t.App, b, "/network set speech_mentions on"));

        foreach (var here in new[] { a, b })
        {
            t.App.Current = here;
            var network = here.Network;
            network.Handle(ModelTests.Said("me", "hello", here.Name, id: "1", isOwn: true));
            t.Listener.Take();
            if (action == "invited")
            {
                network.Handle(new InvitedEvent("#cats", "me", new IrcSource("ann", "u", "h"), true) { Time = t.App.Clock.GetUtcNow() });
            }
            else
            {
                network.Handle(new ReactionEvent(new IrcSource("ann"), here.Name, "1", "x", true, false));
                if (action == "removed the reaction x")
                {
                    t.Listener.Take();
                    network.Handle(new ReactionEvent(new IrcSource("ann"), here.Name, "1", "x", false, false));
                }
            }

            var heard = t.Listener.Take();
            if (here == a)
            {
                Assert.Empty(heard);
            }
            else
            {
                Assert.Contains("ann " + action, Assert.Single(heard), StringComparison.Ordinal);
            }
        }
    });

    [Fact]
    public void A_network_and_a_channel_have_settings_of_their_own() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config("#a", "#b")) { Server = server };
        await t.App.StartAsync();
        await server.Accept();
        await server.Send(":me!u@h JOIN #a", ":me!u@h JOIN #b");
        await t.Until(() => t.Network.Find("#b")?.IsIn == true, "joined");
        var (a, b) = (t.Conversation("#a"), t.Conversation("#b"));
        t.App.Current = a;
        async Task Type(string text) => await Commands.TypedAsync(t.App, a, text);

        await Type("/hilight -network purr*");
        await Type("/hilight -channel tuna");
        Assert.Equal(["purr*"], t.Network.Config.MentionWords);
        Assert.Equal(["tuna"], a.MentionWords);
        await Type("/hilight");
        Assert.Contains("purr* on Net; tuna in #a", t.App.Announcer.Last, StringComparison.Ordinal);
        await server.Send(":ann!u@h PRIVMSG #a :tuna here", ":ann!u@h PRIVMSG #b :tuna there", ":ann!u@h PRIVMSG #b :purring");
        await t.Until(() => b.Lines.Any(l => l.Text == "purring"), "all");
        Assert.True(a.Lines.Single(l => l.Text == "tuna here").IsMention);
        Assert.False(b.Lines.Single(l => l.Text == "tuna there").IsMention);
        Assert.True(b.Lines.Single(l => l.Text == "purring").IsMention);

        // Speech for the whole network, and a channel that differs.
        t.Listener.Take();
        t.Network.Config.Spoken.WhenNotOpen = true;
        t.Network.Config.Filters = ["spam"];
        await server.Send(":ann!u@h PRIVMSG #b :spam spam", ":ann!u@h PRIVMSG #b :heard");
        await t.Until(() => t.Listener.Said.Exists(s => s.Contains("heard", StringComparison.Ordinal)), "heard");
        Assert.DoesNotContain(b.Lines, l => l.Text.Contains("spam", StringComparison.Ordinal));
        t.Listener.Take();
        b.Speaks = false;
        await server.Send(":ann!u@h PRIVMSG #b :not heard", ":ann!u@h PRIVMSG #a :last");
        await t.Until(() => t.Listener.Said.Exists(s => s.Contains("last", StringComparison.Ordinal)), "last");
        Assert.DoesNotContain(t.Listener.Said, s => s.Contains("not heard", StringComparison.Ordinal));

        // Sounds and notifications go by the network's choice too.
        t.Alerts.Clear();
        t.Sounds.Clear();
        (t.Network.Config.MutesSounds, t.Network.Config.MutesNotifications) = (true, true);
        await server.Send(":ann!u@h PRIVMSG #a :me: tuna", ":ann!u@h PRIVMSG #a :end");
        await t.Until(() => a.Lines.Any(l => l.Text == "end"), "end");
        Assert.Empty(t.Alerts);
        Assert.DoesNotContain(SoundEvent.Mention, t.Sounds);
        await Type("/network set notify nothing");
    });

    [Fact]
    public void A_conversation_is_spoken_with_its_network_when_it_could_be_on_another() => OneThread.Run(async () =>
    {
        using var one = new ScriptedServer();
        using var two = new ScriptedServer();
        var second = two.Config("#b");
        (second.Name, second.SpokenName) = ("Other", "Oh");
        await using var t = new TestApp(settings: new Settings { Networks = [one.Config("#a"), second] }) { Server = one };
        await t.App.StartAsync();
        await Task.WhenAll(one.Accept(), two.Accept());
        await one.Send(":me!u@h JOIN #a");
        await two.Send(":me!u@h JOIN #b");
        var other = t.App.Networks[1];
        await t.Until(() => other.Find("#b")?.IsIn == true && t.Network.Find("#a")?.IsIn == true, "joined");
        t.App.Current = t.Conversation("#a");
        t.Listener.Take();
        await two.Send(":ann!u@h PRIVMSG #b :me: hello");
        await t.Until(() => t.Listener.Said.Exists(s => s.Contains("hello", StringComparison.Ordinal)), "the mention");
        Assert.Contains(t.Listener.Take(), s => s.Contains("ann on #b, Oh: me: hello", StringComparison.Ordinal));
        other.Config.SpeechFormats.Channel = "{nick} says {message}";
        await two.Send(":ann!u@h PRIVMSG #b :me: again");
        await t.Until(() => t.Listener.Said.Exists(s => s.Contains("again", StringComparison.Ordinal)), "the second");
        Assert.Contains("ann says me: again", t.Listener.Said);

        async Task<string> Hear(ScriptedServer from, string where, string text)
        {
            await from.Send($":ann!u@h PRIVMSG {where} :me: {text}");
            await t.Until(() => t.Listener.Said.Exists(s => s.Contains(text, StringComparison.Ordinal)), text);
            return t.Listener.Said.Last(s => s.Contains(text, StringComparison.Ordinal));
        }

        // Never, wherever a format has it. In the open conversation only where the format for that has it.
        other.Config.SpeechFormats.Channel = "";
        t.App.Preferences.SpokenNetwork = SpokenNetwork.Never;
        Assert.Contains("ann on #b: me: one", await Hear(two, "#b", "one"), StringComparison.Ordinal);
        t.App.Preferences.SpokenNetwork = SpokenNetwork.Always;
        Assert.Contains("ann on #b, Oh: me: two", await Hear(two, "#b", "two"), StringComparison.Ordinal);
        Assert.EndsWith("ann: me: three", await Hear(one, "#a", "three"), StringComparison.Ordinal);
        t.App.Preferences.SpeechFormats.Message = "{nick}[ on {network}]: {message}";
        Assert.EndsWith("ann on Net: me: four", await Hear(one, "#a", "four"), StringComparison.Ordinal);
        t.App.Preferences.SpokenNetwork = SpokenNetwork.Several;
        Assert.EndsWith("ann on Net: me: five", await Hear(one, "#a", "five"), StringComparison.Ordinal);
        await other.DisconnectAsync();
        Assert.EndsWith("ann: me: six", await Hear(one, "#a", "six"), StringComparison.Ordinal);
        two.Hang();
    });

    [Fact]
    public void Traffic_of_those_who_said_nothing_can_be_hidden_and_lines_follow_each_other() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config("#a")) { Server = server };
        t.App.Preferences.HidesIdleTraffic = true;
        await t.App.StartAsync();
        await server.Accept();
        await server.Send(":me!u@h JOIN #a", ":s 353 me = #a :me ann bob", ":s 366 me #a :End", ":cat!u@h JOIN #a", ":ann!u@h PRIVMSG #a :one", ":ann!u@h PRIVMSG #a :two", ":bob!u@h PRIVMSG #a :three",
            ":ann!u@h NICK anna", ":anna!u@h PART #a", ":cat!u@h PART #a", ":bob!u@h PRIVMSG #a :end");
        var a = t.Conversation("#a");
        await t.Until(() => a.Lines.Any(l => l.Text == "end"), "all");
        Assert.DoesNotContain(a.Lines, l => l.Text.Contains("cat", StringComparison.Ordinal));
        Assert.Contains(a.Lines, l => l.Text.Contains("anna left", StringComparison.Ordinal));
        Assert.False(a.Lines.Single(l => l.Text == "one").IsContinued);
        Assert.True(a.Lines.Single(l => l.Text == "two").IsContinued);
        Assert.False(a.Lines.Single(l => l.Text == "three").IsContinued);
    });

    [Fact]
    public void Ctcp_replies_and_default_messages_are_the_users_own() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config("#a")) { Server = server };
        await t.App.StartAsync();
        await server.Accept();
        await server.Send(":me!u@h JOIN #a");
        await t.Until(() => t.Network.Find("#a")?.IsIn == true, "joined");
        var a = t.Conversation("#a");
        t.App.Current = a;
        async Task<string> Type(string text)
        {
            await Commands.TypedAsync(t.App, a, text);
            return t.App.Announcer.Last;
        }

        async Task<string> Ask(string what)
        {
            await server.Send($":ann!u@h PRIVMSG me :\u0001{what}\u0001");
            return await server.Expect("NOTICE ann");
        }

        // Three at most, as no more are answered within half a minute.
        Assert.Contains("PING $N 5", await Ask("PING $N 5"), StringComparison.Ordinal);

        // What is changed counts at once, and the network's own goes first.
        Assert.Equal("ctcp_version_reply: cats of $N", await Type("/set ctcp_version_reply cats of $N"));
        Assert.Contains("VERSION cats of me", await Ask("VERSION"), StringComparison.Ordinal);
        Assert.Equal("CTCP VERSION on Net: cats", await Type("/ctcpreplies -network version cats"));
        Assert.Contains("VERSION cats", await Ask("VERSION"), StringComparison.Ordinal);
        Assert.StartsWith("There is no reply", await Type("/ctcpreplies nothing"), StringComparison.Ordinal);

        Assert.Equal("AppleCat " + ChatApp.Version, Variables.Fill(CtcpText.Usual["VERSION"], t.Network));
        await Type("/network set away_message asleep on $network");
        await Type("/away");
        Assert.EndsWith("asleep on Net", await server.Expect("AWAY"), StringComparison.Ordinal);
        await Type("/set kick_message shoo $$5");
        await Type("/kick bob");
        Assert.EndsWith("shoo $5", await server.Expect("KICK"), StringComparison.Ordinal);
        await Type("/kick bob as $N typed");
        Assert.EndsWith("as $N typed", await server.Expect("KICK"), StringComparison.Ordinal);
        await Type("/set part_message bye from $app");
        await Type("/part");
        Assert.EndsWith($"bye from AppleCat {ChatApp.Version}", await server.Expect("PART"), StringComparison.Ordinal);
        await t.Network.DisconnectAsync();
        Assert.EndsWith("Leaving", await server.Expect("QUIT"), StringComparison.Ordinal);
    });

    [Fact]
    public void Ctcp_replies_read_and_write_as_text_and_come_back_from_a_file()
    {
        var read = CtcpText.Read("version cats 1.4\r\n\r\ndcc no\r\nTIME\nx-cat  meow $N ");
        Assert.Equal("TIME\nVERSION cats 1.4\nX-CAT meow $N", CtcpText.Write(read).ReplaceLineEndings("\n"));
        var store = new SettingsStore(_folder);
        store.Save(new Settings { Preferences = new() { CtcpReplies = read }, Networks = [new() { Name = "Net", Host = "h", CtcpReplies = read }] });
        var back = new SettingsStore(_folder).Load();
        Assert.Equal("cats 1.4", back.Preferences.CtcpReplies["version"]);
        Assert.Equal("", back.Networks.First(n => n.Name == "Net").CtcpReplies["Time"]);
    }

    [Theory]
    [InlineData("{network}/{year}/{name} {month}-{day}.txt", null)]
    [InlineData("{network}/{nick}.log", "There is no {nick}")]
    [InlineData("{name", "has no }")]
    [InlineData("{network}.log", null)]
    [InlineData("C:/{name}.log", null)]
    [InlineData("", "Type a name")]
    [InlineData("{name}/", "end with a slash")]
    public void Names_for_logs_are_checked(string pattern, string? problem)
    {
        var got = LogStyle.WhyNotName(pattern);
        Assert.True(problem is null ? got is null : got?.Contains(problem, StringComparison.Ordinal) == true, got);
    }

    [Fact]
    public void On_Windows_a_path_from_the_root_has_no_drive_and_isnt_whole()
    {
        var got = LogStyle.WhyNotName("/{name}.log");
        Assert.Equal(OperatingSystem.IsWindows(), got?.Contains("whole path", StringComparison.Ordinal) == true);
    }

    [Fact]
    public void Logs_can_have_names_times_and_marks_of_the_users_choice() => OneThread.Run(async () =>
    {
        static StoredLine Said(DateTimeOffset at, string text) => new(at, LineKind.Message, "ann", text);
        var style = new LogStyle(_folder, "{network}/{year}/{name}.txt") { Time = "HH:mm", KeepsFormatting = true, HasMarks = true };
        await using (var log = new TextLog())
        {
            log.Add(style, "Net", "#cats/../x", Said(Noon, "\u0002bold\u0002"));
            log.Add(style, "Net", "#cats/../x", Said(Noon.AddDays(1), "next day"));
            log.Add(style, "Net", "#cats/../x", Said(Noon, "from before"));
            log.Add(style with { Time = "", KeepsFormatting = false, HasMarks = false }, "Net", "plain", Said(Noon, "\u0002bold\u0002"));
        }

        var lines = await File.ReadAllLinesAsync(Path.Combine(_folder, "Net", "2026", "#cats_.._x.txt"), TestContext.Current.CancellationToken);
        Assert.StartsWith("--- Log opened ", lines[0], StringComparison.Ordinal);
        Assert.Equal(["12:00 <ann> \u0002bold\u0002", "--- Day changed Sun Dec 27 2026", "12:00 <ann> next day", "12:00 <ann> from before"], lines[1..^1]);
        Assert.StartsWith("--- Log closed ", lines[^1], StringComparison.Ordinal);
        Assert.Equal(["<ann> bold"], await File.ReadAllLinesAsync(Path.Combine(_folder, "Net", "2026", "plain.txt"), TestContext.Current.CancellationToken));
    });

    [Fact]
    public void Only_the_chosen_lines_are_logged_and_the_network_if_wanted() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using (var t = new TestApp(server.Config("#a")) { Server = server })
        {
            var p = t.App.Preferences;
            (p.WritesLogs, p.LogFolder, p.LogsMarks, p.LogsNetworks, p.KeepsEvents, p.LogLevels) = (true, _folder, false, true, false, Levels.All & ~Levels.Joins);
            await t.App.StartAsync();
            await server.Accept();
            await server.Send(":me!u@h JOIN #a", ":cat!u@h JOIN #a", ":cat!u@h PART #a", ":ann!u@h PRIVMSG #a :hello");
            await t.Until(() => t.Network.Find("#a")?.Lines.Any(l => l.Text == "hello") == true, "all");
        }

        var lines = await File.ReadAllLinesAsync(Path.Combine(_folder, "Net", "#a.log"), TestContext.Current.CancellationToken);
        Assert.Contains(lines, l => l.EndsWith("<ann> hello", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("cat left", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains("joined", StringComparison.Ordinal));
        Assert.True(File.Exists(Path.Combine(_folder, "Net", "server.log")));
    });
}
