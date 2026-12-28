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

namespace AppleCat.Core;

/// <summary>Colors that go together. What it has none for keeps the usual one, light or dark.</summary>
public sealed class ColorTheme
{
    public string Name { get; set; } = "";

    public string Author { get; set; } = "";

    public string Description { get; set; } = "";

    /// <summary>Light text on a dark background.</summary>
    public bool IsDark { get; set; }

    /// <summary>The colors by name, as in <see cref="ChatColors.Every"/>.</summary>
    public Dictionary<string, string> Colors { get; set; } = [];

    /// <summary>"Paper, light, by ann: warm and calm".</summary>
    [JsonIgnore]
    public string Spoken => $"{Name}, {(IsDark ? "dark" : "light")}{(Author.Length > 0 ? ", by " + Author : "")}{(Description.Length > 0 ? ": " + Description : "")}";
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(ColorTheme))]
internal sealed partial class ColorThemeJson : JsonSerializerContext;

/// <summary>The color themes that come with AppleCat, and those that the user made or added. One is a small file to give to others.</summary>
public static class ColorThemes
{
    internal const string Folder = "color-themes";
    private const int MostOfFile = 64 * 1024;

    public static ImmutableArray<ColorTheme> Own { get; } =
    [
        Make("Paper", isDark: false, "warm and calm", ("background", 0xFAF4E8), ("text", 0x33291D), ("accent", 0x8A4B08), ("own_nick", 0x8A4B08), ("link", 0x7A3E9D), ("time", 0x6B5E4B), ("event", 0x6B5E4B)),
        Make("Midnight", isDark: true, "dark blue", ("background", 0x0F1626), ("text", 0xE3E9F5), ("accent", 0x7FB4FF), ("own_nick", 0x7FB4FF), ("link", 0x8FD3FF), ("time", 0x9AA8C2), ("event", 0x9AA8C2)),
        Make("Green terminal", isDark: true, "green on black", ("background", 0x000000), ("text", 0x4DF07A), ("own", 0xB6FFC8), ("action", 0x4DF07A), ("notice", 0x4DF07A), ("mention", 0xE8FFEE), ("nick", 0x8CFFAA), ("accent", 0x4DF07A), ("own_nick", 0xE8FFEE), ("link", 0xA0FFE0), ("time", 0x35B85A), ("event", 0x35B85A)),
        Make("Amber terminal", isDark: true, "amber on black", ("background", 0x0A0700), ("text", 0xFFB637), ("own", 0xFFE0A3), ("action", 0xFFB637), ("notice", 0xFFB637), ("mention", 0xFFF3DC), ("nick", 0xFFD27A), ("accent", 0xFFB637), ("own_nick", 0xFFF3DC), ("link", 0xFFDE73), ("time", 0xC98A1B), ("event", 0xC98A1B)),

        // From the colors that Masataka Okabe and Kei Ito found for people who don't tell red and green apart.
        Make("Color blind friendly, light", isDark: false, "blue and orange in place of green and red", Apart()),
        Make("Color blind friendly, dark", isDark: true, "blue and orange in place of green and red", Apart()),
    ];

