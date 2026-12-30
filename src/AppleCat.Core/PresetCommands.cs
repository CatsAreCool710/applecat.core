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

namespace AppleCat.Core;

/// <summary>What the settings do with one button: presets of formats, a sound theme from your own sounds, and putting all colors or shortcuts back.</summary>
public static partial class Commands
{
    private static readonly ImmutableDictionary<string, bool> ThemeOptions = ImmutableDictionary<string, bool>.Empty.Add("author", true);

    /// <summary>The formats that have presets, by what to type for them.</summary>
    private static readonly ImmutableArray<(string Name, string About, FormatSet Set, Func<Preferences, SpeechFormats> Read, Action<Preferences, SpeechFormats> Write)> FormatKinds =
    [
        ("speech", "What is spoken", SpeechFormats.Speech, p => p.SpeechFormats, (p, v) => p.SpeechFormats = v),
        ("messages", "What messages look like", SpeechFormats.List, p => p.ListFormats, (p, v) => (p.ListFormats, p.Layout) = (v, MessageLayout.Custom)),
        ("reading", "How the message list reads", SpeechFormats.Reading, p => p.ReadFormats, (p, v) => p.ReadFormats = v),
    ];

    internal static IEnumerable<string> FormatNames => FormatKinds.Select(k => k.Name);

    internal static IEnumerable<string> PresetsOf(string kind) =>
        FormatKinds.FirstOrDefault(k => k.Name.Equals(kind, StringComparison.OrdinalIgnoreCase)).Set?.Presets.Select(p => p.Name) ?? [];

    private static ImmutableArray<Command> PresetCommands() =>
    [
        new("format", "[list, or speech, messages or reading [PRESET] [-yes]]",
            "Shows how messages are put into words when they are spoken, shown and read, or chooses one of the presets, by its number or the start of its name", FormatOf),
    ];

    private static Task<bool> FormatOf(CommandCall c)
    {
        var p = c.App.Preferences;
        string InUse(FormatSet set, SpeechFormats formats) =>
            p.Layout != MessageLayout.Custom && set == SpeechFormats.List ? $"the {Options.NameOf(p.Layout)} layout" : SpeechFormats.PresetOf(set, formats)?.Name ?? "your own";
        var (word, rest) = CommandCall.Split(c.Rest);
        if (word.Length == 0 || word.Equals("list", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var (name, about, set, read, _) in FormatKinds)
            {
                Show(c, $"{about}, /format {name}: {InUse(set, read(p))}");
                foreach (var (index, preset) in word.Length == 0 ? [] : set.Presets.Index())
                {
                    Show(c, $"{index + 1}. {preset.Name}");
                }
            }

            return Answer(c, word.Length == 0 ? "/format list has the presets" : "Type /format, one of these three, and a number");
        }

        if (FormatKinds.FirstOrDefault(k => k.Name.Equals(word, StringComparison.OrdinalIgnoreCase)) is not { Set: { } wanted } kind)
        {
            return Usage(c, "format");
        }

        var isSure = TakeYes(ref rest);
        var now = kind.Read(p);
        if (rest.Length == 0)
        {
            foreach (var (index, preset) in wanted.Presets.Index())
            {
                Show(c, $"{index + 1}. {preset.Name}");
            }

            return Answer(c, $"In use: {InUse(wanted, now)}");
        }

        rest = rest.Trim('"');
        var found = NumberIn(rest) is { } number ? wanted.Presets.Skip(number - 1).Take(1).ToList()
            : [.. wanted.Presets.Where(f => f.Name.StartsWith(rest, StringComparison.OrdinalIgnoreCase))];
        if (found.Count != 1)
        {
            return Problem(c, found.Count == 0 ? $"There is no preset {rest}. /format {kind.Name} lists them" : $"{rest} can be {Phrases.Join(found.Select(f => f.Name))}");
        }

        if (!isSure && SpeechFormats.PresetOf(wanted, now) is null)
        {
            return Problem(c, $"That takes the place of the formats that you wrote yourself. To do it, type /format {kind.Name} {rest} -yes");
        }

        kind.Write(p, found[0].Formats.Copy());
        c.App.ApplyPreferences();
        return Answer(c, $"{kind.About}: {found[0].Name}");
    }

    /// <summary>Takes -yes out of what was typed, wherever it is, and tells whether it was there.</summary>
    private static bool TakeYes(ref string text)
    {
        var words = text.Split(' ');
        var left = words.Where(w => !w.Equals("-yes", StringComparison.OrdinalIgnoreCase)).ToList();
        text = string.Join(' ', left).Trim();
        return left.Count < words.Length;
    }

