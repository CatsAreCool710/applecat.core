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

using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using AppleCat.Irc.Session;
using AppleCat.Irc.Text;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;

namespace AppleCat.Core;

/// <summary>
/// The lines of FiSH, which many older clients have: Blowfish with a key that both sides know. It
/// writes the CBC form. The older ECB form shows when parts of messages are the same, so it is
/// only read, and only when asked to.
/// </summary>
internal static class FishText
{
    private const int Block = 8;
    private const int EcbBlock = 12;
    private const string Mark = "+OK ";
    private const string OldMark = "mcps ";
    private const string Digits = "./0123456789abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ";

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>How many bytes of text fit in a line of this many.</summary>
    public static int RoomFor(int room) => Math.Max(0, (((room - Mark.Length - 1) / 4 * 3 / Block) - 1) * Block);

    public static string Encrypt(byte[] key, string text) => Encrypt(key, text, RandomNumberGenerator.GetBytes(Block));

    internal static string Encrypt(byte[] key, string text, byte[] start)
    {
        var said = Encoding.UTF8.GetBytes(text);
        Array.Resize(ref said, Math.Max(1, (said.Length + Block - 1) / Block) * Block);
        return $"{Mark}*{Convert.ToBase64String([.. start, .. Run(key, start, said, isEncrypting: true)])}";
    }

    /// <summary>Whether a text is encrypted at all, and in the older way. Words after a +OK that someone typed aren't.</summary>
    public static bool IsEncrypted(string text, out bool isEcb) => Read(text, out isEcb) is not null;

    /// <summary>What it says, or null when the key isn't the one, or it isn't encrypted.</summary>
    public static string? Decrypt(byte[] key, string text, bool readsEcb)
    {
        if (Read(text, out var isEcb) is not { } data || (isEcb && !readsEcb))
        {
            return null;
        }

        var said = isEcb ? Run(key, null, data, isEncrypting: false) : Run(key, data[..Block], data[Block..], isEncrypting: false);
        var end = Array.IndexOf(said, (byte)0);
        said = end < 0 ? said : said[..end];
        string found;
        try
        {
            found = Utf8.GetString(said);
        }
        catch (DecoderFallbackException)
        {
            // An old client, or the wrong key. Curly quotes and the like are only believed among plain letters.
            if (said.Any(b => b is >= 0x80 and < 0xA0) && said.Count(b => b is >= 0x20 and < 0x7F) <= said.Length / 2)
            {
                return null;
            }

            found = TextEncodings.Western.GetString(said);
        }

        // A wrong key gives noise, which has characters in it that nobody types.
        return found.Length == 0 || FormattedText.Strip(found).Any(c => char.IsControl(c) && c != '\t') ? null : found;
    }

    private static byte[]? Read(string text, out bool isEcb)
    {
        isEcb = false;
        var body = text.StartsWith(Mark, StringComparison.Ordinal) ? text[Mark.Length..]
            : text.StartsWith(OldMark, StringComparison.Ordinal) ? text[OldMark.Length..] : "";
        body = body.TrimEnd(' ');
        if (body.StartsWith('*'))
        {
            var data = new byte[body.Length];
            return Convert.TryFromBase64String(body[1..], data, out var length) && length >= 2 * Block && length % Block == 0 ? data[..length] : null;
        }

        isEcb = true;
        return body.Length < EcbBlock || body.Length % EcbBlock != 0 || body.Any(c => !Digits.Contains(c)) ? null : FromDigits(body);
    }

