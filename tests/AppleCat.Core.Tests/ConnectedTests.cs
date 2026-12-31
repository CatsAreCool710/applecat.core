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

/// <summary>The app with a real connection, to a server that follows a script.</summary>
public sealed class ConnectedTests
{
    [Theory]
    [InlineData("hello (filtered)", "hello (filtered)")]
    [InlineData("hello   ", "hello")]
    public void A_message_has_the_words_the_server_sent_on(string returned, string expected) => OneThread.Run(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("applecat-echo-");
        try
        {
            using var server = new ScriptedServer();
            await using (var t = new TestApp(server.Config(), history: new HistoryStore(Path.Combine(folder.FullName, "history.db"))) { Server = server })
            {
                var preferences = t.App.Preferences;
                (preferences.WritesLogs, preferences.LogFolder, preferences.LogsMarks) = (true, folder.FullName, false);
                var ann = t.Network.OpenChat("ann");
                t.App.Current = ann;
                await t.App.StartAsync();
                await server.Accept("message-tags batch labeled-response echo-message");
                await t.Until(() => t.Network.IsConnected, "connected");
                Assert.True(await Commands.TypedAsync(t.App, ann, "hello"));
                var sent = await server.Expect("@");
                Assert.Contains("PRIVMSG ann hello", sent, StringComparison.Ordinal);
                var label = sent[(sent.IndexOf("label=", StringComparison.Ordinal) + 6)..].Split(';', ' ')[0];
                await t.Until(() => ann.Lines.Any(l => l.SendState == SendState.Sending), "the line before the echo");
                var line = Assert.Single(ann.Lines, l => l.IsChat);
                Assert.Equal("hello", line.ShownPlainText);
                Assert.Contains("hello", line.Spoken, StringComparison.Ordinal);
                t.Listener.Take();
                await server.Send($"@label={label};msgid=one :me!u@h PRIVMSG ann :{returned}");
                await t.Until(() => line.MessageId == "one", "echo");
                Assert.Same(line, Assert.Single(ann.Lines, l => l.IsChat));
                Assert.Equal(expected, line.Text);
                Assert.Equal(expected, line.ShownPlainText);
                Assert.Contains(expected, line.Spoken, StringComparison.Ordinal);
                Assert.Single(t.Listener.Said, text => text.Contains(expected, StringComparison.Ordinal));
                var kept = await t.App.History.LatestAsync(t.Network.Config.Id, "ann", 10).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
                Assert.Equal(expected, Assert.Single(kept, l => l.IsOwn).Text);
            }

            var lines = await File.ReadAllLinesAsync(Path.Combine(folder.FullName, "Net", "ann.log"), TestContext.Current.CancellationToken);
            Assert.EndsWith(expected, Assert.Single(lines, l => l.Contains("hello", StringComparison.Ordinal)), StringComparison.Ordinal);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    });

