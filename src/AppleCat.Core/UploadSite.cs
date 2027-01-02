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
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using MimeMapping;

namespace AppleCat.Core;

/// <summary>A web site that takes files and gives out links to them: how it wants a file, and where the link is in its answer.</summary>
public sealed partial class UploadSite
{
    /// <summary>What the setting says when there is none.</summary>
    public const string None = "none";

    /// <summary>Where the key goes in a header or a field.</summary>
    public const string KeyPlace = "{key}";

    private const string FileNamePlace = "{filename}";

    /// <summary>What a site wants: where under its address, what it calls the file, its headers, its fields, and where the link is.</summary>
    private sealed record Way(string Path, string Field, string Headers = "", string Fields = "", string Link = "")
    {
        public bool NeedsKey { get; init; }

        public bool OnlyPictures { get; init; }
    }

    private static readonly ImmutableArray<(string Name, Way Way)> Sites =
    [
        ("catbox.moe", new("https://catbox.moe/user/api.php", "fileToUpload", Fields: "reqtype=fileupload; userhash={key}")),
        ("imgbb.com", new("https://api.imgbb.com/1/upload", "image", Fields: "key={key}", Link: "data.url") { NeedsKey = true, OnlyPictures = true }),
    ];

    /// <summary>What people run on a server of their own. Its address comes after the word.</summary>
    private static readonly ImmutableArray<(string Name, Way Way)> Software =
    [
        ("0x0", new("", "file")),
        ("chibisafe", new("/api/v1/upload", "file", Headers: "x-api-key: {key}", Link: "{site}/{json:filename}")),
        ("linx", new("/upload", "file", Headers: "Accept: application/json; X-Requested-With: AppleCat; Linx-Api-Key: {key}", Link: "url")),
        ("rustypaste", new("", "file", Headers: "Authorization: {key}")),
        ("xbackbone", new("/upload", "upload", Fields: "token={key}", Link: "url")),
        ("zipline", new("/api/upload", "file", Headers: "Authorization: {key}", Link: "files[0].url")),
    ];

    private readonly Uri _address;
    private readonly string _base;
    private readonly Way _way;
    private readonly string? _key;

    private UploadSite(string name, Uri address, string @base, Way way, string? key) => (Name, _address, _base, _way, _key) = (name, address, @base, way, key);

    /// <summary>The sites that AppleCat knows how to use.</summary>
    public static IReadOnlyList<string> Known { get; } = [.. Sites.Select(s => s.Name)];

    /// <summary>The programs for a server of one's own that AppleCat knows how to use.</summary>
    public static IReadOnlyList<string> Programs { get; } = [.. Software.Select(s => s.Name)];

    /// <summary>What a list to choose from says: the sites, the programs, another site, and none.</summary>
    public static IReadOnlyList<string> Choices { get; } = [.. Sites.Select(s => s.Name + (s.Way.OnlyPictures ? ", only pictures" : "") + (s.Way.NeedsKey ? ", needs a key" : "")), .. Programs.Select(p => $"A server that runs {p}"), "Another", "None"];

    /// <summary>The site, as people call it.</summary>
    public string Name { get; }

    /// <summary>Takes nothing without a key, and there is none for it.</summary>
    public bool LacksKey => _way.NeedsKey && _key is null;

    /// <summary>The site in the settings, or null when there is none.</summary>
    /// <param name="preferences">The settings.</param>
    /// <param name="kept">What is kept among the passwords for it.</param>
    public static UploadSite? Of(Preferences preferences, string? kept = null)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        if (Parse(preferences.UploadSite) is not { } site)
        {
            return null;
        }

