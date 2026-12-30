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

using AppleCat.Irc.Protocol;
using AppleCat.Irc.Session;
using Microsoft.Extensions.Time.Testing;

namespace AppleCat.Core.Tests;

/// <summary>What is said in Off-the-Record conversations of which one side is gone: nothing vanishes, and nothing goes on in plain text by itself.</summary>
public sealed class OtrLostTests
{
    private const uint Ours = 0x1234567;

    public static bool CanRun => OtrTests.CanRun;

    // Making one takes a moment, so the tests share two.
    private static readonly Lazy<string> AnnKey = new(OtrEngine.MakeKey);
    private static readonly Lazy<string> BobKey = new(OtrEngine.MakeKey);

    /// <summary>One of two people whose AppleCats talk with each other. Each is "me" to their own.</summary>
    private sealed class Side(string nick, string key, NetworkConfig? before = null, TimeProvider? clock = null) : IAsyncDisposable
    {
        private readonly ScriptedServer _server = new();
        private Task _passing = Task.CompletedTask;

        public TestApp App { get; private set; } = null!;

        public Side? Other { get; set; }

        /// <summary>Someone else, who gets what is said to their nick.</summary>
        public Side? Third { get; set; }

        public string Nick { get; set; } = nick;

        public ChatNetwork Network => App.Network;

        /// <summary>What went out, without what is only for the server.</summary>
        public List<string> Sent { get; } = [];

        public async Task Start(string capabilities = "")
        {
            var config = before ?? new NetworkConfig();
            var fresh = _server.Config();
            (config.Name, config.Host, config.Port, config.UseTls, config.Nick) = (fresh.Name, fresh.Host, fresh.Port, false, "me");
            App = new TestApp(config, clock: clock) { Server = _server };
            App.App.Preferences.OtrAnswer = OtrAnswer.Everyone;
            App.App.Secrets.Keep(Secrets.OtrKey(config.Id), key);
            await App.App.StartAsync();
            await _server.Accept(capabilities);
            await App.Until(() => Network.IsConnected, "connected");
            _passing = PassAsync();
        }

        /// <summary>Hands what is said to the other, until the server closes.</summary>
        private async Task PassAsync()
        {
            try
            {
                while (await _server.Expect("PRIVMSG ") is { } line)
                {
                    var text = line[(line.IndexOf(' ', "PRIVMSG ".Length) + 1)..];
                    text = text.StartsWith(':') ? text[1..] : text;
                    Sent.Add(text);
                    if ((Third is { } third && line.StartsWith($"PRIVMSG {third.Nick} ", StringComparison.Ordinal) ? third : Other) is { } other)
                    {
                        await other.Hear(Nick, text);
                    }
                }
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException or TimeoutException)
            {
            }
        }

        public Task Hear(string from, string text) => _server.Send($":{from}!u@h PRIVMSG me :{text}");

        public Task Server(string line) => _server.Send(line);

        public Task<bool> Type(string to, string text) => Commands.TypedAsync(App.App, Network.OpenChat(to), text);

        public IEnumerable<string> Lines(string with) => Network.Find(with)?.Lines.Select(l => l.Text) ?? [];

        public async Task Has(string with, string text) =>
            await App.Until(() => Lines(with).Any(l => l.Contains(text, StringComparison.Ordinal)), $"{text} in {with}");

        /// <summary>Ends as if the power went. Gives the settings that were saved.</summary>
        public async Task<NetworkConfig> Crash()
        {
            Other = null;
            var config = Network.Config.Copy();
            config.KeepStateOf(Network.Config);
            _server.Hang();
            await App.Until(() => !Network.IsConnected, "cut off");
            await DisposeAsync();
            return config;
        }

        public async ValueTask DisposeAsync()
        {
            _server.Hang();
            await App.DisposeAsync();
            await _passing;
            _server.Dispose();
        }
    }