    [Fact]
    public void Problems_showing_requests_or_files_do_not_stop_the_other_windows() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var heard = new List<string>();
        t.App.RequestsChanged += () => throw new IOException("requests");
        t.App.RequestsChanged += () => heard.Add("requests");
        t.App.ChannelsListed += _ => throw new IOException("list");
        t.App.ChannelsListed += _ => heard.Add("list");
        t.App.Files.Changed += () => throw new IOException("files");
        t.App.Files.Changed += () => heard.Add("files");
        t.App.TellRequests();
        t.App.TellListed(t.Network);
        t.App.Files.Clear();
        var errors = t.Failures.Select(e => e.Message).ToList();
        t.Failures.Clear();
        Assert.Equal(["requests", "list", "files"], errors);
        Assert.Equal(errors, heard);
    });

    [Fact]
    public void A_problem_with_the_report_itself_cannot_stop_the_other_listeners() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var heard = new List<string>();
        t.App.Sounded += _ => throw new IOException("sound");
        t.App.Failed += _ => throw new InvalidOperationException("report");
        t.App.Failed += e => heard.Add(e.Message);
        t.App.Sounded += _ => heard.Add("played");
        try
        {
            t.App.Hear(SoundEvent.Connected);
        }
        finally
        {
            t.Failures.Clear();
        }

        Assert.Equal(["sound", "played"], heard);
    });

    [Fact]
    public void Friends_already_online_are_heard_together_and_not_again_after_a_short_break() => OneThread.Run(async () =>
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var t = new TestApp(clock: clock);
        var n = t.Network;
        t.App.Preferences.NotifiesFriends = true;
        string[] friends = ["ann", "bob", "cat", "dan", "eve", "fay"];
        n.SetFriends([.. friends, "gus", "hal"], true);

        void Connect(bool returns = false)
        {
            n.Handle(new ConnectionStateEvent(ConnectionState.Connected));
            t.Listener.Take();
            t.Alerts.Clear();
            t.Sounds.Clear();
            n.Handle(new PresenceEvent(friends[0], true));
            n.Handle(new ReadyEvent());
            foreach (var name in friends.Skip(1))
            {
                n.Handle(new PresenceEvent(name, true));
            }

            if (returns)
            {
                n.Handle(new PresenceEvent("hal", true));
            }

            Assert.All(friends, name => Assert.Contains(name, n.OnlineFriends));
            clock.Advance(TimeSpan.FromSeconds(5));
            n.Tick();
        }

        string[] Onlines() => [.. t.Listener.Take().Where(l => l.Contains("online", StringComparison.Ordinal))];
        Connect();
        Assert.Equal(["6 friends are online: ann, bob, cat, dan, eve, fay"], Onlines());
        Assert.Equal("6 friends are online: ann, bob, cat, dan, eve, fay", Assert.Single(t.Alerts, a => a.Kind == AlertKind.Friend).Line.Text);
        Assert.Single(t.Sounds, s => s == SoundEvent.NotifyOnline);

        n.Handle(new PresenceEvent("gus", true));
        Assert.Equal(["gus is online"], Onlines());

        void Lost()
        {
            n.Handle(new DisconnectedEvent(DisconnectReason.Lost, "", TimeSpan.FromSeconds(1), null));
            n.Handle(new ConnectionStateEvent(ConnectionState.WaitingToReconnect));
        }

        Lost();
        Connect();
        Assert.Empty(Onlines());
        Assert.DoesNotContain(t.Alerts, a => a.Kind == AlertKind.Friend);
        Assert.DoesNotContain(SoundEvent.NotifyOnline, t.Sounds);

        Lost();
        Connect(returns: true);
        Assert.Equal(["hal is online"], Onlines());
        Assert.Single(t.Alerts, a => a.Kind == AlertKind.Friend);
        Assert.Single(t.Sounds, s => s == SoundEvent.NotifyOnline);

        Lost();
        clock.Advance(TimeSpan.FromHours(1));
        Connect();
        Assert.Equal(["6 friends are online: ann, bob, cat, dan, eve, fay"], Onlines());
    });

    [Fact]
    public void A_sound_that_fails_does_not_interrupt_connecting() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        t.App.Preferences.UserModes = "+i";
        t.App.Sounded += sound =>
        {
            if (sound == SoundEvent.Connected)
            {
                throw new IOException("Can't play this");
            }
        };
        var other = new List<SoundEvent>();
        t.App.Sounded += other.Add;
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => t.Failures.Count > 0, "reported");
        var error = Assert.Single(t.Failures);
        t.Failures.Clear();
        Assert.Equal("Can't play this", error.Message);
        Assert.Contains("MODE me +i", await server.Rest(t));
        Assert.Contains(SoundEvent.Connected, other);
    });

    [Fact]
    public void Each_problem_playing_a_sound_or_sending_a_notification_is_told_once() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var app = t.App;
        var heard = new List<string>();
        app.Sounded += _ => throw new IOException("sound");
        app.Sounded += _ => heard.Add("sound");
        app.SoundTried += (_, _) => throw new IOException("theme");
        app.SoundTried += (_, _) => heard.Add("theme");
        app.FileSounded += (_, _) => throw new IOException("file");
        app.FileSounded += (_, _) => heard.Add("file");
        app.Alerted += _ => throw new IOException("notification");
        app.Alerted += _ => heard.Add("notification");
        for (var i = 0; i < 2; i++)
        {
            app.Hear(SoundEvent.Connected);
            app.Hear(SoundEvent.Connected, new Dictionary<SoundEvent, string>());
            Assert.True(app.SoundFile("example.wav", "test"));
            app.Alert(AlertKind.Test, t.Network.Server, "test");
        }

        var errors = t.Failures.Select(e => e.Message).ToList();
        t.Failures.Clear();
        Assert.Equal(["sound", "theme", "file", "notification"], errors);
        Assert.Equal(errors.Concat(errors), heard);
    });

    [Fact]
    public void A_certificate_that_nobody_vouches_for_needs_the_user() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.SecureConfig();
        var print = config.AcceptedCertificates[0].ToUpperInvariant();
        config.AcceptedCertificates = [];
        await using var t = new TestApp(config) { Server = server };
        CertificateQuestion? asked = null;
        t.App.CertificateAsked += q => asked = q;
        await t.App.StartAsync();
        await Assert.ThrowsAnyAsync<Exception>(() => server.Accept());
        await t.Until(() => asked is not null, "the question");
        Assert.Equal((print, print), (asked!.Certificate.Fingerprint, t.Network.RefusedCertificate));
        Assert.Equal(ConnectionState.Disconnected, t.Network.State);
        Assert.Contains(t.Network.Server.Lines, l => l.Text.Contains("the server made it itself", StringComparison.Ordinal));
        Assert.Contains(t.Network.Server.Lines, l => l.Text.Contains(print, StringComparison.Ordinal));

        Assert.False(await Commands.TypedAsync(t.App, t.Network.Server, "/certificate trust 12:34"));
        Assert.Empty(t.Network.Config.AcceptedCertificates);
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/certificate trust"));
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");
        Assert.Equal([print], t.Network.Config.AcceptedCertificates);

        var setting = Options.Network.Single(o => o.Name == "trusted_certificates");
        Assert.NotNull(setting.Write(t.Network.Config, "12"));
        Assert.Null(setting.Write(t.Network.Config, string.Join(':', print.ToLowerInvariant().Chunk(2).Select(p => new string(p))) + " " + print + print));
        Assert.Equal([print, print + print], t.Network.Config.AcceptedCertificates);
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/certificate trust none"));
        Assert.Empty(t.Network.Config.AcceptedCertificates);
    });

    [Fact]
    public void Leaving_to_come_back_keeps_the_key() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => t.Network.State == ConnectionState.Connected, "logged in");
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/join #a pw"));
        Assert.Equal("JOIN #a pw", await server.Expect("JOIN"));
        await server.Send(":me!u@h JOIN #a", ":s 366 me #a :End");
        await t.Until(() => t.Network.Find("#a")?.IsIn == true, "#a");
        Assert.True(await Commands.TypedAsync(t.App, t.Conversation("#a"), "/cycle"));
        await server.Expect("PART #a");

        // Not before it is left: bouncers ignore that.
        await server.Send("PING :early");
        await server.Expect("PONG");
        Assert.Single(server.Received, l => l.StartsWith("JOIN", StringComparison.Ordinal));
        await server.Send(":me!u@h PART #a");
        Assert.Equal("JOIN #a pw", await server.Expect("JOIN"));
        await server.Send(":me!u@h JOIN #a", ":s 333 me #a ann 1796096956", ":s 333 me #a ann 1796096956", ":s 329 me #a 1796096956", ":s 366 me #a :End");
        await t.Until(() => t.Conversation("#a").Lines.Count(l => (l.Level & Levels.Joins) != 0) == 2, "back in #a");
        await t.Until(() => t.Conversation("#a").Lines.Any(l => l.Text.StartsWith("Channel made ", StringComparison.Ordinal) && l.Text.Contains("2026", StringComparison.Ordinal)), "when it was made");
        Assert.Single(t.Conversation("#a").Lines, l => l.Text.StartsWith("Topic set by ann", StringComparison.Ordinal));
        Assert.True(t.Network.Config.Channels.Single().HasKey);
        Assert.Equal("pw", t.Secrets.Find(Secrets.ChannelKey(t.Network.Config.Id, "#a")));

        // Leaving for good forgets it.
        Assert.True(await Commands.TypedAsync(t.App, t.Conversation("#a"), "/part"));
        await server.Expect("PART #a");
        await server.Send(":me!u@h PART #a");
        await t.Until(() => t.Network.Config.Channels.Count == 0, "forgotten");
        Assert.Null(t.Secrets.Find(Secrets.ChannelKey(t.Network.Config.Id, "#a")));
    });

    [Fact]
    public void History_and_search_stop_when_the_server_takes_back_batches() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config("#a")) { Server = server };
        await t.App.StartAsync();
        await server.Accept("batch message-tags server-time draft/chathistory soju.im/search");
        await server.Expect("CHATHISTORY TARGETS");
        await server.Send(":s BATCH +t draft/chathistory-targets", ":s BATCH -t");
        await t.Until(() => t.Network.CanSearch, "the server offers search");
        await server.Send(":s CAP me DEL :batch");
        await t.Until(() => !t.Network.Can("batch"), "batches taken back");
        Assert.True(t.Network.Can("draft/chathistory"));
        Assert.False(t.Network.CanSearch);

        await server.Send(":me!u@h JOIN #a", ":s 366 me #a :End", ":ann!u@h PRIVMSG #a :hello");
        await t.Until(() => t.Conversation("#a").Lines.Any(l => l.Text == "hello"), "the server's own playback");
        Assert.True(t.Conversation("#a").IsCaughtUp);
        await server.Send("PING :end");
        await server.Expect("PONG");
        Assert.Single(server.Received, l => l.StartsWith("CHATHISTORY", StringComparison.Ordinal));
    });

    [Fact]
    public void User_modes_sent_before_the_end_of_the_greeting_last_for_that_connection() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var n = t.Network;
        n.Handle(new ConnectionStateEvent(ConnectionState.Connected));
        // 221 with the modes, then 422 at the end of the greeting.
        n.Handle(new OwnModeChangedEvent(Irc.Protocol.ModeChange.ParseUser("+iw")));
        n.Handle(new ReadyEvent());
        Assert.True(await Commands.TypedAsync(t.App, n.Server, "/umode"));
        Assert.Equal("Your modes: +iw", t.App.Announcer.Last);
        Assert.Contains(n.Server.Lines, l => l.Text == "Your modes: +iw");
        n.Handle(new ConnectionStateEvent(ConnectionState.Disconnected));
        n.Handle(new ConnectionStateEvent(ConnectionState.Connected));
        n.Handle(new ReadyEvent());
        Assert.True(await Commands.TypedAsync(t.App, n.Server, "/umode"));
        Assert.Equal("You have no modes", n.Server.Lines[^1].Text);
    });

    [Fact]
    public void Reconnecting_before_the_server_closes_sends_the_ignores_again() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        t.App.Preferences.IgnoresOnServer = true;
        t.Network.SetIgnored("bob", true);
        await t.App.StartAsync();
        await server.Accept(tokens: "SILENCE=3 ");
        await server.Expect("SILENCE +bob!*@*");
        var leaving = t.Network.DisconnectAsync();
        await server.Expect("QUIT");
        await t.Network.ConnectAsync();
        await server.Accept(tokens: "SILENCE=3 ");
        await leaving.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await server.Expect("SILENCE +bob!*@*");
    });

    [Theory]
    [InlineData(true, true, "JOIN #new")]
    [InlineData(true, false, "JOIN #a,#b,#new")]
    [InlineData(false, false, "JOIN #a,#b,#new")]
    public void Channels_left_on_another_device_stay_left(bool kept, bool restored, string joins) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config();
        await using (var before = new TestApp())
        {
            before.App.Preferences.KeepsJoined = true;
            foreach (var name in new[] { "#a", "#b", "#left", "#skip" })
            {
                before.Network.Handle(new JoinedEvent(name, new("me"), true));
            }

            config.Channels = before.Network.Config.Copy().Channels;
        }

        config.Channels[2].IsLeft = true;
        config.Conversations.Add(new() { Name = "#skip", SkipsJoin = true });
        config.Channels.Add(new() { Name = "#new" });
        await using var t = new TestApp(config) { Server = server };
        await t.App.StartAsync();
        await server.Accept(persistence: kept);
        if (kept)
        {
            var ping = await server.Expect("PING ");
            if (restored)
            {
                await server.Send(":me!u@h JOIN #B");
            }

            await server.Send(":s PONG :" + ping[5..]);
        }

        Assert.Equal(joins, await server.Expect("JOIN "));
        await server.Send(":me!u@h JOIN #new");
        await t.Until(() => t.Network.Find("#new")?.IsIn == true, "joined the new channel");
        Assert.Equal(restored ? ["#b", "#left", "#skip", "#new"] : new[] { "#a", "#b", "#left", "#skip", "#new" }, t.Network.Config.Channels.Select(c => c.Name));
        Assert.Single(await server.Rest(t), l => l.StartsWith("JOIN ", StringComparison.Ordinal));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Channel_commands_stop_when_we_leave_or_the_connection_breaks(bool reconnect) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var config = server.Config("#a");
        config.Reconnects = false;
        await using var t = new TestApp(config, clock: clock) { Server = server };
        t.Network.KeepChannel("#a", null, null, null, "/msg bot one; /wait 6; /msg bot two");
        await t.App.StartAsync();

        async Task Join()
        {
            await server.Accept();
            await server.Expect("JOIN #a");
            await server.Send(":me!u@h JOIN #a", ":s 353 me = #a :me bot", ":s 366 me #a :End");
            await server.Expect("PRIVMSG bot one");
        }

        await Join();
        clock.Advance(TimeSpan.FromSeconds(1));
        if (reconnect)
        {
            server.Hang();
            await t.Until(() => t.Network.State == ConnectionState.Disconnected, "the connection broke");
            await t.Network.ConnectAsync();
            await Join();
        }
        else
        {
            await server.Send(":me!u@h PART #a");
            await t.Until(() => !t.Conversation("#a").IsIn, "left the channel");
        }

        clock.Advance(TimeSpan.FromSeconds(6));
        await Task.Yield();
        if (reconnect)
        {
            await server.Expect("PRIVMSG bot two");
        }

        var sent = (await server.Rest(t)).Where(l => l.StartsWith("PRIVMSG bot ", StringComparison.Ordinal));
        Assert.Equal(reconnect ? ["PRIVMSG bot one", "PRIVMSG bot one", "PRIVMSG bot two"] : new[] { "PRIVMSG bot one" }, sent);
    });

    [Fact]
    public void Connects_joins_talks_and_leaves() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config("#a")) { Server = server };
        await t.App.StartAsync();
        await server.Accept();
        await server.Expect("JOIN #a");
        await server.Send(":me!u@h JOIN #a", ":s 332 me #a :Cats only", ":s 353 me = #a :me @ann", ":s 366 me #a :End");
        await t.Until(() => t.Conversation("#a").People.Count == 2, "people");
        var a = t.Conversation("#a");
        Assert.True(a.IsIn);
        Assert.Equal("Cats only", a.Topic);
        Assert.NotEqual(a, t.App.Current);

        // A channel the user asks for opens. One that is joined on connecting doesn't.
        Assert.True(await Commands.TypedAsync(t.App, a, "/join b"));
        await server.Expect("JOIN #b");
        await server.Send(":me!u@h JOIN #b", ":s 366 me #b :End");
        await t.Until(() => t.App.Current?.Name == "#b", "#b opens");
        Assert.Equal(["#a", "#b"], t.Network.Config.Channels.Select(c => c.Name));

        t.App.Current = a;
        Assert.True(await Commands.TypedAsync(t.App, a, "hello\nthere"));
        Assert.Equal("PRIVMSG #a hello", await server.Expect("PRIVMSG"));
        Assert.Equal("PRIVMSG #a there", await server.Expect("PRIVMSG"));
        Assert.True(await Commands.TypedAsync(t.App, a, "/me waves"));
        Assert.Equal("PRIVMSG #a :\u0001ACTION waves\u0001", await server.Expect("PRIVMSG"));
        Assert.True(await Commands.TypedAsync(t.App, a, "//not a command"));
        Assert.Equal("PRIVMSG #a :/not a command", await server.Expect("PRIVMSG"));

        Assert.True(await Commands.TypedAsync(t.App, a, "/part"));
        Assert.Equal("PART #a", (await server.Expect("PART")).Replace(" :", "", StringComparison.Ordinal));
        await server.Send(":ann!u@h PRIVMSG #a :too late", ":me!u@h PART #a", ":ann!u@h PRIVMSG me :hi");
        await t.Until(() => t.Network.Find("ann") is not null, "chat");
        Assert.Null(t.Network.Find("#a"));
        Assert.Equal(["#b"], t.Network.Config.Channels.Select(c => c.Name));

        server.Hang();
        await t.Until(() => t.Network.State == ConnectionState.WaitingToReconnect, "notices the loss");
        Assert.False(t.Conversation("#b").IsIn);
        Assert.Contains(t.Conversation("#b").Lines, l => l.Spoken.StartsWith("Connection lost", StringComparison.Ordinal));
        t.Network.CheckNow();
        await server.Accept();
        Assert.Equal("JOIN #b", await server.Expect("JOIN"));
        Assert.True(await Commands.TypedAsync(t.App, t.Conversation("#b"), "/quit see you"));
        await server.Expect("QUIT :see you");
    });

    [Theory]
    [InlineData("/op ann bob", "MODE #a +oo ann bob")]
    [InlineData("/devoice #b ann", "MODE #b -v ann")]
    [InlineData("/ban ann", "MODE #a +b *!*@host.test")]
    [InlineData("/ban -nick nobody", "MODE #a +b nobody!*@*")]
    [InlineData("/unban *!*@x", "MODE #a -b *!*@x")]
    [InlineData("/kick ann go now", "KICK #a ann :go now")]
    [InlineData("/topic new topic", "TOPIC #a :new topic")]
    [InlineData("/topic -", "TOPIC #a :")]
    [InlineData("/mode +m", "MODE #a +m")]
    [InlineData("/mode me", "MODE me")]
    [InlineData("/invite bob", "INVITE bob #a")]
    [InlineData("/msg bob hi there", "PRIVMSG bob :hi there")]
    [InlineData("/ns help me", "PRIVMSG NickServ :help me")]
    [InlineData("/ctcp ann version", "PRIVMSG ann \u0001VERSION\u0001")]
    [InlineData("/raw WHO #a", "WHO #a")]
    [InlineData("/away lunch time", "AWAY :lunch time")]
    [InlineData("/nick you", "NICK you")]
    [InlineData("/WHOIS ann", "WHOIS ann")]
    public void Sends_what_commands_ask_for(string typed, string sent) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config("#a")) { Server = server };
        await t.App.StartAsync();
        await server.Accept();
        await server.Send(":me!u@h JOIN #a", ":ann!u@host.test JOIN #a");
        await t.Until(() => t.Network.Find("#a")?.FindPerson("ann") is not null, "ann");
        Assert.True(await Commands.TypedAsync(t.App, t.Conversation("#a"), typed), string.Join('|', t.Listener.Said));
        static string Bare(string line) => line.Replace(" :", " ", StringComparison.Ordinal);
        Assert.Equal(Bare(sent), Bare(await server.Expect(sent.Split(' ')[0])));
    });

    [Fact]
    public void Says_why_something_cannot_be_done() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        foreach (var (typed, answer) in new[]
        {
            ("/nosuch thing", "! There is no command nosuch. To send it as a message, start with //"),
            ("hello", "! Messages go to a channel or a nick. Only commands work here"),
            ("/kick", "! /kick [-yes] [CHANNEL] NICK[,NICK…] [REASON]"),
            ("/msg ann", "! /msg NAME MESSAGE"),
            ("/msg ann hi", "! Not connected"),
            ("/goto zzz", "! There is no buffer zzz"),
            ("/reply x", "! There is nothing here to reply to"),
        })
        {
            Assert.False(await Commands.TypedAsync(t.App, t.Network.Server, typed));
            Assert.Equal([answer], t.Listener.Take());
        }

        Assert.False(await Commands.TypedAsync(t.App, t.Network.Server, "  "));
        Assert.Empty(t.Listener.Take());
        foreach (var command in Commands.All)
        {
            // With nothing after it, and with odd things after it, each does something or says why not.
            await Commands.TypedAsync(t.App, t.Network.Server, "/" + command.Name);
            await Commands.TypedAsync(t.App, t.App.Current!, $"/{command.Name} # , x");
        }
    });

    [Fact]
    public void Several_friends_can_be_added_at_once() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        await Commands.TypedAsync(t.App, t.Network.Server, "/friend ann, bob,cat");
        Assert.Equal(["ann", "bob", "cat"], t.Network.Config.Friends);
        Assert.Equal("! ann, bob and cat are friends", t.Listener.Take()[^1]);
        await Commands.TypedAsync(t.App, t.Network.Server, "/unfriend bob");
        Assert.Equal("! bob is no longer a friend", t.Listener.Take()[^1]);
        Assert.Equal(["ann", "cat"], t.Network.Config.Friends);
    });

    [Fact]
    public void A_joined_channel_doesnt_open_under_someone_who_is_writing() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");
        t.App.MayOpen = () => false;
        await Commands.TypedAsync(t.App, t.Network.Server, "/join #a");
        await server.Expect("JOIN #a");
        await server.Send(":me!u@h JOIN #a");
        await t.Until(() => t.Network.Find("#a")?.IsIn == true, "joined");
        Assert.Equal(t.Network.Server, t.App.Current);
        Assert.Contains("Joined #a", t.Listener.Said);
    });

    [Fact]
    public void A_network_comes_up_only_once_it_is_used() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config();
        (config.ConnectAtStart, config.Nick) = (false, "");
        var settings = new Settings { Networks = [new NetworkConfig { Host = "irc.test", ConnectAtStart = false }, config] };
        await using var t = new TestApp(settings: settings) { Server = server };
        await t.App.StartAsync();
        Assert.Null(t.App.Current);
        Assert.Empty(t.App.Conversations);
        Assert.Null(t.App.Neighbor(1));
        Assert.Equal("", t.App.UsualNick);

        t.App.UseNick("me");
        Assert.All(t.App.Networks, n => Assert.Equal(("me", "me"), (n.Config.Nick, n.Nick)));
        t.App.UseNick("other");
        Assert.Equal("me", t.App.UsualNick);

        // As from a link: connects, joins, and opens the channel.
        var network = t.App.Networks[1];
        await t.App.ConnectToJoinAsync(network, "#a", "letmein");
        await server.Accept();
        Assert.Equal("JOIN #a letmein", await server.Expect("JOIN"));
        await server.Send(":me!u@h JOIN #a");
        await t.Until(() => t.App.Current?.Name == "#a", "opens");
        Assert.Equal([network.Server, network.Find("#a")], t.App.Conversations);
    });

    [Fact]
    public void A_channel_key_is_kept_with_the_secrets() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");
        await Commands.TypedAsync(t.App, t.Network.Server, "/join #a letmein");
        Assert.Equal("JOIN #a letmein", await server.Expect("JOIN"));
        await server.Send(":me!u@h JOIN #a");
        await t.Until(() => t.Network.Config.Channels.Count == 1, "joined");
        Assert.True(t.Network.Config.Channels[0].HasKey);
        Assert.Equal("letmein", t.Network.BuildSettings(null).Channels[0].Key);
        Assert.DoesNotContain(t.App.Conversations.SelectMany(c => c.Lines), l => l.Text.Contains("letmein", StringComparison.Ordinal));
    });

    [Fact]
    public void A_network_can_be_removed_with_its_secrets() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        t.Secrets.Keep(Secrets.Account(t.Network.Config.Id), "x");
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");
        var network = t.Network;
        var removing = t.App.RemoveNetworkAsync(network, forgetsHistory: true);
        await server.Expect("QUIT");
        server.Hang();
        await removing;
        Assert.Empty(t.App.Networks);
        Assert.Null(t.App.Current);
        Assert.Null(t.Secrets.Find(Secrets.Account(network.Config.Id)));
    });
}

