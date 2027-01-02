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
using System.Globalization;

namespace AppleCat.Core;

/// <summary>The commands that change settings: of the program, a network, a conversation and the keys.</summary>
public static partial class Commands
{
    private static IEnumerable<Command> SettingCommands() =>
    [
        new("set", "[NAME] [VALUE], or -add or -remove NAME ENTRY, or -default NAME, or -clear NAME, or [-default] -section [SECTION]", "Shows or changes a setting. Alone, or with part of a name, it lists them. -add and -remove change one entry of a list, -default puts one, or a whole section, back as it was at first, and -clear empties it or turns it off",
            c => SetOption(c, Options.All(c.App), c.App.Preferences, new Preferences(), () => Always(c.App.ApplyPreferences))),
        new("toggle", "NAME", "Turns a setting on or off", c =>
        {
            if (CommandCall.Words(c.Rest) is not [var name])
            {
                return Usage(c, "toggle");
            }

            var found = Options.Find([.. Options.Offered(c.App).Where(o => o.IsSwitch)], name);
            if (found.IsEmpty && NotHere(c, Options.All(c.App), name) is { } why)
            {
                return Problem(c, why);
            }

            if (found.Length != 1)
            {
                return Which(c, found);
            }

            if (OnlyUser(c, found[0], "/set", "toggle") is { } refused)
            {
                return Problem(c, refused);
            }

            if (found[0].Write(c.App.Preferences, "toggle") is { } wrong)
            {
                return Problem(c, wrong);
            }

            c.App.ApplyPreferences();
            return Answer(c, $"{found[0].Name}: {found[0].Read(c.App.Preferences)}");
        }),
        new("chanset", "[CHANNEL] [NAME] [VALUE], or [CHANNEL] -add or -remove NAME ENTRY, or [CHANNEL] -default or -clear NAME", "Shows or changes a setting of this buffer, also those that scripts and plugins have for each: " + string.Join(", ", Options.Here.Select(o => o.Name)), c =>
        {
            var (first, rest) = CommandCall.Split(c.Rest);
            var other = c.Network.Rules.IsChannel(first) ? c.Network.Find(first) : null;
            if (other is null && c.Network.Rules.IsChannel(first))
            {
                return Problem(c, $"{first} isn't open");
            }

            var where = other ?? c.Conversation;
            return SetOption(other is null ? c : c.With(rest), Options.For(where), where, null, () => Always(c.App.SaveSoon));
        }, "here"),
        new("import", "[-all, -list or -network NAME] [-connect or -noconnect] [-bouncer, -server, -apart or -without ADDRESS] FILE", "Adds the networks from the settings file of another IRC program, and connects to those that connected by themselves there. With -all, also those that nothing was changed in, and with -network, only that one. -connect connects to all of them, and -noconnect to none. -list only says which there are", Import),
        new("input", "TEXT", "Puts text in the message box, where the cursor is or at the end. For shortcuts and aliases", Input),
        new("bind", "[KEYS /COMMAND or ACTION], [ACTION KEYS], [-delete or -reset KEYS], [-reset -all], or [-list] [TEXT]", "Shows, makes, changes or removes keyboard shortcuts. Alone, it lists them, and with -list all that can have one", Bind),
    ];

    private static Task<bool> SoundProfileOf(CommandCall c)
    {
        var (what, name) = CommandCall.Split(c.Rest);
        name = name.Trim();
        var p = c.App.Preferences;
        switch (what.ToUpperInvariant())
        {
            case "":
                var now = SoundProfiles.Current(p);
                var all = SoundProfiles.List(p);
                foreach (var profile in all)
                {
                    Show(c, profile + (profile.Name == now.Name ? ", in use" : ""));
                }

                return Answer(c, Listed(c, Wording.Count(all.Length, "sound profile", "sound profiles")));
            case "SAVE" when name.Length > 0:
                if (SoundProfiles.WhyNot(p, name) is { } problem)
                {
                    return Problem(c, problem);
                }

                SoundProfiles.Save(p, name);
                c.App.ApplyPreferences();
                return Answer(c, $"Saved. {SoundProfiles.Current(p)}");
            case "RENAME" when SoundProfiles.Find(p, c.Rest.Trim()) is null:
                return RenameSoundProfile(c, name);
            case "REMOVE" or "SAVE" when name.Length == 0 && SoundProfiles.Find(p, c.Rest.Trim()) is null:
                return Usage(c, "soundprofile");
            case "REMOVE" when SoundProfiles.Find(p, name) is { IsOwn: false } builtIn:
                return Problem(c, $"{builtIn.Name} is AppleCat's own and can't be removed");
            case "REMOVE" when SoundProfiles.Find(p, name) is { IsOwn: true } gone:
                SoundProfiles.Rename(p, gone.Name, null);
                c.App.ApplyPreferences();
                return Answer(c, $"{gone.Name} removed. {SoundProfiles.Current(p).Name} is in use");
            default:
                if (SoundProfiles.Use(p, c.Rest.Trim()) is not { } found)
                {
                    return Problem(c, $"You have no sound profile {(what is "remove" ? name : c.Rest)}");
                }

                c.App.ApplyPreferences();
                return Answer(c, found + (p.PlaysSounds ? "" : ". Sounds are off"));
        }
    }

