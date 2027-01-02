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

using System.Text.Json;
using System.Text.RegularExpressions;

namespace AppleCat.Core;

/// <summary>An upload site as a ShareX file (.sxcu) describes it. Many sites hand out such a file with the user's key in it.</summary>
/// <param name="Name">What the file calls it.</param>
/// <param name="Address">Where files go.</param>
/// <param name="Field">What the site calls the file in its form.</param>
/// <param name="Headers">As in the setting upload_headers, with the place of the key.</param>
/// <param name="Fields">As in the setting upload_fields.</param>
/// <param name="Link">As in the setting upload_link.</param>
/// <param name="Key">The key that was in it, or empty.</param>
public sealed partial record ShareXSite(string Name, string Address, string Field, string Headers, string Fields, string Link, string Key)
{
    /// <summary>The ending of such files.</summary>
    public const string Ending = ".sxcu";

    private const long Longest = 100_000;

    private static readonly JsonDocumentOptions Loose = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    /// <summary>What is said before it is used: where files go then.</summary>
    public string Says => $"{(Name.Length == 0 ? "This file" : Name)} sends your files to {Address}{(Key.Length == 0 ? "" : ", with a key")}";

    /// <summary>Reads a file. What is wrong with it is in the exception.</summary>
    public static ShareXSite Open(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length > Longest)
        {
            throw new InvalidDataException("This is too long for a ShareX file");
        }