    private static Task<bool> ResetColors(CommandCall c, string rest)
    {
        var p = c.App.Preferences;
        var isSure = TakeYes(ref rest);
        if (rest.Length > 0)
        {
            return Usage(c, "colors");
        }

        if (!isSure && p.Colors.Count > 0)
        {
            return Answer(c, $"{Wording.Count(p.Colors.Count, "color", "colors")} that you chose would be the usual again. To do it, type /colors -reset -yes");
        }

        p.Colors.Clear();
        c.App.ApplyPreferences();
        return Answer(c, ChatColors.WhichAreAll(p));
    }

    private static Task<bool> ResetShortcuts(CommandCall c, IClientActions client, string rest)
    {
        var isSure = TakeYes(ref rest);
        if (rest.Length > 0)
        {
            return Usage(c, "bind");
        }

        var p = c.App.Preferences;
        var own = new Dictionary<string, string>(p.Keys);
        var before = client.Actions;
        var prefix = c.App.Kind == ClientKind.Cli ? Shortcuts.TerminalPrefix : "";
        foreach (var action in before)
        {
            p.Keys.Remove(prefix + action.Name);
        }

        // Look at the usual keys again before keeping a command's first key free.
        c.App.ApplyPreferences();
        foreach (var keys in Shortcuts.CommandsFor(p, c.App.Kind).Keys)
        {
            if (client.ActionWith(Shortcuts.Split(keys)[0]) is { } taken)
            {
                p.Keys[prefix + taken.Name] = "";
            }
        }

        c.App.ApplyPreferences();
        var count = before.Join(client.Actions, a => a.Name, a => a.Name, (old, now) => old.Keys != now.Keys).Count(isOther => isOther);
        if (!isSure)
        {
            p.Keys = own;
            c.App.ApplyPreferences();
        }

        if (count > 0 && !isSure)
        {
            return Answer(c, $"{Wording.Count(count, "shortcut", "shortcuts")} that you changed would be the usual again. Those of commands stay. To do it, type /bind -reset -all -yes");
        }

        return Answer(c, count == 0 ? "All shortcuts are the usual ones" : $"{Wording.Count(count, "shortcut is", "shortcuts are")} the usual again");
    }

    private static Task<bool> RenameSoundProfile(CommandCall c, string typed)
    {
        // Its name can have spaces without quotes, as long as it is one of them.
        var p = c.App.Preferences;
        var (old, name) = TakeValue(typed);
        if (!typed.TrimStart().StartsWith('"')
            && p.OwnSoundProfiles.Keys.Where(k => typed.StartsWith(k + " ", StringComparison.OrdinalIgnoreCase)).MaxBy(k => k.Length) is { } known)
        {
            (old, name) = (known, typed[known.Length..]);
        }

        name = name.Trim().Trim('"');
        if (name.Length == 0)
        {
            return Usage(c, "soundprofile");
        }

        if (SoundProfiles.Find(p, old) is not { IsOwn: true } own)
        {
            return Problem(c, SoundProfiles.Find(p, old) is null ? $"You have no sound profile {old}" : "Only your own profiles can be renamed");
        }

        if (SoundProfiles.WhyNot(p, name, own.Name) is { } problem)
        {
            return Problem(c, problem);
        }

        SoundProfiles.Rename(p, own.Name, name);
        c.App.ApplyPreferences();
        return Answer(c, $"{own.Name} renamed to {name}");
    }

    /// <summary>Makes a theme from the sounds that are in use now.</summary>
    private static async Task<bool> SaveSoundTheme(CommandCall c, string typed)
    {
        var read = CommandOptions.Read(typed, ThemeOptions);
        if (read.Problem is { } wrong)
        {
            return await Problem(c, wrong);
        }

        var words = read.Words;
        var file = words.Count > 1 && words[^1].EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? words[^1] : "";
        var name = string.Join(' ', file.Length > 0 ? words.SkipLast(1) : words);
        if (name.Length is 0 or > SoundThemes.LongestName)
        {
            return name.Length == 0 ? await Usage(c, "soundtheme") : await Problem(c, $"Type a name of up to {SoundThemes.LongestName} characters");
        }

        var p = c.App.Preferences;
        var files = SoundThemes.FilesOf(c.App.DataFolder, p.SoundTheme, p.SoundFiles);
        if (files.Count == 0)
        {
            return await Problem(c, "All sounds are AppleCat's own. Choose your own files first, such as with /set sound_file.mention");
        }

        var path = Path.GetFullPath(file.Length > 0 ? Uploads.PathOf(file) : Path.Combine(c.App.LogFolder, string.Concat(name.Split(Path.GetInvalidFileNameChars())) + ".zip"));
        if (File.Exists(path))
        {
            return await Problem(c, $"There is a file {path} already");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        SoundThemes.Make(path, name, read["author"] is { Length: > 0 } author ? author : c.Network.Nick, "", files);
        return await Answer(c, $"The theme is in {path}, with {Wording.Count(files.Count, "sound", "sounds")}. Others add it with /soundtheme add");
    }
}
