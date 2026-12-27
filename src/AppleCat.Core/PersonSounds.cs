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

/// <summary>Sounds for messages of certain people, so that they can be told by ear: one of AppleCat's own by name, or a file.</summary>
public static class PersonSounds
{
    /// <summary>The files that can be chosen for one.</summary>
    internal static readonly string[] Kinds = ["wav", "mp3", "ogg", "flac", "m4a"];

    /// <summary>One of AppleCat's sounds by its name or that of its file, such as "private", or null.</summary>
    internal static SoundEvent? Named(string sound) =>
        Sounds.All.Where(s => s.File.Equals(sound, StringComparison.OrdinalIgnoreCase) || s.Name.Equals(sound, StringComparison.OrdinalIgnoreCase)).Select(s => (SoundEvent?)s.Event).FirstOrDefault();

    /// <summary>Why it can't be used, or null.</summary>
    public static string? WhyNot(string sound) => Named(sound) is not null || File.Exists(sound) ? null : $"There is no sound or file called {sound}";

    /// <summary>"ann = private" on each line.</summary>
    public static string Write(IReadOnlyDictionary<string, string> sounds, string between)
    {
        ArgumentNullException.ThrowIfNull(sounds);
        return string.Join(between, sounds.OrderBy(s => s.Key, StringComparer.CurrentCultureIgnoreCase).Select(s => $"{s.Key} = {s.Value}"));
    }

    /// <summary>Reads what <see cref="Write"/> gives, or says what is wrong with it.</summary>
    public static string? Read(string text, out Dictionary<string, string> sounds)
    {
        ArgumentNullException.ThrowIfNull(text);
        sounds = new(StringComparer.OrdinalIgnoreCase);
        foreach (var part in text.Split([';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part.Split('=', 2, StringSplitOptions.TrimEntries) is not [{ Length: > 0 } nick, { Length: > 0 } sound])
            {
                return $"{part} isn't a nick, a = and a sound";
            }

            if (WhyNot(sound) is { } wrong)
            {
                return wrong;
            }

            sounds[nick] = sound;
        }

        return null;
    }
}
