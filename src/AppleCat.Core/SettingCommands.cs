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
        new("set", "[NAME] [VALUE], or -default NAME, or -clear NAME, or -section [SECTION]", "Shows or changes a setting. Alone, or with part of a name, it lists them. -default puts one back as it was at first, and -clear empties it or turns it off",
            c => SetOption(c, Options.All(c.App), c.App.Preferences, new Preferences(), c.App.ApplyPreferences)),
        new("toggle", "NAME", "Turns a setting on or off", c =>
        {
            var found = Options.Find([.. Options.Offered(c.App).Where(o => o.IsSwitch)], CommandCall.Split(c.Rest).First);
            if (found.IsEmpty && NotHere(c, Options.All(c.App), CommandCall.Split(c.Rest).First) is { } why)
            {
                return Problem(c, why);
            }

            if (c.Rest.Length == 0 || found.Length != 1)
            {
                return c.Rest.Length == 0 ? Usage(c, "toggle") : Which(c, found);
            }

            found[0].Write(c.App.Preferences, "toggle");
            c.App.ApplyPreferences();
            return Answer(c, $"{found[0].Name}: {found[0].Read(c.App.Preferences)}");
        }),
        new("chanset", "[CHANNEL] [NAME] [VALUE]", "Shows or changes a setting of this conversation: " + string.Join(", ", Options.Here.Select(o => o.Name)), c =>
        {
            var (first, rest) = CommandCall.Split(c.Rest);
            var other = c.Network.Rules.IsChannel(first) ? c.Network.Find(first) : null;
            if (other is null && c.Network.Rules.IsChannel(first))
            {
                return Problem(c, $"{first} isn't open");
            }

            return SetOption(other is null ? c : c.With(rest), Options.Here, other ?? c.Conversation, null, c.App.SaveSoon);
        }, "here"),
        new("network", "[list, add NAME ADDRESS [PORT], remove NAME, connect NAME, disconnect NAME, next, previous, or set [NAME] [VALUE]]",
            "Lists or changes your networks. Its set changes the one that is open. Move changes their order", Network),
        new("server", "[-notls] ADDRESS [PORT] [PASSWORD]", "Connects to a server, and adds it to your networks when it isn't there. The words of /network work here too", Server),
        new("import", "[-all] FILE", "Adds the networks from the settings file of another IRC program. With -all, also those that nothing was changed in", Import),
        new("input", "TEXT", "Puts text in the message box, where the cursor is or at the end. For shortcuts and aliases", Input),
        new("bind", "[KEYS /COMMAND or ACTION], [ACTION KEYS], [-delete or -reset KEYS], or [-list] [TEXT]", "Shows, makes, changes or removes keyboard shortcuts. Alone, it lists them, and with -list all that can have one", Bind),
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
                return await Use(wanted, "Color theme: " + wanted.Name + (preferences.Colors.Count == 0 ? "" : ". The colors that you chose yourself stay. /set -default color.NAME puts one back"));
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
                case "SAVE" when rest.Length > 0:
                    if (ColorThemes.WhyNot(rest) is { } wrong)
                    {
                        return await Problem(c, wrong);
                    }

                    ColorThemes.Save(folder, ColorThemes.Of(preferences, rest.Trim(), c.Network.Nick, WindowColors.Of(preferences, c.App.IsSystemDark).IsDark));
                    return await Answer(c, $"Your colors are saved as {rest.Trim()}. /colortheme export {rest.Trim()} makes a file to give to others");
                case "ADD" when rest.Length > 0:
                    var added = ColorThemes.Add(folder, Uploads.PathOf(rest.Trim('"')));
                    return await Use(added, "Color theme added: " + added.Name);
                case "EXPORT" when rest.Length > 0:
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
            ColorThemes.Use(preferences, theme);
            c.App.ApplyPreferences();
            return Answer(c, answer);
        }
    }

    /// <summary>The colors for messages, each in itself, with its number.</summary>
    private static Task<bool> ColorsOf(CommandCall c)
    {
        var all = Enumerable.Range(0, c.Rest.Trim().Equals("all", StringComparison.OrdinalIgnoreCase) ? 99 : 16);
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

    private static Task<bool> SetOption<T>(CommandCall c, ImmutableArray<NamedSetting<T>> options, T on, T? usual, Action changed) where T : class
    {
        var (name, value) = CommandCall.Split(c.Rest);
        if (name.Equals("-section", StringComparison.OrdinalIgnoreCase))
        {
            options = Needs.In(c.App, options);
            var sections = options.Select(o => o.Section).Where(s => s.Length > 0).Distinct().ToList();
            var within = options.Where(o => o.Section.Length > 0 && o.Section.Equals(value, StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var option in within)
            {
                Show(c, $"{option.Name} = {Shown(option, on)}");
            }

            return sections.Count == 0 ? Problem(c, "These settings have no sections")
                : within.Count > 0 ? Answer(c, Listed(c, Wording.Count(within.Count, "setting", "settings")))
                : value.Length == 0 ? Answer(c, "Sections: " + string.Join(", ", sections))
                : Problem(c, $"There is no section {value}, only {string.Join(", ", sections)}");
        }

        var isDefault = name.Equals("-default", StringComparison.OrdinalIgnoreCase);
        var isClearing = name.Equals("-clear", StringComparison.OrdinalIgnoreCase);
        if (isDefault || isClearing)
        {
            (name, value) = CommandCall.Split(value);
            if (isDefault && usual is null)
            {
                return Problem(c, "These settings have no default to go back to here");
            }

            if (name.Length == 0 || value.Length > 0)
            {
                return Problem(c, $"/set {(isDefault ? "-default" : "-clear")} needs the name of one setting");
            }
        }

        if (NotHere(c, options, name) is { } why)
        {
            return Problem(c, why);
        }

        options = Needs.In(c.App, options);
        var found = Options.Find(options, name);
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
                _ => Answer(c, (found.Length == 1 && all.Count > MostRead ? $"{found[0].Name}: {Shown(found[0], on)}. " : "") + Listed(c, $"{all.Count} settings")),
            };
        }

        if (found.Length != 1)
        {
            return Which(c, found);
        }

        var wanted = isClearing ? (found[0].IsSwitch ? "off" : "") : isDefault ? found[0].Read(usual!) : value;
        if (found[0].Write(on, wanted) is { } wrong)
        {
            return Problem(c, wrong);
        }

        changed();
        return Answer(c, $"{found[0].Name}: {Shown(found[0], on)}");
    }

    /// <summary>What to say about a setting that this program doesn't have, when it was typed in full.</summary>
    private static string? NotHere<T>(CommandCall c, ImmutableArray<NamedSetting<T>> options, string name) =>
        options.FirstOrDefault(o => o.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } setting ? Needs.WhyNot(c.App, setting.Name) : null;

    private static string Shown<T>(NamedSetting<T> option, T on) => option.Read(on) is not { Length: > 0 } value ? "nothing"
        : option.Name == "commands" ? ShownCommand(value) : value;

    private static Task<bool> Which<T>(CommandCall c, ImmutableArray<NamedSetting<T>> found) => Problem(c, found.IsEmpty
        ? $"There is no setting {CommandCall.Split(c.Rest).First}"
        : $"Which one: {string.Join(", ", found.Take(10).Select(o => o.Name))}{(found.Length > 10 ? " and more" : "")}?");

    private static bool IsNetworkWord(string word) => word.ToUpperInvariant()
        is "" or "LIST" or "ADD" or "REMOVE" or "MOVE" or "NEXT" or "PREVIOUS" or "PREV" or "CONNECT" or "DISCONNECT" or "SET";

    /// <summary>Whether something typed after /server has a password in it, as its third word.</summary>
    private static bool HasServerPassword(string typed) =>
        CommandCall.Words(typed).SkipWhile(w => w.StartsWith('-')).ToList() is { Count: > 1 } words && !IsNetworkWord(words[0])
        && (words.Count > 2 || !int.TryParse(words[1].TrimStart('+'), NumberStyles.None, CultureInfo.InvariantCulture, out _));

    /// <summary>Goes to a server right away. One that is known by its name or address is connected to as it is set.</summary>
    private static async Task<bool> Import(CommandCall c)
    {
        var path = c.Rest.Trim();
        var isAll = path.StartsWith("-all ", StringComparison.OrdinalIgnoreCase);
        path = (isAll ? path[5..] : path).Trim().Trim('"');
        if (path.Length == 0)
        {
            return await Usage(c, "import");
        }

        IReadOnlyList<ImportedNetwork> found;
        try
        {
            found = await Importing.ReadAsync([Uploads.PathOf(path)]);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return await Problem(c, e.Message);
        }

        if (found.Count == 0)
        {
            return await Problem(c, "There are no networks in that file that AppleCat can read");
        }

        var wanted = found.Where(n => (isAll || n.IsOwn) && Importing.Known(c.App, n) is null).ToList();
        foreach (var network in wanted)
        {
            Importing.Add(c.App, network);
            Show(c, network.ToString());
        }

        return await Answer(c, wanted.Count > 0 ? Importing.Told(wanted)
            : found.Any(n => n.IsOwn) || isAll ? "All of them are in your networks already" : $"Nothing was changed in its {Wording.Count(found.Count, "network", "networks")}. To add them all, type /import -all and the file");
    }

    private static async Task<bool> Server(CommandCall c)
    {
        var words = CommandCall.Words(c.Rest).ToList();
        if (words.Count == 0 || IsNetworkWord(words[0]))
        {
            return await Network(c);
        }

        var isPlain = words.RemoveAll(w => w.Equals("-notls", StringComparison.OrdinalIgnoreCase)) > 0;
        if (words.Count is 0 or > 3 || words[0].StartsWith('-'))
        {
            return await Usage(c, "server");
        }

        // As in host:port, but an address with more than one colon is one of IPv6.
        if (words[0].Count(l => l == ':') == 1)
        {
            words = [.. words[0].Split(':'), .. words.Skip(1)];
        }

        var port = 0;
        if (words.Count > 1 && !(int.TryParse(words[1].TrimStart('+'), NumberStyles.None, CultureInfo.InvariantCulture, out port) && port is > 0 and < 65536))
        {
            return await Problem(c, "The port has to be a number up to 65535. A password comes after it");
        }

        if (port == 6667 && !isPlain)
        {
            return await Problem(c, $"Port 6667 is for connections without encryption. To connect that way, type /server -notls {words[0]}");
        }

        port = port > 0 ? port : isPlain ? 6667 : 6697;
        var app = c.App;
        var network = app.Networks.FirstOrDefault(n => n.Title.Equals(words[0], StringComparison.OrdinalIgnoreCase))
            ?? app.Networks.FirstOrDefault(n => n.Config.Host.Equals(words[0], StringComparison.OrdinalIgnoreCase) && (words.Count == 1 || n.Config.Port == port));
        if (network is null)
        {
            if (Uri.CheckHostName(words[0]) == UriHostNameType.Unknown)
            {
                return await Problem(c, $"{words[0]} isn't an address");
            }

            var config = new NetworkConfig { Name = words[0], Host = words[0], Port = port, UseTls = !isPlain, Nick = app.UsualNick, ConnectAtStart = false };
            network = NetworkEdits.Add(app, config, words.Count > 2 ? new Dictionary<string, string> { [Secrets.Server(config.Id)] = words[2] } : new Dictionary<string, string>());
            app.Announcer.Answer($"Added {words[0]} to your networks");
        }
        else if (words.Count > 2)
        {
            app.Secrets.Keep(Secrets.Server(network.Config.Id), words[2]);
            app.Announcer.Answer($"{network.Title} has this password from now on");
        }

        app.Current = network.Server;
        if (!network.IsConnected)
        {
            await network.ConnectAsync();
        }

        return true;
    }

    private static bool IsNetwork(ChatApp app, string name) => app.Networks.Any(n => n.Title.StartsWith(name, StringComparison.OrdinalIgnoreCase));

    private static async Task<bool> Network(CommandCall c)
    {
        var app = c.App;
        var (what, rest) = CommandCall.Split(c.Rest);
        ChatNetwork? Named() => app.Networks.FirstOrDefault(n => n.Title.Equals(rest, StringComparison.OrdinalIgnoreCase))
            ?? (rest.Length > 0 && app.Networks.Where(n => n.Title.StartsWith(rest, StringComparison.OrdinalIgnoreCase)).ToList() is [var only] ? only : null);
        switch (what.ToUpperInvariant())
        {
            case "" or "LIST":
                foreach (var network in app.Networks)
                {
                    Show(c, $"{network.Title}: {Wording.State(network.State).ToLowerInvariant()}, {network.Config.Host} {network.Config.Port}");
                }

                return await Answer(c, app.Networks.Count == 0 ? "No networks" : Listed(c, Wording.Count(app.Networks.Count, "network", "networks")));
            case "ADD":
                // The name can have spaces: the address is the last word, or the one before a port.
                var words = CommandCall.Words(rest).ToList();
                var isPlain = words.RemoveAll(w => w.Equals("-notls", StringComparison.OrdinalIgnoreCase)) > 0;
                var port = words.Count > 2 && int.TryParse(words[^1].TrimStart('+'), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
                    && number is > 0 and < 65536 ? number : 0;
                if (port > 0)
                {
                    words.RemoveAt(words.Count - 1);
                }

                if (words.Count < 2)
                {
                    return await Usage(c, "network");
                }

                var name = string.Join(' ', words.SkipLast(1));
                if (app.Networks.Any(n => n.Title.Equals(name, StringComparison.OrdinalIgnoreCase)))
                {
                    return await Problem(c, $"There is a network {name} already");
                }

                if (port == 6667 && !isPlain)
                {
                    return await Problem(c, $"Port 6667 is for connections without encryption. To add it that way, type /network add -notls {name} {words[^1]}");
                }

                app.AddNetwork(new NetworkConfig { Name = name, Host = words[^1], Port = port > 0 ? port : isPlain ? 6667 : 6697, UseTls = !isPlain, Nick = app.UsualNick, ConnectAtStart = false });
                return await Answer(c, $"Added {name}. /network connect {name} connects to it");
            case "REMOVE":
                if (rest.Length == 0 || app.Networks.FirstOrDefault(n => n.Title.Equals(rest, StringComparison.OrdinalIgnoreCase)) is not { } unwanted)
                {
                    return await Problem(c, $"Type the whole name of the network to remove{(rest.Length > 0 ? $". There is no {rest}" : "")}");
                }

                await app.RemoveNetworkAsync(unwanted, forgetsHistory: false);
                return await Answer(c, $"Removed {unwanted.Title}. Its history stays");
            case "MOVE":
                var (place, title) = CommandCall.Split(rest);
                var moved = title.Length == 0 ? c.Network : app.Networks.FirstOrDefault(n => n.Title.Equals(title, StringComparison.OrdinalIgnoreCase));
                int? by = place.ToUpperInvariant() switch { "UP" => -1, "DOWN" => 1, "FIRST" => -app.Networks.Count, "LAST" => app.Networks.Count, _ => null };
                return by is null ? await Usage(c, "network")
                    : moved is null ? await Problem(c, $"There is no network {title}")
                    : !app.MoveNetwork(moved, by.Value) ? await Problem(c, $"{moved.Title} is {(by < 0 ? "first" : "last")} already")
                    : await Answer(c, $"{moved.Title} is number {app.Networks.IndexOf(moved) + 1} of {app.Networks.Count}");
            case "NEXT" or "PREVIOUS" or "PREV":
                if (app.NeighborNetwork(what.Equals("next", StringComparison.OrdinalIgnoreCase) ? 1 : -1) is not { } neighbor)
                {
                    return await Problem(c, "There is no other network open");
                }

                app.Current = neighbor;
                return neighbor.Kind == ConversationKind.Server || await Answer(c, neighbor.Network.SpokenName);
            case "CONNECT" when Named() is { } network:
                await network.ConnectAsync();
                app.Current = network.Server;
                return true;
            case "DISCONNECT" when Named() is { } network:
                await network.DisconnectAsync();
                return true;
            case "CONNECT" or "DISCONNECT":
                return await Problem(c, $"There is no network {rest}");
            case "SET":
                var changed = c.Network.Config.Copy();
                changed.Usual = app.Preferences;
                return await SetOption(c.With(rest), Options.Network, changed, new NetworkConfig(), () => app.ChangeNetwork(c.Network, changed));
            default:
                return await Usage(c, "network");
        }
    }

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
        for (var count = Math.Min(words.Length, 6); count > 0; count--)
        {
            if (client.KeyOf(string.Join(' ', words[..count])) is { } keys)
            {
                return (keys, string.Join(' ', words[count..]));
            }
        }

        return null;
    }

    /// <summary>-delete and -reset. Null for -list with a text, which is as without it.</summary>
    private static Task<bool>? BindOption(CommandCall c, IClientActions client, string option, string text)
    {
        if (option.Equals("-list", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var isDelete = option.Equals("-delete", StringComparison.OrdinalIgnoreCase);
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

        var hadCommand = c.App.Preferences.CommandKeys.ContainsKey(keys);
        if (hadCommand)
        {
            client.BindCommand(keys, null);
        }

        if (isDelete)
        {
            var had = client.ActionWith(keys);
            return had is null ? hadCommand ? Answer(c, $"{keys}: no command") : Problem(c, $"{keys} has no shortcut")
                : client.Bind(had.Name, "") is { } wrong ? Problem(c, wrong) : Answer(c, $"{had.Name}: no shortcut");
        }

        return client.ResetKeys(keys) is { } usual ? Answer(c, $"{usual.Name}: {usual.Keys}") : Answer(c, $"{keys}: nothing, as usual");
    }

    /// <summary>What keys do, or another command or action for them.</summary>
    private static Task<bool> BindKeys(CommandCall c, IClientActions client, string keys, string what)
    {
        var commands = c.App.Preferences.CommandKeys;
        var had = client.ActionWith(keys);
        var before = had?.Name ?? (commands.TryGetValue(keys, out var old) ? ShownCommand(old) : null);
        if (what.Length == 0)
        {
            var longer = commands.Where(k => Shortcuts.IsStart(keys, k.Key)).ToList();
            longer.ForEach(k => Show(c, $"{k.Key}: {ShownCommand(k.Value)}"));
            return before is null && longer.Count > 0 ? Answer(c, Listed(c, Wording.Count(longer.Count, "shortcut", "shortcuts")))
                : Answer(c, $"{keys}: {before ?? "nothing"}");
        }

        if (what.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            return BindOption(c, client, "-delete", keys)!;
        }

        if (!what.StartsWith('/'))
        {
            var word = CommandCall.Split(what).First;
            if (client.Actions.FirstOrDefault(a => a.Name.Equals(word, StringComparison.OrdinalIgnoreCase)) is not { } action)
            {
                return Problem(c, $"There is no action {word}. A command starts with a slash. /bind -list lists the actions");
            }

            if (action.Keys == keys)
            {
                return Answer(c, $"{keys}: {action.Name}");
            }

            // Its first keys are in the menu. Any more are kept as those of a command, which every action is.
            if (action.Keys.Length == 0 && !keys.Contains(", ", StringComparison.Ordinal))
            {
                client.BindCommand(keys, null);
                return client.Bind(action.Name, keys) is { } problem ? Problem(c, problem) : Answer(c, Bound(action.Name));
            }

            what = "/" + action.Name;
        }

        return client.BindCommand(keys, what) is { } wrong ? Problem(c, wrong) : Answer(c, Bound(ShownCommand(what)));

        string Bound(string to) => before is null || before == to ? $"{keys}: {to}" : $"{keys}: {to}, no longer {before}";
    }

    private static Task<bool> Bind(CommandCall c)
    {
        if (c.App.Client is not { } client)
        {
            return Problem(c, "There are no shortcuts to change here");
        }

        var (name, keys) = CommandCall.Split(c.Rest);
        var ofCommands = c.App.Preferences.CommandKeys;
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
                : Answer(c, command is null ? $"{name}: no command" : $"{name}: {ShownCommand(command)}");
        }

        if (client.Actions.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is not { } action)
        {
            var found = client.Actions.Where(a => a.Name.Contains(name, StringComparison.OrdinalIgnoreCase)
                || (name.Length > 0 && a.About.Contains(name, StringComparison.OrdinalIgnoreCase)))
                .Where(a => a.Keys.Length > 0 || isList || name.Length > 0).ToList();
            var commands = ofCommands.Where(k => name.Length == 0 || k.Key.Contains(name, StringComparison.OrdinalIgnoreCase) || k.Value.Contains(name, StringComparison.OrdinalIgnoreCase)).ToList();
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
                Show(c, $"{chord}: {ShownCommand(command)}");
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
                return Answer(c, $"{action.Keys} moved from {other.Name} to {action.Name}");
            }
        }

        return Answer(c, $"{action.Name}: {(action.Keys.Length > 0 ? action.Keys : "no shortcut")}");
    }
}
