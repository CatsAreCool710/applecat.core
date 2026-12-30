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

public sealed class FishTests
{
    private static readonly byte[] Key = "sixteen byte key"u8.ToArray();

    private static MessageEvent From(string nick, string where, string text, bool isEncrypted = false) =>
        new() { Sender = new IrcSource(nick, "u", "h"), Conversation = where, Text = text, Kind = MessageKind.Message, IsEncrypted = isEncrypted };

    private static Conversation Open(TestApp t)
    {
        t.Network.Handle(From("ann", "#cats", "first"));
        return t.Network.Find("#cats")!;
    }

    // What OpenSSL makes of the same key and text.
    [Fact]
    public void It_writes_what_other_programs_write()
    {
        byte[] start = [1, 2, 3, 4, 5, 6, 7, 8];
        var expected = "+OK *" + Convert.ToBase64String([.. start, .. Convert.FromHexString("8e68c40c3e41073dee5935d537ca1750")]);
        Assert.Equal(expected, FishText.Encrypt(Key, "hello there", start));
        Assert.Equal("hello there", FishText.Decrypt(Key, expected, readsEcb: false));
    }

    [Fact]
    public void The_older_form_is_only_read_when_asked_to()
    {
        const string Old = "+OK pGHih0zSxKQ.Nm7Vb1ONEgH/";
        Assert.Equal("hello there", FishText.Decrypt(Key, Old, readsEcb: true));
        Assert.Null(FishText.Decrypt(Key, Old, readsEcb: false));
    }

    [Theory]
    [InlineData("")]
    [InlineData("exactly8")]
    [InlineData("a longer line, past one block, with ünïcödé 🐱")]
    [InlineData("\u0002bold\u0002 and \u00034red")]
    public void What_goes_in_comes_out(string text)
    {
        var sent = FishText.Encrypt(Key, text);
        Assert.NotEqual(sent, FishText.Encrypt(Key, text));
        Assert.Equal(text.Length == 0 ? null : text, FishText.Decrypt(Key, sent, readsEcb: false));
        Assert.NotEqual(text, FishText.Decrypt("another key"u8.ToArray(), sent, readsEcb: true));
    }

    [Fact]
    public void Tabs_and_the_quotes_of_older_programs_are_read()
    {
        Assert.Equal("if (x)\treturn;", FishText.Decrypt(Key, FishText.Encrypt(Key, "if (x)\treturn;"), readsEcb: false));

        // "it’s “fine” – really" as older programs on Windows write it.
        Assert.Equal("it’s “fine” – really", FishText.Decrypt(Key, Cover([.. "it"u8, 0x92, .. "s "u8, 0x93, .. "fine"u8, 0x94, .. " "u8, 0x96, .. " really"u8]), readsEcb: false));
        Assert.Equal("café", FishText.Decrypt(Key, Cover([.. "caf"u8, 0xE9]), readsEcb: false));

        // Signs that no text has, and bytes that stand for nothing.
        Assert.Null(FishText.Decrypt(Key, Cover([.. "beep "u8, 0x07]), readsEcb: false));
        Assert.Null(FishText.Decrypt(Key, Cover([.. "a long enough text"u8, 0x81]), readsEcb: false));
    }

    /// <summary>Bytes as another program encrypts them, which needn't be UTF-8.</summary>
    private static string Cover(byte[] said)
    {
        Array.Resize(ref said, (said.Length + 7) / 8 * 8);
        var start = new byte[8];
        var cipher = new Org.BouncyCastle.Crypto.BufferedBlockCipher(new Org.BouncyCastle.Crypto.Modes.CbcBlockCipher(new Org.BouncyCastle.Crypto.Engines.BlowfishEngine()));
        cipher.Init(true, new Org.BouncyCastle.Crypto.Parameters.ParametersWithIV(new Org.BouncyCastle.Crypto.Parameters.KeyParameter(Key), start));
        return "+OK *" + Convert.ToBase64String([.. start, .. cipher.DoFinal(said)]);
    }

    [Fact]
    public void Another_key_is_still_noticed()
    {
        var sent = FishText.Encrypt(Key, "A message of a usual length, with a\ttab in it, as people write them", [1, 2, 3, 4, 5, 6, 7, 8]);
        for (var i = 0; i < 100; i++)
        {
            Assert.Null(FishText.Decrypt(System.Text.Encoding.ASCII.GetBytes($"another key {i}"), sent, readsEcb: false));
        }
    }