    /// <summary>All there are: those that come with AppleCat, and then the user's own, by name.</summary>
    public static ImmutableArray<ColorTheme> List(string dataFolder)
    {
        var folder = Path.Combine(dataFolder, Folder);
        return !Directory.Exists(folder) ? Own
            : [.. Own, .. Directory.EnumerateFiles(folder, "*.json").Select(TryRead).OfType<ColorTheme>().Where(t => !IsOurs(t.Name)).OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    public static ColorTheme? Find(string dataFolder, string name) => List(dataFolder).FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether it comes with AppleCat, so that it can't be changed or removed.</summary>
    public static bool IsOurs(string name) => Own.Any(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Uses one, or none with null. Colors that the user chose themself stay, since they come before those of a theme.</summary>
    public static void Use(Preferences preferences, ColorTheme? theme)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        preferences.ColorTheme = theme;
    }

    /// <summary>A theme of all the colors there are now, those of the theme in use and the user's own.</summary>
    public static ColorTheme Of(Preferences preferences, string name, string author, bool isDark)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        var theme = new ColorTheme { Name = name, Author = author, IsDark = isDark };
        foreach (var color in ChatColors.Every)
        {
            if (ChatColors.OwnOf(preferences, color.Name) is { } its)
            {
                theme.Colors[color.Name] = ChatColors.Write(its);
            }
        }

        return theme;
    }

    /// <summary>Why a theme can't have this name, or null.</summary>
    public static string? WhyNot(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name.Trim().Length is 0 or > 60 ? "The name can have 1 to 60 characters"
            : IsOurs(name.Trim()) ? $"{name.Trim()} comes with AppleCat, so yours needs another name"
            : name.Equals("default", StringComparison.OrdinalIgnoreCase) ? "default is for the usual colors, so yours needs another name"
            : null;
    }

    /// <summary>Keeps one with the user's own, in place of one with the same name.</summary>
    public static void Save(string dataFolder, ColorTheme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        if (WhyNot(theme.Name) is { } problem)
        {
            throw new InvalidDataException(problem);
        }

        Directory.CreateDirectory(Path.Combine(dataFolder, Folder));
        Write(theme, FileOf(dataFolder, theme.Name));
    }

    /// <summary>Takes one from a file and keeps it.</summary>
    public static ColorTheme Add(string dataFolder, string file)
    {
        var theme = Read(file);
        Save(dataFolder, theme);
        return theme;
    }

    public static void Remove(string dataFolder, string name) => File.Delete(FileOf(dataFolder, name));

    /// <summary>Writes one to a file, to give to others.</summary>
    public static void Write(ColorTheme theme, string file) => File.WriteAllText(file, JsonSerializer.Serialize(theme, ColorThemeJson.Default.ColorTheme));

    /// <summary>Reads one. Colors that AppleCat doesn't know are left out, and what isn't a theme is refused.</summary>
    public static ColorTheme Read(string file)
    {
        if (new FileInfo(file).Length > MostOfFile)
        {
            throw new InvalidDataException("That isn't a color theme");
        }

        ColorTheme? theme;
        try
        {
            theme = JsonSerializer.Deserialize(File.ReadAllText(file), ColorThemeJson.Default.ColorTheme);
        }
        catch (JsonException)
        {
            throw new InvalidDataException("That isn't a color theme");
        }

        if (theme is not { Name: { } name, Colors: { } colors } || string.IsNullOrWhiteSpace(name))
        {
            throw new InvalidDataException("That isn't a color theme: it needs a name, and colors");
        }

        // It can come from anyone, and all of this is shown in one line.
        static string Line(string? text) => Wording.Shorten(Irc.Text.FormattedText.Strip(ChatNetwork.OneLine(text ?? "")).Trim(), 200);
        return new ColorTheme
        {
            Name = Wording.Shorten(Line(name), 60),
            Author = Line(theme.Author),
            Description = Line(theme.Description),
            IsDark = theme.IsDark,
            Colors = colors.Where(c => ChatColors.Every.Any(k => k.Name == c.Key) && c.Value is not null)
                .Select(c => (c.Key, Color: ChatColors.Parse(c.Value))).Where(c => c.Color is not null).ToDictionary(c => c.Key, c => ChatColors.Write(c.Color!.Value)),
        };
    }

    private static ColorTheme? TryRead(string file)
    {
        try
        {
            return Read(file);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The names of files can have less in them than those of themes.</summary>
    private static string FileOf(string dataFolder, string name) =>
        Path.Combine(dataFolder, Folder, Uri.EscapeDataString(name.Trim().ToLowerInvariant()).Replace("*", "%2A", StringComparison.Ordinal) + ".json");

    private static (string, int)[] Apart() =>
    [
        ("accent", 0x0072B2), ("own_nick", 0x0072B2), ("link", 0x0072B2), ("join", 0x0072B2), ("op", 0x0072B2), ("part", 0xD55E00), ("error", 0xD55E00), ("operator", 0xD55E00),
        ("halfop", 0x56B4E9), ("voice", 0x56B4E9), ("owner", 0xCC79A7), ("admin", 0xE69F00),
    ];

    private static ColorTheme Make(string name, bool isDark, string description, params (string Name, int Color)[] colors) => new()
    {
        Name = name,
        Author = "AppleCat",
        Description = description,
        IsDark = isDark,
        Colors = colors.ToDictionary(c => c.Name, c => ChatColors.Write(Rgb.From(c.Color))),
    };
}
