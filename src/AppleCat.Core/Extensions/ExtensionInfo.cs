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

    /// <summary>The same in words, such as "0.1.0 or later, with API 2".</summary>
    public string NeedsInWords => Needs.Split(", API ", 2) is [var version, var api] ? $"{version} or later, with API {api}" : Needs.Length > 0 ? Needs + " or later" : "";

    /// <summary>The systems that it works on: windows, linux and macos. All of them when it names none.</summary>
    public ImmutableArray<string> Systems { get; init; } = [];

    /// <summary>The kinds of AppleCat that it is for: gui with windows, and cli in a terminal. Both when it names none.</summary>
    public ImmutableArray<string> Apps { get; init; } = [];

    /// <summary>What it is among on AppleCat's site, such as Games.</summary>
    public string Group { get; init; } = "";

    /// <summary>It does nothing by itself, but has functions for the scripts that name it. "@kind library" in a script.</summary>
    public bool IsLibrary { get; init; }

    /// <summary>The libraries that a script needs, each from a version on. "@uses game_functions 1.0" in a script.</summary>
    public ImmutableArray<LibraryNeed> Libraries { get; init; } = [];

    /// <summary>What changed, the newest version first.</summary>
    public ImmutableArray<ExtensionChange> Changes { get; init; } = [];

    /// <summary>The files that come with it, such as a list of words, with where they are from.</summary>
    public ImmutableArray<ExtensionFile> Files { get; init; } = [];

    [JsonIgnore]
    public bool IsPlugin => Kind == "plugin";

    /// <summary>Whether it works on this computer's system, by what it says.</summary>
    [JsonIgnore]
    public bool WorksHere => Systems.IsDefaultOrEmpty || Systems.Any(OperatingSystem.IsOSPlatform);

    /// <summary>The systems by their names, such as "Windows and Linux", or empty when it works on all.</summary>
    [JsonIgnore]
    public string SystemNames => Systems.IsDefaultOrEmpty || _systems.Keys.All(k => Systems.Contains(k, StringComparer.OrdinalIgnoreCase)) ? ""
        : Wording.And(Systems.Select(s => _systems.GetValueOrDefault(s, s)));

    /// <summary>Whether it is for this kind of AppleCat, by what it says.</summary>
    public bool WorksIn(ClientKind kind) => Apps.IsDefaultOrEmpty || Apps.Contains(kind.ToString(), StringComparer.OrdinalIgnoreCase);

    /// <summary>The versions of AppleCat that it says it is for, such as "the desktop and terminal versions", or empty when it doesn't say.</summary>
    [JsonIgnore]
    public string AppNames => Apps.IsDefaultOrEmpty ? "" : (WorksIn(ClientKind.Gui), WorksIn(ClientKind.Cli)) switch
    {
        (true, true) => "the desktop and terminal versions",
        (true, false) => "only the desktop version",
        (false, true) => "only the terminal version",
        _ => "",
    };

    /// <summary>Where it works, such as "Works on Windows and Linux, in the desktop and terminal versions", or empty when it says nothing of that.</summary>
    [JsonIgnore]
    public string Places => (SystemNames, AppNames) switch
    {
        ("", "") => "",
        (var systems, "") => $"Works on {systems}",
        ("", var apps) => $"Works in {apps}",
        var (systems, apps) => $"Works on {systems}, in {apps}",
    };

    /// <summary>What it names there and nobody knows.</summary>
    [JsonIgnore]
    internal IEnumerable<string> UnknownApps => Apps.IsDefaultOrEmpty ? [] : Apps.Where(a => !Enum.GetNames<ClientKind>().Contains(a, StringComparer.OrdinalIgnoreCase));

    /// <summary>What this computer's system is called in a package, or null for one that has no name there.</summary>
    internal static string? Here => _systems.Keys.FirstOrDefault(OperatingSystem.IsOSPlatform);

    private static readonly Dictionary<string, string> _systems = new(StringComparer.OrdinalIgnoreCase) { ["windows"] = "Windows", ["linux"] = "Linux", ["macos"] = "macOS" };

    /// <summary>A name that can be a file on every system, and is no folder of ours.</summary>
    public static bool IsName(string name) => NameShape().IsMatch(name) && !Reserved().IsMatch(name);

    /// <summary>Such a name has a meaning already: "data" is the folder where all of them keep things.</summary>
    internal static bool IsReserved(string name) => Reserved().IsMatch(name);

    internal static ExtensionInfo Read(ReadOnlySpan<byte> json) =>
        Tidy(JsonSerializer.Deserialize<ExtensionInfo>(json is [0xEF, 0xBB, 0xBF, .. var rest] ? rest : json, _json) ?? new());

    internal byte[] Write() => JsonSerializer.SerializeToUtf8Bytes(this with { Changes = Changes.IsDefaultOrEmpty ? default : Changes, Systems = Systems.IsDefaultOrEmpty ? default : Systems, Apps = Apps.IsDefaultOrEmpty ? default : Apps, Files = Files.IsDefaultOrEmpty ? default : Files, Libraries = Libraries.IsDefaultOrEmpty ? default : Libraries }, _json);

    /// <summary>What the comments at the start of a script say.</summary>
    internal static ExtensionInfo OfScript(string name, string source)
    {
        var tags = new Dictionary<string, string>(StringComparer.Ordinal);
        var about = "";
        var changes = new List<ExtensionChange>();
        var files = new List<ExtensionFile>();
        var libraries = new List<LibraryNeed>();
        foreach (var line in Start().Match(source).Value.Split('\n').Select(l => l.Trim().TrimStart('/', '*').TrimEnd('/', '*').Trim()))
        {
            if (Tag().Match(line) is { Success: true } tag)
            {
                if (tag.Groups["name"].Value == "change")
                {
                    // Such as "@change 1.1.0 Rolls up to 20 dice", once for each thing.
                    var parts = tag.Groups["text"].Value.Trim().Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
                    var at = changes.FindIndex(c => c.Version == parts[0]);
                    if (parts.Length == 2 && at >= 0)
                    {
                        changes[at] = changes[at] with { What = changes[at].What.Add(parts[1]) };
                    }
                    else if (parts.Length == 2)
                    {
                        changes.Add(new(parts[0], [parts[1]]));
                    }
                }

                if (tag.Groups["name"].Value == "file")
                {
                    files.Add(ExtensionFile.Of(tag.Groups["text"].Value.Trim()));
                }

                if (tag.Groups["name"].Value == "uses")
                {
                    libraries.Add(LibraryNeed.Of(tag.Groups["text"].Value));
                }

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
            IsLibrary = Of("kind").Equals("library", StringComparison.OrdinalIgnoreCase),
            Libraries = [.. libraries],
            Systems = [.. Of("systems").Split([' ', ','], StringSplitOptions.RemoveEmptyEntries)],
            Apps = [.. Of("apps").Split([' ', ','], StringSplitOptions.RemoveEmptyEntries)],
            Changes = [.. changes],
            Files = [.. files],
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
            Systems = info.Systems.IsDefaultOrEmpty ? [] : [.. info.Systems.Take(10).Select(s => One(s, 40)).Where(s => s.Length > 0)],
            Apps = info.Apps.IsDefaultOrEmpty ? [] : [.. info.Apps.Take(10).Select(a => One(a, 40)).Where(a => a.Length > 0)],
            Files = info.Files.IsDefaultOrEmpty ? [] :
            [
                .. info.Files.Where(f => f is { Name.Length: > 0 } && ExtensionFile.IsBelow(One(f.Name))).Take(50)
                    .Select(f => new ExtensionFile(One(f.Name).Replace('\\', '/'), One(f.About), One(f.Source, 500), One(f.License)))
                    .DistinctBy(f => f.Name, StringComparer.OrdinalIgnoreCase),
            ],
            IsLibrary = info.IsLibrary && info.Kind == "script",
            Libraries = info.Libraries.IsDefaultOrEmpty ? [] :
            [
                .. info.Libraries.Where(l => l is { Name: not null }).Select(l => new LibraryNeed(One(l.Name, 64), One(l.Version, 40)))
                    .Where(l => IsName(l.Name)).DistinctBy(l => l.Name, StringComparer.OrdinalIgnoreCase).Take(20),
            ],
            Changes = info.Changes.IsDefaultOrEmpty ? [] :
            [
                .. info.Changes.Where(c => c is { Version.Length: > 0, What.IsDefaultOrEmpty: false }).Take(30)
                    .Select(c => new ExtensionChange(One(c.Version, 40), [.. c.What.Take(30).Select(w => One(w, 500)).Where(w => w.Length > 0)])),
            ],
        };
    }

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_-]{0,63}$")]
    private static partial Regex NameShape();

    [GeneratedRegex("^(data|before-update|con|prn|aux|nul|com[0-9]|lpt[0-9])$", RegexOptions.IgnoreCase)]
    private static partial Regex Reserved();

    [GeneratedRegex(@"\A(?:\s*//[^\n]*(?:\n|\z)|\s*/\*.*?\*/)+", RegexOptions.Singleline)]
    private static partial Regex Start();

    [GeneratedRegex(@"^@(?<name>[a-z]+)\s+(?<text>.+)$")]
    private static partial Regex Tag();

    [GeneratedRegex(@"[\p{C}\p{Zl}\p{Zp}]+")]
    private static partial Regex Breaks();
}
