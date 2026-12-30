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

using System.Text;

namespace AppleCat.Core;

/// <summary>Reads a site's answer after the caller has buffered it up to its own limit.</summary>
internal static class WebText
{
    public static async Task<string> ReadAsync(HttpContent content, CancellationToken stop)
    {
        var encoding = Encoding.UTF8;
        if (content.Headers.ContentType?.CharSet?.Trim('"', '\'') is { Length: > 0 } name)
        {
            try
            {
                encoding = CodePagesEncodingProvider.Instance.GetEncoding(name) ?? Encoding.GetEncoding(name);
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException)
            {
                // Some sites say utf8 or give a name that isn't known here.
            }
        }

        using var reader = new StreamReader(await content.ReadAsStreamAsync(stop), encoding);
        return await reader.ReadToEndAsync(stop);
    }
}
