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
using AppleCat.Core;

namespace AppleCat.Core.Tests;

public sealed class OtrTests
{
    /// <summary>A Mac only has the library when its user installed it. Where AppleCat's builds need it, a missing one is a failure.</summary>
    public static bool CanRun => Otr.IsAvailable || !OperatingSystem.IsMacOS();

    // Making one takes a moment, so the tests share two.
    private static readonly Lazy<string> AnnKey = new(OtrEngine.MakeKey);
    private static readonly Lazy<string> BobKey = new(OtrEngine.MakeKey);

    [Fact(Skip = "libotr isn't installed", SkipUnless = nameof(CanRun))]
    public void Talks_verifies_and_ends()
    {
        using var ann = new OtrEngine(AnnKey.Value, 0x1234567, _ => 300);
        using var bob = new OtrEngine(BobKey.Value, 0xfedcba98, _ => 300);
        Assert.Matches("^([0-9A-F]{8} ){4}[0-9A-F]{8}$", ann.Fingerprint);
        Assert.NotEqual(ann.Fingerprint, bob.Fingerprint);

        List<OtrHappened> annNews = [], bobNews = [];
        List<string> annHeard = [], bobHeard = [];
        void Pass(IEnumerable<string> toBob, IEnumerable<string> toAnn)
        {
            Queue<(bool ToBob, string Line)> lines = new([.. toBob.Select(l => (true, l)), .. toAnn.Select(l => (false, l))]);
            while (lines.TryDequeue(out var line))
            {
                Assert.True(line.Line.Length <= 300, line.Line);
                var (text, answers, news) = line.ToBob ? bob.Receive("1", line.Line) : ann.Receive("1", line.Line);
                (line.ToBob ? bobNews : annNews).AddRange(news);
                if (text is not null)
                {
                    (line.ToBob ? bobHeard : annHeard).Add(text);
                }

                foreach (var answer in answers)
                {
                    lines.Enqueue((!line.ToBob, answer));
                }
            }
        }

        Assert.Empty(ann.Encrypt("1", "too early"));
        Pass(["?OTRv23?"], []);
        Assert.Equal(LibOtr.MessageState.Encrypted, ann.StateOf("1"));
        Assert.Equal(LibOtr.MessageState.Encrypted, bob.StateOf("1"));
        Assert.Contains(annNews, n => n.News == OtrNews.Started);
        Assert.Contains(annNews, n => n.News == OtrNews.NewFingerprint);
        Assert.Equal(new OtrFingerprint(bob.Fingerprint!, false), ann.Current("1"));

        var text = "Grüße, 猫! " + new string('x', 900);
        var lines = ann.Encrypt("1", text);
        Assert.True(lines.Length > 3);
        Assert.All(lines, l => Assert.StartsWith("?OTR|", l));
        Pass(lines, []);
        Assert.Equal([text], bobHeard);

        // Bob's question proves Ann to Bob, and nothing to Ann.
        Pass([], bob.Verify("1", "Which cat?", "Mog")!.Value.Lines);
        Assert.Contains(new OtrHappened(OtrNews.AskedForAnswer, "Which cat?"), annNews);
        Assert.True(ann.IsAsked("1"));
        var answer = ann.Verify("1", null, "Mog")!.Value;
        Assert.True(answer.IsAnswer);
        Pass(answer.Lines, []);
        Assert.Contains(bobNews, n => n.News == OtrNews.Verified);
        Assert.Contains(annNews, n => n.News == OtrNews.AnsweredThem);
        Assert.True(bob.Current("1")!.IsVerified);
        Assert.False(ann.Current("1")!.IsVerified);

        // A wrong secret.
        Pass(ann.Verify("1", null, "one")!.Value.Lines, []);
        Assert.Contains(bobNews, n => n.News == OtrNews.AskedForSecret);
        Pass([], bob.Verify("1", null, "two")!.Value.Lines);
        Assert.Contains(annNews, n => n.News == OtrNews.NotVerified);
        Assert.False(ann.Current("1")!.IsVerified);

        Assert.True(ann.SetVerified("1", true));
        Assert.True(ann.Known("1").Single().IsVerified);
        Assert.NotNull(bob.PollEvery);
        bob.Poll();

        Pass(ann.End("1"), []);
        Assert.Contains(bobNews, n => n.News == OtrNews.EndedByThem);
        Assert.Equal(LibOtr.MessageState.Finished, bob.StateOf("1"));
        Assert.Empty(bob.Encrypt("1", "not in the clear"));
        Assert.Equal(LibOtr.MessageState.Plain, ann.StateOf("1"));
    }

