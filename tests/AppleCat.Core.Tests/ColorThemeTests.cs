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

using AppleCat.Core;

namespace AppleCat.Core.Tests;

[CollectionDefinition(nameof(ColorThemeTests), DisableParallelization = true)]
public sealed class ColorThemeGroup;

[Collection(nameof(ColorThemeTests))]
public sealed class ColorThemeTests : IDisposable
{
    private readonly Rgb? _before = Accents.System;

    private readonly string _folder = Directory.CreateTempSubdirectory("applecat-themes-").FullName;

    public void Dispose()
    {
        Accents.System = _before;
        Directory.Delete(_folder, recursive: true);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Every_row_keeps_its_text_readable(bool strong)
    {
        foreach (var theme in ColorThemes.Own.Cast<ColorTheme?>().Append(null))
        {
            foreach (var dark in new[] { false, true })
            {
                var p = new Preferences { ColorTheme = theme, HasHighContrast = strong, ShadesRows = true };
                var c = WindowColors.Of(p, dark);
                var enough = strong ? ReadableColors.Strong : ReadableColors.Enough;
                foreach (var back in new[] { c.Back, c.Selected, c.Shade, c.Mention })
                {
                    foreach (var color in ChatColors.All.Concat(ChatColors.Numbered))
                    {
                        var front = ChatColors.Of(p, color, c);
                        Assert.True(ReadableColors.Contrast(front, back) >= enough, $"{theme?.Name} {color.Name}: {front} on {back}");
                    }

                    Assert.True(ReadableColors.Contrast(c.Text, back) >= enough);
                    Assert.True(ReadableColors.Contrast(c.Dim, back) >= enough);
                    Assert.True(ReadableColors.Contrast(c.Accent, back) >= ReadableColors.Mark);
                    Assert.True(ReadableColors.Contrast(c.Line, back) >= ReadableColors.Mark);
                }

                Assert.True(ReadableColors.Contrast(c.FoundText, c.Found) >= enough);
                Assert.True(ReadableColors.Contrast(c.AccentText, c.Accent) >= enough);
            }
        }
    }

    [Theory]
    [InlineData("#FFFFFF")]
    [InlineData("#111111")]
    public void Frames_and_focus_can_be_seen_on_each_row(string color)
    {
        var p = new Preferences { Colors = new() { ["background"] = color, ["lines"] = color, ["accent"] = color } };
        var c = WindowColors.Of(p, false);
        foreach (var back in new[] { c.Back, c.Selected, c.Shade, c.Mention })
        {
            Assert.True(ReadableColors.Contrast(c.Line, back) >= ReadableColors.Mark);
            Assert.True(ReadableColors.Contrast(c.Accent, back) >= ReadableColors.Mark);
        }
    }

    [Theory]
    [InlineData("#FFFFFF", "#757575")]
    [InlineData("#757575", "#FFFFFF")]
    public void White_on_gray_must_still_show_on_white(string background, string selected)
    {
        var p = new Preferences
        {
            Colors = new()
            {
                ["background"] = background,
                ["window_text"] = "#000000",
                ["selected"] = selected,
                ["lines"] = "#FFFFFF",
                ["accent"] = "#FFFFFF",
                ["irc0"] = "#FFFFFF",
            },
        };
        var c = WindowColors.Of(p, false);
        var white = ChatColors.Of(p, ChatColors.Numbered[0], c);
        Assert.True(ReadableColors.Contrast(white, Rgb.White) >= ReadableColors.Enough);
        Assert.True(ReadableColors.Contrast(c.Line, Rgb.White) >= ReadableColors.Mark);
        Assert.True(ReadableColors.Contrast(c.Accent, Rgb.White) >= ReadableColors.Mark);
    }

    [Fact]
    public void Long_names_that_start_alike_keep_two_themes()
    {
        var start = new string('Я', 59);
        foreach (var letter in "аб")
        {
            ColorThemes.Save(_folder, new() { Name = start + letter, Colors = new() { ["text"] = "#000000" } });
        }

        Assert.Equal(start + "а", ColorThemes.Find(_folder, start + "А")?.Name);
        Assert.Equal(start + "б", ColorThemes.Find(_folder, start + "б")?.Name);
        ColorThemes.Remove(_folder, start + "А");
        Assert.Null(ColorThemes.Find(_folder, start + "а"));
        Assert.NotNull(ColorThemes.Find(_folder, start + "б"));
    }

    [Fact]
    public void Reading_an_old_color_theme_still_gives_the_whole_file()
    {
        var path = Path.Combine(_folder, "theme.json");
        File.WriteAllText(path, "old");
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        ColorThemes.Write(new() { Name = "New", Colors = new() { ["text"] = "#123456" } }, path);
        Assert.Equal("old", reader.ReadToEnd());
        Assert.Equal("New", ColorThemes.Read(path).Name);
    }

    [Fact]
    public void The_themes_have_colors_that_can_be_read_as_they_are()
    {
        Assert.Equal(ColorThemes.Own.Length, ColorThemes.Own.Select(t => t.Name.ToUpperInvariant()).Distinct().Count());
        foreach (var theme in ColorThemes.Own.Where(t => t.Colors.ContainsKey("background")))
        {
            var p = new Preferences { ColorTheme = theme };
            var c = WindowColors.Of(p, false);

            // Changed as little as can be, so that a theme looks the way it was made.
            foreach (var (name, now) in new[] { ("text", c.Text), ("accent", c.Accent) }.Concat(ChatColors.All.Where(a => theme.Colors.ContainsKey(a.Name)).Select(a => (a.Name, Now: ChatColors.Of(p, a, c.IsDark, c.Selected)))))
            {
                var wanted = ChatColors.Parse(theme.Colors[name])!.Value;
                var away = Math.Abs(wanted.R - now.R) + Math.Abs(wanted.G - now.G) + Math.Abs(wanted.B - now.B);
                Assert.True(away <= 110, $"{theme.Name}: {name} is {ChatColors.Write(now)} in place of {ChatColors.Write(wanted)}");
            }
        }
    }

    [Theory]
    [InlineData("#000000", "black")]
    [InlineData("#FFFFFF", "white")]
    [InlineData("#808080", "gray")]
    [InlineData("#1D1430", "very dark purple")]
    [InlineData("#F0E9FA", "very light purple")]
    [InlineData("#8E44C9", "purple")]
    [InlineData("#FF9FD6", "light pink")]
    [InlineData("#D6408F", "pink")]
    [InlineData("#8FC1FF", "light blue")]
    [InlineData("#5A3010", "dark brown")]
    [InlineData("#FF0000", "red")]
    [InlineData("#FFB4B4", "very light pink")]
    public void Colors_are_said_in_words(string color, string words) => Assert.Equal(words, ColorWords.Of(ChatColors.Parse(color)!.Value));

    [Fact]
    public void The_accent_is_that_of_the_theme_or_the_system_or_the_users() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: _folder);
        Task<bool> Type(string line) => Commands.TypedAsync(t.App, t.Network.Server, line);
        var p = t.App.Preferences;
        Rgb Now() => WindowColors.Of(p, false).Accent;
        var usual = Now();
        Assert.Equal("theme", Accents.Read(p));
        Accents.System = Rgb.From(0x006000);
        Assert.Equal(usual, Now());
        Assert.True(await Type("/set accent system"));
        Assert.Equal((Rgb.From(0x006000), "system"), (Now(), Accents.Read(p)));