    private static async Task<(Side Ann, Side Bob)> Talk(TimeProvider? clock = null)
    {
        Side ann = new("ann", AnnKey.Value, clock: clock), bob = new("bob", BobKey.Value);
        await ann.Start();
        await bob.Start();
        (ann.Other, bob.Other) = (bob, ann);
        Assert.True(await ann.Type("bob", "/otr init"));
        await ann.App.Until(() => ann.Network.Otr.StateOf("bob") == OtrState.On && bob.Network.Otr.StateOf("ann") == OtrState.On, "encrypted");
        return (ann, bob);
    }

    private static async Task<Side> Again(Side ann, Side bob)
    {
        ann.Other = null;
        var again = new Side("bob", BobKey.Value, await bob.Crash());
        await again.Start();
        (ann.Other, again.Other) = (again, ann);
        return again;
    }

    private static readonly Lazy<string> ThirdKey = new(OtrEngine.MakeKey);

    /// <summary>One of them has another nick, which the other sees.</summary>
    private static async Task Rename(Side who, string nick, Side seenBy)
    {
        await seenBy.Server($":{who.Nick}!u@h NICK {nick}");
        await seenBy.Server($":s NOTICE me :{nick} is it");
        await seenBy.App.Until(() => seenBy.Network.Server.Lines.Any(l => l.Text.Contains($"{nick} is it", StringComparison.Ordinal)), "the new nick");
        who.Nick = nick;
    }

    private static async Task Start(Side from, Side to)
    {
        Assert.True(await from.Type(to.Nick, "/otr init"));
        await from.App.Until(() => from.Network.Otr.StateOf(to.Nick) == OtrState.On && to.Network.Otr.StateOf(from.Nick) == OtrState.On, "encrypted");
    }

    private static bool? IsVerified(Side side, string nick) => side.Network.Otr.KeyOf(nick)?.IsVerified;

    [Theory(Skip = "libotr isn't installed", SkipUnless = nameof(CanRun))]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Who_is_verified_stays_so_after_another_nick_and_a_start(bool isBack, bool isVerified) => OneThread.Run(async () =>
    {
        var (ann, bob) = await Talk();
        await using var two = bob;
        await Rename(bob, "bobby", seenBy: ann);
        if (isVerified)
        {
            Assert.True(await ann.Type("bobby", "/otr trust"));
        }

        bob.Other = null;
        await using var again = new Side("ann", AnnKey.Value, await ann.Crash());
        await again.Start();
        (again.Other, bob.Other) = (bob, again);
        if (isBack)
        {
            await Rename(bob, "bob", seenBy: again);
        }

        Assert.Equal(OtrState.Ended, again.Network.Otr.StateOf(bob.Nick));
        await Start(again, bob);
        Assert.Equal(isVerified, IsVerified(again, bob.Nick));
        Assert.Equal(0, Count(again.Lines(bob.Nick), "another key"));
        Assert.Equal(isVerified ? 1 : 0, again.Network.Config.OtrKeys.Count(k => k.IsVerified));
    });

    [Theory(Skip = "libotr isn't installed", SkipUnless = nameof(CanRun))]
    [InlineData("bob")]
    [InlineData("bobby")]
    public void Nobody_is_verified_for_having_the_nick(string taken) => OneThread.Run(async () =>
    {
        var (ann, bob) = await Talk();
        await Rename(bob, "bobby", seenBy: ann);
        Assert.True(await ann.Type("bobby", "/otr trust"));
        await bob.DisposeAsync();
        await using var again = new Side("ann", AnnKey.Value, await ann.Crash());
        await again.Start();
        await using var other = new Side(taken, ThirdKey.Value);
        await other.Start();
        (again.Other, other.Other) = (other, again);
        await Start(again, other);
        Assert.False(IsVerified(again, taken));
        await again.Has(taken, "with another key than before. It may be someone else");

        // Not with another nick either, and the one who is verified is still known.
        await Rename(other, taken == "bob" ? "bobby" : "bob", seenBy: again);
        Assert.NotEqual(true, IsVerified(again, other.Nick));
        Assert.Single(again.Network.Config.OtrKeys, k => k.IsVerified);
        Assert.DoesNotContain(again.Network.Config.OtrKeys, k => k.IsVerified && k.Fingerprint == other.Network.Otr.Fingerprint);
    });

