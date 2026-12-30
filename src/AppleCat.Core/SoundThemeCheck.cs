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

using System.Buffers.Binary;
using System.Globalization;
using AppleCat.Core.Extensions;

namespace AppleCat.Core;

/// <summary>What a folder of sounds is like, for whoever makes a sound theme of it.</summary>
public static class SoundThemeCheck
{
    /// <summary>What there is to say about a folder: how much it has, and what to mend.</summary>
    public static IReadOnlyList<string> Of(string folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        List<string> found = [];
        var about = Path.Combine(folder, SoundThemes.About);
        if (!File.Exists(about))
        {
            found.Add("It has no theme.txt. /soundtheme new makes one");
        }
        else if (SoundThemes.Read(File.ReadAllText(about)) is null)
        {
            found.Add("Its theme.txt needs a line that starts with Name: and one with Author:");
        }

        var known = new Dictionary<SoundEvent, string>();
        var levels = new List<(string Name, double Level)>();
        foreach (var file in Directory.EnumerateFiles(folder).Order(StringComparer.OrdinalIgnoreCase))
        {
            var (name, ending) = (Path.GetFileNameWithoutExtension(file), Path.GetExtension(file));
            if (!OwnSounds.IsSound(file))
            {
                if (SoundThemes.EventOf(file) is not null && ending.Length > 0)
                {
                    found.Add($"{name}{ending} is left out. {Phrases.Join(OwnSounds.Kinds)} files play on every system");
                }

                continue;
            }

            if (SoundThemes.EventOf(file) is not { } sound)
            {
                var near = Sounds.All.Select(s => s.File).MinBy(f => ExtensionCheck.Distance(f, name))!;
                found.Add($"{name}{ending} isn't the name of an event, so it is left out{(ExtensionCheck.Distance(near, name) <= 3 ? $". Did you mean {near}?" : "")}");
                continue;
            }

            if (!known.TryAdd(sound, file))
            {
                found.Add($"{name} is there twice, as {Path.GetExtension(known[sound])} and as {ending}");
                continue;
            }

            if (new FileInfo(file).Length > SoundThemes.MostOfSound)
            {
                found.Add($"{name} is larger than {Phrases.Size(SoundThemes.MostOfSound)}, so it is left out");
            }
            else if (ending.Equals(".wav", StringComparison.OrdinalIgnoreCase))
            {
                if (Measure(File.ReadAllBytes(file)) is not { } its)
                {
                    found.Add($"{name} can't be read as a wav file of plain samples, so its length and loudness aren't known");
                    continue;
                }

                if (its.Length > TimeSpan.FromSeconds(3) && sound is not SoundEvent.Connected and not SoundEvent.Disconnected)
                {
                    found.Add($"{name} is {Seconds(its.Length)} long. The next one can come while it still plays");
                }

                if (its.IsSilent)
                {
                    found.Add($"{name} is silent");
                    continue;
                }

                if (its.SilenceBefore > TimeSpan.FromMilliseconds(80))
                {
                    found.Add($"{name} begins with {Seconds(its.SilenceBefore)} of silence, so it is heard late");
                }

                levels.Add((name, its.Level));
            }
        }

        if (levels.Count >= 3)
        {
            var usual = levels.Select(l => l.Level).Order().ElementAt(levels.Count / 2);
            foreach (var (name, level) in levels.Where(l => Math.Abs(l.Level - usual) >= 10))
            {
                found.Add($"{name} is much {(level < usual ? "quieter" : "louder")} than most of them, by {Math.Abs(level - usual).ToString("0", CultureInfo.InvariantCulture)} decibels");
            }
        }

        var missing = Sounds.All.Where(s => !known.ContainsKey(s.Event)).Select(s => s.File).ToList();
        return
        [
            $"{Wording.Count(known.Count, "sound", "sounds")} of {Sounds.All.Length}",
            .. found,
            .. missing.Count > 0 ? [$"AppleCat's own sounds stay for {string.Join(", ", missing)}"] : Array.Empty<string>(),
        ];
    }

    private static string Seconds(TimeSpan time) => time.TotalSeconds.ToString("0.0#", CultureInfo.InvariantCulture) + " seconds";

    /// <summary>The length of a wav file, its loudness in decibels, and how long it is silent first. Null when it has no plain samples.</summary>
    internal static (TimeSpan Length, double Level, TimeSpan SilenceBefore, bool IsSilent)? Measure(ReadOnlySpan<byte> file)
    {
        if (file.Length < 12 || !file[..4].SequenceEqual("RIFF"u8) || !file[8..12].SequenceEqual("WAVE"u8))
        {
            return null;
        }

        var (kind, channels, rate, bits) = (0, 0, 0, 0);
        for (var at = 12; at + 8 <= file.Length;)
        {
            var name = file.Slice(at, 4);
            long size = BinaryPrimitives.ReadUInt32LittleEndian(file[(at + 4)..]);
            var body = file[(at + 8)..];
            body = body[..(int)Math.Min(size, body.Length)];
            if (name.SequenceEqual("fmt "u8) && body.Length >= 16)
            {
                (kind, channels) = (BinaryPrimitives.ReadUInt16LittleEndian(body), BinaryPrimitives.ReadUInt16LittleEndian(body[2..]));
                (rate, bits) = (BinaryPrimitives.ReadInt32LittleEndian(body[4..]), BinaryPrimitives.ReadUInt16LittleEndian(body[14..]));

                // The newer form says further on which kind it is.
                kind = kind == 0xFFFE && body.Length >= 26 ? BinaryPrimitives.ReadUInt16LittleEndian(body[24..]) : kind;
            }
            else if (name.SequenceEqual("data"u8))
            {
                return (kind, bits) is not ((1, 8 or 16 or 24 or 32) or (3, 32)) || channels is < 1 or > 32 || rate < 1 ? null : Of(body, kind, channels, rate, bits / 8);
            }

            var next = at + 8 + size + (size & 1);
            if (next > file.Length)
            {
                break;
            }

            at = (int)next;
        }

        return null;

        static (TimeSpan, double, TimeSpan, bool)? Of(ReadOnlySpan<byte> samples, int kind, int channels, int rate, int bytes)
        {
            var (count, sum, first) = (samples.Length / bytes, 0d, -1);
            for (var i = 0; i < count; i++)
            {
                var one = samples.Slice(i * bytes, bytes);
                var value = (kind, bytes) switch
                {
                    (3, _) => BinaryPrimitives.ReadSingleLittleEndian(one),
                    (_, 1) => (one[0] - 128) / 128d,
                    (_, 2) => BinaryPrimitives.ReadInt16LittleEndian(one) / 32768d,
                    (_, 3) => ((one[0] << 8 | one[1] << 16 | one[2] << 24) >> 8) / 8388608d,
                    _ => BinaryPrimitives.ReadInt32LittleEndian(one) / 2147483648d,
                };
                sum += value * value;

                // About 46 decibels below the loudest there is.
                if (first < 0 && Math.Abs(value) > 0.005)
                {
                    first = i;
                }
            }

            var frames = count / channels;
            return (TimeSpan.FromSeconds((double)frames / rate), 10 * Math.Log10(Math.Max(sum / Math.Max(count, 1), 1e-12)),
                TimeSpan.FromSeconds((double)Math.Max(first, 0) / channels / rate), first < 0);
        }
    }
}