/// <summary>Two copies of the app on a real server.</summary>
public sealed class LiveTests(ErgoServer server) : IClassFixture<ErgoServer>
{
    private const string Why = "APPLECAT_ERGO doesn't hold the path of an Ergo server.";

    private NetworkConfig Config(string nick, params string[] channels) => new()
    {
        Name = "Ergo",
        Host = "127.0.0.1",
        Port = server.SecurePort,
        AcceptedCertificates = [server.Fingerprint],
        Nick = nick,
        Channels = [.. channels.Select(c => new ChannelConfig { Name = c })],
    };

    [Fact(Skip = Why, SkipUnless = nameof(ErgoServer.IsHere), SkipType = typeof(ErgoServer))]
    public void Two_apps_talk_so_that_the_server_cannot_read_it() => OneThread.Run(async () =>
    {
        await using var ann = new TestApp(Config("fishann", "#fish"));
        await using var bob = new TestApp(Config("fishbob", "#fish"));
        await using var eve = new TestApp(Config("fisheve", "#fish"));
        foreach (var app in new[] { ann, bob, eve })
        {
            await app.App.StartAsync();
            await app.Until(() => app.Network.Find("#fish") is { IsIn: true }, "is in");
        }

        Assert.True(Commands.SetKey(ann.Network, "#fish", "correct-horse"));
        Assert.True(Commands.SetKey(bob.Network, "#fish", "correct-horse"));

        // Longer than fits in one line, so it goes as several.
        var text = string.Join(' ', Enumerable.Range(0, 60).Select(i => $"wörd{i}"));
        Assert.True(await Commands.TypedAsync(ann.App, ann.Conversation("#fish"), text));
        Assert.True(await Commands.TypedAsync(ann.App, ann.Conversation("#fish"), "/me waves"));
        ChatLine[] Lines(TestApp app) => [.. app.Conversation("#fish").Lines.Where(l => l.IsChat)];
        foreach (var app in new[] { ann, bob })
        {
            await app.Until(() => Lines(app) is [.., { Kind: LineKind.Action, Text: "waves" }], "the action");
            Assert.All(Lines(app), l => Assert.True(l.IsEncrypted));
            Assert.Equal(text, string.Join(' ', Lines(app)[..^1].Select(l => l.Text.Trim())));
        }

        await ann.Until(() => Lines(ann).All(l => l.SendState == SendState.Done), "confirmed");
        await eve.Until(() => Lines(eve) is [.., { Kind: LineKind.Action }], "what eve sees");
        Assert.All(Lines(eve), l => Assert.Equal("Encrypted message, and there is no key for it", l.Text));
        Assert.True(await Commands.TypedAsync(eve.App, eve.Conversation("#fish"), "hello?"));
        await bob.Until(() => Lines(bob) is [.., { Text: "hello?", IsNotEncrypted: true }], "what wasn't encrypted");
    });