    /// <summary>Each 12 characters are a block: its right half and then its left, 6 bits at a time from the lowest.</summary>
    private static byte[] FromDigits(string body)
    {
        var data = new byte[body.Length / EcbBlock * Block];
        for (var i = 0; i < body.Length / EcbBlock; i++)
        {
            uint Half(int from)
            {
                var half = 0u;
                for (var at = 5; at >= 0; at--)
                {
                    half = (half << 6) | (uint)Digits.IndexOf(body[(i * EcbBlock) + from + at], StringComparison.Ordinal);
                }

                return half;
            }

            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(i * Block), Half(6));
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan((i * Block) + 4), Half(0));
        }

        return data;
    }

    private static byte[] Run(byte[] key, byte[]? start, byte[] data, bool isEncrypting)
    {
        IBlockCipherMode mode = start is null ? new EcbBlockCipher(new BlowfishEngine()) : new CbcBlockCipher(new BlowfishEngine());
        ICipherParameters with = new KeyParameter(key);
        var cipher = new BufferedBlockCipher(mode);
        cipher.Init(isEncrypting, start is null ? with : new ParametersWithIV(with, start));
        return cipher.DoFinal(data);
    }
}

/// <summary>The FiSH keys of a network's conversations. The connection asks it from another thread.</summary>
public sealed class Fish : IMessageCipher
{
    /// <summary>The most that Blowfish takes.</summary>
    public const int LongestKey = 56;

    /// <summary>Shorter ones are easy to guess.</summary>
    public const int ShortestGoodKey = 12;

    private const int ShortestKey = 4;

    private readonly ChatNetwork _network;

    /// <summary>An empty key is one that couldn't be read.</summary>
    private ImmutableArray<(string Name, byte[] Key)> _keys = [];

    internal Fish(ChatNetwork network)
    {
        _network = network;
        Load();
    }

    /// <summary>The conversations that are encrypted.</summary>
    public IEnumerable<string> Names => _keys.Select(k => k.Name);

    /// <summary>What is said there is encrypted.</summary>
    public bool Has(string? conversation) => KeyOf(conversation) is not null;

    /// <summary>A text as it goes to a conversation, encrypted if that is. Null when its key couldn't be read.</summary>
    internal string? Cover(string conversation, string text) =>
        KeyOf(conversation) is not { } key ? text : key.Length == 0 ? null : FishText.Encrypt(key, text);

    /// <summary>
    /// Encrypts a conversation from now on, or stops doing that when the key is null. Returns what
    /// is wrong with the key, or null.
    /// </summary>
    public string? Set(string conversation, string? key)
    {
        // Other programs have these before the key, to say which form they want.
        if (key?.StartsWith("ecb:", StringComparison.OrdinalIgnoreCase) == true)
        {
            return "AppleCat doesn't send FiSH's older ECB form, which shows when parts of messages are the same. Use the key without ecb:";
        }

        key = key?.StartsWith("cbc:", StringComparison.OrdinalIgnoreCase) == true ? key[4..] : key;
        if (key is not null && Encoding.UTF8.GetByteCount(key) is < ShortestKey or > LongestKey)
        {
            return $"A key has {ShortestKey} to {LongestKey} characters";
        }

        var known = _network.Config.Conversations.Find(c => _network.Names.Equals(c.Name, conversation));
        if (known is null && key is null)
        {
            return null;
        }

        known ??= _network.ConfigOf(conversation);
        _network.App.Secrets.Keep(Secrets.FishKey(_network.Config.Id, known.Name), key);
        known.IsEncrypted = key is not null;
        Load();
        _network.RefreshSettings();
        _network.Find(conversation)?.StateChanged();
        _network.App.SaveSoon();
        return null;
    }

    /// <summary>
    /// A person has another nick, or a channel another name. The key goes along, so what is typed
    /// next is still encrypted. The old name keeps it too: whoever has that name next can't read it.
    /// </summary>
    internal void Rename(ConversationConfig config, string name)
    {
        var from = config.Name;
        config.Name = name;
        if (_network.Names.Equals(from, name))
        {
            return;
        }

        var others = _network.Config.Conversations.FindAll(c => c != config && _network.Names.Equals(c.Name, name));
        var hasOwn = others.Exists(c => c.IsEncrypted);
        if (config.IsEncrypted && !hasOwn)
        {
            _network.App.Secrets.Keep(Secrets.FishKey(_network.Config.Id, name), _network.App.Secrets.Find(Secrets.FishKey(_network.Config.Id, from)));
        }

        if (config.IsEncrypted)
        {
            _network.Config.Conversations.Add(new ConversationConfig { Name = from, IsEncrypted = true, WasRenamed = true });
        }

        config.IsEncrypted |= hasOwn;
        _network.Config.Conversations.RemoveAll(others.Contains);
        Load();
        _network.RefreshSettings();
    }

