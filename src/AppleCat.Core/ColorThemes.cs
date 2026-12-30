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
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AppleCat.Core;

/// <summary>Finish writing the new theme beside the old one before replacing it.</summary>
internal static class ThemeFile
{
    public static void Write(string path, Action<string> write)
    {
        var next = Path.Combine(Path.GetDirectoryName(path) ?? "", Path.GetRandomFileName());
        try
        {
            write(next);
            if (File.Exists(path))
            {
                File.Replace(next, path, null);
            }
            else
            {
                File.Move(next, path);
            }
        }
        finally
        {
            File.Delete(next);
        }
    }
}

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
        Make("Lilac", isDark: false, "light purple, with pink and blue", ("background", 0xF7F1FF), ("text", 0x2B1D42), ("accent", 0x7A2FC0), ("own_nick", 0xB0206E), ("link", 0x1F55B5), ("time", 0x5C4E73), ("event", 0x5C4E73), ("selected", 0xDFCBFA), ("mention_background", 0xFFDDF0)),
        Make("Twilight", isDark: true, "dark purple, with pink and blue", ("background", 0x1D1430), ("text", 0xF0E9FA), ("accent", 0xC79BFF), ("own_nick", 0xFF9FD6), ("link", 0x8FC1FF), ("time", 0xBCAED4), ("event", 0xBCAED4), ("selected", 0x43307A), ("mention_background", 0x4F1C48)),
        Make("Cotton candy", isDark: false, "pink and light blue", ("background", 0xFFF2F8), ("text", 0x3A1F30), ("accent", 0xB5206F), ("own_nick", 0x1F5FB0), ("link", 0x1F5FB0), ("time", 0x6B4C60), ("event", 0x6B4C60), ("selected", 0xFFCFE4), ("mention_background", 0xD9EBFF)),
        Make("Berry", isDark: true, "dark pink", ("background", 0x2A0F1E), ("text", 0xFCE8F1), ("accent", 0xFF8FC4), ("own_nick", 0xFFB3D9), ("link", 0xA9C4FF), ("time", 0xD8AEC2), ("event", 0xD8AEC2), ("selected", 0x6B2149), ("mention_background", 0x1F3560)),
        Make("Sky", isDark: false, "light blue", ("background", 0xEFF7FF), ("text", 0x12293D), ("accent", 0x0B62B0), ("own_nick", 0x0B62B0), ("link", 0x5B3FB5), ("time", 0x46596C), ("event", 0x46596C), ("selected", 0xC4E0FA), ("mention_background", 0xFFEFC2)),
        Make("Blueberry", isDark: true, "blue and purple", ("background", 0x161A3A), ("text", 0xE8EAFF), ("accent", 0x9AA8FF), ("own_nick", 0xC7A5FF), ("link", 0x8FD3FF), ("time", 0xAEB3D9), ("event", 0xAEB3D9), ("selected", 0x343C86), ("mention_background", 0x55306B)),
        Make("Ocean", isDark: true, "blue and green, like deep water", ("background", 0x06212B), ("text", 0xE0F4F5), ("accent", 0x4FD6D2), ("own_nick", 0x7FE3B5), ("link", 0x8CCBFF), ("time", 0x9DBEC5), ("event", 0x9DBEC5), ("selected", 0x0F4A5C), ("mention_background", 0x3A4418)),
        Make("Mint", isDark: false, "light green", ("background", 0xEFFAF3), ("text", 0x15301F), ("accent", 0x136B45), ("own_nick", 0x136B45), ("link", 0x17609B), ("time", 0x445C4E), ("event", 0x445C4E), ("selected", 0xC5EBD3), ("mention_background", 0xFFF0C4)),
        Make("Forest", isDark: true, "dark green", ("background", 0x122018), ("text", 0xE6F2E6), ("accent", 0x8FD694), ("own_nick", 0xC9E88A), ("link", 0x9BD0E8), ("time", 0xA9C1AC), ("event", 0xA9C1AC), ("selected", 0x2A4C35), ("mention_background", 0x4A4415)),
        Make("Peach", isDark: false, "light orange", ("background", 0xFFF4EC), ("text", 0x3B2416), ("accent", 0xA83F0C), ("own_nick", 0xA83F0C), ("link", 0x7A3E9D), ("time", 0x695243), ("event", 0x695243), ("selected", 0xFFD9BF), ("mention_background", 0xFFF0B8)),
        Make("Ember", isDark: true, "dark red and orange, like a fire", ("background", 0x21110D), ("text", 0xFBEAE2), ("accent", 0xFF9A5C), ("own_nick", 0xFFC266), ("link", 0xFFB3A0), ("time", 0xCDADA2), ("event", 0xCDADA2), ("selected", 0x5E2A1A), ("mention_background", 0x54400F)),
        Make("Sunset", isDark: true, "purple and orange", ("background", 0x2B1630), ("text", 0xFDEBE6), ("accent", 0xFF9E7A), ("own_nick", 0xFFC36B), ("link", 0xE0A8FF), ("time", 0xCDB0CC), ("event", 0xCDB0CC), ("selected", 0x5F2F62), ("mention_background", 0x5C3A12)),
        Make("Cocoa", isDark: true, "brown and cream", ("background", 0x261C16), ("text", 0xF3E8DC), ("accent", 0xE0B07A), ("own_nick", 0xE0B07A), ("link", 0xA8CFE0), ("time", 0xC6B49F), ("event", 0xC6B49F), ("selected", 0x4F3A2B), ("mention_background", 0x4D4413)),
        Make("Pearl", isDark: false, "soft gray", ("background", 0xF3F4F6), ("text", 0x22262B), ("accent", 0x465A73), ("own_nick", 0x465A73), ("link", 0x0B5CAD), ("time", 0x50565E), ("event", 0x50565E), ("selected", 0xD5DBE3), ("mention_background", 0xFFF1C9)),
        Make("Slate", isDark: true, "cool gray", ("background", 0x20262E), ("text", 0xE8EDF2), ("accent", 0x9DB8D9), ("own_nick", 0x9DB8D9), ("link", 0x8CC8FF), ("time", 0xB4BFCB), ("event", 0xB4BFCB), ("selected", 0x3A4757), ("mention_background", 0x4A4220)),
        Make("Black", isDark: true, "pure black, which saves power on some screens", ("background", 0x000000), ("text", 0xF2F2F2), ("accent", 0x6CB8FF), ("own_nick", 0x8CC8FF), ("link", 0x8CC8FF), ("time", 0xB8B8B8), ("event", 0xB8B8B8), ("selected", 0x1F3F60), ("mention_background", 0x3A3000)),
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

    /// <summary>What to call the usual colors, where a theme has a name.</summary>
    public const string Usual = "default";

    /// <summary>Whether there is one for day and one for night, or at least one of the two.</summary>
    public static bool HasDayAndNight(Preferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        return preferences.DayColorTheme.Length + preferences.NightColorTheme.Length > 0;
    }

    /// <summary>Uses the one that the user has for day or for night, by whether the system uses dark colors now. Says whether that changed anything.</summary>
    public static bool FollowSystem(Preferences preferences, string dataFolder, bool isSystemDark)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        var name = isSystemDark ? preferences.NightColorTheme : preferences.DayColorTheme;
        if (name.Length == 0 || name.Equals(preferences.ColorTheme?.Name ?? Usual, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var theme = Find(dataFolder, name);
        if (theme is null && !name.Equals(Usual, StringComparison.OrdinalIgnoreCase))
        {
            // Its file is gone.
            return false;
        }

        preferences.ColorTheme = theme;
        return true;
    }

    /// <summary>Uses one now. With one for day and one for night, it takes the place of the one that is in use.</summary>
    public static void UseNow(Preferences preferences, ColorTheme? theme, bool isSystemDark)
    {
        Use(preferences, theme);
        var name = theme?.Name ?? Usual;
        if (isSystemDark && preferences.NightColorTheme.Length > 0)
        {
            preferences.NightColorTheme = name;
        }
        else if (!isSystemDark && preferences.DayColorTheme.Length > 0)
        {
            preferences.DayColorTheme = name;
        }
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
            : new[] { Usual, "show", "day", "night" }.FirstOrDefault(w => name.Trim().Equals(w, StringComparison.OrdinalIgnoreCase)) is { } word ? $"{word} means something else in /colortheme, so yours needs another name"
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
    public static void Write(ColorTheme theme, string file) =>
        ThemeFile.Write(file, next => File.WriteAllText(next, JsonSerializer.Serialize(theme, ColorThemeJson.Default.ColorTheme)));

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
    private static string FileOf(string dataFolder, string name)
    {
        var file = Uri.EscapeDataString(name.Trim().ToLowerInvariant()).Replace("*", "%2A", StringComparison.Ordinal);
        if (file.Length > 250)
        {
            var ending = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(file)).AsSpan(0, 8));
            file = file[..80] + "-" + ending;
        }

        return Path.Combine(dataFolder, Folder, file + ".json");
    }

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