    [Theory(Skip = Why, SkipUnless = nameof(ErgoServer.IsHere), SkipType = typeof(ErgoServer))]
    [InlineData(FileWay.Listen)]
    [InlineData(FileWay.Connect)]
    public void Two_apps_send_a_file(FileWay way) => OneThread.Run(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("applecat-files-").FullName;
        try
        {
            await using var ann = new TestApp(Config("dccann" + (int)way));
            await using var bob = new TestApp(Config("dccbob" + (int)way));
            foreach (var app in new[] { ann, bob })
            {
                app.App.Files.AllowsThisComputer = true;
                app.App.Files.UsualFolder = Path.Combine(folder, "got");
                await app.App.StartAsync();
                await app.Until(() => app.Network.IsConnected, "connected");
            }

            var content = new byte[2_000_000];
            new Random(3).NextBytes(content);
            var path = Path.Combine(folder, "my cat.bin");
            await File.WriteAllBytesAsync(path, content, TestContext.Current.CancellationToken);
            ann.App.Preferences.FileWay = way;
            for (var i = 0; i < 2; i++)
            {
                var sending = ann.App.Files.OfferAsync(ann.Network, bob.Network.Nick, path, isSecure: i == 1);
                await bob.Until(() => bob.App.Files.Offered(bob.Network) is not null, "offered");
                Assert.True(await Commands.TypedAsync(bob.App, bob.App.Current!, "/dcc get"));
                Assert.True(await sending);
            }

            // The second one doesn't replace the first.
            foreach (var name in new[] { "my cat.bin", "my cat (2).bin" })
            {
                Assert.Equal(content, await File.ReadAllBytesAsync(Path.Combine(folder, "got", name), TestContext.Current.CancellationToken));
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    });

    [Theory(Skip = Why, SkipUnless = nameof(ErgoServer.IsHere), SkipType = typeof(ErgoServer))]
    [InlineData(FileWay.Listen, false)]
    [InlineData(FileWay.Connect, true)]
    public void Two_apps_talk_straight(FileWay way, bool isSecure) => OneThread.Run(async () =>
    {
        await using var ann = new TestApp(Config("chatann" + (int)way));
        await using var bob = new TestApp(Config("chatbob" + (int)way));
        foreach (var app in new[] { ann, bob })
        {
            app.App.Files.AllowsThisComputer = true;
            await app.App.StartAsync();
            await app.Until(() => app.Network.IsConnected, "connected");
        }

        ann.App.Preferences.FileWay = way;
        var (annIs, bobIs) = (ann.Network.Nick, bob.Network.Nick);
        Assert.True(await Commands.TypedAsync(ann.App, ann.App.Current!, $"/dcc chat {(isSecure ? "-secure " : "")}{bobIs}"));
        await bob.Until(() => bob.App.DirectChats.Offered(bob.Network) is not null, "asked");
        Assert.True(await Commands.TypedAsync(bob.App, bob.App.Current!, "/dcc chat " + annIs));
        await ann.Until(() => ann.Network.Find("=" + bobIs) is { IsIn: true }, "ann's is open");
        await bob.Until(() => bob.Network.Find("=" + annIs) is { IsIn: true }, "bob's is open");
        var (withBob, withAnn) = (ann.Conversation("=" + bobIs), bob.Conversation("=" + annIs));
        Assert.Same(withAnn, bob.App.Current);
        Assert.Equal(isSecure, withBob.IsEncrypted);
        static string Fingerprint(Conversation c) => string.Join("", c.Lines.Where(l => l.Text.Contains("same fingerprint: ", StringComparison.Ordinal)).Select(l => l.Text.Split(": ")[^1]));
        Assert.Equal(isSecure ? 79 : 0, Fingerprint(withBob).Length);
        Assert.Equal(Fingerprint(withBob), Fingerprint(withAnn));

        Assert.True(await Commands.TypedAsync(ann.App, withBob, "hello, größe"));
        Assert.True(await Commands.TypedAsync(bob.App, withAnn, "/me waves"));
        static ChatLine[] Said(Conversation c) => [.. c.Lines.Where(l => l.IsChat)];
        await bob.Until(() => Said(withAnn).Length == 2, "bob has both");
        await ann.Until(() => Said(withBob).Length == 2, "ann has both");
        Assert.Contains(Said(withAnn), l => l is { Text: "hello, größe", IsOwn: false } && l.Sender == annIs && l.IsEncrypted == isSecure);
        Assert.Contains(Said(withBob), l => l is { Text: "waves", Kind: LineKind.Action, IsOwn: false });

        // It doesn't need the network.
        await ann.Network.DisconnectAsync();
        Assert.True(await Commands.TypedAsync(ann.App, withBob, "still here"));
        await bob.Until(() => Said(withAnn).Length == 3, "without the network");
        await ann.Network.CloseAsync(withBob);
        await bob.Until(() => !withAnn.IsIn, "ended");
        Assert.False(await Commands.TypedAsync(bob.App, withAnn, "anyone?"));
        Assert.Empty(bob.App.DirectChats.All);
    });

    [Fact(Skip = Why, SkipUnless = nameof(ErgoServer.IsHere), SkipType = typeof(ErgoServer))]
    public void Two_apps_talk_off_the_record() => OneThread.Run(async () =>
    {
        var settings = new Settings { Networks = [Config("otrann", "#otr")] };
        await using var bob = new TestApp(Config("otrbob", "#otr"));
        await using (var ann = new TestApp(settings: settings))
        {
            foreach (var app in new[] { ann, bob })
            {
                await app.App.StartAsync();
                await app.Until(() => app.Network.Find("#otr") is { People.Count: > 0 }, "is in");
            }

            await bob.Until(() => bob.Conversation("#otr").People.Count == 2, "both are in");
            var withBob = ann.Network.OpenChat("otrbob");
            Task<bool> Ann(string text) => Commands.TypedAsync(ann.App, withBob, text);
            Assert.True(await Ann("hello"));
            await bob.Until(() => bob.Network.Find("otrann") is { Lines.Count: > 0 }, "the first message");
            var withAnn = bob.Conversation("otrann");
            bob.App.Current = withAnn;
            Task<bool> Bob(string text) => Commands.TypedAsync(bob.App, withAnn, text);
            static ChatLine[] Said(Conversation where) => [.. where.Lines.Where(l => l.IsChat)];

            // Bob is asked first, and nothing gets out meanwhile.
            Assert.True(await Ann("/otr init"));
            Assert.False(await Ann("too early"));
            await bob.Until(() => bob.Listener.Said.Exists(l => l.StartsWith("otrann wants to start OTR", StringComparison.Ordinal)), "the question");
            Assert.Equal(OtrState.Off, bob.Network.Otr.StateOf("otrann"));
            Assert.True(await Bob("/otr init"));
            await ann.Until(() => ann.Network.Otr.StateOf("otrbob") == OtrState.On, "on for ann");
            await bob.Until(() => bob.Network.Otr.StateOf("otrann") == OtrState.On, "on for bob");
            Assert.Contains(SoundEvent.Encrypted, bob.Sounds);
            Assert.EndsWith("encrypted, not verified", withAnn.Spoken);

            var text = string.Join(' ', Enumerable.Range(0, 200).Select(i => $"wörd{i}"));
            Assert.True(await Ann(text));
            Assert.True(await Ann("/me waves"));
            Assert.False(await Ann("/notice otrbob psst"));
            await bob.Until(() => Said(withAnn) is [.., { Kind: LineKind.Action, Text: "waves" }], "the action");
            Assert.Equal(["hello", text, "waves"], Said(withAnn).Select(l => l.Text));
            Assert.Equal([false, true, true], Said(withAnn).Select(l => l.IsEncrypted));
            Assert.Equal(["hello", text, "waves"], Said(withBob).Select(l => l.Text));

            // It goes along when a nick changes.
            Assert.True(await Bob("/nick otrbobby"));
            await ann.Until(() => withBob.Name == "otrbobby", "the new nick");
            Assert.True(await Bob("still me"));
            await ann.Until(() => Said(withBob) is [.., { Text: "still me", IsEncrypted: true }], "after the new nick");

            Assert.True(Commands.HasSecret(ann.App, withBob, "/otr auth Mog"));
            Assert.True(await Ann("/otr authq Which cat? Mog"));
            await bob.Until(() => bob.Network.Otr.QuestionOf("otrann") == "Which cat?", "the question to prove it");
            Assert.True(await Bob("/otr auth Mog"));
            await ann.Until(() => withBob.Encryption == "encrypted and verified", "verified");
            Assert.Equal("encrypted, not verified", withAnn.Encryption);
            Assert.True(await Bob("/otr trust"));
        }

        // Ann's program closed, and said so.
        await bob.Until(() => bob.Network.Otr.StateOf("otrann") == OtrState.Ended, "ended");
        Assert.False(await Commands.TypedAsync(bob.App, bob.Conversation("otrann"), "are you there?"));

        // She has another key by now, but bob is known, so he is answered without being asked about.
        await using var back = new TestApp(settings: settings);
        await back.App.StartAsync();
        await back.Until(() => back.Network.IsConnected, "back");
        Assert.True(await Commands.TypedAsync(bob.App, bob.Conversation("otrann"), "/nick otrbob"));
        await bob.Until(() => bob.Network.Nick == "otrbob", "the old nick");
        Assert.True(await Commands.TypedAsync(bob.App, bob.Conversation("otrann"), "/otr init"));
        await back.Until(() => back.Network.Otr.StateOf("otrbob") == OtrState.On, "on again");
        Assert.True(back.Network.Otr.KeyOf("otrbob")!.IsVerified);
        await bob.Until(() => bob.Listener.Said.Exists(l => l.Contains("another key than before", StringComparison.Ordinal)), "the warning");
        Assert.True(await Commands.TypedAsync(bob.App, bob.Conversation("otrann"), "/otr finish"));
        await back.Until(() => back.Network.Otr.StateOf("otrbob") == OtrState.Ended, "ended by bob");
        Assert.True(await Commands.TypedAsync(bob.App, bob.Conversation("otrann"), "plain"));
        await back.Until(() => back.Conversation("otrbob").Lines.Any(l => l is { Text: "plain", IsNotEncrypted: true }), "plain text");
    });

    [Fact(Skip = Why, SkipUnless = nameof(ErgoServer.IsHere), SkipType = typeof(ErgoServer))]
    public void Two_apps_talk_and_one_catches_up_after_being_away() => OneThread.Run(async () =>
    {
        var settings = new Settings { Networks = [Config("ann", "#cats")] };
        await using var history = new HistoryStore(null);
        await using var bob = new TestApp(Config("bob", "#cats"));
        await using (var ann = new TestApp(history: new HistoryStore(null), settings: settings))
        {
            await ann.App.StartAsync();
            await ann.Until(() => ann.Network.Find("#cats") is { IsIn: true }, "ann is in");
            await bob.App.StartAsync();
            await bob.Until(() => bob.Network.Find("#cats")?.People.Count == 2, "bob sees both");
            ann.App.Current = ann.Conversation("#cats");
            Assert.True(await Commands.TypedAsync(bob.App, bob.Conversation("#cats"), "hi ann, how are you?"));
            await ann.Until(() => ann.Conversation("#cats").Lines.Any(l => l.IsMention), "the mention");
            Assert.Contains("bob: hi ann, how are you?", ann.Listener.Said);
            var line = ann.Conversation("#cats").Lines.Last(l => l.IsChat);
            Assert.True(await ann.Network.ReactAsync(ann.Conversation("#cats"), line, "❤"));
            await bob.Until(() => bob.Conversation("#cats").Lines.Any(l => !l.Reactions.IsEmpty), "the reaction");
            Assert.Equal("bob: hi ann, how are you? ❤ from ann", bob.Conversation("#cats").Lines.Last(l => l.IsChat).Spoken);
            Assert.True(await Commands.TypedAsync(ann.App, ann.Conversation("#cats"), "/reply fine"));
            await bob.Until(() => bob.Conversation("#cats").Lines.Any(l => l.RepliesTo is not null), "the reply");
            await ann.Until(() => ann.Conversation("#cats").Lines.All(l => l.SendState == SendState.Done), "confirmed");
        }

        // Ann is away. The settings know how far they read.
        for (var i = 0; i < 5; i++)
        {
            Assert.True(await Commands.TypedAsync(bob.App, bob.Conversation("#cats"), $"missed {i}"));
        }

        await bob.Until(() => bob.Conversation("#cats").Lines.Count(l => l.IsOwn && l.SendState == SendState.Done) == 6, "all sent");
        await using var back = new TestApp(settings: settings);
        await back.App.StartAsync();
        await back.Until(() => back.Network.Find("#cats")?.Lines.Count(l => l.Text.StartsWith("missed", StringComparison.Ordinal)) == 5, "what they missed");
        var cats = back.Conversation("#cats");
        // It was open before, so it is again, and what was missed is marked and told of.
        Assert.Same(cats, back.App.Current);
        Assert.Equal(0, cats.Unread);
        Assert.Equal("missed 0", cats.FirstUnread?.Text);
        Assert.Equal(Enumerable.Range(0, 5).Select(i => $"missed {i}"), cats.Lines.Where(l => l.IsChat).TakeLast(5).Select(l => l.Text));
        Assert.DoesNotContain(back.Alerts, a => a.Kind is AlertKind.Mention);
        Assert.DoesNotContain(back.Listener.Said, s => s.Contains("missed", StringComparison.Ordinal));

        await Commands.TypedAsync(back.App, cats, "/list");
        await back.Network.ListChannelsAsync();
        await back.Until(() => back.Network.Channels.Any(c => c.Channel == "#cats"), "the list");
    });
}
