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

using System.Net.Http.Headers;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AppleCat.Core;

/// <summary>
/// Sites that run PrivateBin. A text is encrypted before it goes there, and the key is only in the
/// link, after the #, which programs don't send to the site.
/// </summary>
internal static class PrivateBin
{
    private const int Rounds = 100_000;
    private const int TagBytes = 16;
    private const string Digits = "123456789ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz";

    /// <summary>What was encrypted is checked together with this text, so it has to be written the way browsers write it.</summary>
    private static readonly JsonSerializerOptions AsBrowsers = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>How long it can keep a text, unless whoever runs it changed that.</summary>
    private static readonly (int Days, string Name)[] Times = [(1, "1day"), (7, "1week"), (30, "1month"), (365, "1year")];

    private static (int Days, string Name) TimeFor(int days) => Times.FirstOrDefault(t => t.Days >= days, Times[^1]);

    public static int DaysFor(int days) => TimeFor(days).Days;

    public static async Task<Uri> SendAsync(HttpClient web, Uri site, string text, int days, CancellationToken stop)
    {
        var key = RandomNumberGenerator.GetBytes(32);
        using var content = new StringContent(Encrypt(text, key, TimeFor(days).Name), Encoding.UTF8, "application/json");
        using var request = new HttpRequestMessage(HttpMethod.Post, site) { Content = content };
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("AppleCat", null));

        // Without this it answers with a page for people.
        request.Headers.Add("X-Requested-With", "JSONHttpRequest");
        using var answer = await web.SendAsync(request, stop);
        Uploads.CheckStays(answer, site.Host);
        JsonNode? said = null;
        try
        {
            said = JsonNode.Parse(await WebText.ReadAsync(answer.Content, stop));
        }
        catch (JsonException)
        {
            // A page, from something that isn't PrivateBin or that is in front of it.
        }

        if (answer.IsSuccessStatusCode && said is JsonObject its && its["status"] is JsonValue state && state.TryGetValue(out int code) && code == 0 && its["id"] is JsonValue value && value.TryGetValue(out string? id) && id.Length is > 0 and < 100 && id.All(char.IsAsciiLetterOrDigit))
        {
            return new Uri(site, $"{site.AbsolutePath}?{id}#{Base58(key)}");
        }

        throw new IOException((said as JsonObject)?["message"] is JsonValue why && why.TryGetValue(out string? reason) && reason.Length > 0 ? $"{site.Host} says: {Wording.Shorten(reason, 200)}"
            : !answer.IsSuccessStatusCode ? $"{site.Host} says {(int)answer.StatusCode} {answer.ReasonPhrase}"
            : $"{site.Host} doesn't answer like PrivateBin");
    }

    /// <summary>What the site gets.</summary>
    internal static string Encrypt(string text, byte[] key, string keeps)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var salt = RandomNumberGenerator.GetBytes(8);
        var about = new JsonArray(
            new JsonArray(Convert.ToBase64String(nonce), Convert.ToBase64String(salt), Rounds, 256, TagBytes * 8, "aes", "gcm", "none"), "plaintext", 0, 0);
        var plain = Encoding.UTF8.GetBytes(new JsonObject { ["paste"] = text }.ToJsonString());
        var hidden = new byte[plain.Length + TagBytes];
        using var cipher = new AesGcm(Rfc2898DeriveBytes.Pbkdf2(key, salt, Rounds, HashAlgorithmName.SHA256, 32), TagBytes);
        cipher.Encrypt(nonce, plain, hidden.AsSpan(0, plain.Length), hidden.AsSpan(plain.Length), Encoding.UTF8.GetBytes(about.ToJsonString(AsBrowsers)));
        return new JsonObject
        {
            ["v"] = 2,
            ["adata"] = about,
            ["ct"] = Convert.ToBase64String(hidden),
            ["meta"] = new JsonObject { ["expire"] = keeps },
        }.ToJsonString(AsBrowsers);
    }

    /// <summary>A key as it is written in a link, without letters and digits that look alike.</summary>
    internal static string Base58(ReadOnlySpan<byte> bytes)
    {
        var made = new StringBuilder();
        for (var left = new BigInteger(bytes, isUnsigned: true, isBigEndian: true); left > 0; left /= Digits.Length)
        {
            made.Insert(0, Digits[(int)(left % Digits.Length)]);
        }

        // Each zero at the start is a digit of its own.
        return made.Insert(0, new string(Digits[0], bytes.IndexOfAnyExcept((byte)0) is >= 0 and var zeros ? zeros : bytes.Length)).ToString();
    }
}
