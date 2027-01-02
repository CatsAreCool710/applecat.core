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

/// <summary>What can come next in a command, for Tab.</summary>
internal static partial class CommandCompletion
{
    private static readonly ImmutableArray<string> LevelNames = ["ALL", "NONE", "EVENTS", .. LevelText.Each.Select(LevelText.Name), "HILIGHT", "NO_ACT", "NO_SPEECH", "DEFAULT"];
    private static IEnumerable<string> OptionsOf(ImmutableDictionary<string, bool> options) => options.Keys.Select(o => "-" + o);

    private static readonly ImmutableArray<string> LastLogFlags = ["-before", "-after", "-count", "-case", "-regex", "-events", "-server"];

    /// <summary>
    /// The choices for the word after <paramref name="words"/>, the first of which is the command
    /// without its slash. Null when it is an ordinary word, a nick or a channel most likely.
    /// </summary>
    public static IEnumerable<string>? After(Conversation here, IReadOnlyList<string> words, string word)
    {
        var app = here.Network.App;
        if (app.Extensions.Commands.FirstOrDefault(c => c.Command.Name.Equals(words[0], StringComparison.OrdinalIgnoreCase)) is { } own)
        {
            return own.Complete?.Invoke(here, words);
        }

        if (DefaultAliases.NamedBy(app.Settings, words[0]) is { } meant && !meant.Equals(words[0], StringComparison.OrdinalIgnoreCase))
        {
            words = [meant, .. words.Skip(1)];
        }

        var name = Commands.Find(app, words[0])?.Name ?? words[0].ToLowerInvariant();
        var at = words.Count;
        string Word(int index) => index < words.Count ? words[index].ToUpperInvariant() : "";

        if (IsAboutEntries(here, name, words, out var entries))
        {
            return entries;
        }

        if (AfterOption(here, name, words, word) is { } offered)
        {
            return offered;
        }

        // A channel can go first in many commands, and then all else is one further.
        IEnumerable<string> networks = app.Networks.Select(n => n.Title);
        switch (name)
        {
            case "help" when at == 1:
                return Commands.Names(app).Concat(Help.AllTopics.Select(t => t.Name)).Append("topics").Concat(SettingHelp.Names(app)).Concat(app.Extensions.Loaded.Select(e => e.Name)).Distinct().Order(NameOrder.Usual);
            case "help" when at == 2 && Word(1) is "PLUGIN" or "SCRIPT":
                return app.Extensions.Loaded.Where(e => e.IsPlugin == (Word(1) == "PLUGIN")).Select(e => e.Name).Order(NameOrder.Usual);
            case "help" when at == 2 && Word(1) == "SET":
                return NamesOf(app);
            case "help" when at == 2 && Word(1) == "NETWORK":
                return Needs.In(app, Options.Network).Select(o => o.Name).Order(NameOrder.Usual);
            case "help" when at == 2 && Word(1) == "CHANSET":
                return Needs.In(app, Options.For(here)).Select(o => o.Name).Order(NameOrder.Usual);
            case "exec":
                return Commands.AfterExec(app, words);
            case "unalias" or "alias" when at == 1:
                return app.Settings.Aliases.Keys.Order(NameOrder.Usual);
            case "set" when at == 1:
                return NamesOf(app).Concat(["-add", "-remove", "-default", "-clear", "-section", "-preset"]);
            case "set" when Word(1) == "-PRESET":
                var offers = Options.Offered(app).Where(o => o.Owner is { Setting.Presets.IsEmpty: false });
                return at == 2 ? offers.Select(o => o.Name).Order(NameOrder.Usual) : Rest(offers.Where(o => o.Name.Equals(words[2], StringComparison.OrdinalIgnoreCase)).SelectMany(o => o.Owner!.Value.Setting.Presets.Select(p => p.Name)), words, 3);
            case "set" when Word(1) == "-DEFAULT" && at == 2:
                return NamesOf(app).Prepend("-section");
            case "set" when Word(1) == "-SECTION" || (Word(1) == "-DEFAULT" && Word(2) == "-SECTION"):
                return at == (Word(1) == "-DEFAULT" ? 3 : 2) ? SettingSections.In(app).Order(NameOrder.Usual) : null;
            case "set" when Word(1) is "-DEFAULT" or "-CLEAR":
                return at == 2 ? NamesOf(app) : null;
            case "set":
                return Values(Options.Offered(app), words[1], app.Preferences, at == 2);
            case "toggle" when at == 1:
                return Options.Offered(app).Where(o => o.IsSwitch).Select(o => o.Name).Order(NameOrder.Usual);
            case "chanset":
                var skipped = here.Network.Rules.IsChannel(words.ElementAtOrDefault(1) ?? "") ? 1 : 0;
                var place = skipped == 0 ? here : here.Network.Find(words[1]) ?? here;
                var settings = Needs.In(app, Options.For(place));
                return at == 1 + skipped ? settings.Select(o => o.Name).Order(NameOrder.Usual).Concat(["-add", "-remove", "-default", "-clear"])
                    : Word(1 + skipped) is "-DEFAULT" or "-CLEAR" ? at == 2 + skipped ? settings.Select(o => o.Name).Order(NameOrder.Usual) : null
                    : Values(settings, words[1 + skipped], place, at == 2 + skipped);
            case "debug" when at == 1:
                return ["errors", "events", "hooks", "line", "memory", "off", "sounds", "speech", "text", "time"];
            case "debug" when at == 2:
                return Word(1) switch
                {
                    "EVENTS" => ["off", "list", .. Extensions.EventKinds.All.Order(StringComparer.Ordinal)],
                    "SOUNDS" => ["off"],
                    "SPEECH" => ["on", "off"],
                    "HOOKS" => app.Extensions.Loaded.Select(e => e.Name),
                    "TIME" => Commands.Names(app).Select(n => "/" + n),
                    _ => null,
                };
            case "rawlog" when at == 1:
                return Verbs.Of(name);
            case "soundtheme" when Word(1) == "PLAY":
                return at == 2 ? ["all", "stop", .. Sounds.All.Select(s => s.Group).Distinct(), .. Sounds.All.Select(s => s.File)] : null;
            case "script" or "plugin" when at == 1:
                return Verbs.Of(name);
            case "script" or "plugin" when Word(1) == "FIND":
                return at == 2 ? ["-category"] : at == 3 && Word(2) == "-CATEGORY" ? Extensions.Categories.All.Select(Extensions.Categories.TypedAs) : null;
            case "script" or "plugin" when at == 2:
                return Word(1) is "FOLDER" or "LIST" or "NEW" ? [] : Word(1) == "INSTALL" ? app.Catalog.Items.Where(i => i.Info.IsPlugin == (name == "plugin")).Select(i => i.Info.Name) : Word(1) == "UNLOAD" ? app.Extensions.Loaded.Where(e => e.IsPlugin == (name == "plugin")).Select(e => e.Name)
                    : Word(1) == "CLEANUP" ? [.. app.Extensions.LeftBehind().Left.Where(d => d.IsPlugin is null || d.IsPlugin == (name == "plugin")).Select(d => d.Name), "-all"] : app.Extensions.Available(name == "plugin");
            case "network" when at == 1:
                return Verbs.Of(name);
            case "network" or "server" or "channel" when at > 1 && words[^1].Equals("-network", StringComparison.OrdinalIgnoreCase):
                return networks.Select(CommandOptions.Quoted);
            case "network" when Word(1) is "ADD" or "MODIFY" && word.StartsWith('-'):
                return OptionsOf(NetworkDraft.NetworkOptions);
            case "network" when Word(1) is "ADD" or "MODIFY" && words[^1].Equals("-sasl_mechanism", StringComparison.OrdinalIgnoreCase):
                return NetworkDraft.LoginMethods;
            case "network" when Word(1) is "ADD" or "MODIFY" && Word(at - 1) is "-BOUNCER" or "-PROXY_KIND":
                return Options.Network.First(o => o.Name.Equals(words[at - 1][1..], StringComparison.OrdinalIgnoreCase)).Choices;
            case "network" when Word(1) is "ADD" or "MODIFY" && Word(at - 1) == "-COLOR":
                return NickColors.Names.Append("none");
            case "network" when Word(1) is "REMOVE" && word.StartsWith('-'):
                return ["-history", "-yes"];
            case "network" when Word(1) is "REGISTER" or "VERIFY":
                return word.StartsWith('-') ? Word(1) == "VERIFY" ? ["-network"] : OptionsOf(Commands.RegisterOptions) : [];
            case "exceptions" or "invites" when at == 1:
                return Verbs.Of(name).Concat(here.Network.Conversations.Where(c => c.Kind == ConversationKind.Channel).Select(c => c.Name));
            case "exceptions" or "invites" when Word(1) == "ADD" && word.StartsWith('-'):
                return ["-host", "-nick", "-user", "-domain", "-account", "-time"];
            case "exceptions" or "invites" when Word(1) == "REMOVE" && here.ListOf(name == "invites" ? 'I' : 'e') is { Count: > 0 } masks:
                return masks;
            case "server" when Word(1) is "ADD" or "MODIFY" or "REMOVE" && word.StartsWith('-'):
                return OptionsOf(NetworkDraft.ServerOptions);
            case "server" when Word(1) is "MODIFY" or "REMOVE":
                return app.Networks.SelectMany(n => n.Config.Servers).Select(s => s.Host).Distinct();
            case "server" when at >= 2 && Word(1) is "LIST" or "CONNECT" or "DISCONNECT":
                return Rest(networks, words, 2);
            case "channel" when at == 1:
                return Verbs.Of(name);
            case "channel" when Word(1) == "LIST":
                return Rest(networks, words, 2);
            case "channel" when word.StartsWith('-'):
                return ["-auto", "-noauto", "-bots", "-botcmd", "-network"];
            case "channel" when at == 2 && Word(1) is "MODIFY" or "REMOVE":
                return here.Network.Config.Channels.Select(c => c.Name);
            case "channel" when at == 3 && !words[2].StartsWith('-'):
                return networks.Select(CommandOptions.Quoted);
            case "network" when Word(1) == "MOVE":
                return at == 2 ? ["up", "down", "first", "last"] : Rest(networks, words, 3);
            case "server" when at == 1:
                return networks.Concat(Verbs.Of(name));
            case "find" when at == 1:
                return ["-older", "-newer", "-clear"];
            case "network" when Word(1) is "REMOVE" or "MODIFY" && at > 2 && words[2].StartsWith('-'):
                return networks.Select(CommandOptions.Quoted);
            case "network" when Word(1) is "REMOVE" or "CONNECT" or "DISCONNECT" or "MODIFY" or "LIST":
                return Rest(networks, words, 2);
            case "network" when Word(1) == "SET":
                return at == 2 ? Options.Network.Select(o => o.Name).Concat(["-add", "-remove", "-default", "-clear"]) : Values(Options.Network, words[2], here.Network.Config, at == 3);
            case "connect" when at >= 1:
                return Rest(networks, words, 1);
            case "bind" when at == 1:
                return [.. app.Client?.Actions.Select(a => a.Name) ?? [], "Ctrl+", "Alt+", "Ctrl+Shift+", "-list", "-delete", "-reset"];
            case "bind" when at == 2 && Word(1) == "-RESET":
                return ["-all", "Ctrl+", "Alt+", "Shift+"];
            case "requests" when at == 1:
                return Verbs.Of(name);
            case "bind" when at == 2:
                return ["none", "default", "Ctrl+", "Alt+", "Shift+"];
            case "buffer" when at == 1:
                return Verbs.Of(name, app);
            case "buffer" when Word(1) is "LEVEL" or "LEVELS" or "HIDELEVEL" or "HIDELEVELS" || (Word(1) == "NEW" && at > 2):
                return Word(1) == "NEW" ? LevelNames.Concat(here.Network.Conversations.Where(c => c.IsTalk).Select(c => c.Name)) : LevelNames;
            case "buffer" when Word(1) == "SERVER":
                return Rest(networks.Append("all").Append("-sticky").Append("-unsticky"), words, 2);
            case "buffer" when Word(1) == "STATUS":
                return Rest(networks, words, 2);
            case "buffer" when Word(1) == "PROTECT":
                return at == 2 ? ["on", "off"] : [];
            case "buffer" when Word(1) == "ITEM":
                return at == 2 ? ["next", "previous", "goto", "move"]
                    : Word(2) == "GOTO" ? Rest(here.Buffer.Parts.Select(c => c.TalkName), words, 3)
                    : Word(2) == "MOVE" ? Rest(app.AllConversations.Where(c => c.Buffer != here.Buffer && !c.IsStatus).Select(c => c.Title).Distinct(), words, 3) : [];
            case "buffer" when Word(1) is "GOTO" or "BESIDE" or "BELOW":
                return Rest(app.AllConversations.Select(c => c.Title), words, 2);
            case "buffer" when Word(1) == "ADD":
                var addWords = CommandOptions.SplitWords(string.Join(' ', words.Skip(2)));
                var networkAt = addWords.FindIndex(w => !w.IsQuoted && w.Text.Equals("-network", StringComparison.OrdinalIgnoreCase));
                if (networkAt >= 0 && networkAt == addWords.Count - 1)
                {
                    return networks.Select(n => n.Contains(' ', StringComparison.Ordinal) ? $"\"{n}\"" : n);
                }

                var on = networkAt >= 0 ? addWords[networkAt + 1].Text : null;
                var open = app.AllConversations.Where(c => c.IsTalk && c.Buffer != here.Buffer
                    && (on is null || c.Network.Title.Equals(on, StringComparison.OrdinalIgnoreCase))).Select(c => c.Name).Distinct();
                return at == 2 ? open.Append("-network") : open;
            case "buffer" when Word(1) is "REMOVE" or "TALK":
                return Rest(here.Buffer.Parts.Select(c => c.TalkName), words, 2);
            case "buffer" when Word(1) is "MOVE" or "ORDER":
                return at != 2 ? [] : Word(1) == "ORDER" ? ["up", "down", "first", "last", "name"] : ["up", "down", "first", "last"];
            case "layout" when at == 1:
                return Verbs.Of(name);
            case "layout" when Word(1) is "SAVE" or "LOAD" or "REMOVE":
                return Rest(app.Layouts.Names, words, 2);
            case "dnd" when at == 1:
                return Verbs.Of(name);
            case "dnd" when Word(1) == "DENY":
                return app.Preferences.QuietAllowed;
            case "dnd" when Word(1) == "HOURS":
                return ["22:00-07:00", "off"];
            case "nick_color" when at == 1:
                return here.Network.Config.NickColors.Select(n => n.Nick).Concat(here.People.Select(p => p.Nick)).Distinct(here.Network.Names);
            case "nick_color" when at == 2:
                return NickColors.Names.Append("default");
            case "personsound" when at == 1:
                return here.People.Select(p => p.Nick).Concat(app.Preferences.SoundsOfPeople.Select(p => p.Who)).Distinct(here.Network.Names);
            case "personsound":
                return Word(at - 1) == "-IN" ? here.Network.Conversations.Where(c => c.Kind == ConversationKind.Channel).Select(c => c.Name)
                    : Word(at - 1) == "-NETWORK" ? app.Networks.Select(n => n.Title.Contains(' ', StringComparison.Ordinal) ? $"\"{n.Title}\"" : n.Title)
                    : at == 2 ? [.. OwnSounds.List(app.DataFolder).Select(s => s.Name), .. Sounds.All.Select(s => s.File), "choose", "play", "pause", "resume", "off"]
                    : ["-private", "-channels", "-in", "-network"];
            case "own_sounds" when at == 1:
                return Verbs.Of(name);
            case "own_sounds" when at == 2 && Word(1) != "ADD":
                return OwnSounds.List(app.DataFolder).Select(s => s.Name);
            case "missed" when at == 1:
                return here.Network.Conversations.Select(c => c.Name);
            case "bookmarks" when at == 1:
                return Verbs.Of(name);
            case "goto":
                return Rest(app.AllConversations.Select(c => c.Title), words, 1);
            case "ignore" or "unignore" when at == 2 && Word(1) == "-BOUNCER":
                return !here.Network.Blocks.IsAvailable ? [] : name == "unignore" ? here.Network.Blocks.Nicks : here.People.Select(p => p.Member.User.Nick);
            case "ignore" when at == 1 && word.StartsWith('-'):
                return here.Network.Blocks.IsAvailable ? ["-time", "-all", "-except", "-bouncer"] : ["-time", "-all", "-except"];
            case "ignore" when at >= 2:
                return LevelNames.Concat(["-time", "-all", "-except", "-pattern"]);
            case "unignore" or "speechunignore" when at == 1:
                return here.Network.Config.Ignored.Concat(app.Preferences.Ignored).Select(i => CommandCall.Split(i).First)
                    .Concat(name == "unignore" && here.Network.Blocks is { IsAvailable: true, Nicks.Count: > 0 } ? ["-bouncer"] : []);
            case "unfriend" when at == 1:
                return here.Network.Config.Friends;
            case "dehilight" when at == 1:
                return app.Preferences.MentionWords;
            case "bouncer" when at == 1:
                return Verbs.Of(name);
            case "bouncer" when Word(1) == "IMPORT":
                return Rest(here.Network.BouncerNetworks.Values.Select(n => n.Name).Append("all"), words, 2);
            case "bouncer" when Word(1) is "ADD" or "MODIFY" && word.StartsWith('-'):
                return OptionsOf(Word(1) == "ADD" ? BouncerDraft.NewOptions : BouncerDraft.Options);
            case "bouncer" when Word(1) == "ADD":
                return [];
            case "bouncer" when Word(1) == "REMOVE" && word.StartsWith('-'):
                return ["-yes"];
            case "bouncer" when Word(1) == "MODIFY" || (Word(1) == "REMOVE" && Word(2) == "-YES"):
                return here.Network.BouncerNetworks.Values.Select(n => CommandOptions.Quoted(n.Name));
            case "bouncer" when Word(1) is "REMOVE" or "ON" or "OFF" or "LOGOUT":
                return Rest(here.Network.BouncerNetworks.Values.Select(n => n.Name), words, 2);
            case "bouncer" when at == 2 && Word(1) is "LOGIN" or "COMMANDS" or "AWAY":
                return here.Network.BouncerNetworks.Values.Select(n => n.Name);
            case "certificate" when at == 1:
                return Verbs.Of(name);
            case "certificate" when at == 2 && Word(1) == "TRUST":
                return ["none"];
            case "bouncer" when at == 2 && Word(1) == "CERTIFICATE":
                return ["add", "list", "remove"];
            case "bouncer" when at == 2 && Word(1) == "USER":
                return ["list", "add", "remove", "on", "off"];
            case "bouncer" when Word(1) == "USER" && word.StartsWith('-'):
                return Word(2) switch { "ADD" => ["-admin"], "REMOVE" => ["-yes"], _ => [] };
            case "bouncer" when at == 2 && Word(1) == "CHANNEL":
                return ["list", "modify"];
            case "bouncer" when Word(1) == "CHANNEL" && word.StartsWith('-'):
                return OptionsOf(Commands.BouncerChannelOptions);
            case "bouncer" when Word(1) == "CHANNEL" && Word(at - 1) is "-RELAY" or "-REATTACH" or "-DETACH":
                return SojuCommands.Filters;
            case "bouncer" when Word(1) == "CHANNEL":
                return here.Network.Conversations.Where(c => c.Kind == ConversationKind.Channel).Select(c => c.Name);
            case "soundprofile" when Word(1) != "SAVE":
                return Rest(Word(1) is "REMOVE" or "RENAME" ? app.Preferences.OwnSoundProfiles.Keys : [.. SoundProfiles.List(app.Preferences).Select(p => p.Name), "save", "rename", "remove"],
                    words, Word(1) is "REMOVE" or "RENAME" ? 2 : 1);
            case "soundtheme" when Word(1) is not ("ADD" or "SAVE" or "PLAY"):
                return Rest(Word(1) == "REMOVE" ? SoundThemes.List(app.DataFolder).Select(t => t.Name)
                    : [.. SoundThemes.List(app.DataFolder).Select(t => t.Name), "add", "default", "remove", "new", "check", "pack", "save", "play"], words, Word(1) == "REMOVE" ? 2 : 1);
            case "colortheme" when Word(1) is not ("ADD" or "SAVE"):
                return Word(1) is "SHOW" or "DAY" or "NIGHT" ? Rest([.. ColorThemes.List(app.DataFolder).Select(t => t.Name), "default", .. Word(1) == "SHOW" ? Array.Empty<string>() : ["off"]], words, 2)
                    : Rest(Word(1) is "REMOVE" or "EXPORT" ? ColorThemes.List(app.DataFolder).Where(t => Word(1) == "EXPORT" || !ColorThemes.IsOurs(t.Name)).Select(t => t.Name)
                    : [.. ColorThemes.List(app.DataFolder).Select(t => t.Name), "default", .. Verbs.Of("colortheme", app)], words, Word(1) is "REMOVE" or "EXPORT" ? 2 : 1);
            case "away" or "aaway" when at == 1:
                return ["-time"];
            case "scrollback" when at == 1:
                return Verbs.Of(name);
            case "scrollback" when at == 2 && Word(1) == "GOTO":
                return ["today", "yesterday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday"];
            case "lastlog":
                return LastLogFlags.Concat(LevelText.Each.Select(l => "-" + LevelText.Name(l)))
                    .Concat(here.People.Select(p => p.Nick));
            case "log" when at == 1:
                return Verbs.Of(name);
            case "ftts" when at == 1:
                return ["on", "off", "here", "background"];
            case "speech" when at == 1:
                return here.Network.Conversations.Where(c => c.IsTalk).Select(c => c.Name).Concat(["on", "off"]);
            case "speech" when at == 2:
                return ["on", "off"];
            case "dcc" when at == 1:
                return Verbs.Of(name);
            case "dcc" when Word(1) == "SEND" && at >= 3:
                return Files(string.Concat(words.Skip(3).Select(w => w + " ")), word);
            case "dcc" when Word(1) == "GET" && Word(2) == "-NEW":
                var waiting = app.Files.All.Where(t => t.State == TransferState.Offered && t.Network == here.Network);
                return at == 3 ? waiting.Select(t => t.Nick).Distinct(here.Network.Names)
                    : Rest(waiting.Where(t => here.Network.Names.Equals(t.Nick, words[3])).Select(t => t.Name), words, 4);
            case "dcc" when at == 2 && Word(1) is "GET" or "CLOSE":
                var nicks = app.Files.All.Where(t => !t.IsOver && t.Network == here.Network).Select(t => t.Nick)
                    .Concat(app.DirectChats.All.Where(d => d.Network == here.Network).Select(d => d.Nick)).Distinct(here.Network.Names);
                return Word(1) == "GET" ? nicks.Append("-new") : nicks;
            case "dcc" when Word(1) is "GET" or "CLOSE":
                return Rest(app.Files.All.Where(t => !t.IsOver && t.Network == here.Network).Select(t => t.Name), words, 3);
            case "dcc" when at == 2 && Word(1) == "TRUST":
                return here.People.Select(p => p.Member.User.Account).OfType<string>().Append("-remove").Distinct(StringComparer.OrdinalIgnoreCase);
            case "dcc" when Word(1) == "TRUST":
                return Word(2) == "-REMOVE" && at == 3 ? here.Network.Config.TrustedSenders : [];
            case "import" when word.StartsWith('-'):
                return ["-all", "-list", "-network", "-connect", "-noconnect", "-bouncer", "-server", "-apart", "-without"];
            case "import":
                var typed = Commands.ReadImport(string.Concat(words.Skip(1).Select(w => w + " ")) + "\0");
                return typed.Problem is null && typed.Path is [.., '\0'] ? Files(typed.Path[..^1], word) : [];
            case "import_log":
                var log = Commands.ReadImportLog(string.Concat(words.Skip(1).Select(w => w + " ")) + "\0").Path;
                return log is [.., '\0'] ? Files(log[..^1], word) : [];
            case "upload":
                return [.. Files(string.Concat(words.Skip(words.Count > 1 && words[1] is "-keep" or "-import" ? words.Count > 2 && words[2] == "-yes" ? 3 : 2 : 1).Select(w => w + " ")), word), .. at == 1 ? (string[])["-keep", "-import", "stop"] : []];
            case "schedule" when at == 1:
                return Verbs.Of(name);
            case "timer" when at == 1:
                return app.Timers.Select(t => t.Name).Append("off");
            case "cat":
                return Files(string.Join(' ', words.Skip(words.Count > 1 && words[1] == "-all" ? 2 : 1)) is { Length: > 0 } folders ? folders + " " : "", word);
            case "beep" when at == 1:
                return Sounds.All.Select(s => s.File).Order(NameOrder.Usual);
            case "foreach" when at == 1:
                return ["channel", "query", "server", "buffer"];
            case "foreach" when at == 2:
                return Commands.Names(app).Select(n => "/" + n);
            case "close" when at == 1:
                return here.Network.Conversations.Where(c => c.IsTalk).Select(c => c.Name);
            case "notifications" or "sounds" or "alerts" when at == 1:
                return here.Network.Conversations.Where(c => c.IsTalk).Select(c => c.Name).Concat(["on", "off"]).Concat(Verbs.Of(name));
            case "notifications" or "sounds" or "alerts" when at == 2 && Word(1) is not ("ON" or "OFF"):
                return ["on", "off"];
            case "allchan" or "allserv" when at == 1:
                return Commands.Names(app);
            case "playback" when at == 1:
                return ["PLAY", "LIST", "CLEAR", "HELP"];
            case "znc" when at == 1:
                return ["Attach", "ClearAllBuffers", "ClearBuffer", "Connect", "Detach", "Disconnect", "Help", "Jump", "JumpNetwork", "ListAvailMods", "ListChans",
                    "ListClients", "ListMods", "ListNetworks", "ListNicks", "ListServers", "LoadMod", "PlayBuffer", "SetBuffer", "Topics", "UnloadMod", "Uptime",
                    "Version"];
            case "controlpanel" when at == 1:
                return ["AddChan", "AddNetwork", "AddServer", "DelChan", "DelNetwork", "DelServer", "Disconnect", "Get", "GetChan", "GetNetwork", "Help",
                    "ListMods", "ListNetMods", "ListNetworks", "ListUsers", "LoadNetModule", "Reconnect", "Set", "SetChan", "SetNetwork", "UnLoadNetModule"];
            case "bouncerserv" when at == 1:
                return ["certfp", "channel", "help", "network", "sasl", "server", "user"];
            case "bouncerserv" when at == 2:
                return Word(1) switch
                {
                    "NETWORK" => ["create", "delete", "quote", "status", "update"],
                    "CHANNEL" => ["create", "delete", "status", "update"],
                    "CERTFP" => ["fingerprint", "generate"],
                    "SASL" => ["reset", "set-plain", "status"],
                    "USER" => ["run", "status", "update"],
                    _ => null,
                };
            case "ns" when at == 1:
                return ["CERT", "DROP", "GHOST", "GROUP", "HELP", "IDENTIFY", "INFO", "LISTCHANS", "LOGOUT", "RECOVER", "REGAIN", "REGISTER", "RELEASE", "SET",
                    "STATUS", "UNGROUP"];
            case "cs" when at == 1:
                return ["ACCESS", "AKICK", "DEOP", "DEVOICE", "DROP", "FLAGS", "HELP", "INFO", "INVITE", "OP", "QUIET", "RECOVER", "REGISTER", "SET", "STATUS",
                    "UNBAN", "UNQUIET", "VOICE"];
            case "ms" when at == 1:
                return ["DELETE", "FORWARD", "HELP", "IGNORE", "LIST", "READ", "SEND"];
            case "as" when at == 1:
                return ["ACCOUNTINFO", "ADDMASK", "AUTH", "DELMASK", "HELP", "PASS", "REGISTER", "SET"];
            case "ns" or "cs" or "ms" or "hs" or "bs" or "x3" when at == 1:
                return ["HELP"];
            case "ctcp" or "nctcp" when at == 2:
                return ["VERSION", "TIME", "PING", "CLIENTINFO", "USERINFO", "FINGER", "SOURCE"];
            case "persistence" when at == 1:
                return ["GET", "SET"];
            case "persistence" when at == 2:
                return ["ON", "OFF", "DEFAULT"];
            case "whowas" or "query" or "whois" when at == 1:
                return null;
            case "join" when at == 1:
                return here.Network.Config.Channels.Select(c => c.Name)
                    .Concat(here.Network.Conversations.Where(c => c.Kind == ConversationKind.Channel).Select(c => c.Name));
            default:
                // What is in the menu of a nick is a command for one.
                return at == 1 && app.Extensions.Actions.Any(a => a.Place == ActionPlace.Nick && a.Name.Equals(Word(0).TrimStart('/'), StringComparison.OrdinalIgnoreCase))
                    ? here.People.Select(p => p.Nick) : null;
        }
    }