        // It is in the selection as well, and one of the user's own goes before it.
        Assert.NotEqual(WindowColors.Light.Selected, WindowColors.Of(p, false).Selected);
        Assert.True(await Type("/set accent purple"));
        Assert.Equal((Rgb.From(0x8E44C9), "purple", false), (Now(), Accents.Read(p), p.FollowsSystemAccent));
        Assert.True(await Type("/set accent #402000"));
        Assert.Equal("#402000", Accents.Read(p));
        Assert.False(await Type("/set accent nothing"));
        Assert.Contains("not a color", t.Listener.Said[^1], StringComparison.Ordinal);
        Assert.True(await Type("/set accent theme"));
        Assert.Equal(usual, Now());
        Assert.All(Accents.All, a => Assert.Equal(a.Name, Accents.Set(p, a.Name) ?? Accents.Read(p)));

        // A system that has none leaves it to the theme.
        Assert.True(await Type("/set accent system"));
        Accents.System = null;
        Assert.Equal(usual, Now());
        Assert.True(await Type("/set accent theme"));
        Assert.True(await Type("/set accent system"));
        Assert.EndsWith("This system has no accent color, so it is that of the theme", t.Listener.Said[^1], StringComparison.Ordinal);
    });

    [Fact]
    public void One_theme_is_for_day_and_one_for_night() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: _folder);
        Task<bool> Type(string line) => Commands.TypedAsync(t.App, t.Network.Server, line);
        string? Now() => t.App.Preferences.ColorTheme?.Name;
        Assert.True(await Type("/colortheme night twilight"));
        Assert.Null(Now());
        t.App.IsSystemDark = true;
        Assert.Equal("Twilight", Now());

        // With only one of them, that one stays when the system changes.
        t.App.IsSystemDark = false;
        Assert.Equal("Twilight", Now());
        Assert.True(await Type("/colortheme day Lilac"));
        Assert.Equal("Lilac", Now());

        // One that is chosen now is for now only, and is there the next day.
        Assert.True(await Type("/colortheme Paper"));
        t.App.IsSystemDark = true;
        Assert.Equal("Twilight", Now());
        t.App.IsSystemDark = false;
        Assert.Equal("Paper", Now());
        Assert.True(await Type("/colortheme day default"));
        Assert.Null(Now());
        Assert.False(await Type("/colortheme day nothing"));
        Assert.True(await Type("/colortheme night off"));
        Assert.True(await Type("/colortheme day off"));
        Assert.False(ColorThemes.HasDayAndNight(t.App.Preferences));
        Assert.True(await Type("/set colortheme_night Berry"));
        t.App.IsSystemDark = true;
        Assert.Equal("Berry", Now());
    });

    [Fact]
    public void A_theme_can_be_seen_and_heard_before_it_is_used() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: _folder);
        Task<bool> Type(string line) => Commands.TypedAsync(t.App, t.Network.Server, line);
        t.App.Preferences.Colors["background"] = "#FFFFFF";
        Assert.True(await Type("/colortheme show Twilight"));
        Assert.Equal("Twilight: Very dark purple background, very light purple text, light purple accent, light pink for your nick, light blue links, dark magenta behind mentions", t.Network.Server.Lines[^1].Text);
        Assert.Contains(t.Network.Server.Lines, l => l.Text.Contains("1D1430", StringComparison.Ordinal) && l.Text.Contains("marmalade", StringComparison.Ordinal));
        Assert.Null(t.App.Preferences.ColorTheme);
        Assert.True(await Type("/colortheme show"));
        Assert.StartsWith("The colors you have: White background", t.Network.Server.Lines[^1].Text, StringComparison.Ordinal);
        Assert.True(await Type("/colortheme show default"));
        Assert.False(await Type("/colortheme show nothing"));
        Assert.Contains("Twilight", CommandCompletion.After(t.Network.Server, ["colortheme", "show"], "") ?? []);
    });

    /// <summary>No gray of the user's own makes the text of windows hard to read, and neither does a color between light and dark.</summary>
    [Fact]
    public void Text_can_be_read_on_any_background_of_your_own()
    {
        var wrong = new List<string>();
        foreach (var isStrong in new[] { false, true })
        {
            foreach (var back in Enumerable.Range(0, 52).Select(i => $"#{i * 5:X2}{i * 5:X2}{i * 5:X2}").Concat(["#777777", "#767676", "#CC4444", "#3388AA", "#AA7700", "#8866CC"]))
            {
                var preferences = new Preferences { HasHighContrast = isStrong };
                preferences.Colors["background"] = back;
                var colors = WindowColors.Of(preferences, isSystemDark: false);

                // On some colors not even black and white reach what is wanted.
                var best = Math.Max(ReadableColors.Contrast(colors.Back, Rgb.From(0)), ReadableColors.Contrast(colors.Back, Rgb.From(0xFFFFFF)));
                var enough = Math.Min(isStrong ? ReadableColors.Strong : ReadableColors.Enough, best);
                var (onBack, onSelected) = (ReadableColors.Contrast(colors.Back, colors.Text), ReadableColors.Contrast(colors.Selected, colors.Text));
                if (onBack < enough - 0.01 || onSelected < enough - 0.01)
                {
                    wrong.Add($"{back}{(isStrong ? " strong" : "")}: {onBack:0.0} and {onSelected:0.0} instead of {enough:0.0}");
                }
            }
        }

        Assert.Empty(wrong);
    }
}