    /// <summary>The color themes, and those of the user.</summary>
    private static async Task<bool> ColorThemeOf(CommandCall c)
    {
        var (what, rest) = CommandCall.Split(c.Rest);
        var (folder, preferences) = (c.App.DataFolder, c.App.Preferences);
        try
        {
            if (ColorThemes.Find(folder, c.Rest.Trim()) is { } wanted)
            {
                return await Use(wanted, "Color theme: " + wanted.Name + (preferences.Colors.Count == 0 ? "" : ". The colors that you chose yourself stay. /set -default color.NAME puts one back, and /set accent theme the accent color"));
            }

            switch (what.ToUpperInvariant())
            {
                case "":
                    var all = ColorThemes.List(folder);
                    foreach (var theme in all)
                    {
                        Show(c, theme.Spoken + (theme.Name.Equals(preferences.ColorTheme?.Name, StringComparison.OrdinalIgnoreCase) ? ", in use" : ""));
                    }

                    return await Answer(c, Listed(c, Wording.Count(all.Length, "color theme", "color themes")));
                case "DEFAULT" when rest.Length == 0:
                    return await Use(null, "The usual colors");
                case "SHOW":
                    var isUsual = rest.Equals(ColorThemes.Usual, StringComparison.OrdinalIgnoreCase);
                    if (ColorThemes.Find(folder, rest) is not { } shown && rest.Length > 0 && !isUsual)
                    {
                        return await Problem(c, $"There is no color theme {rest}");
                    }

                    var look = preferences.Copy();
                    if (rest.Length > 0)
                    {
                        look.ColorTheme = ColorThemes.Find(folder, rest);
                        look.Colors.Clear();
                        look.FollowsSystemAccent = false;
                    }

                    c.App.Write(c.Conversation, [.. ColorThemeExample.Lines(look, c.App.IsSystemDark)]);
                    return await Answer(c, $"{(rest.Length == 0 ? "The colors you have" : look.ColorTheme?.Name ?? "The usual colors")}: {ColorThemeExample.Words(look, c.App.IsSystemDark)}");
                case "DAY" or "NIGHT" when Needs.WhyNot(c.App, "colortheme", what) is { } notHere:
                    return await Problem(c, notHere);
                case "DAY" or "NIGHT":
                    var isNight = what.Equals("night", StringComparison.OrdinalIgnoreCase);
                    var its = isNight ? preferences.NightColorTheme : preferences.DayColorTheme;
                    if (rest.Length > 0)
                    {
                        its = rest.Equals("off", StringComparison.OrdinalIgnoreCase) ? "" : rest.Equals(ColorThemes.Usual, StringComparison.OrdinalIgnoreCase) ? ColorThemes.Usual : ColorThemes.Find(folder, rest)?.Name;
                        if (its is null)
                        {
                            return await Problem(c, $"There is no color theme {rest}");
                        }

                        _ = isNight ? preferences.NightColorTheme = its : preferences.DayColorTheme = its;
                        c.App.ApplyPreferences();
                    }

                    return await Answer(c, $"While the system uses {(isNight ? "dark" : "light")} colors: {(its.Length == 0 ? "the color theme in use" : its == ColorThemes.Usual ? "the usual colors" : its)}");
                case "SAVE" or "ADD" or "EXPORT" or "REMOVE" when rest.Length == 0:
                    return await Usage(c, "colortheme");
                case "SAVE":
                    if (ColorThemes.WhyNot(rest) is { } wrong)
                    {
                        return await Problem(c, wrong);
                    }

                    ColorThemes.Save(folder, ColorThemes.Of(preferences, rest.Trim(), c.Network.Nick, WindowColors.Of(preferences, c.App.IsSystemDark).IsDark));
                    return await Answer(c, $"Your colors are saved as {rest.Trim()}. /colortheme export {rest.Trim()} makes a file to give to others");
                case "ADD":
                    var added = ColorThemes.Add(folder, Uploads.PathOf(rest.Trim('"')));
                    return await Use(added, "Color theme added: " + added.Name);
                case "EXPORT":
                    var at = rest.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? rest.LastIndexOf(" \"", StringComparison.Ordinal) is > 0 and var quote ? quote : rest.LastIndexOf(' ') : -1;
                    var name = (at < 0 ? rest : rest[..at]).Trim();
                    if (ColorThemes.Find(folder, name) is not { } given)
                    {
                        return await Problem(c, $"There is no color theme {name}");
                    }

                    var file = Uploads.PathOf(at < 0 ? Path.Combine(c.App.LogFolder, string.Concat(given.Name.Split(Path.GetInvalidFileNameChars())) + ".json") : rest[at..].Trim().Trim('"'));
                    if (File.Exists(file))
                    {
                        return await Problem(c, $"There is a file {file} already");
                    }

                    ColorThemes.Write(given, file);
                    return await Answer(c, $"The theme is in {file}. Others add it with /colortheme add");
                case "REMOVE" when ColorThemes.Find(folder, rest) is { } gone:
                    if (ColorThemes.IsOurs(gone.Name))
                    {
                        return await Problem(c, $"{gone.Name} comes with AppleCat and stays");
                    }

                    ColorThemes.Remove(folder, gone.Name);
                    return gone.Name == preferences.ColorTheme?.Name ? await Use(null, $"{gone.Name} removed. The usual colors") : await Answer(c, $"{gone.Name} removed");
                default:
                    return await Problem(c, $"There is no color theme {(what.Equals("remove", StringComparison.OrdinalIgnoreCase) ? rest : c.Rest)}");
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return await Problem(c, e.Message);
        }

        Task<bool> Use(ColorTheme? theme, string answer)
        {
            if (Needs.WhyNot(c.App, "colortheme", "day") is null)
            {
                ColorThemes.UseNow(preferences, theme, c.App.IsSystemDark);
            }
            else
            {
                ColorThemes.Use(preferences, theme);
            }

            c.App.ApplyPreferences();
            return Answer(c, answer);
        }
    }

    /// <summary>The colors for messages, each in itself, with its number.</summary>
    private static Task<bool> ColorsOf(CommandCall c)
    {
        var (first, rest) = CommandCall.Split(c.Rest);
        if (first.Equals("-reset", StringComparison.OrdinalIgnoreCase))
        {
            return ResetColors(c, rest);
        }

        if (c.Rest.Length > 0 && !IsAll(c.Rest))
        {
            return Usage(c, "colors");
        }

        var all = Enumerable.Range(0, IsAll(c.Rest) ? 99 : 16);
        c.App.Write(c.Conversation, [.. all.Select(n => $"{n}: \u0003{ColorNames.Code(n)}{ColorNames.All[n]}\u0003")]);
        return Yes;
    }

    private static Task<bool> SoundThemeOf(CommandCall c)
    {
        var (what, rest) = CommandCall.Split(c.Rest);
        var all = SoundThemes.List(c.App.DataFolder);
        SoundTheme? Named(string name) => all.FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase) || t.Title.Equals(name, StringComparison.OrdinalIgnoreCase));
        switch (what.ToUpperInvariant())
        {
            case "":
                foreach (var theme in all)
                {
                    Show(c, $"{theme.Title}: {Wording.Count(theme.Files.Count, "sound", "sounds")}{(theme.Id == c.App.Preferences.SoundTheme ? ", in use" : "")}{(theme.Description.Length > 0 ? ". " + theme.Description : "")}");
                }

                return Answer(c, all.IsEmpty ? "No sound themes, only AppleCat's own" : Listed(c, Wording.Count(all.Length, "sound theme", "sound themes")));
            case "DEFAULT" when rest.Length == 0:
                return Use("", "AppleCat's own sounds");
            case "NEW" or "CHECK" or "PACK" or "PLAY" when Named(c.Rest.Trim()) is null:
                return MakeSoundTheme(c, what.ToUpperInvariant(), rest);
            case "SAVE" when Named(c.Rest.Trim()) is null:
                return MakeSoundTheme(c, "SAVE", rest);
            case "ADD" when rest.Length > 0:
                try
                {
                    var added = SoundThemes.Add(c.App.DataFolder, Uploads.PathOf(rest.Trim('"')));
                    return Use(added.Id, $"{added.Title}, with {Wording.Count(added.Files.Count, "sound", "sounds")}");
                }
                catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    return Problem(c, "Not added: " + e.Message);
                }