    private static IEnumerable<string> NamesOf(ChatApp app) => Options.Offered(app).Select(o => o.Name).Order(NameOrder.Usual);

    private static IEnumerable<string>? Values<T>(ImmutableArray<NamedSetting<T>> options, string name, T now, bool isFirst) => Options.Find(options, name) switch
    {
        [{ TakesLevels: true }] => LevelNames,
        [{ Choices.IsEmpty: false } option] when isFirst => option.Choices,

        // To change what is there instead of typing it anew.
        [var option] when isFirst && option.Read(now) is { Length: > 0 } value => [value],
        _ => null,
    };

    /// <summary>What is in the folder of the path being typed. Paths can have spaces, so only what comes after the last of those is a choice.</summary>
    private static List<string> Files(string before, string word)
    {
        var quote = before.Length == 0 && word.StartsWith('"') ? "\"" : "";
        var typed = (before + word).TrimStart('"');
        var skipped = before.TrimStart('"').Length;
        var end = typed.LastIndexOfAny(['/', '\\']) + 1;
        var folder = typed[..end];
        try
        {
            var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
            return [.. new DirectoryInfo(Uploads.PathOf(folder)).EnumerateFileSystemInfos("*", options)
                .OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(i => folder + i.Name + (i is DirectoryInfo ? Path.DirectorySeparatorChar : ""))
                .Where(f => f.StartsWith(typed, StringComparison.OrdinalIgnoreCase) && f.Length > skipped)
                .Select(f => quote + f[skipped..])];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        {
            return [];
        }
    }

    /// <summary>Names can have spaces. The words typed already must fit, and what is left of each name is a choice.</summary>
    private static List<string> Rest(IEnumerable<string> names, IReadOnlyList<string> words, int from)
    {
        var typed = string.Concat(words.Skip(from).Select(w => w + " "));
        return [.. names.Where(n => n.StartsWith(typed, StringComparison.OrdinalIgnoreCase)).Select(n => n[typed.Length..]).Where(n => n.Length > 0)];
    }
}
