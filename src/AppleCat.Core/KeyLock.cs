// AppleCat, an accessible IRC client for Linux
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
using System.Security.Cryptography;

namespace AppleCat.Core;

/// <summary>Locks a key with a password, for a file that others may get to see.</summary>
internal static class KeyLock
{
    private const int Rounds = 600_000;

    /// <summary>A file from elsewhere can't keep AppleCat busy for longer than this.</summary>
    private const int MostRounds = 10_000_000;

    private const int SaltSize = 16;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int Start = sizeof(int) + SaltSize + NonceSize + TagSize;

    /// <summary>The rounds, the salt, the nonce, the tag and the locked key, in this order.</summary>
    public static string Close(byte[] key, string password)
    {
        var whole = new byte[Start + key.Length];
        BinaryPrimitives.WriteInt32LittleEndian(whole, Rounds);
        RandomNumberGenerator.Fill(whole.AsSpan(sizeof(int), SaltSize + NonceSize));
        using var cipher = Cipher(whole, password, Rounds);
        cipher.Encrypt(Nonce(whole), key, whole.AsSpan(Start), Tag(whole), whole.AsSpan(0, sizeof(int)));
        return Convert.ToBase64String(whole);
    }

    /// <summary>The key, or null when the password is another one or the text is damaged.</summary>
    public static byte[]? Open(string text, string password)
    {
        if (Read(text) is not { } whole || whole.Length <= Start || BinaryPrimitives.ReadInt32LittleEndian(whole) is not (> 0 and <= MostRounds and var rounds))
        {
            return null;
        }

        try
        {
            var key = new byte[whole.Length - Start];
            using var cipher = Cipher(whole, password, rounds);
            cipher.Decrypt(Nonce(whole), whole.AsSpan(Start), Tag(whole), key, whole.AsSpan(0, sizeof(int)));
            return key;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    public static byte[]? Read(string? text)
    {
        try
        {
            return text is null ? null : Convert.FromBase64String(text);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static AesGcm Cipher(byte[] whole, string password, int rounds) =>
        new(Rfc2898DeriveBytes.Pbkdf2(password, whole.AsSpan(sizeof(int), SaltSize), rounds, HashAlgorithmName.SHA256, 32), TagSize);

    private static Span<byte> Nonce(byte[] whole) => whole.AsSpan(sizeof(int) + SaltSize, NonceSize);

    private static Span<byte> Tag(byte[] whole) => whole.AsSpan(sizeof(int) + SaltSize + NonceSize, TagSize);
}