        using var reader = new StreamReader(file);
        return Read(reader.ReadToEnd());
    }

    /// <summary>Puts it in the settings, and its key among the passwords.</summary>
    public void Use(ChatApp app)
    {
        ArgumentNullException.ThrowIfNull(app);
        var p = app.Preferences;
        (p.UploadSite, p.UploadField, p.UploadHeaders, p.UploadFields, p.UploadLink) = (Address, Field, Headers, Fields, Link);
        app.Secrets.Keep(Secrets.UploadKey, UploadSite.ToKeep(Address, Key));
        app.SaveSoon();
    }

    internal static ShareXSite Read(string json)
    {
        try
        {
            using var data = JsonDocument.Parse(json, Loose);
            return data.RootElement.ValueKind == JsonValueKind.Object ? Read(data.RootElement) : throw NotOne();
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            throw NotOne();
        }

        static InvalidDataException NotOne() => new("This isn't a ShareX file for an upload site");
    }

    private static ShareXSite Read(JsonElement data)
    {
        var kinds = Text(data, "DestinationType");
        if (kinds.Length > 0 && !kinds.Contains("FileUploader", StringComparison.OrdinalIgnoreCase) && !kinds.Contains("ImageUploader", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("This ShareX file is for something else than sending files");
        }

        var method = Text(data, "RequestMethod") is { Length: > 0 } way ? way : Text(data, "RequestType");
        if (method.Length > 0 && !method.Equals("POST", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"This site wants files with {Wording.Shorten(method, 20)}. AppleCat only sends with POST");
        }

        if (Text(data, "Body") is { Length: > 0 } body && !body.Equals("MultipartFormData", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("This site doesn't take files as web forms send them, and AppleCat sends them in no other way");
        }

        var address = Plain(Text(data, "RequestURL"), "RequestURL");
        var more = Pairs(data, "Parameters").Select(p => (p.Name, Value: Plain(p.Value, p.Name))).ToList();
        if (more.Count > 0)
        {
            address += (address.Contains('?', StringComparison.Ordinal) ? "&" : "?") + string.Join('&', more.Select(p => $"{Uri.EscapeDataString(p.Name)}={Uri.EscapeDataString(p.Value)}"));
        }

        if (!Uri.TryCreate(address, UriKind.Absolute, out var site) || site.Scheme != "https" || site.UserInfo.Length > 0)
        {
            throw new InvalidDataException("The address in this ShareX file doesn't start with https://");
        }

        if (site.Query.TrimStart('?').Split('&').Select(q => q.Split('=', 2)).Any(q => q.Length == 2 && IsSecret(q[0], q[1])))
        {
            throw new InvalidDataException("This site wants its key in the web address, where others can see it. AppleCat doesn't do that");
        }

        var field = Text(data, "FileFormName") is { Length: > 0 } its ? its : "file";
        if (field.Any(char.IsControl))
        {
            throw new InvalidDataException("This ShareX file has a name for the file that no form can have");
        }

        var key = "";
        var headers = string.Join("; ", Pairs(data, "Headers").Select(h => $"{h.Name}: {Hide(h.Name, Plain(h.Value, h.Name), ref key)}"));
        var fields = string.Join("; ", Pairs(data, "Arguments").Where(a => !Typed.IsMatch(a.Value)).Select(a => $"{a.Name}={Hide(a.Name, Plain(a.Value, a.Name, mayName: true), ref key)}"));
        if ((UploadSite.WhyNotHeaders(headers) ?? UploadSite.WhyNotFields(fields)) is { } wrong)
        {
            throw new InvalidDataException($"AppleCat can't use this ShareX file. {wrong}");
        }

        return new(Wording.Shorten(Text(data, "Name").ReplaceLineEndings(" ").Trim(), 60), site.AbsoluteUri, field,
            headers, fields, LinkOf(Text(data, "URL")), key);
    }

    private static string Text(JsonElement data, string name)
    {
        foreach (var part in data.EnumerateObject())
        {
            if (part.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return part.Value.ValueKind == JsonValueKind.String ? part.Value.GetString() ?? "" : "";
            }
        }

        return "";
    }

    private static List<(string Name, string Value)> Pairs(JsonElement data, string name)
    {
        var all = data.EnumerateObject().FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Value;
        if (all.ValueKind != JsonValueKind.Object)
        {
            return [];
        }

        List<(string, string)> pairs = [.. all.EnumerateObject().Select(p => (p.Name, p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() ?? "" : p.Value.GetRawText()))];
        return pairs.Exists(p => p.Item1.Contains(';', StringComparison.Ordinal) || p.Item2.Contains(';', StringComparison.Ordinal))
            ? throw new InvalidDataException($"AppleCat can't use this ShareX file, since there is a ; in its {name}") : pairs;
    }

    /// <summary>The place for a text that was typed, which a file isn't.</summary>
    [GeneratedRegex(@"^(?:\{input\}|\$input\$)$", RegexOptions.CultureInvariant)]
    private static partial Regex Typed { get; }

    /// <summary>One of ShareX's own words, as newer files have them and as older ones do, or a sign that is meant as it is.</summary>
    [GeneratedRegex(@"\\(?<sign>.)|\{(?<word>[^{}]*)\}|\$(?<word>(?:json|response|filename|regex|xml|random|select|prompt|base64|header|responseurl|input)[^$]*)\$", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture | RegexOptions.IgnoreCase)]
    private static partial Regex Word { get; }

    /// <summary>A value without ShareX's own words, which AppleCat doesn't know, apart from the name of the file.</summary>
    private static string Plain(string value, string where, bool mayName = false) => Word.Replace(value, m =>
        m.Groups["sign"].Success ? m.Groups["sign"].Value
        : mayName && m.Groups["word"].Value.Equals("filename", StringComparison.OrdinalIgnoreCase) ? "{filename}"
        : throw new InvalidDataException($"AppleCat doesn't know {Wording.Shorten(m.Value, 40)} in {Wording.Shorten(where, 40)}"));

    private static string LinkOf(string url)
    {
        // {json:{response}|data.url} says the same in a longer way.
        var link = Word.Replace(url.Replace("{response}|", "", StringComparison.OrdinalIgnoreCase).Replace("{json:input|", "{json:", StringComparison.OrdinalIgnoreCase), m =>
            m.Groups["sign"].Success ? m.Groups["sign"].Value
            : m.Groups["word"].Value switch
            {
                var w when w.Equals("response", StringComparison.OrdinalIgnoreCase) => "{response}",
                var w when w.StartsWith("json:", StringComparison.OrdinalIgnoreCase) => $"{{json:{w[5..]}}}",
                _ => throw new InvalidDataException($"AppleCat doesn't know {Wording.Shorten(m.Value, 40)}, which this site needs to find the link"),
            });
        return UploadSite.WhyNotLink(link) is null ? link : throw new InvalidDataException("AppleCat can't tell from this ShareX file where the link is");
    }

    private static bool IsSecret(string name, string value) => value.Length >= 8 && UploadSite.IsSecretName(name)
        || value.Length >= 20 && value.Any(char.IsAsciiDigit) && value.Any(char.IsAsciiLetter) && value.All(c => char.IsAsciiLetterOrDigit(c) || "-_+=|:~".Contains(c, StringComparison.Ordinal));

    /// <summary>The place for the key where a key is, which is taken out. After a word such as Bearer it is the rest.</summary>
    private static string Hide(string name, string value, ref string key)
    {
        if (!IsSecret(name, value))
        {
            return value;
        }

        var at = value.LastIndexOf(' ') + 1;
        if (key.Length > 0 && key != value[at..])
        {
            throw new InvalidDataException("There are two keys in this ShareX file, and AppleCat can keep only one");
        }

        key = value[at..];
        return value[..at] + UploadSite.KeyPlace;
    }
}