    /// <summary>
    /// Nothing but what <see cref="Rename"/> leaves behind: the key under a nick that the same person
    /// had before, so that they can have it again.
    /// </summary>
    internal bool IsLeftBehind(string nick, string by) =>
        _network.Config.Conversations.Find(c => _network.Names.Equals(c.Name, nick)) is { IsEncrypted: true, WasRenamed: true }
        && KeyOf(nick) is { Length: > 0 } key && KeyOf(by) is { } its && key.AsSpan().SequenceEqual(its);

    /// <summary>It should be encrypted, but its key couldn't be read, on another computer for example.</summary>
    internal bool HasLostKey(string conversation) => KeyOf(conversation) is [];

    /// <summary>Words for a message that can't be read, or null when it is an ordinary one.</summary>
    internal string? Unreadable(string? conversation, string text) =>
        !FishText.IsEncrypted(text, out var isEcb) ? null
        : KeyOf(conversation) is not { Length: > 0 } ? "Encrypted message, and there is no key for it"
        : isEcb && !_network.App.Preferences.ReadsFishEcb ? "Encrypted message in FiSH's older ECB form, which isn't read"
        : "Encrypted message that the key can't read";

    int? IMessageCipher.RoomFor(string conversation, int room) => KeyOf(conversation) switch
    {
        null => null,
        [] when Alike(conversation) is { } name => throw new InvalidOperationException($"{name} has a key, and this may be the same in other letters. Type the name as it is there."),
        [] => throw new InvalidOperationException("The key can't be read."),
        _ => FishText.RoomFor(room),
    };

    string IMessageCipher.Encrypt(string conversation, string text) =>
        FishText.Encrypt(KeyOf(conversation) ?? throw new InvalidOperationException("The key was taken away."), text);

    string? IMessageCipher.Decrypt(string conversation, string text) =>
        KeyOf(conversation) is { Length: > 0 } key ? FishText.Decrypt(key, text, _network.App.Preferences.ReadsFishEcb) : null;

    private byte[]? KeyOf(string? conversation)
    {
        foreach (var (name, key) in _keys)
        {
            if (_network.Names.Equals(name, conversation))
            {
                return key;
            }
        }

        return Alike(conversation) is null ? null : [];
    }

    /// <summary>
    /// A name with a key that differs only in the case of letters outside of ASCII. Some servers take
    /// such for the same and don't say so, and then nothing may go there as it is.
    /// </summary>
    private string? Alike(string? conversation)
    {
        if (conversation is null || System.Text.Ascii.IsValid(conversation))
        {
            return null;
        }

        static string Plain(string name) => Irc.Protocol.CaseMapping.Unicode.Fold(name).ToUpperInvariant();
        return _keys.Select(k => k.Name).FirstOrDefault(n => !_network.Names.Equals(n, conversation) && Plain(n) == Plain(conversation));
    }

    /// <summary>Reads the keys, at first and when the saved passwords were opened since.</summary>
    internal void Load() => _keys =
    [
        // Without its key, nothing may go there as if it was an ordinary conversation.
        .. _network.Config.Conversations.Where(c => c.IsEncrypted).Select(c =>
            (c.Name, Encoding.UTF8.GetBytes(_network.App.Secrets.Find(Secrets.FishKey(_network.Config.Id, c.Name)) ?? ""))),
    ];
}