        var way = site.Way ?? new("", preferences.UploadField.Trim() is { Length: > 0 } field ? field : "file", preferences.UploadHeaders, preferences.UploadFields, preferences.UploadLink.Trim());
        return new(site.Name, site.Address, site.Base, way, KeyIn(kept, site.Address));
    }

    /// <summary>What is wrong with a site that was typed, or null.</summary>
    public static string? WhyNot(string typed)
    {
        ArgumentNullException.ThrowIfNull(typed);
        if (typed.Trim() is "" or None || Parse(typed) is not null)
        {
            return null;
        }

        var (word, _) = CommandCall.Split(typed.Trim());
        return Programs.FirstOrDefault(p => p.Equals(word, StringComparison.OrdinalIgnoreCase)) is { } program ? $"Type the address of the site after {program}, such as {program} https://files.example.org"
            : $"Type {string.Join(", ", Known)}, {None}, an address that starts with https://, or the program that the site runs and its address: {string.Join(", ", Programs)}";
    }

    /// <summary>The word for the program of a site, or null for others, and the address.</summary>
    public static (string? Program, string Address) Split(string typed)
    {
        ArgumentNullException.ThrowIfNull(typed);
        var (word, address) = CommandCall.Split(typed.Trim());
        return Programs.FirstOrDefault(p => p.Equals(word, StringComparison.OrdinalIgnoreCase)) is { } program ? (program, address) : (null, typed.Trim());
    }

    private static (string Name, Uri Address, string Base, Way? Way)? Parse(string typed)
    {
        typed = typed.Trim();
        if (Sites.FirstOrDefault(s => s.Name.Equals(typed, StringComparison.OrdinalIgnoreCase)) is { Name: not null } known)
        {
            return (known.Name, new(known.Way.Path), "", known.Way);
        }

        var (program, address) = Split(typed);
        if (!Uri.TryCreate(address, UriKind.Absolute, out var own) || own.Scheme != "https" || own.Host.Length == 0 || own.UserInfo.Length > 0)
        {
            return null;
        }

        if (program is null)
        {
            return (own.Host, own, own.GetLeftPart(UriPartial.Path).TrimEnd('/'), null);
        }

        // With nothing after it, the address stays as it was typed.
        var way = Software.First(s => s.Name == program).Way;
        var start = own.GetLeftPart(UriPartial.Path).TrimEnd('/');
        return (own.Host, way.Path.Length == 0 ? own : new(start + way.Path), start, way);
    }

    // ---- The key. It is kept together with the site that it is for, and goes to no other.

    private static string OriginOf(Uri address) => address.GetLeftPart(UriPartial.Authority);

    private static string? KeyIn(string? kept, Uri address) =>
        kept?.Split(' ', 2) is [var origin, { Length: > 0 } key] && origin.Equals(OriginOf(address), StringComparison.OrdinalIgnoreCase) ? key : null;

    /// <summary>The key for a site, out of what is kept, or null.</summary>
    public static string? KeyFor(string typed, string? kept)
    {
        ArgumentNullException.ThrowIfNull(typed);
        return Parse(typed) is { } site ? KeyIn(kept, site.Address) : null;
    }

    /// <summary>What to keep for a key of a site. Empty for no key.</summary>
    public static string ToKeep(string typed, string key)
    {
        ArgumentNullException.ThrowIfNull(typed);
        ArgumentNullException.ThrowIfNull(key);
        return key.Trim().Length > 0 && Parse(typed) is { } site ? $"{OriginOf(site.Address)} {key.Trim()}" : "";
    }

    /// <summary>What is wrong with a key, or null.</summary>
    public static string? WhyNotKey(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return key.Trim().Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) ? "A key has no spaces" : null;
    }

    // ---- Headers and fields, as they are typed: one after the other, with ; between them.

    [GeneratedRegex("auth|key|token|secret|pass|hash|cookie|session|credential", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SecretName { get; }

    internal static bool IsSecretName(string name) => SecretName.IsMatch(name);

    /// <summary>Those that say how the request itself is sent.</summary>
    private static readonly ImmutableHashSet<string> NotForUsers = ImmutableHashSet.Create(StringComparer.OrdinalIgnoreCase,
        "Host", "Connection", "Content-Length", "Content-Type", "Transfer-Encoding", "Expect", "Upgrade", "TE", "Trailer", "Proxy-Authorization");

    private static IEnumerable<(string Name, string Value)> Pairs(string text, char between) =>
        text.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(p => p.IndexOf(between, StringComparison.Ordinal) is > 0 and var at
            ? (p[..at].Trim(), p[(at + 1)..].Trim()) : (p, "\0"));

    /// <summary>What is wrong with headers that were typed, or null.</summary>
    public static string? WhyNotHeaders(string typed)
    {
        ArgumentNullException.ThrowIfNull(typed);
        return WhyNotPairs(typed, ':', "Type a name, a colon and a value, such as Accept: application/json, and ; between two of them")
            ?? Pairs(typed, ':').Select(p => p.Name).FirstOrDefault(n => NotForUsers.Contains(n) || !n.All(c => char.IsAsciiLetterOrDigit(c) || "!#$%&'*+-.^_`|~".Contains(c, StringComparison.Ordinal))) switch
            {
                null => null,
                var name => $"{name} can't be a header here",
            };
    }

    /// <summary>What is wrong with fields that were typed, or null.</summary>
    public static string? WhyNotFields(string typed)
    {
        ArgumentNullException.ThrowIfNull(typed);
        return WhyNotPairs(typed, '=', "Type a name, = and a value, such as expires=24, and ; between two of them");
    }

    private static string? WhyNotPairs(string typed, char between, string how) =>
        typed.Any(char.IsControl) || Pairs(typed, between).Any(p => p.Value == "\0") ? how
        : Pairs(typed, between).FirstOrDefault(p => p.Value.Length >= 8 && !p.Value.Contains(KeyPlace, StringComparison.Ordinal) && SecretName.IsMatch(p.Name)) is { Name: not null } secret
            ? $"Write {KeyPlace} for the key in {secret.Name}, and keep the key itself with /set upload_key, which puts it with your passwords"
        : null;

    /// <summary>What is wrong with a place for the link, or null.</summary>
    public static string? WhyNotLink(string typed)
    {
        ArgumentNullException.ThrowIfNull(typed);
        var left = Place.Replace(typed, "");
        return typed.Any(char.IsControl) || left.AsSpan().ContainsAny('{', '}') ? "Type where the link is in the answer, such as data.url or files[0].url, or nothing for the first link in it" : null;
    }

    /// <summary>A place in a text for the link: {site}, {response}, or {json:...} with a path in the data.</summary>
    [GeneratedRegex(@"\{(?:site|response|json:(?<path>[^{}]+))\}", RegexOptions.CultureInvariant)]
    private static partial Regex Place { get; }

    [GeneratedRegex(@"\G\.?(?:\[(?<at>\d{1,6})\]|\['(?<name>[^']+)'\]|(?<name>[^.\[\]]+))", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture)]
    private static partial Regex Step { get; }

    // ---- Sending.

    /// <summary>Puts a file there. The answer is the link.</summary>
    internal async Task<Uri> SendAsync(HttpClient web, Stream content, string name, CancellationToken stop)
    {
        var type = MimeUtility.GetMimeMapping(name);
        if (LacksKey)
        {
            throw new IOException($"{Name} needs a key from your account there. /set upload_key takes it");
        }

        if (_way.OnlyPictures && !type.StartsWith("image/", StringComparison.Ordinal))
        {
            throw new IOException($"{Name} takes only pictures");
        }

        using var form = new MultipartFormDataContent();
        foreach (var (field, value) in Filled(_way.Fields, '='))
        {
            // Without a type, as forms of web pages have it. Some sites take one with a type for a file.
            var part = new StringContent(value.Replace(FileNamePlace, name, StringComparison.Ordinal));
            part.Headers.ContentType = null;
            form.Add(part, Quoted(field));
        }

        using var file = new StreamContent(content);
        file.Headers.ContentType = new(type);
        form.Add(file, Quoted(_way.Field), name);
        using var request = new HttpRequestMessage(HttpMethod.Post, _address) { Content = form };
        foreach (var (header, value) in Filled(_way.Headers, ':'))
        {
            request.Headers.TryAddWithoutValidation(header, value);
        }

        using var answer = await web.SendAsync(request, stop);
        Uploads.CheckStays(answer, Name);
        var text = await WebText.ReadAsync(answer.Content, stop);
        if (!answer.IsSuccessStatusCode)
        {
            throw new IOException($"{Name} says {(int)answer.StatusCode} {answer.ReasonPhrase}" + (answer.StatusCode is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) ? ""
                : _key is null ? ". It may need a key, which /set upload_key takes" : !UsesKey ? $". upload_headers or upload_fields need {KeyPlace} where the key goes" : ". It may not know the key"));
        }

        return LinkIn(text) ?? throw new IOException($"{Name} gave no link");
    }

    private bool UsesKey => _way.Headers.Contains(KeyPlace, StringComparison.Ordinal) || _way.Fields.Contains(KeyPlace, StringComparison.Ordinal);

    private static string Quoted(string name) => $"\"{name.Replace("\"", "%22", StringComparison.Ordinal)}\"";

    /// <summary>With the key in its place. What needs one stays away when there is none.</summary>
    private IEnumerable<(string Name, string Value)> Filled(string pairs, char between) =>
        Pairs(pairs, between).Where(p => p.Value != "\0" && (_key is not null || !p.Value.Contains(KeyPlace, StringComparison.Ordinal)))
            .Select(p => (p.Name, p.Value.Replace(KeyPlace, _key, StringComparison.Ordinal)));

    /// <summary>The link in an answer, or null.</summary>
    internal Uri? LinkIn(string text)
    {
        if (_way.Link.Length == 0)
        {
            return Uploads.LinkIn(text);
        }

        JsonDocument? data = null;
        try
        {
            var isWhole = true;
            var link = Place.Replace(_way.Link.Contains('{', StringComparison.Ordinal) ? _way.Link : $"{{json:{_way.Link}}}", place =>
            {
                if (place.Value == "{site}")
                {
                    return _base;
                }

                if (place.Value == "{response}")
                {
                    return text.Trim();
                }

                data ??= JsonDocument.Parse(text);
                var found = At(data.RootElement, place.Groups["path"].Value);
                isWhole &= found is not null;
                return found ?? "";
            });
            return isWhole && Uri.TryCreate(_address, link.Trim(), out var there) && there.Scheme is "http" or "https" && link.Trim().Length > 0 ? there : null;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            return null;
        }
        finally
        {
            data?.Dispose();
        }
    }

    private static string? At(JsonElement data, string path)
    {
        path = path.StartsWith("$.", StringComparison.Ordinal) ? path[2..] : path;
        var read = 0;
        foreach (Match step in Step.Matches(path))
        {
            read += step.Length;
            if (step.Groups["at"] is { Success: true } at)
            {
                var n = int.Parse(at.Value, CultureInfo.InvariantCulture);
                if (data.ValueKind != JsonValueKind.Array || n >= data.GetArrayLength())
                {
                    return null;
                }

                data = data[n];
            }
            else if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty(step.Groups["name"].Value, out data))
            {
                return null;
            }
        }

        return read != path.Length ? null : data.ValueKind switch
        {
            JsonValueKind.String => data.GetString(),
            JsonValueKind.Number => data.GetRawText(),
            _ => null,
        };
    }
}