    [Theory]
    [InlineData("+OK")]
    [InlineData("+OK *")]
    [InlineData("+OK *!!!!")]
    [InlineData("+OK *AAECAwQFBgc=")]
    [InlineData("+OK *AAECAwQFBgcICQoL")]
    [InlineData("+OK abc")]
    [InlineData("+OK !!!!!!!!!!!!")]
    [InlineData("+OK ééééééééééééé")]
    [InlineData("+OK then, see you there")]
    [InlineData("hello")]
    public void Anything_else_is_not_taken_for_encrypted(string text)
    {
        Assert.False(FishText.IsEncrypted(text, out _));
        Assert.Null(FishText.Decrypt(Key, text, readsEcb: true));
    }

    [Fact]
    public void What_is_said_to_fit_does()
    {
        for (var room = 64; room < 500; room++)
        {
            var most = FishText.RoomFor(room);
            Assert.InRange(FishText.Encrypt(Key, new string('a', most)).Length, 1, room);
        }
    }

    [Fact]
    public void A_conversation_is_encrypted_with_a_key() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var cats = Open(t);
        t.App.Current = cats;
        Assert.True(await Commands.TypedAsync(t.App, cats, "/setkey cbc:correct-horse"));
        Assert.True(cats.IsEncrypted);
        Assert.Contains("encrypted", cats.Spoken, StringComparison.Ordinal);
        Assert.Equal("correct-horse", t.Secrets.Find(Secrets.FishKey(t.Network.Config.Id, "#cats")));

        IMessageCipher cipher = t.Network.Fish;
        var sent = cipher.Encrypt("#CATS", "hi");
        Assert.StartsWith("+OK *", sent, StringComparison.Ordinal);
        Assert.Equal("hi", cipher.Decrypt("#cats", sent));
        Assert.Null(cipher.RoomFor("#dogs", 400));
        Assert.InRange(cipher.RoomFor("#cats", 400)!.Value, 200, 399);