    [Theory(Skip = "libotr isn't installed", SkipUnless = nameof(CanRun))]
    [InlineData(true)]
    [InlineData(false)]
    public void Two_who_had_the_same_nick_keep_their_own_keys(bool isTrusted) => OneThread.Run(async () =>
    {
        var (ann, bob) = await Talk();
        await using var one = ann;
        await using var two = bob;
        if (!isTrusted)
        {
            Assert.True(await ann.Type("bob", "/otr trust"));
        }

        await Rename(bob, "bobby", seenBy: ann);
        await using var other = new Side("bob", ThirdKey.Value);
        await other.Start();
        (ann.Third, other.Other) = (other, ann);
        await Start(ann, other);
        Assert.False(IsVerified(ann, "bob"));

        // What the user says of one of them isn't undone by what the other one does.
        Assert.True(await ann.Type("bobby", isTrusted ? "/otr trust" : "/otr distrust"));
        Assert.True(await other.Type("ann", "hello"));
        await ann.Has("bob", "hello");
        await Start(ann, other);
        Assert.Equal(isTrusted, IsVerified(ann, "bobby"));
        Assert.False(IsVerified(ann, "bob"));
        var keys = ann.Network.Config.OtrKeys;
        Assert.Equal(2, keys.Count);
        Assert.Equal(isTrusted, keys.Single(k => k.Fingerprint == bob.Network.Otr.Fingerprint).IsVerified);
        Assert.False(keys.Single(k => k.Fingerprint == other.Network.Otr.Fingerprint).IsVerified);
    });

    [Fact(Skip = "libotr isn't installed", SkipUnless = nameof(CanRun))]
    public void Others_stay_verified_after_a_new_key_of_our_own() => OneThread.Run(async () =>
    {
        var (ann, bob) = await Talk();
        await using var one = ann;
        await using var two = bob;
        await Rename(bob, "bobby", seenBy: ann);
        Assert.True(await ann.Type("bobby", "/otr trust"));
        Assert.True(await ann.Type("bobby", "/otr newkey"));
        await Start(ann, bob);
        Assert.True(IsVerified(ann, "bobby"));
        Assert.False(IsVerified(bob, "ann"));
    });

    [Fact(Skip = "libotr isn't installed", SkipUnless = nameof(CanRun))]
    public void After_a_start_the_nick_is_kept_too_when_whoever_has_it_changes_theirs() => OneThread.Run(async () =>
    {
        var (ann, bob) = await Talk();
        await bob.DisposeAsync();
        await using var again = new Side("ann", AnnKey.Value, await ann.Crash());
        await again.Start();
        await again.Server(":bob!x@elsewhere NICK zed");
        await again.App.Until(() => again.Network.Otr.StateOf("zed") == OtrState.Ended, "the new nick");
        Assert.False(await again.Type("bob", "for bob alone"));
        Assert.False(await again.Type("zed", "for bob alone"));
        Assert.Empty(again.Sent);
    });

    private static int Count(IEnumerable<string> lines, string text) => lines.Count(l => l.Contains(text, StringComparison.Ordinal));

