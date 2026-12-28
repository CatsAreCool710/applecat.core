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
        Assert.DoesNotContain(server.Received, l => l.Contains("secret", StringComparison.Ordinal));

        await Commands.TypedAsync(t.App, t.Conversation("alice"), "/otr finish");
        Assert.True(await Commands.TypedAsync(t.App, t.Conversation("alice"), "in the open"));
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
}