    /// <summary>Whoever takes a nick must not get what was meant for the one who had it.</summary>
    [Theory(Skip = "libotr isn't installed", SkipUnless = nameof(CanRun))]
    [InlineData(false)]
    [InlineData(true)]
    public void A_nick_that_changes_hands_ends_it_and_keeps_plain_text_in(bool isTheTalkerWhoMoves) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        t.App.Preferences.OtrAnswer = OtrAnswer.Everyone;
        t.App.Secrets.Keep(Secrets.OtrKey(t.Network.Config.Id), AnnKey.Value);
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => t.Listener.Said.Contains("Net: Connected"), "connected");

        using var peer = new OtrEngine(BobKey.Value, 0xfedcba98, _ => 400);
        await server.Send(":alice!u@h PRIVMSG me :?OTRv23?");
        var answering = AnswerAsync();
        await t.Until(() => t.Network.Otr.StateOf("alice") == OtrState.On, "encrypted");

        // Goes on until the server closes, as nobody knows beforehand which line is the last.
        async Task AnswerAsync()
        {
            try
            {
                while (await server.Expect("PRIVMSG alice") is { } line)
                {
                    // It cleans up every second, also while someone is slow to answer.
                    t.Network.Otr.Tick();
                    foreach (var answer in t.Network.Otr.StateOf("alice") == OtrState.On ? [] : peer.Receive("1", line["PRIVMSG alice ".Length..].TrimStart(':')).Lines)
                    {
                        await server.Send(":alice!u@h PRIVMSG me :" + answer);
                    }
                }
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException)
            {
            }
        }

        if (isTheTalkerWhoMoves)
        {
            // Bob is somebody we talked with before.
            t.Network.OpenChat("bob");
            await server.Send(":alice!u@h NICK bob");
        }
        else
        {
            await server.Send(":mallory!u@h PRIVMSG me :?OTR Error: hi", ":alice!u@h QUIT :gone", ":mallory!u@h NICK alice");
        }

        await t.Until(() => t.Network.Otr.StateOf("alice") == OtrState.Ended, "ended");
        Assert.Contains(t.Listener.Said, s => s.Contains("changed hands", StringComparison.Ordinal));
        Assert.False(await Commands.TypedAsync(t.App, t.Network.OpenChat("alice"), "secret"));
        Assert.Equal(isTheTalkerWhoMoves ? OtrState.Off : OtrState.Ended, t.Network.Otr.StateOf(isTheTalkerWhoMoves ? "bob" : "alice"));

        // Whoever sends a file there now is told that it isn't encrypted, until all is ordinary again.
        Assert.True(Uploads.IsEncryptedChat(t.Conversation("alice")));
        await Commands.TypedAsync(t.App, t.Conversation("alice"), "/otr finish");
        Assert.False(Uploads.IsEncryptedChat(t.Conversation("alice")));
        Assert.True(await Commands.TypedAsync(t.App, t.Conversation("alice"), "in the open"));

        // Once this one is there, everything before it is too.
        await t.Until(() => server.Received.Any(l => l.Contains("in the open", StringComparison.Ordinal)), "the last one has arrived");
        Assert.DoesNotContain(server.Received, l => l.Contains("secret", StringComparison.Ordinal));

        // It is while one that was asked for hasn't started, too.
        Assert.True(await Commands.TypedAsync(t.App, t.Conversation("alice"), "/otr start"));
        Assert.True(Uploads.IsEncryptedChat(t.Conversation("alice")));
    });

    /// <summary>A keyring that can be locked. New secrets are only in memory then, as on systems that have one.</summary>
    private sealed class Keyring : ISecretStore
    {
        private readonly Dictionary<string, string> _new = [];

        public Dictionary<string, string> Kept { get; } = [];

        public bool IsLocked { get; set; }

        public string? Problem => IsLocked ? "The keyring is locked" : null;

        public IReadOnlyCollection<string> Names => IsLocked ? _new.Keys : Kept.Keys;

        public string? Find(string name) => (IsLocked ? _new : Kept).GetValueOrDefault(name);

        public void Keep(string name, string? value)
        {
            var where = IsLocked ? _new : Kept;
            where.Remove(name);
            if (value is not null)
            {
                where[name] = value;
            }
        }
    }

    [Fact(Skip = "libotr isn't installed", SkipUnless = nameof(CanRun))]
    public void A_key_that_cannot_be_read_now_is_waited_for() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config();
        using (var known = new OtrEngine(AnnKey.Value, 0x100, _ => 400))
        {
            (config.OtrFingerprint, config.OtrInstance) = (known.Fingerprint!, 0x100);
        }

        var fingerprint = config.OtrFingerprint;
        var keyring = new Keyring { IsLocked = true };
        keyring.Kept[Secrets.OtrKey(config.Id)] = AnnKey.Value;
        await using var t = new TestApp(config, secrets: keyring) { Server = server };
        t.App.Preferences.OtrAnswer = OtrAnswer.Everyone;
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");

        var alice = t.Network.OpenChat("alice");
        Assert.False(await Commands.TypedAsync(t.App, alice, "/otr init"));
        Assert.Contains(t.Listener.Said, s => s.Contains("key can't be read now", StringComparison.Ordinal) && s.Contains("unlock it", StringComparison.Ordinal));

        // What was meant to be encrypted doesn't go out by itself, and those who write are told of.
        Assert.False(await Commands.TypedAsync(t.App, alice, "for alice alone"));
        t.Network.Handle(OtrLineTests.From("bob", "?OTRv23?"));
        t.Network.Handle(OtrLineTests.From("carol", OtrLineTests.Data(0x100)));
        Assert.Contains(t.Conversation("bob").Lines, l => l.Text.Contains("bob wants to start OTR", StringComparison.Ordinal));
        Assert.Contains(t.Conversation("carol").Lines, l => l.Text.Contains("can't be read", StringComparison.Ordinal));
        await server.Expect("PRIVMSG carol :?OTR Error:");
        Assert.DoesNotContain(server.Received, l => l.Contains("alone", StringComparison.Ordinal) || l.StartsWith("PRIVMSG bob", StringComparison.Ordinal));
        Assert.Equal(fingerprint, config.OtrFingerprint);
        Assert.Empty(keyring.Names);

        // Unlocked, it is the same key as before.
        keyring.IsLocked = false;
        Assert.True(await Commands.TypedAsync(t.App, alice, "/otr init"));
        Assert.Equal(fingerprint, t.Network.Otr.Fingerprint);
        Assert.Equal(AnnKey.Value, keyring.Kept.Values.Single());
        Assert.DoesNotContain(t.Network.Server.Lines, l => l.Text.Contains("lost or damaged", StringComparison.Ordinal));
    });

    [Theory(Skip = "libotr isn't installed", SkipUnless = nameof(CanRun))]
    [InlineData(false)]
    [InlineData(true)]
    public void The_user_can_have_another_key_all_the_same(bool isFirst) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config();
        config.OtrFingerprint = isFirst ? "" : "OLD";
        await using var t = new TestApp(config, secrets: new Keyring { IsLocked = true }) { Server = server };
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");
        Assert.True(await Commands.TypedAsync(t.App, t.Network.OpenChat("alice"), isFirst ? "/otr init" : "/otr newkey"));
        Assert.Matches("^([0-9A-F]{8} ){4}[0-9A-F]{8}$", t.Network.Otr.Fingerprint);

        // It is forgotten soon, and the old one may be back then.
        Assert.Equal(isFirst ? "" : "OLD", config.OtrFingerprint);
        Assert.Contains(t.Network.Server.Lines, l => l.Text.Contains("can't be saved, so it is forgotten", StringComparison.Ordinal));
        Assert.DoesNotContain(t.Network.Server.Lines, l => l.Text.Contains("lost or damaged", StringComparison.Ordinal));
    });

    /// <summary>A file whose protection fails when the system says so.</summary>
    private sealed class FailingFile(string folder) : SecretFile(folder)
    {
        public bool IsFailing { get; set; }

        protected override byte[] Protect(byte[] secret, byte[] name) => IsFailing ? throw new System.Security.Cryptography.CryptographicException("no") : secret;

        protected override byte[] Unprotect(byte[] secret, byte[] name) => Protect(secret, name);
    }

    [Fact(Skip = "libotr isn't installed", SkipUnless = nameof(CanRun))]
    public void A_new_key_that_cannot_be_saved_leaves_the_old_one() => OneThread.Run(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("applecat-otr-").FullName;
        try
        {
            var file = new FailingFile(folder);
            await using var t = new TestApp(secrets: file);
            var name = Secrets.OtrKey(t.Network.Config.Id);
            Assert.False(file.MayHave(name));
            file.Keep(name, AnnKey.Value);
            Assert.True(file.IsKept(name));
            file.IsFailing = true;
            Assert.Null(file.Find(name));
            Assert.True(file.MayHave(name));
            await Commands.TypedAsync(t.App, t.Network.OpenChat("alice"), "/otr newkey");
            Assert.Contains(t.Listener.Said, s => s.Contains("couldn't be saved", StringComparison.Ordinal));
            file.IsFailing = false;
            Assert.Equal(AnnKey.Value, file.Find(name));
            Assert.Equal(AnnKey.Value, new FailingFile(folder).Find(name));

            // A file that can't be read may have had it.
            File.WriteAllText(Path.Combine(folder, "secrets.json"), "{");
            Assert.True(new FailingFile(folder).MayHave(name));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    });

    [Fact(Skip = "libotr isn't installed", SkipUnless = nameof(CanRun))]
    public void After_closing_it_refuses_and_doesnt_take_the_program_down()
    {
        var engine = new OtrEngine(AnnKey.Value, 0x100, _ => 400);
        engine.Dispose();
        engine.Dispose();
        Assert.Throws<ObjectDisposedException>(() => engine.Receive("bob", "?OTRv23?"));
        Assert.Throws<ObjectDisposedException>(() => engine.StateOf("bob"));
        Assert.Throws<ObjectDisposedException>(() => engine.Fingerprint);
        Assert.Throws<ObjectDisposedException>(engine.Poll);
    }

    [Fact(Skip = "libotr isn't installed", SkipUnless = nameof(CanRun))]
    public void Knows_keys_from_before()
    {
        using var ann = new OtrEngine(AnnKey.Value, 0x100, _ => 400);
        using var again = new OtrEngine(AnnKey.Value, 0x100, _ => 400);
        Assert.Equal(ann.Fingerprint, again.Fingerprint);
        ImmutableArray<OtrFingerprint> known = [new(ann.Fingerprint!, true)];
        again.Know("bob", known);
        Assert.Equal(known, again.Known("bob"));
        Assert.Empty(again.Known("ann"));
        Assert.Throws<InvalidOperationException>(() => new OtrEngine("(broken", 0x100, _ => 400));
    }

    // A key for this test alone. Its secret number happens to be written as letters, as in one of 200 keys.
    private const string LettersKey = "(privkeys\n (account\n(name me)\n(protocol irc)\n(private-key \n (dsa \n  (p #00C3D3E8544BCE262DD8A65F0680378ADBEEDF52072F1F521091CD6F3C344D24F3D7517B2EF9C9289C9366E659B49DCE00E52A5F8A584EB54BC15BF21B59A0291D692EBFFD15FC3F4E05FF36E414C05D8AF25B60AB4EB7766663BB5AE87E374BF19AF8FD2C8BA77FEDB202D670901E76D1CFB8B5237EAA3B5D88F18A769691281F#)\n  (q #0084081D26E1ECD2DBCC63E5B82B7B365DDCEF1875#)\n  (g #0099C41E2BDE76A600A22548EBEFA5EAEDEFED9845AEB83CE7694A822AD9A44F3E5F093F7EBF01316105482DA38852F19B905BCF06C031E9063341468A43082B5A9FFBD340C4C46FF92DC35CF8B59DCD7D7DDE9251171E05F19428AFD4A451B59C9B424978B0C9992F49D7451FF4E9CFFEDB354A566EE11D559E739FA07B1C63FE#)\n  (y #009FF7875EAFA4BAAB021D1F1B983663A6310609BDD6298013A946031C34B2F7179202AA76E8A7E5A70A9AB33F988C7D9148887AAD16D01F3E03F2D38F27203D43D195F8754003B2001B72FE40AE1BA4D4CBC37F67EB964E15D2ADE3025A05FA31D7A701AA9C10B45D023C9D546C57E21A217F5DAC97DDD1495B6D4935EAE0FF4B#)\n  (x \"%l\u00B2H\u00F7\\f\u00B10\u00C8w\u00E9v\u00DC\u00A1;\u00B5\u00D5v\u00EB~\")\n  )\n )\n\n )\n)\n";

    [Fact(Skip = "libotr isn't installed", SkipUnless = nameof(CanRun))]
    public void Every_kind_of_key_works_and_a_damaged_one_is_replaced() => OneThread.Run(async () =>
    {
        using (var ann = new OtrEngine(LettersKey, 0x101, _ => 400))
        using (var bob = new OtrEngine(BobKey.Value, 0x102, _ => 400))
        {
            Queue<(bool ToBob, string Line)> lines = new([(true, "?OTRv23?")]);
            while (lines.TryDequeue(out var line))
            {
                foreach (var answer in (line.ToBob ? bob.Receive("1", line.Line) : ann.Receive("1", line.Line)).Lines)
                {
                    lines.Enqueue((!line.ToBob, answer));
                }
            }

            Assert.Equal(LibOtr.MessageState.Encrypted, ann.StateOf("1"));
            Assert.Equal(LibOtr.MessageState.Encrypted, bob.StateOf("1"));
        }

        // Some were saved like this once. They can be read, and nobody could talk with them.
        var damaged = string.Concat(LettersKey.Select(c => c > '\u007f' ? '?' : c));
        Assert.NotEqual(LettersKey, damaged);
        Assert.False(LibOtr.IsWhole(damaged));
        Assert.Throws<InvalidOperationException>(() => new OtrEngine(damaged, 0x101, _ => 400));

        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        t.App.Secrets.Keep(Secrets.OtrKey(t.Network.Config.Id), damaged);
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => t.Listener.Said.Contains("Net: Connected"), "connected");
        await Commands.TypedAsync(t.App, t.Network.OpenChat("alice"), "/otr init");
        var saved = t.App.Secrets.Find(Secrets.OtrKey(t.Network.Config.Id));
        Assert.True(LibOtr.IsWhole(saved!));
        Assert.NotEqual(damaged, saved);
    });
}