    [Theory(Skip = "libotr isn't installed", SkipUnless = nameof(CanRun))]
    [InlineData(OtrAnswer.Everyone, false)]
    [InlineData(OtrAnswer.Verified, false)]
    [InlineData(OtrAnswer.NoOne, false)]
    [InlineData(OtrAnswer.Everyone, true)]
    [InlineData(OtrAnswer.Verified, true)]
    public void Both_are_told_when_one_of_them_lost_the_conversation(OtrAnswer answer, bool isVerified) => OneThread.Run(async () =>
    {
        var (ann, bob) = await Talk();
        Assert.True(await ann.Type("bob", "hello"));
        await bob.Has("ann", "hello");
        if (isVerified)
        {
            Assert.True(await bob.Type("ann", "/otr trust"));
        }

        bob = await Again(ann, bob);
        await using var one = ann;
        await using var two = bob;
        bob.App.App.Preferences.OtrAnswer = answer;
        bob.App.Sounds.Clear();
        for (var i = 0; i < 10; i++)
        {
            Assert.True(await ann.Type("bob", $"secret {i} {new string('x', i * 100)}"));
        }

        await bob.Has("ann", "ann said something Off-the-Record that can't be read");
        await ann.Has("bob", "The program of bob says: Your encrypted message couldn't be read");
        Assert.True(await ann.Type("bob", "one more"));
        var sent = ann.Sent.Count;
        await ann.App.Until(() => ann.Sent.Count > sent || ann.Sent.Count > 20, "sent");
        await bob.Hear("ann", "in the open");
        await bob.Has("ann", "in the open");
        Assert.Equal(1, Count(bob.Lines("ann"), "can't be read"));
        Assert.Equal(0, Count(bob.Lines("ann"), "couldn't be read"));
        Assert.Contains(SoundEvent.Private, bob.App.Sounds);
        Assert.StartsWith("?OTR Error: ", Assert.Single(bob.Sent), StringComparison.Ordinal);
        Assert.Equal(1, Count(ann.Lines("bob"), "couldn't be read"));

        // What Bob types is meant for that conversation, so it doesn't go out for all to read.
        Assert.False(await bob.Type("ann", "for ann alone"));
        Assert.Single(bob.Sent);

        // Starting again works, from either side.
        Assert.True(await bob.Type("ann", "/otr init"));
        await ann.App.Until(() => bob.Network.Otr.StateOf("ann") == OtrState.On, "encrypted again");
        Assert.True(await bob.Type("ann", "back"));
        await ann.Has("bob", "back");
        Assert.True(await ann.Type("bob", "good"));
        await bob.Has("ann", "good");
    });

    [Theory(Skip = "libotr isn't installed", SkipUnless = nameof(CanRun))]
    [InlineData(true)]
    [InlineData(false)]
    public void Nothing_goes_on_in_plain_text_after_a_start(bool isCrash) => OneThread.Run(async () =>
    {
        var (ann, bob) = await Talk();
        await using var one = ann;
        NetworkConfig config;
        if (isCrash)
        {
            config = await bob.Crash();
        }
        else
        {
            config = bob.Network.Config;
            await bob.Network.Otr.EndAllAsync();
            await ann.Has("bob", "bob ended Off-the-Record");
            await bob.DisposeAsync();
            Assert.False(await ann.Type("bob", "too late"));
        }

        Assert.Equal(["ann"], config.OtrChats.Select(c => c.Nick));
        ann.Other = null;
        await using var again = new Side("bob", BobKey.Value, config);
        await again.Start();
        Assert.Equal(OtrState.Ended, again.Network.Otr.StateOf("ann"));
        Assert.False(await again.Type("ann", "for ann alone"));
        Assert.Contains(again.App.Listener.Said, s => s.Contains("Off-the-Record with ann ended when AppleCat closed", StringComparison.Ordinal));
        Assert.False(await again.Type("ann", "/msg ann for ann alone"));
        await again.Network.SendAsync("PRIVMSG", "ann", "?OTR is for ann alone");
        Assert.True(await again.Type("ann", "/otr"));
        Assert.Empty(again.Sent);

        // The user says so, and it stays so.
        Assert.True(await again.Type("ann", "/otr finish"));
        Assert.True(await again.Type("ann", "in the open"));
        await again.App.Until(() => again.Sent.Count > 0, "sent");
        Assert.Equal(["in the open"], again.Sent);
        Assert.Empty(again.Network.Config.OtrChats);
        await again.Hear("ann", OtrLineTests.Data(again.Network.Config.OtrInstance));
        await again.Has("ann", "can't be read");
        Assert.True(await again.Type("ann", "still in the open"));
    });

