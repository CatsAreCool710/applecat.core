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

using System.Globalization;
using System.Net.Http.Headers;
using System.Text;

namespace AppleCat.Core;

/// <summary>A web site that keeps texts, and gives out links to them.</summary>
public sealed class PasteSite
{
    /// <summary>What the setting says when there is none.</summary>
    public const string None = "none";

    /// <summary>The day counts that dpaste.org takes, which has no others.</summary>
    private static readonly int[] OrgDays = [7, 30];

    /// <summary>The sites that AppleCat knows how to use. None of them wants an account.</summary>
    public static IReadOnlyList<string> Known { get; } = ["dpaste.com", "dpaste.org", "paste.rs"];

    private readonly Uri _address;
    private readonly string _field;
    private readonly int _days;

    private PasteSite(Uri address, string field, int days) => (_address, _field, _days) = (address, field, days);

    public string Name => _address.Host;

    /// <summary>How long it keeps a text, in days, or null when nobody can say.</summary>
    public int? Days => Name switch
    {
        "dpaste.com" => _days,
        "dpaste.org" => OrgDays.FirstOrDefault(d => d >= _days, OrgDays[^1]),
        _ => null,
    };

    /// <summary>The site in the settings, or null.</summary>
    public static PasteSite? Of(Preferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        return Address(preferences.PasteSite) is { } address ? new PasteSite(address, preferences.PasteField.Trim(), preferences.PasteDays) : null;
    }

    /// <summary>What is wrong with a site that was typed, or null.</summary>
    public static string? WhyNot(string typed)
    {
        ArgumentNullException.ThrowIfNull(typed);
        return typed.Trim() is "" or None || Address(typed) is not null ? null
            : $"Type {string.Join(", ", Known)}, {None}, or an address that starts with https://";
    }

    private static Uri? Address(string typed) => typed.Trim().ToLowerInvariant() switch
    {
        "dpaste.com" => new Uri("https://dpaste.com/api/v2/"),
        "dpaste.org" => new Uri("https://dpaste.org/api/"),
        "paste.rs" => new Uri("https://paste.rs/"),
        _ => Uri.TryCreate(typed.Trim(), UriKind.Absolute, out var own) && own.Scheme == "https" ? own : null,
    };

    /// <summary>Puts a text there. The answer is the link.</summary>
    internal async Task<Uri> SendAsync(HttpClient web, string text, CancellationToken stop)
    {
        // Three sites, three ways, and one's own can be like any of them.
        var isKnown = Known.Contains(Name);
        using HttpContent content = Name == "paste.rs" || (!isKnown && _field.Length == 0)
            ? new StringContent(text, Encoding.UTF8, "text/plain")
            : new FormUrlEncodedContent(Name switch
            {
                "dpaste.com" => [new("content", text), new("expiry_days", _days.ToString(CultureInfo.InvariantCulture))],
                "dpaste.org" => [new("content", text), new("format", "url"), new("expires", (Days!.Value * 86400).ToString(CultureInfo.InvariantCulture))],
                _ => new Dictionary<string, string> { [_field] = text },
            });
        using var request = new HttpRequestMessage(HttpMethod.Post, _address) { Content = content };
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("AppleCat", null));
        using var answer = await web.SendAsync(request, stop);
        if (!answer.IsSuccessStatusCode)
        {
            throw new IOException($"{Name} says {(int)answer.StatusCode} {answer.ReasonPhrase}");
        }

        // This one keeps the start of what is too long for it.
        if (answer.StatusCode == System.Net.HttpStatusCode.PartialContent)
        {
            throw new IOException($"The text is too long for {Name}");
        }

        return Uploads.LinkIn(await answer.Content.ReadAsStringAsync(stop)) ?? throw new IOException($"{Name} gave no link");
    }
}
