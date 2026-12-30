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

    /// <summary>The one that wants a key, which people get with an account there.</summary>
    public const string WithKey = "pastebin.com";

    /// <summary>What goes before the address of a site that runs PrivateBin.</summary>
    public const string PrivateBinWord = "privatebin";

    private const string PublicPrivateBin = "privatebin.net";

    /// <summary>How long pastebin.com can keep a text.</summary>
    private static readonly (int Days, string Name)[] PastebinDays = [(1, "1D"), (7, "1W"), (14, "2W"), (30, "1M"), (182, "6M"), (365, "1Y")];

    /// <summary>The sites that AppleCat knows how to use.</summary>
    public static IReadOnlyList<string> Known { get; } = ["dpaste.com", "dpaste.org", "paste.rs", PublicPrivateBin, WithKey];

    private readonly Uri _address;
    private readonly string _field;
    private readonly int _days;
    private readonly string _key;

    private PasteSite(Uri address, string field, int days, string key) => (_address, _field, _days, _key) = (address, field, days, key);

    /// <summary>The site can't read the texts, only those who have the link.</summary>
    public bool Encrypts { get; private init; }

    public string Name => _address.Host;

    /// <summary>How long it keeps a text, in days, or null when nobody can say.</summary>
    public int? Days => Encrypts ? PrivateBin.DaysFor(_days) : Name switch
    {
        WithKey => TimeFor(_days).Days,
        "dpaste.com" => _days,
        "dpaste.org" => OrgDays.FirstOrDefault(d => d >= _days, OrgDays[^1]),
        _ => null,
    };

    private static (int Days, string Name) TimeFor(int days) => PastebinDays.FirstOrDefault(d => d.Days >= days, PastebinDays[^1]);

    /// <summary>The site in the settings, or null when there is none, or it has no key yet and needs one.</summary>
    public static PasteSite? Of(Preferences preferences, string? key = null)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        return Address(preferences.PasteSite) is not { } address || (NeedsKey(preferences.PasteSite) && string.IsNullOrEmpty(key)) ? null
            : new PasteSite(address, preferences.PasteField.Trim(), preferences.PasteDays, key ?? "") { Encrypts = OwnPrivateBin(preferences.PasteSite) is not null || address.Host == PublicPrivateBin };
    }

    public static bool NeedsKey(string typed)
    {
        ArgumentNullException.ThrowIfNull(typed);
        return typed.Trim().Equals(WithKey, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The address after the word for PrivateBin, or null when it is something else.</summary>
    public static string? OwnPrivateBin(string typed)
    {
        ArgumentNullException.ThrowIfNull(typed);
        var (word, address) = CommandCall.Split(typed.Trim());
        return word.Equals(PrivateBinWord, StringComparison.OrdinalIgnoreCase) ? address : null;
    }

    /// <summary>What is wrong with a site that was typed, or null.</summary>
    public static string? WhyNot(string typed)
    {
        ArgumentNullException.ThrowIfNull(typed);
        return typed.Trim() is "" or None || Address(typed) is not null ? null
            : OwnPrivateBin(typed) is not null ? $"Type the address of the site after {PrivateBinWord}, such as {PrivateBinWord} https://bin.example.org"
            : $"Type {string.Join(", ", Known)}, {None}, or an address that starts with https://";
    }

    private static Uri? Address(string typed) => typed.Trim().ToLowerInvariant() switch
    {
        "dpaste.com" => new Uri("https://dpaste.com/api/v2/"),
        "dpaste.org" => new Uri("https://dpaste.org/api/"),
        "paste.rs" => new Uri("https://paste.rs/"),
        PublicPrivateBin => new Uri("https://privatebin.net/"),
        WithKey => new Uri("https://pastebin.com/api/api_post.php"),
        _ => Uri.TryCreate(OwnPrivateBin(typed) ?? typed.Trim(), UriKind.Absolute, out var own) && own.Scheme == "https" ? own : null,
    };

    /// <summary>Puts a text there. The answer is the link.</summary>
    internal async Task<Uri> SendAsync(HttpClient web, string text, CancellationToken stop)
    {
        if (Encrypts)
        {
            return await PrivateBin.SendAsync(web, _address, text, _days, stop);
        }

        // Every site has its own way, and one's own can be like any of them.
        var isKnown = Known.Contains(Name);
        using HttpContent content = Name == "paste.rs" || (!isKnown && _field.Length == 0)
            ? new StringContent(text, Encoding.UTF8, "text/plain")
            : new FormUrlEncodedContent(Name switch
            {
                "dpaste.com" => [new("content", text), new("expiry_days", _days.ToString(CultureInfo.InvariantCulture))],
                "dpaste.org" => [new("content", text), new("format", "url"), new("expires", (Days!.Value * 86400).ToString(CultureInfo.InvariantCulture))],
                WithKey => [new("api_dev_key", _key), new("api_option", "paste"), new("api_paste_private", "1"), new("api_paste_expire_date", TimeFor(_days).Name), new("api_paste_code", text)],
                _ => new Dictionary<string, string> { [_field] = text },
            });
        using var request = new HttpRequestMessage(HttpMethod.Post, _address) { Content = content };
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("AppleCat", null));
        using var answer = await web.SendAsync(request, stop);
        Uploads.CheckStays(answer, Name);
        if (!answer.IsSuccessStatusCode)
        {
            throw new IOException($"{Name} says {(int)answer.StatusCode} {answer.ReasonPhrase}");
        }

        // This one keeps the start of what is too long for it.
        if (answer.StatusCode == System.Net.HttpStatusCode.PartialContent)
        {
            throw new IOException($"The text is too long for {Name}");
        }

        // This one tells what is wrong as if all were well.
        const string Refusal = "Bad API request, ";
        var said = (await WebText.ReadAsync(answer.Content, stop)).Trim();
        return Name == WithKey && said.StartsWith(Refusal, StringComparison.OrdinalIgnoreCase) ? throw new IOException($"{Name} says: {Wording.Shorten(said[Refusal.Length..], 200)}")
            : Uploads.LinkIn(said) ?? throw new IOException($"{Name} gave no link");
    }
}