    [Fact(Skip = "libotr isn't installed", SkipUnless = nameof(CanRun))]
    public void A_new_key_ends_what_was_on_and_keeps_plain_text_in() => OneThread.Run(async () =>
    {
        var (ann, bob) = await Talk();
        await using var one = ann;
        await using var two = bob;
        await bob.Type("ann", "/otr newkey");
        Assert.Equal(OtrState.Ended, bob.Network.Otr.StateOf("ann"));
        var sent = bob.Sent.Count;
        Assert.False(await bob.Type("ann", "for ann alone"));
        await ann.Has("bob", "bob ended Off-the-Record");
        Assert.DoesNotContain("for ann alone", bob.Sent);
    });

    [Theory(Skip = "libotr isn't installed", SkipUnless = nameof(CanRun))]
    [InlineData(true)]
    [InlineData(false)]
    public void Asking_again_holds_back_what_is_typed(bool isAnswered) => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var (ann, bob) = await Talk(clock);
        await using var one = ann;
        await using var two = bob;
        await ann.App.Until(() => bob.Sent.Count > 0, "sent");
        ann.Other = null;
        var sent = ann.Sent.Count;
        Assert.True(await ann.Type("bob", "/otr init"));
        Assert.False(await ann.Type("bob", "too early"));
        Assert.Contains(ann.App.Listener.Said, s => s.Contains("hasn't started again yet", StringComparison.Ordinal));
        await ann.App.Until(() => ann.Sent.Count > sent, "asked");
        Assert.Equal("?OTRv23?", Assert.Single(ann.Sent.Skip(sent)));

        // What they still say with the old keys can be read.
        Assert.True(await bob.Type("ann", "still here"));
        await ann.Has("bob", "still here");
        if (isAnswered)
        {
            ann.Other = bob;
            await bob.Hear("ann", "?OTRv23?");
            await ann.App.Until(() => Count(ann.Lines("bob"), "is on") == 2, "on again");
            Assert.True(await ann.Type("bob", "now"));
            await bob.Has("ann", "now");
            return;
        }

