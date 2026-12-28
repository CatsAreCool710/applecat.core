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

namespace AppleCat.Core;

/// <summary>The parts of /soundtheme for people who make one.</summary>
public static partial class Commands
{
    /// <summary>Between the name of a sound and the sound, and until the next one.</summary>
    private static readonly TimeSpan _toName = TimeSpan.FromSeconds(1.2);
    private static readonly TimeSpan _toPlay = TimeSpan.FromSeconds(2);

    private static async Task<bool> MakeSoundTheme(CommandCall c, string what, string rest)
    {
        try
        {
            switch (what)
            {
                case "NEW" when rest.Length > 0:
                    var folder = Uploads.PathOf(rest.Trim('"'));
                    SoundThemes.Begin(folder, c.Network.Nick);
                    return await Answer(c, $"Put your sounds into {folder}. names.txt there has the names that they need. Then /soundtheme check {rest} says what to mend, and /soundtheme add {rest} uses it");
                case "CHECK":
                    var used = c.App.Preferences.SoundTheme;
                    var place = rest.Length > 0 ? Uploads.PathOf(rest.Trim('"')) : used.Length > 0 ? Path.Combine(c.App.DataFolder, Backup.Themes, used) : "";
                    if (!Directory.Exists(place))
                    {
                        return await Problem(c, rest.Length > 0 ? $"There is no folder {place}" : "You have AppleCat's own sounds. Give the folder of a theme to check");
                    }

                    c.App.Write(c.Conversation, SoundThemeCheck.Of(place));
                    return true;
                case "PACK" when rest.Length > 0:
                    // The folder can have spaces in it, so only a file that ends in .zip is the second one.
                    var at = rest.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? SplitPaths(rest) : (rest, "");
                    var from = Path.TrimEndingDirectorySeparator(Uploads.PathOf(at.Item1.Trim('"')));
                    var into = at.Item2.Length > 0 ? Uploads.PathOf(at.Item2.Trim('"')) : from + ".zip";
                    SoundThemes.Pack(from, into);
                    return await Answer(c, $"The theme is in {into}. Others add it with /soundtheme add");
                case "SAVE":
                    return await SaveSoundTheme(c, rest);
                case "PLAY":
                    return await PlaySounds(c, rest);
                default:
                    return await Usage(c, "soundtheme");
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return await Problem(c, e.Message);
        }
    }

    private static (string, string) SplitPaths(string text)
    {
        if (text.StartsWith('"') && text.IndexOf('"', 1) is > 0 and var end)
        {
            return (text[..(end + 1)], text[(end + 1)..].Trim());
        }

        var at = text.IndexOf(' ', StringComparison.Ordinal);
        while (at > 0 && !Directory.Exists(Uploads.PathOf(text[..at])))
        {
            at = text.IndexOf(' ', at + 1);
        }

        return at < 0 ? (text, "") : (text[..at], text[at..].Trim());
    }

    /// <summary>Plays one sound, those of a group, or all of them, each after its name.</summary>
    private static async Task<bool> PlaySounds(CommandCall c, string which)
    {
        if (which.Equals("stop", StringComparison.OrdinalIgnoreCase))
        {
            c.App.SoundsToHear = 0;
            return true;
        }

        IReadOnlyDictionary<SoundEvent, string>? files = null;
        if (CommandCall.Split(which) is var (option, after) && option.Equals("-theme", StringComparison.OrdinalIgnoreCase))
        {
            (var name, which) = TakeValue(after);
            var isOurs = name.ToUpperInvariant() is "DEFAULT" or "APPLECAT";
            var theme = SoundThemes.List(c.App.DataFolder).FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase) || t.Title.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (theme is null && !isOurs)
            {
                return await Problem(c, name.Length == 0 ? "-theme needs the name of a sound theme" : $"There is no sound theme {name}");
            }

            files = SoundThemes.FilesOf(c.App.DataFolder, theme?.Id ?? "", new Dictionary<SoundEvent, string>());
        }

        var wanted = which.Length == 0 || which.Equals("all", StringComparison.OrdinalIgnoreCase) ? Sounds.All
            : [.. Sounds.All.Where(s => s.File.Equals(which, StringComparison.OrdinalIgnoreCase) || s.Name.Equals(which, StringComparison.OrdinalIgnoreCase) || s.Group.Equals(which, StringComparison.OrdinalIgnoreCase))];
        if (wanted.IsEmpty)
        {
            return await Problem(c, $"There is no sound or group {which}. The groups are {Phrases.Join(Sounds.All.Select(s => s.Group).Distinct())}");
        }

        if (wanted is [var only])
        {
            c.App.Hear(only.Event, files);
            return true;
        }

        // Another one that begins, or stop, ends this one.
        var turn = c.App.SoundsToHear = Environment.TickCount64;
        c.App.Write(c.Conversation, [$"{Wording.Count(wanted.Length, "sound", "sounds")}. /soundtheme play stop ends it"]);
        _ = PlayAll(c.App, wanted, turn, files);
        return true;
    }

    private static async Task PlayAll(ChatApp app, IEnumerable<SoundInfo> sounds, long turn, IReadOnlyDictionary<SoundEvent, string>? files)
    {
        foreach (var sound in sounds)
        {
            await Task.Delay(_toPlay, app.Clock);
            if (app.SoundsToHear != turn)
            {
                return;
            }

            app.Announcer.Answer(sound.Name);
            await Task.Delay(_toName, app.Clock);
            if (app.SoundsToHear != turn)
            {
                return;
            }

            app.Hear(sound.Event, files);
        }
    }
}
