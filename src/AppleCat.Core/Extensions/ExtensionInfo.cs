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
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace AppleCat.Core.Extensions;

/// <summary>
/// What a script or plugin says about itself. A plugin has it in package.json beside its library, and
/// a script in its first comments, such as "// @version 1.0.0". Nobody has checked any of it.
/// </summary>
public sealed partial record ExtensionInfo
{
    internal const string FileName = "package.json";

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public string Name { get; init; } = "";

    /// <summary>"script" or "plugin".</summary>
    public string Kind { get; init; } = "";

    public string Version { get; init; } = "";

    /// <summary>What it does, in a sentence or two.</summary>
    public string About { get; init; } = "";

    public string Author { get; init; } = "";

    /// <summary>The license, best as its SPDX name, such as GPL-3.0-or-later.</summary>
    public string License { get; init; } = "";

    public string Website { get; init; } = "";

    /// <summary>The oldest version of AppleCat that it works with, or empty.</summary>
    public string Needs { get; init; } = "";

    /// <summary>What it is among on AppleCat's site, such as Games.</summary>
    public string Group { get; init; } = "";

    [JsonIgnore]
    public bool IsPlugin => Kind == "plugin";

    /// <summary>A name that can be a file on every system, and is no folder of ours.</summary>
    public static bool IsName(string name) => NameShape().IsMatch(name) && !Reserved().IsMatch(name);

    internal static ExtensionInfo Read(ReadOnlySpan<byte> json) =>
        Tidy(JsonSerializer.Deserialize<ExtensionInfo>(json is [0xEF, 0xBB, 0xBF, .. var rest] ? rest : json, _json) ?? new());

    internal byte[] Write() => JsonSerializer.SerializeToUtf8Bytes(this, _json);

    /// <summary>What the comments at the start of a script say.</summary>
    internal static ExtensionInfo OfScript(string name, string source)
    {
        var tags = new Dictionary<string, string>(StringComparer.Ordinal);
        var about = "";
        foreach (var line in Start().Match(source).Value.Split('\n').Select(l => l.Trim().TrimStart('/', '*').TrimEnd('/', '*').Trim()))
        {
            if (Tag().Match(line) is { Success: true } tag)
            {
                tags.TryAdd(tag.Groups["name"].Value, tag.Groups["text"].Value.Trim());
            }
            else if (about.Length == 0)
            {
                about = line;
            }
        }

        string Of(string tag) => tags.GetValueOrDefault(tag, "");
        return Tidy(new()
        {
            Name = name,
            Kind = "script",
            About = about,
            Version = Of("version"),
            Author = Of("author"),
            License = Of("license"),
            Website = Of("website"),
            Needs = Of("needs"),
            Group = Of("group"),
        });
    }

    /// <summary>Each on one line, and none so long that it hides the rest.</summary>
    internal static ExtensionInfo Tidy(ExtensionInfo info)
    {
        static string One(string? text, int most = 200)
        {
            var line = Breaks().Replace(text ?? "", " ").Trim();
            return line.Length > most ? line[..most].TrimEnd() + "…" : line;
        }

        return info with
        {
            Name = One(info.Name),
            Kind = One(info.Kind),
            Version = One(info.Version, 40),
            About = One(info.About, 1000),
            Author = One(info.Author),
            License = One(info.License),
            Website = One(info.Website, 500),
            Needs = One(info.Needs, 40),
            Group = One(info.Group, 40),
        };
    }

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_-]{0,63}$")]
    private static partial Regex NameShape();

    [GeneratedRegex("^(data|con|prn|aux|nul|com[0-9]|lpt[0-9])$", RegexOptions.IgnoreCase)]
    private static partial Regex Reserved();

    [GeneratedRegex(@"\A(?:\s*//[^\n]*(?:\n|\z)|\s*/\*.*?\*/)+", RegexOptions.Singleline)]
    private static partial Regex Start();

    [GeneratedRegex(@"^@(?<name>[a-z]+)\s+(?<text>.+)$")]
    private static partial Regex Tag();

    [GeneratedRegex(@"[\p{C}\p{Zl}\p{Zp}]+")]
    private static partial Regex Breaks();
}