        clock.Advance(TimeSpan.FromSeconds(50));
        ann.Network.Otr.Tick();
        await ann.Has("bob", "bob didn't answer, so Off-the-Record goes on as before");
        Assert.Equal(OtrState.On, ann.Network.Otr.StateOf("bob"));
        ann.Other = bob;
        Assert.False(await ann.Type("bob", "with the old keys"));
        Assert.Contains(ann.App.Listener.Said, s => s.Contains("Send it again to send it with the old keys", StringComparison.Ordinal));
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.True(await ann.Type("bob", "with the old keys"));
        await bob.Has("ann", "with the old keys");
    });

    [Theory(Skip = "libotr isn't installed", SkipUnless = nameof(CanRun))]
    [InlineData("what does ?OTR? mean")]
    [InlineData("?OTRv23?")]
    [InlineData("/me types ?OTRv2? again")]
    public void A_message_that_libotr_would_replace_is_not_shown_as_sent(string text) => OneThread.Run(async () =>
    {
        var (ann, bob) = await Talk();
        await using var one = ann;
        await using var two = bob;
        Assert.False(await ann.Type("bob", text));
        Assert.Contains(ann.App.Listener.Said, s => s.Contains("can't be encrypted", StringComparison.Ordinal));
        Assert.True(await ann.Type("bob", "?OTR is fine, and so is this"));
        await bob.Has("ann", "?OTR is fine, and so is this");
        Assert.Single(ann.Network.Find("bob")!.Lines, l => l.IsChat);
        Assert.DoesNotContain(ann.Sent, l => l.Contains("fine", StringComparison.Ordinal) || l.Contains("has requested", StringComparison.Ordinal));
    });

    [Fact(Skip = "libotr isn't installed", SkipUnless = nameof(CanRun))]
    public void Someone_who_sends_such_lines_on_purpose_gets_few_answers() => OneThread.Run(async () =>
    {
        await using var bob = new Side("bob", BobKey.Value);
        await bob.Start();
        for (var i = 0; i < 50; i++)
        {
            await bob.Hear("mallory", OtrLineTests.Data(0, from: 0x500 + (uint)i));
            await bob.Hear($"m{i}", OtrLineTests.Data(0));
            await bob.Hear("mallory", "?OTR Error: no");
            await bob.Hear("mallory", "?OTRv23?");
        }

        // The answer to this one goes out after all the others.
        await bob.Hear("zoe", "?OTRv23?");
        await bob.App.Until(() => bob.Sent.Count(l => OtrLine.Read(l) is { Kind: OtrLineKind.Answer }) == 6, "answered");
        Assert.Single(bob.Lines("mallory"), l => l.Contains("can't be read", StringComparison.Ordinal));
        Assert.Equal(10, bob.Sent.Count(l => l.StartsWith("?OTR Error:", StringComparison.Ordinal)));

        // There never was a conversation, so what is typed there isn't held back.
        Assert.Equal(OtrState.Off, bob.Network.Otr.StateOf("m1"));
        Assert.Empty(bob.Network.Config.OtrChats);
    });

    [Fact]
    public void What_was_said_while_away_is_told_once() => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
        await using var t = new TestApp(clock: clock);
        t.Network.Config.OtrInstance = Ours;
        MessageEvent Old(string text, int minutesAgo) => OtrLineTests.From("ann", text) with { IsHistory = true, Time = clock.GetUtcNow().AddMinutes(-minutesAgo) };
        int Told() => Count(t.Network.Find("ann")?.Lines.Select(l => l.Text) ?? [], "before you connected");

        // For another program, a wish to talk that is over, and one that nobody typed.
        t.Network.Handle(Old(OtrLineTests.Data(0x9999), 60));
        t.Network.Handle(Old("?OTRv23?", 60));
        Assert.Null(t.Network.Find("ann"));
        for (var i = 50; i > 30; i--)
        {
            t.Network.Handle(Old(OtrLineTests.Data(Ours), i));
        }

        Assert.Equal(1, Told());

        // The bouncer plays the same again, and then something new.
        clock.Advance(TimeSpan.FromMinutes(5));
        for (var i = 55; i > 35; i--)
        {
            t.Network.Handle(Old(OtrLineTests.Data(Ours), i));
        }

        Assert.Equal(1, Told());
        t.Network.Handle(Old(OtrLineTests.Data(Ours), 2));
        Assert.Equal(2, Told());

        // What was there when AppleCat ran before is known.
        t.Network.Config.Conversations.Find(c => c.Name == "ann")!.CaughtUpTo = clock.GetUtcNow();
        clock.Advance(TimeSpan.FromMinutes(5));
        t.Network.Handle(Old(OtrLineTests.Data(Ours), 6));
        Assert.Equal(2, Told());
    });

    [Fact(Skip = "libotr isn't installed", SkipUnless = nameof(CanRun))]
    public void Someone_who_isnt_there_is_told_of() => OneThread.Run(async () =>
    {
        var (ann, bob) = await Talk();
        await using var one = ann;
        await bob.Crash();
        ann.Other = null;
        Assert.True(await ann.Type("bob", "hello?"));
        await ann.Server(":s 401 me bob :No such nick");
        await ann.Has("bob", "No such nick");
    });
}
