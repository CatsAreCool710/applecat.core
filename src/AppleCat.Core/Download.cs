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

using System.Security.Cryptography;

namespace AppleCat.Core;

/// <summary>Gets files from the web that are known in advance, and only takes them when they are what they should be.</summary>
public static class Download
{
    /// <summary>A client for a site of AppleCat's. It says which program asks, and nothing about the user.</summary>
    public static HttpClient Client(HttpMessageHandler? handler = null)
    {
        var web = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        web.Timeout = TimeSpan.FromSeconds(30);
        web.DefaultRequestHeaders.UserAgent.ParseAdd($"AppleCat/{ChatApp.Version}");
        return web;
    }

    /// <summary>
    /// Writes a file of a known size and SHA-256. An <see cref="InvalidDataException"/> says that it is
    /// another one, and then what was written is worth nothing. <paramref name="progress"/> gets percentages.
    /// </summary>
    public static async Task ToAsync(HttpClient web, Uri from, Stream into, long size, string sha256, IProgress<int>? progress = null, CancellationToken stop = default)
    {
        ArgumentNullException.ThrowIfNull(web);
        ArgumentNullException.ThrowIfNull(into);
        using var answer = await web.GetAsync(from, HttpCompletionOption.ResponseHeadersRead, stop);
        answer.EnsureSuccessStatusCode();
        await using var body = await answer.Content.ReadAsStreamAsync(stop);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var part = new byte[81920];
        long done = 0;
        var told = -1;
        while (true)
        {
            // The client's own limit ends with the headers, so a site that stops talking has to be given up on here.
            using var patience = CancellationTokenSource.CreateLinkedTokenSource(stop);
            patience.CancelAfter(TimeSpan.FromSeconds(60));
            var read = await body.ReadAsync(part, patience.Token);
            if (read == 0)
            {
                break;
            }

            if ((done += read) > size)
            {
                throw new InvalidDataException("The download is larger than it should be.");
            }

            hash.AppendData(part, 0, read);
            await into.WriteAsync(part.AsMemory(0, read), stop);
            if ((int)(done * 100 / size) is var percent && percent != told)
            {
                progress?.Report(told = percent);
            }
        }

        if (done != size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(sha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The download isn't complete, or not the right file.");
        }
    }

    /// <summary>Whether getting something can go wrong this way.</summary>
    public static bool IsTrouble(Exception e) =>
        e is HttpRequestException or IOException or InvalidDataException or OperationCanceledException or UnauthorizedAccessException or System.Text.Json.JsonException;

    /// <summary>What went wrong, in words.</summary>
    public static string WordsOf(Exception e)
    {
        ArgumentNullException.ThrowIfNull(e);
        return e switch
        {
            HttpRequestException { StatusCode: { } code } => $"the site answered {(int)code}",
            HttpRequestException => "the site can't be reached",
            OperationCanceledException => "the site didn't answer in time",
            System.Text.Json.JsonException => "the site's answer can't be read",
            _ => e.Message.TrimEnd('.'),
        };
    }
}