        Assert.True(await Commands.TypedAsync(t.App, cats, "/delkey"));
        Assert.False(cats.IsEncrypted);
        Assert.Null(t.Secrets.Find(Secrets.FishKey(t.Network.Config.Id, "#cats")));
        Assert.Null(cipher.RoomFor("#cats", 400));
    });

    [Fact]
    public void A_key_of_several_words_is_not_taken_for_a_name() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var cats = Open(t);
        t.App.Current = cats;
        Assert.False(await Commands.TypedAsync(t.App, cats, "/setkey my secret key"));
        Assert.False(cats.IsEncrypted);
        Assert.Empty(t.Network.Fish.Names);
        Assert.Contains(t.Listener.Said, s => s.Contains("No key was set", StringComparison.Ordinal));
        Assert.DoesNotContain(t.Listener.Said, s => s.Contains("secret", StringComparison.Ordinal));

        // With someone of that name in a channel, or in an open chat, it is for them.
        cats.SetPerson(new ChannelMember(new UserInfo("my"), ""));
        Assert.True(await Commands.TypedAsync(t.App, cats, "/setkey MY secretsecret"));
        t.Network.OpenChat("ann");
        Assert.True(await Commands.TypedAsync(t.App, cats, "/setkey ann secretsecret"));
        cats.RemovePerson("my");
        Assert.True(await Commands.TypedAsync(t.App, cats, "/setkey my othersecret"));
        Assert.True(await Commands.TypedAsync(t.App, cats, "/setkey #dogs secret with spaces"));
        Assert.Equal(["#dogs", "ann", "MY"], t.Network.Fish.Names.Order(StringComparer.OrdinalIgnoreCase));
        Assert.False(cats.IsEncrypted);
    });

    [Theory]
    [InlineData("ecb:some long key")]
    [InlineData("abc")]
    [InlineData("0123456789012345678901234567890123456789012345678901234567")]
    public void A_key_that_cannot_be_used_is_refused(string key) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Assert.False(Commands.SetKey(t.Network, "#cats", key));
        Assert.False(t.Network.Fish.Has("#cats"));
    });

    [Fact]
    public void What_was_not_encrypted_or_cannot_be_read_says_so() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var cats = Open(t);
        Commands.SetKey(t.Network, "#cats", "correct-horse");
        var other = FishText.Encrypt("another key"u8.ToArray(), "a text that is long enough to be noise");
        t.Network.Handle(From("ann", "#cats", "secret", isEncrypted: true));
        t.Network.Handle(From("ann", "#cats", "open"));
        t.Network.Handle(From("ann", "#cats", other));
        t.Network.Handle(From("ann", "#dogs", other));
        var lines = cats.Lines.Where(l => l.IsChat).Skip(1).ToList();
        Assert.Contains("ann: secret", lines[0].Spoken, StringComparison.Ordinal);
        Assert.Contains("ann, not encrypted: open", lines[1].Spoken, StringComparison.Ordinal);
        Assert.Contains("Encrypted message that the key can't read", lines[2].Spoken, StringComparison.Ordinal);
        Assert.Contains("there is no key for it", t.Network.Find("#dogs")!.Lines[^1].Spoken, StringComparison.Ordinal);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Encrypted_messages_are_only_kept_when_wanted(bool isKept) => OneThread.Run(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("applecat-fish-").FullName;
        try
        {
            await using var t = new TestApp(history: new HistoryStore(Path.Combine(folder, "history.db")));
            t.App.Preferences.KeepsEncrypted = isKept;
            Commands.SetKey(t.Network, "#cats", "correct-horse");
            t.Network.Handle(From("ann", "#cats", "secret", isEncrypted: true));
            t.Network.Handle(From("ann", "#dogs", "public"));
            Assert.Single(await t.App.History.SearchAsync("public"));
            Assert.Equal(isKept ? 1 : 0, (await t.App.History.SearchAsync("secret")).Length);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    });

    [Fact]
    public void The_key_follows_a_person_to_another_nick() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.Network.Handle(From("ann", "ann", "hi"));
        Commands.SetKey(t.Network, "ann", "correct-horse");
        t.Network.Handle(new NickChangedEvent("ann", "ann2", [], false));
        Assert.True(t.Network.Find("ann2")!.IsEncrypted);
        Assert.True(t.Network.Fish.Has("ann"));
        IMessageCipher cipher = t.Network.Fish;
        Assert.Equal("x", cipher.Decrypt("ann2", cipher.Encrypt("ann", "x")));
    });

    [Theory]
    [InlineData("#cats", true)]
    [InlineData("ann", true)]
    [InlineData("ann", false)]
    public void No_reaction_goes_to_an_encrypted_conversation(string name, bool isFish) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config("#cats");
        config.OtrChats = isFish ? [] : [new OtrKeptChat { Nick = "ann" }];
        await using var t = new TestApp(config) { Server = server };
        t.App.Preferences.KeepsEncrypted = true;
        await t.App.StartAsync();
        await server.Accept("message-tags");
        await server.Expect("JOIN");
        await server.Send(":me!u@h JOIN #cats", $"@msgid=1 :ann!u@h PRIVMSG {(name == "ann" ? "me" : name)} :hello", "@msgid=2 :bob!b@elsewhere PRIVMSG me :hi");
        await t.Until(() => t.Network.Find(name)?.Find("1") is not null && t.Network.Find("bob")?.Find("2") is not null, "heard");
        var (where, line) = (t.Conversation(name), t.Conversation(name).Find("1")!);
        if (isFish)
        {
            Assert.True(ChatNetwork.CanReactTo(where, line));
            Assert.True(await Commands.TypedAsync(t.App, where, $"/setkey {name} a long enough key"));
        }

        Assert.False(ChatNetwork.CanReactTo(where, line));
        Assert.DoesNotContain(MessageButton.React, MessageButtons.For(where, line));
        Assert.False(await Commands.TypedAsync(t.App, where, "/react 👍"));
        Assert.Contains(t.Listener.Said, s => s.Contains("Reactions can't be encrypted", StringComparison.Ordinal));

        // A window that shows lines of others goes by where a line is from.
        var bob = t.Conversation("bob");
        Assert.True(ChatNetwork.CanReactTo(bob, bob.Find("2")!));
        Assert.True(await Commands.TypedAsync(t.App, bob, "/react 👍"));
        Assert.Contains("reply=2", await server.Expect("@"), StringComparison.Ordinal);
        Assert.DoesNotContain(server.Received, l => l.Contains("reply=1", StringComparison.Ordinal));
    });

    [Fact]
    public void Nothing_is_sent_when_the_key_is_lost() => OneThread.Run(async () =>
    {
        var config = new NetworkConfig { Name = "Net", Host = "irc.test", Nick = "me" };
        config.Conversations.Add(new ConversationConfig { Name = "#cats", IsEncrypted = true });
        await using var t = new TestApp(config);
        Assert.False(await t.Network.SayToAsync("#cats", "secret", MessageKind.Message, null));
        Assert.Contains(t.Listener.Said, s => s.Contains("Not sent", StringComparison.Ordinal));
        IMessageCipher cipher = t.Network.Fish;
        Assert.Throws<InvalidOperationException>(() => cipher.RoomFor("#cats", 400));
    });

    [Theory]
    [InlineData("/setkey #cats pa55word")]
    [InlineData("/key pa55word")]
    public void A_key_that_is_typed_is_a_secret(string text) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Assert.True(Commands.HasSecret(t.App, t.Network.Server, text));
    });
}