            case "REMOVE" when Named(rest) is { } gone:
                try
                {
                    SoundThemes.Remove(c.App.DataFolder, gone);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    return Problem(c, "Not removed: " + e.Message);
                }

                return gone.Id == c.App.Preferences.SoundTheme ? Use("", $"{gone.Title} removed. AppleCat's own sounds") : Answer(c, $"{gone.Title} removed");
            default:
                return Named(c.Rest.Trim()) is { } wanted ? Use(wanted.Id, wanted.Title) : Problem(c, $"There is no sound theme {(what is "remove" ? rest : c.Rest)}");
        }

        Task<bool> Use(string id, string title)
        {
            c.App.Preferences.SoundTheme = id;
            c.App.ApplyPreferences();
            return Answer(c, $"Sound theme: {title}");
        }
    }

    private static (string? Wrong, string Note) Always(Action changed)
    {
        changed();
        return (null, "");
    }

    /// <param name="changed">Takes the change over. It gives why it can't, or null and what to say after the new value.</param>
    private static Task<bool> SetOption<T>(CommandCall c, ImmutableArray<NamedSetting<T>> options, T on, T? usual, Func<(string? Wrong, string Note)> changed) where T : class
    {
        var (name, value) = CommandCall.Split(c.Rest);
        if (usual is Preferences && SectionToReset(c.Rest) is { } reset)
        {
            return ResetSection(c, reset);
        }

        if (name.Equals("-section", StringComparison.OrdinalIgnoreCase))
        {
            options = Needs.In(c.App, options);
            var sections = usual is Preferences ? SettingSections.In(c.App) : [.. options.Select(o => o.Section).Where(s => s.Length > 0).Distinct()];
            var within = options.Where(o => o.Section.Length > 0 && o.Section.Equals(value, StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var option in within)
            {
                Show(c, $"{option.Name} = {Shown(option, on)}");
            }

            foreach (var section in value.Length == 0 ? sections : [])
            {
                Show(c, SettingSections.AboutOf(section) is { Length: > 0 } about ? $"{section}: {about}" : section);
            }

            return sections.Count == 0 ? Problem(c, "These settings have no sections")
                : within.Count > 0 ? Answer(c, Listed(c, Wording.Count(within.Count, "setting", "settings")))
                : value.Length == 0 ? Answer(c, Listed(c, Wording.Count(sections.Count, "section", "sections")))
                : Problem(c, NoSection(value));
        }

        if (name.ToUpperInvariant() is "-ADD" or "-REMOVE")
        {
            return ChangeEntries(c.With(value), options, on, name.Equals("-add", StringComparison.OrdinalIgnoreCase), changed);
        }

        if (name.Equals("-preset", StringComparison.OrdinalIgnoreCase))
        {
            return UsePreset(c.With(value), Needs.In(c.App, options), on, changed);
        }

        var isDefault = name.Equals("-default", StringComparison.OrdinalIgnoreCase);
        var isClearing = name.Equals("-clear", StringComparison.OrdinalIgnoreCase);
        if (isDefault || isClearing)
        {
            (name, value) = CommandCall.Split(value);
            if (name.Length == 0 || value.Length > 0)
            {
                return Problem(c, $"{(isDefault ? "-default" : "-clear")} needs the name of one setting");
            }
        }
        else
        {
            isDefault = value.TrimEnd().Equals("-default", StringComparison.OrdinalIgnoreCase);
            isClearing = value.TrimEnd().Equals("-clear", StringComparison.OrdinalIgnoreCase);
        }

        if (NotHere(c, options, name) is { } why)
        {
            return Problem(c, why);
        }

        options = Needs.In(c.App, options);
        var found = Options.Find(options, name);
        if (found.IsEmpty && on is Preferences { Unknown: { } newer } && newer.Keys.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            return Problem(c, $"{name} belongs to a newer version of AppleCat");
        }

        if (value.Length == 0 && !isDefault && !isClearing)
        {
            // Asked about, every setting with that in its name is of interest, not only the one called so.
            var all = options.Where(o => found.Contains(o) || o.Name.Contains(name, StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var option in all)
            {
                Show(c, $"{option.Name} = {Shown(option, on)}. {option.About}"
                    + (option.Choices.IsEmpty || option.IsSwitch ? "" : $" ({string.Join(", ", option.Choices)})"));
            }

            return all.Count switch
            {
                0 => Problem(c, $"There is no setting {name}"),
                1 => Answer(c, $"{all[0].Name}: {Shown(all[0], on)}"),
                _ => Answer(c, (found.Length == 1 && all.Count > c.App.Preferences.SpokenListLines ? $"{found[0].Name}: {Shown(found[0], on)}. " : "") + Listed(c, $"{all.Count} settings")),
            };
        }

        if (found.Length != 1)
        {
            return Which(c.With(name), found);
        }

        if (on is Preferences && found[0].Name == "density" && value.Equals("custom", StringComparison.OrdinalIgnoreCase))
        {
            return Problem(c, "For a custom density, change message_spacing, line_height or compact_window");
        }

        if (OnlyUser(c, found[0], on is NetworkConfig ? "/network set" : on is Conversation ? "/chanset" : "/set", isDefault || isClearing ? "off" : value) is { } refused)
        {
            return Problem(c, refused);
        }

        if (isDefault && on is Conversation where && found[0] is NamedSetting<Conversation> buffer)
        {
            return Finish(where.PutBack(buffer));
        }

        var wanted = isClearing ? found[0].TakesLevels ? "NONE" : found[0].IsSwitch ? "off" : ""
            : isDefault ? found[0].Usual ?? found[0].Read(usual!) : value;
        if (found[0].Name == "away_nick" && Variables.NamesIn(wanted.Replace("$N", "N", StringComparison.Ordinal))
            .FirstOrDefault(n => !c.App.HasVariable(n) && !Variables.All.Any(v => v.Name == n && !v.NeedsPlace)) is { } unknown)
        {
            return Problem(c, $"The away nick can't use ${unknown}");
        }

        if (found[0].Name == ChatApp.SecretStorageName && c.App.PasswordChoice is { } secrets)
        {
            return MovePasswordsAsync(secrets);
        }

        async Task<bool> MovePasswordsAsync(MovableSecrets its)
        {
            var place = Enum.GetValues<PasswordStorage>().Where(p => found[0].Choices.Contains(its.NameOf(p)) && its.NameOf(p).Equals(wanted.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            if (place.Count == 0)
            {
                return await Problem(c, $"{ChatApp.SecretStorageName} is {Phrases.Join(found[0].Choices, "or")}");
            }

            var (problem, said) = await c.App.KeepPasswordsInAsync(place[0]);
            return problem is null ? await Answer(c, said) : await Problem(c, problem);
        }

        if (found[0].Name == "background_picture" && c.App.Client is { } client
            && !(on is Conversation && wanted.ToUpperInvariant() is "NONE" or "DEFAULT") && Backdrop.PathOf(wanted) is { Length: > 0 } path)
        {
            return PictureAsync(client, path);
        }

        async Task<bool> PictureAsync(IClientActions reader, string file)
        {
            var before = found[0].Read(on);
            if ((Backdrop.WhyNot(wanted) ?? await reader.CheckBackgroundAsync(file)) is { } problem)
            {
                return await Problem(c, problem);
            }

            if (found[0].Read(on) != before || on is Conversation { IsClosed: true })
            {
                return await Problem(c, "The buffer or its picture changed while the file was being read");
            }

            return await Finish(found[0].Write(on, wanted));
        }

        return on is Preferences && found[0].Name is "history_days" or "event_days" or "history_size" or "log_days" ? KeepLessAsync() : Finish(found[0].Write(on, wanted));

        Task<bool> Finish(string? wrong)
        {
            if (wrong is not null)
            {
                return Problem(c, wrong);
            }

            var (whyNot, note) = changed();
            return whyNot is not null ? Problem(c, whyNot) : Answer(c, $"{found[0].Name}: {Shown(found[0], on)}{note}{(found[0].Note?.Invoke(on) is { } more ? ". " + more : "")}");
        }

        // What is too old then is deleted at once, and one digit too few would be enough.
        async Task<bool> KeepLessAsync()
        {
            const string Yes = " -yes";
            var isSure = wanted.EndsWith(Yes, StringComparison.OrdinalIgnoreCase);
            var text = isSure ? wanted[..^Yes.Length].Trim() : wanted;
            if (found[0].Write((T)(object)new Preferences(), text) is { } wrong)
            {
                return await Problem(c, wrong);
            }

            if (int.TryParse(text, out var value) && await c.App.ChooseLimitAsync(found[0].Name, value, isSure) is { } problem)
            {
                return await Problem(c, problem);
            }

            return await Finish(found[0].Write(on, text));
        }
    }

    /// <summary>Lists the texts that a script or plugin offers for a setting, or takes one of them, by its number or name.</summary>
    private static async Task<bool> UsePreset<T>(CommandCall c, ImmutableArray<NamedSetting<T>> options, T on, Func<(string? Wrong, string Note)> changed) where T : class
    {
        var (name, which) = CommandCall.Split(c.Rest);
        var with = options.Where(o => o.Owner is { Setting.Presets.IsEmpty: false }).ToImmutableArray();
        if (name.Length == 0)
        {
            with.ToList().ForEach(o => Show(c, $"{o.Name}: {o.About}"));
            return await (with.IsEmpty ? Problem(c, "No setting has texts to choose from here. Those of plugins and scripts can") : Answer(c, Listed(c, Wording.Count(with.Length, "setting", "settings"))));
        }

        if (Options.Find(with, name) is not [{ Owner: { } owner } option])
        {
            return await (Options.Find(options, name).Length > 0 ? Problem(c, $"{name} has no texts to choose from") : Problem(c, $"There is no setting {name} with texts to choose from. -preset alone lists those there are"));
        }

        var presets = owner.Setting.Presets;
        if (which.Length == 0)
        {
            var now = option.Read(on);
            foreach (var (index, preset) in presets.Index())
            {
                await c.App.Extensions.PrepareAsync(preset.Value, owner.Extension.VariableSpace);
                var says = owner.Setting.HasVariables ? owner.Extension.Fill(preset.Value, c.Conversation).Trim() : "";
                Show(c, $"{index + 1}. {preset.Name}{(preset.Value == now ? ", in use" : "")}: {(says.Length > 0 ? says : preset.Value)}");
            }

            return await Answer(c, Listed(c, Wording.Count(presets.Length, "text", "texts")));
        }

        var found = NumberIn(which) is { } number ? [.. presets.Skip(number - 1).Take(1)]
            : presets.Where(p => p.Name.Equals(which, StringComparison.OrdinalIgnoreCase)).ToList() is { Count: > 0 } same ? same
            : presets.Where(p => p.Name.StartsWith(which, StringComparison.OrdinalIgnoreCase)).ToList();
        if (found.Count != 1)
        {
            return await Problem(c, found.Count == 0 ? $"{option.Name} has no {which}. It has 1 to {presets.Length}" : $"That could be {Wording.And([.. found.Select(f => f.Name)])}");
        }

        var (wrong, note) = option.Write(on, found[0].Value) is { } refused ? (refused, "") : changed();
        return await (wrong is not null ? Problem(c, wrong) : Answer(c, $"{option.Name} is {found[0].Name} now{note}: {found[0].Value}"));
    }

    private static string NoSection(string name) => $"There is no section {name}. /set -section lists them";

    /// <summary>The section in "-default -section NAME", in either order, or null.</summary>
    private static string? SectionToReset(string typed)
    {
        var words = CommandCall.Words(typed);
        int Of(string option) => Array.FindIndex(words, w => w.Equals(option, StringComparison.OrdinalIgnoreCase));
        return Of("-default") >= 0 && Of("-section") >= 0
            ? string.Join(' ', words.Where(w => !w.Equals("-default", StringComparison.OrdinalIgnoreCase) && !w.Equals("-section", StringComparison.OrdinalIgnoreCase))) : null;
    }

    /// <summary>Why a script can't change a setting, with how the user does it, or null when it can or it is the user who does.</summary>
    private static string? OnlyUser<T>(CommandCall c, NamedSetting<T> option, string command, string value) => c.App.IsScriptActing ? OnlyUser(option, command, value) : null;

    internal static string? OnlyUser<T>(NamedSetting<T> option, string command, string value) => !option.IsForUser ? null
        : option.IsSwitch ? value.Equals("off", StringComparison.OrdinalIgnoreCase) ? $"Only the user can turn this off: {command} {option.Name} off" : $"Only the user can turn this on: {command} {option.Name} on"
        : $"Only the user can change this: {command} {option.Name} {value}";

    private static Task<bool> ResetSection(CommandCall c, string name)
    {
        var section = Options.Offered(c.App).Select(o => o.Section).FirstOrDefault(s => s.Length > 0 && s.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (section is null)
        {
            return Problem(c, name.Length == 0 ? "Which section? /set -section lists them" : NoSection(name));
        }

        if (c.App.IsScriptActing && Options.Offered(c.App).Any(o => o.Section == section && o.IsForUser))
        {
            return Problem(c, $"Only the user can put this section back, since it is about encrypted messages: /set -default -section {section}");
        }

        var changed = SettingSections.Reset(c.App, c.App.Preferences, section);
        if (!changed.IsEmpty)
        {
            c.App.ApplyPreferences();
        }

        foreach (var setting in changed)
        {
            Show(c, $"{setting.Name} = {Shown(setting, c.App.Preferences)}");
        }

        return Answer(c, changed.IsEmpty ? $"Everything in {section} is as it came" : $"{Wording.Count(changed.Length, "setting", "settings")} in {section} put back{(changed.Length > c.App.Preferences.SpokenListLines ? "" : ": " + string.Join(", ", changed.Select(s => s.Name)))}");
    }

    /// <summary>What to say about a setting that this program doesn't have, when it was typed in full.</summary>
    private static string? NotHere<T>(CommandCall c, ImmutableArray<NamedSetting<T>> options, string name) =>
        options.FirstOrDefault(o => o.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } setting ? Needs.WhyNot(c.App, setting.Name) : null;

    internal static string Shown<T>(NamedSetting<T> option, T on) => option.Read(on) is not { Length: > 0 } value ? "nothing"
        : option.Name == "commands" ? ShownCommand(value) : value;

    private static Task<bool> Which<T>(CommandCall c, ImmutableArray<NamedSetting<T>> found) => Problem(c, found.IsEmpty
        ? $"There is no setting {CommandCall.Split(c.Rest).First}"
        : $"Which one: {string.Join(", ", found.Take(10).Select(o => o.Name))}{(found.Length > 10 ? " and more" : "")}?");

    private static bool IsNetwork(ChatApp app, string name) => app.Networks.Any(n => n.Title.StartsWith(name, StringComparison.OrdinalIgnoreCase));

    private static Task<bool> Input(CommandCall c)
    {
        if (c.App.Client is not { } client)
        {
            return Problem(c, "There is no message box here");
        }

        if (c.Rest.Length == 0)
        {
            return Usage(c, "input");
        }

        client.Insert(c.Rest);
        return Task.FromResult(true);
    }

    /// <summary>The shortcut that a text starts with, which can have spaces as in Ctrl+K, C, and what comes after it.</summary>
    private static (string Keys, string After)? KeysIn(IClientActions client, string text)
    {
        var words = CommandCall.Words(text);
        // A saved Delete takes two words on the Mac, Forward Delete.
        for (var count = Math.Min(words.Length, Needs.IsMac() ? 12 : 6); count > 0; count--)
        {
            if (client.KeyOf(string.Join(' ', words[..count])) is { } keys)
            {
                // Read only the shortcut as words. Spaces in a command belong to it.
                for (var i = 0; i < count; i++)
                {
                    text = CommandCall.Split(text).After;
                }

                return (keys, text);
            }
        }

        return null;
    }

    private static string ShownKeys(string keys) => Needs.IsMac() ? Shortcuts.OnMac(keys) : keys;

    /// <summary>-delete and -reset. Null for -list with a text, which is as without it.</summary>
    private static Task<bool>? BindOption(CommandCall c, IClientActions client, string option, string text)
    {
        if (option.Equals("-list", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var isDelete = option.Equals("-delete", StringComparison.OrdinalIgnoreCase);
        if (!isDelete && CommandCall.Split(text) is var (word, after) && word.Equals("-all", StringComparison.OrdinalIgnoreCase))
        {
            return ResetShortcuts(c, client, after);
        }

        if (text.Length == 0)
        {
            return Usage(c, "bind");
        }

        if (client.Actions.FirstOrDefault(a => a.Name.Equals(text, StringComparison.OrdinalIgnoreCase)) is { } named)
        {
            return Bind(c.With($"{named.Name} {(isDelete ? "none" : "default")}"));
        }

        if (KeysIn(client, text) is not ({ } keys, ""))
        {
            return Problem(c, $"{text} isn't a shortcut or an action");
        }

        var hadCommand = Shortcuts.CommandsFor(c.App.Preferences, c.App.Kind).ContainsKey(keys);
        if (hadCommand)
        {
            client.BindCommand(keys, null);
        }

        if (isDelete)
        {
            var had = client.ActionWith(keys);
            return had is null ? hadCommand ? Answer(c, $"{ShownKeys(keys)}: no command") : Problem(c, $"{ShownKeys(keys)} has no shortcut")
                : client.Bind(had.Name, "") is { } wrong ? Problem(c, wrong) : Answer(c, $"{had.Name}: no shortcut");
        }

        return client.ResetKeys(keys) is { } usual ? Answer(c, $"{usual.Name}: {usual.Keys}") : Answer(c, $"{ShownKeys(keys)}: nothing, as usual");
    }

    /// <summary>What keys do, or another command or action for them.</summary>
    private static Task<bool> BindKeys(CommandCall c, IClientActions client, string keys, string what)
    {
        var commands = Shortcuts.CommandsFor(c.App.Preferences, c.App.Kind);
        var had = client.ActionWith(keys);
        var before = had?.Name ?? (commands.TryGetValue(keys, out var old) ? ShownCommand(old) : null);
        if (what.Length == 0)
        {
            var longer = commands.Where(k => Shortcuts.IsStart(keys, k.Key)).ToList();
            longer.ForEach(k => Show(c, $"{ShownKeys(k.Key)}: {ShownCommand(k.Value)}"));
            return before is null && longer.Count > 0 ? Answer(c, Listed(c, Wording.Count(longer.Count, "shortcut", "shortcuts")))
                : Answer(c, $"{ShownKeys(keys)}: {before ?? "nothing"}");
        }

        if (what.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            return BindOption(c, client, "-delete", ShownKeys(keys))!;
        }

        if (!what.StartsWith('/'))
        {
            var word = CommandCall.Split(what).First;
            if (client.Actions.FirstOrDefault(a => a.Name.Equals(word, StringComparison.OrdinalIgnoreCase)) is not { } action)
            {
                return Problem(c, $"There is no action {word}. A command starts with a slash. /bind -list lists the actions");
            }

            if (action.Keys == ShownKeys(keys))
            {
                return Answer(c, $"{ShownKeys(keys)}: {action.Name}");
            }

            // Its first keys are in the menu. Any more are kept as those of a command, which every action is.
            if (action.Keys.Length == 0 && !keys.Contains(", ", StringComparison.Ordinal))
            {
                if (client.Bind(action.Name, keys) is { } problem)
                {
                    return Problem(c, problem);
                }

                // A reserved shortcut can still have a command from before it was reserved.
                client.BindCommand(keys, null);
                return Answer(c, Bound(action.Name));
            }

            what = "/" + action.Name;
        }

        return client.BindCommand(keys, what) is { } wrong ? Problem(c, wrong) : Answer(c, Bound(ShownCommand(what)));

        string Bound(string to) => WithKeyUse(client, keys, before is null || before == to ? $"{ShownKeys(keys)}: {to}" : $"{ShownKeys(keys)}: {to}, no longer {before}");
    }

    private static string WithKeyUse(IClientActions client, string keys, string answer) =>
        client.UsualKeyUse(keys) is { Length: > 0 } use ? $"{answer}. {use}" : answer;

    private static Task<bool> Bind(CommandCall c)
    {
        if (c.App.Client is not { } client)
        {
            return Problem(c, "There are no shortcuts to change here");
        }

        var (name, keys) = CommandCall.Split(c.Rest);
        var ofCommands = Shortcuts.CommandsFor(c.App.Preferences, c.App.Kind);
        if (name.ToUpperInvariant() is "-DELETE" or "-RESET" or "-LIST" && BindOption(c, client, name, keys) is { } done)
        {
            return done;
        }

        var isList = name.Equals("-list", StringComparison.OrdinalIgnoreCase);
        if (isList)
        {
            (name, keys) = (keys, "");
        }
        else if (!client.Actions.Any(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) && KeysIn(client, c.Rest) is var (shortcut, rest))
        {
            return BindKeys(c, client, shortcut, rest);
        }

        if (keys.StartsWith('/') || (keys.Equals("none", StringComparison.OrdinalIgnoreCase) && ofCommands.Keys.Any(k => k.Equals(name, StringComparison.OrdinalIgnoreCase))))
        {
            var command = keys.StartsWith('/') ? keys : null;
            return client.BindCommand(name, command) is { } problem ? Problem(c, problem)
                : Answer(c, command is null ? $"{name}: no command" : WithKeyUse(client, name, $"{name}: {ShownCommand(command)}"));
        }

        if (client.Actions.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is not { } action)
        {
            var found = client.Actions.Where(a => a.Name.Contains(name, StringComparison.OrdinalIgnoreCase)
                || (name.Length > 0 && a.About.Contains(name, StringComparison.OrdinalIgnoreCase)))
                .Where(a => a.Keys.Length > 0 || isList || name.Length > 0).ToList();
            var commands = ofCommands.Where(k => name.Length == 0 || ShownKeys(k.Key).Contains(name, StringComparison.OrdinalIgnoreCase) || k.Value.Contains(name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (name.Length + keys.Length > 0 && (found.Count + commands.Count == 0 || keys.Length > 0))
            {
                return Problem(c, $"There is nothing called {name} to give a shortcut");
            }

            foreach (var one in found)
            {
                Show(c, $"{one.Name}: {(one.Keys.Length > 0 ? one.Keys : "no shortcut")}. {one.About}");
            }

            foreach (var (chord, command) in commands)
            {
                Show(c, $"{ShownKeys(chord)}: {ShownCommand(command)}");
            }

            return Answer(c, Listed(c, Wording.Count(found.Count + commands.Count, "shortcut", "shortcuts")));
        }

        if (keys.Length > 0)
        {
            var before = client.Actions;
            var wrong = client.Bind(action.Name, keys.ToUpperInvariant() switch { "NONE" => "", "DEFAULT" => null, _ => keys });
            if (wrong is not null)
            {
                return Problem(c, wrong);
            }

            action = client.Actions.First(a => a.Name == action.Name);
            if (action.Keys.Length > 0 && before.FirstOrDefault(a => a.Keys == action.Keys && a.Name != action.Name) is { } other)
            {
                return Answer(c, WithKeyUse(client, action.Keys, $"{action.Keys} moved from {other.Name} to {action.Name}"));
            }
        }

        var answer = $"{action.Name}: {(action.Keys.Length > 0 ? action.Keys : "no shortcut")}";
        return Answer(c, keys.Length > 0 && action.Keys.Length > 0 ? WithKeyUse(client, action.Keys, answer) : answer);
    }
}
