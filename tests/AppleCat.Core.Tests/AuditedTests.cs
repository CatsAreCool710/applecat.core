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

using System.Collections.Immutable;
using AppleCat.Core.Extensions;
using AppleCat.Irc.Protocol;
using AppleCat.Irc.Session;
using Microsoft.Extensions.Time.Testing;

namespace AppleCat.Core.Tests;

/// <summary>What went wrong once and was found by reading, not by using it.</summary>
public sealed class AuditedTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("applecat-tests-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static UserInfo User(string nick, string host = "host.example", string? account = null) => new(nick) { User = "u", Host = host, Account = account };

    private static async Task<(ScriptedServer Server, TestApp App, Conversation Channel)> In(string capabilities = "", TimeProvider? clock = null)
    {
        var server = new ScriptedServer();
        var t = new TestApp(server.Config("#a"), clock: clock) { Server = server };
        await t.App.StartAsync();
        await server.Accept(capabilities);
        await server.Expect("JOIN #a");
        await server.Send(":me!u@h JOIN #a", ":s 353 me = #a :@me ann", ":s 366 me #a :End");
        await t.Until(() => t.Network.Find("#a") is { IsIn: true, IsOperator: true }, "in #a");
        t.App.Current = t.Conversation("#a");
        return (server, t, t.Conversation("#a"));
    }

    private static Task<bool> Type(TestApp t, Conversation where, string text) => Commands.TypedAsync(t.App, where, text);

    [Fact]
    public void A_command_on_two_keys_keeps_its_password_out_of_the_settings() => OneThread.Run(async () =>
    {
        const string Command = "/msg NickServ IDENTIFY hunter2";
        await using var t = new TestApp(folder: _folder);
        t.App.Preferences.CommandKeys["Ctrl+K, C"] = Command;
        var kept = t.App.WithoutSecrets();
        Assert.Empty(kept.Preferences.CommandKeys);
        var secrets = new MemorySecretStore();
        secrets.Keep(Secrets.CommandKeys, t.Secrets.Find(Secrets.CommandKeys));
        await using var again = new ChatApp(kept, null, secrets, new Irc.Net.MemorySecurePromiseStore(), new HistoryStore(null), new Listener());
        Assert.Equal(Command, again.Preferences.CommandKeys["Ctrl+K, C"]);

        // As it was kept before, when the second key was taken for a part of the command.
        secrets.Keep(Secrets.CommandKeys, "Ctrl+K, C " + Command + "\nF9 /quit");
        await using var older = new ChatApp(new Settings(), null, secrets, new Irc.Net.MemorySecurePromiseStore(), new HistoryStore(null), new Listener());
        Assert.Equal((Command, "/quit"), (older.Preferences.CommandKeys["Ctrl+K, C"], older.Preferences.CommandKeys["F9"]));
    });

    [Fact]
    public void A_setting_that_cant_be_read_costs_only_itself()
    {
        var path = Path.Combine(_folder, "settings.json");
        var settings = new Settings { Networks = [new NetworkConfig { Name = "Net", Host = "irc.example.org" }], Version = 6 };
        settings.Preferences.TextScale = 1.5;
        new SettingsStore(_folder).Save(settings);
        var text = File.ReadAllText(path).Replace("\"Login\": \"None\"", "\"Login\": \"Telepathy\"", StringComparison.Ordinal)
            .Replace("\"BusyCount\": ", "\"BusyCount\": 9999, \"Nothing\": ", StringComparison.Ordinal);
        Assert.Contains("Telepathy", text, StringComparison.Ordinal);
        File.WriteAllText(path, text);
        var store = new SettingsStore(_folder);
        var read = store.Load();
        Assert.Equal(("Net", 1.5, new Preferences().BusyCount), (read.Networks.Single().Name, read.Preferences.TextScale, read.Preferences.BusyCount));
        Assert.Null(store.Problem);
        Assert.Contains("Login", Assert.Single(store.Skipped), StringComparison.Ordinal);
        Assert.True(File.Exists(path + ".broken"));
    }

    [Theory]
    [InlineData(1, 3, 8)]
    [InlineData(2, 3, 8)]
    [InlineData(2, 4, 4)]
    [InlineData(3, 3, 3)]
    public void A_flood_of_three_is_eight_now_unless_it_was_chosen(int version, int before, int after)
    {
        var settings = new Settings { Version = version, Preferences = new() { FloodCount = before, FloodLull = 5 } };
        new SettingsStore(_folder).Save(settings);
        var read = new SettingsStore(_folder).Load();
        Assert.Equal((9, after), (read.Version, read.Preferences.FloodCount));
    }

    [Theory]
    [InlineData(3, TimePlace.None, TimePlace.Before)]
    [InlineData(3, TimePlace.After, TimePlace.After)]
    [InlineData(4, TimePlace.None, TimePlace.None)]
    public void Times_are_spoken_once_for_those_who_have_older_settings(int version, TimePlace before, TimePlace after)
    {
        Assert.Equal(TimePlace.Before, new Preferences().SpokenTime);
        new SettingsStore(_folder).Save(new Settings { Version = version, Preferences = new() { SpokenTime = before } });
        Assert.Equal(after, new SettingsStore(_folder).Load().Preferences.SpokenTime);
    }

    [Fact]
    public void Settings_that_something_else_has_open_are_waited_for()
    {
        new SettingsStore(_folder).Save(new Settings { Version = 6, Networks = [new NetworkConfig { Name = "Net" }] });
        var held = new FileStream(Path.Combine(_folder, "settings.json"), FileMode.Open, FileAccess.Read, FileShare.None);
        _ = Task.Delay(300, TestContext.Current.CancellationToken).ContinueWith(_ => held.Dispose(), TaskScheduler.Default);
        Assert.Equal("Net", new SettingsStore(_folder).Load().Networks.Single().Name);
    }

    [Theory]
    [InlineData("Solanum-1", "/kline *@bad.example 1d spam", "KLINE 1440 *@bad.example spam")]
    [InlineData("Solanum-1", "/kline 60 *@bad.example spam and more", "KLINE 60 *@bad.example :spam and more")]
    [InlineData("Solanum-1", "/dline 192.0.2.7 1h spam", "DLINE 60 192.0.2.7 spam")]
    [InlineData("UnrealIRCd-6", "/gline 1d *@bad.example spam", "GLINE *@bad.example 1440m spam")]
    [InlineData("UnrealIRCd-6", "/kline *@bad.example spam here", "KLINE *@bad.example 0 :spam here")]
    [InlineData("UnrealIRCd-6", "/zline -192.0.2.7", "ZLINE -192.0.2.7")]
    public void Server_bans_have_their_time_where_the_server_wants_it(string program, string typed, string sent) => OneThread.Run(async () =>
    {
        var (server, t, a) = await In();
        using (server)
        {
            await using (t)
            {
                await server.Send($":s 004 me s {program} abc def");
                await t.Until(() => t.Network.ServerProgram.Contains(program[..4], StringComparison.OrdinalIgnoreCase), "the program");
                Assert.True(await Type(t, a, typed));
                Assert.Equal(sent, await server.Expect(sent[..5]));
            }
        }
    });

    [Fact]
    public void Lifting_a_ban_takes_every_one_that_fits() => OneThread.Run(async () =>
    {
        var (server, t, a) = await In();
        using (server)
        {
            await using (t)
            {
                await server.Send(":bob!u@host.example JOIN #a");
                await t.Until(() => a.FindPerson("bob") is not null, "bob");
                var done = Type(t, a, "/unban bob");
                await server.Expect("MODE #a +b");
                await server.Send(":s 367 me #a *!*@host.example ann 1", ":s 367 me #a bob!*@* ann 1", ":s 367 me #a *!*@other.example ann 1", ":s 368 me #a :End");
                Assert.True(await done);
                Assert.Equal("MODE #a -bb *!*@host.example bob!*@*", await server.Expect("MODE #a -"));

                // Someone else can have set one since.
                var none = Type(t, a, "/unban ann");
                await server.Expect("MODE #a +b");
                await server.Send(":s 367 me #a *!*@other.example ann 1", ":s 368 me #a :End");
                await server.Expect("WHOIS ann");
                await server.Send(":s 311 me ann u elsewhere.example * :Ann", ":s 318 me ann :End");
                Assert.False(await none);
                Assert.Contains("No ban in #a", t.App.Announcer.Last, StringComparison.Ordinal);

                Assert.False(await Type(t, a, "/kickban *!*@host.example"));
                Assert.DoesNotContain(await server.Rest(t), l => l.StartsWith("KICK", StringComparison.Ordinal));
            }
        }
    });

    [Theory]
    [InlineData("account:bob", true)]
    [InlineData("!account:bob", false)]
    [InlineData("mute:*!*@host.example", true)]
    [InlineData("~account:bob", true)]
    [InlineData("account:ann", false)]
    [InlineData("*!*@*.example", true)]
    public void Bans_by_name_fit_too(string mask, bool fits) => Assert.Equal(fits, BanMasks.Fits(mask, User("bob", account: "bob"), CaseMapping.Rfc1459));

    [Fact]
    public void Several_channels_and_people_at_once() => OneThread.Run(async () =>
    {
        var (server, t, a) = await In();
        using (server)
        {
            await using (t)
            {
                Assert.True(await Type(t, a, "/join #b, #c secret"));
                Assert.Equal("JOIN #b,#c secret", await server.Expect("JOIN"));
                await server.Send(":me!u@h JOIN #b", ":me!u@h JOIN #c");
                await t.Until(() => t.Network.Find("#b")?.IsIn == true && t.Network.Find("#c")?.IsIn == true, "in both");
                Assert.True(await Type(t, a, "/msg ann,bob hello"));
                Assert.Equal("PRIVMSG ann hello", await server.Expect("PRIVMSG"));
                Assert.Equal("PRIVMSG bob hello", await server.Expect("PRIVMSG"));
                Assert.True(await Type(t, a, "/part #b,#c bye"));
                Assert.Equal("PART #b bye", await server.Expect("PART"));
                Assert.Equal("PART #c bye", await server.Expect("PART"));
            }
        }
    });

    [Fact]
    public void A_password_after_a_space_isnt_said_to_everyone() => OneThread.Run(async () =>
    {
        var (server, t, a) = await In();
        using (server)
        {
            await using (t)
            {
                await Type(t, a, " /msg NickServ IDENTIFY hunter2");
                Assert.StartsWith("PRIVMSG NickServ", await server.Expect("PRIVMSG"), StringComparison.Ordinal);
                await Type(t, a, " /shrug is a command");
                Assert.StartsWith("PRIVMSG #a", await server.Expect("PRIVMSG"), StringComparison.Ordinal);
                Assert.True(Commands.HasSecret(t.App, a, "/bitlbee identify hunter2"));
                Assert.True(Commands.HasSecret(t.App, a, "/bitlbee account add jabber me@example.org hunter2"));
                Assert.False(Commands.HasSecret(t.App, a, "/bitlbee blist"));
            }
        }
    });

    [Fact]
    public void What_follows_someone_follows_their_new_nick() => OneThread.Run(async () =>
    {
        var (server, t, a) = await In();
        using (server)
        {
            await using (t)
            {
                await server.Send(":ann!u@h PRIVMSG #a :hi", ":ann!u@h NICK anna");
                await t.Until(() => a.FindPerson("anna") is not null, "the nick");
                Assert.Equal("anna", t.Network.LastSpeaker);
            }
        }
    });

    [Fact]
    public void Invites_are_heard_until_they_are_a_flood() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.App.Preferences.AsksOnInvite = false;
        for (var i = 0; i < 20; i++)
        {
            t.Network.Handle(new InvitedEvent("#c" + i, "me", new IrcSource("bot" + i, "u", "h"), IsSelf: true) { Time = t.App.Clock.GetUtcNow() });
        }

        Assert.Equal(5, t.Listener.Said.Count(s => s.Contains("invited you", StringComparison.Ordinal)));
        Assert.Equal((5, 1), (t.Alerts.Count, t.Sounds.Count(s => s == SoundEvent.Invite)));
        Assert.Equal(20, t.Network.Invitations.Count);
    });

    [Fact]
    public void A_channel_can_show_what_is_hidden_everywhere() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var (a, b) = (t.Network.Open("#a", ConversationKind.Channel), t.Network.Open("#b", ConversationKind.Channel));
        t.App.Preferences.HiddenLevels = Levels.Joins | Levels.Parts;
        Assert.True(await Type(t, a, "/buffer hidelevel -JOINS +NICKS"));
        Assert.Equal((false, true, true), (a.Hides(Levels.Joins), a.Hides(Levels.Parts), a.Hides(Levels.Nicks)));
        Assert.Equal((true, true, false), (b.Hides(Levels.Joins), b.Hides(Levels.Parts), b.Hides(Levels.Nicks)));

        // What wasn't chosen here goes on following the settings.
        t.App.Preferences.HiddenLevels = Levels.Quits;
        Assert.Equal((false, false, true), (a.Hides(Levels.Joins), a.Hides(Levels.Parts), a.Hides(Levels.Quits)));

        // The network between them.
        t.App.Preferences.HiddenLevels = Levels.Joins;
        t.Network.Config.Shown = Levels.Joins;
        Assert.False(b.Hides(Levels.Joins));

        // One's own are shown whatever is hidden.
        a.AllHidden = Levels.Joins | Levels.Kicks;
        t.Network.Handle(new JoinedEvent("#a", new UserInfo("me"), IsSelf: true));
        t.Network.Handle(new JoinedEvent("#a", new UserInfo("ann"), IsSelf: false));
        Assert.Single(a.Lines, l => l.Level == Levels.Joins);
    });

    [Fact]
    public void Each_conversation_can_say_what_is_spoken_there() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var a = t.Network.Open("#a", ConversationKind.Channel);
        t.App.Current = a;
        var at = t.App.Clock.GetUtcNow();
        List<string> Heard(params string[] texts)
        {
            t.Listener.Take();
            foreach (var text in texts)
            {
                t.Network.Handle(new MessageEvent { Kind = MessageKind.Message, Sender = new IrcSource("ann", "u", "h"), Conversation = "#a", Text = text, Time = at });
            }

            return [.. t.Listener.Take()];
        }

        Assert.Equal(SpokenHere.Default, a.Speech);
        Assert.Equal(2, Heard("hi", "me: hi").Count);
        Assert.True(await Type(t, a, "/buffer goto #a"));
        a.Speech = SpokenHere.Mentions;
        Assert.Contains("me: hi", Assert.Single(Heard("hi", "me: hi")), StringComparison.Ordinal);
        a.Speech = SpokenHere.Nothing;
        Assert.Empty(Heard("hi", "me: hi"));
        a.Speech = SpokenHere.Default;
        t.App.Preferences.SpeaksMentions = false;
        a.Speech = SpokenHere.All;
        Assert.Equal(2, Heard("hi", "me: hi").Count);

        var option = Options.Here.First(o => o.Name == "speech");
        foreach (var (typed, now) in new[] { ("nothing", "nothing"), ("off", "mentions"), ("on", "all"), ("default", "default") })
        {
            Assert.Null(option.Write(a, typed));
            Assert.Equal(now, option.Read(a));
        }

        Assert.NotNull(option.Write(a, "loud"));

        // A network's own levels.
        t.Network.SpokenLevels = t.App.Preferences.SpokenLevels & ~Levels.Public;
        Assert.Empty(Heard("hi"));
    });

    [Fact]
    public void Says_again_what_was_spoken() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Assert.False(t.App.Announcer.Again());
        t.App.Announcer.Say("one");
        t.App.Announcer.Say("two");
        t.Listener.Take();
        Assert.True(t.App.Announcer.Again());
        Assert.True(await Type(t, t.Network.Server, "/again 2"));
        Assert.Equal(["two", "one"], t.Listener.Take().Select(s => s.TrimStart('!', ' ')));
        Assert.False(await Type(t, t.Network.Server, "/again 40"));
    });

    [Fact]
    public void What_a_server_offers_can_be_seen_and_chosen() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        t.App.Preferences.ShowsCapabilities = true;
        var here = t.Network.Server;
        t.Network.Config.UnwantedCapabilities = ["away-notify"];
        await t.App.StartAsync();
        await server.Accept("batch echo-message");
        await t.Until(() => t.Network.IsConnected, "connected");
        await server.Send(":s CAP me NEW :odd/thing=7 away-notify");
        await t.Until(() => t.Network.OfferedCapabilities.Count == 4, "more");
        Assert.Contains(here.Lines, l => l.Text == "In use: batch, echo-message");
        Assert.Contains(here.Lines, l => l.Text == "The server also offers now: away-notify, odd/thing");

        t.App.Current = here;
        Assert.True(await Type(t, here, "/cap"));
        Assert.Contains(here.Lines, l => l.Text == "Turned off by you: away-notify");
        Assert.Contains(here.Lines, l => l.Text == "Offered, and not used: odd/thing");
        var page = ServerCapabilities.Page(t.Network);
        Assert.Contains("- Your own messages, sent back to you: `echo-message`", page, StringComparison.Ordinal);
        Assert.Contains("- `odd/thing`, 7", page, StringComparison.Ordinal);
        Assert.Contains("- `MODES`: 4", page, StringComparison.Ordinal);

        Assert.True(await Type(t, here, "/cap off echo-message"));
        Assert.Equal("CAP REQ -echo-message", await server.Expect("CAP REQ"));
        await server.Send(":s CAP me ACK :-echo-message");
        await t.Until(() => !t.Network.Capabilities.Contains("echo-message"), "off");
        Assert.Contains("echo-message", t.Network.Config.UnwantedCapabilities);
        Assert.True(await Type(t, here, "/cap on away-notify"));
        Assert.Equal("CAP REQ away-notify", await server.Expect("CAP REQ"));
        Assert.DoesNotContain("away-notify", t.Network.Config.UnwantedCapabilities);

        // Turned on while it isn't offered, it is used as soon as it is.
        Assert.True(await Type(t, here, "/cap off invite-notify"));
        Assert.True(await Type(t, here, "/cap on invite-notify"));
        await server.Send(":s CAP me NEW :invite-notify");
        Assert.Equal("CAP REQ invite-notify", await server.Expect("CAP REQ"));
        Assert.False(await Type(t, here, "/cap off sasl"));
        Assert.False(await Type(t, here, "/cap off ecko-message"));
    });

    [Fact]
    public void The_greeting_and_the_message_of_the_day_can_be_hidden_until_they_are_asked_for() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        (t.App.Preferences.ShowsGreeting, t.App.Preferences.ShowsMessageOfTheDay) = (false, false);
        var here = t.Network.Server;
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");
        await server.Send(":s 251 me :There are 5 users", ":s 375 me :- s", ":s 372 me :- Welcome", ":s 376 me :End", ":s NOTICE me :done");
        await t.Until(() => here.Lines.Any(l => l.Text == "done"), "all");
        Assert.DoesNotContain(here.Lines, l => l.Text.Contains("There are 5", StringComparison.Ordinal) || l.Text.Contains("Welcome", StringComparison.Ordinal));
        Assert.True(await Type(t, here, "/motd"));
        await server.Expect("MOTD");
        await server.Send(":s 375 me :- s", ":s 372 me :- Welcome", ":s 376 me :End");
        await t.Until(() => here.Lines.Any(l => l.Text.Contains("Welcome", StringComparison.Ordinal)), "the message");
        Assert.True(await Type(t, here, "/lusers"));
        await server.Send(":s 251 me :There are 6 users");
        await t.Until(() => here.Lines.Any(l => l.Text.Contains("There are 6", StringComparison.Ordinal)), "the answer");
    });

    [Fact]
    public void Two_channels_whose_names_are_the_same_file_are_both_exported() => OneThread.Run(async () =>
    {
        var history = new HistoryStore(Path.Combine(_folder, "history.db"));
        await using var t = new TestApp(history: history);
        foreach (var name in new[] { "#a?b", "#a*b" })
        {
            history.Add(t.Network.Config.Id, name, StoredLine.Of(new ChatLine(t.App.Wording) { Kind = LineKind.Message, Level = Levels.Public, Sender = "ann", Text = "hi", Time = t.App.Clock.GetUtcNow() }));
        }

        var into = Directory.CreateDirectory(Path.Combine(_folder, "out")).FullName;
        Assert.Equal((2, null), await t.App.ExportAllAsync(null, into));
        Assert.Equal(2, Directory.GetFiles(into).Length);
    });

    [Fact]
    public void Closing_what_is_open_goes_to_something_that_is_still_there() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var chat = t.Network.Open("ann", ConversationKind.Chat);
        t.App.Current = chat;
        await t.Network.CloseAsync(chat);
        Assert.Contains(t.App.Current, t.App.Conversations);
        t.App.GiveOwnWindow(t.Network.Server);
        var other = t.Network.Open("bob", ConversationKind.Chat);
        t.App.Current = other;
        await t.Network.CloseAsync(other);
        Assert.NotEqual(other, t.App.Current);
    });
}
