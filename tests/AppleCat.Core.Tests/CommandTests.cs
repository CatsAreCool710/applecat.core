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
using Microsoft.Extensions.Time.Testing;

namespace AppleCat.Core.Tests;

/// <summary>Everything can be done by a command, and Tab finishes all of it.</summary>
public sealed class CommandTests
{
    [Fact]
    public void Every_setting_can_be_read_written_and_reset()
    {
        // A setting that is added and forgotten here is one that no command can reach.
        string[] elsewhere = ["SoundSwitches", "SoundFiles", "Keys", "TimePattern", "QuietUntil", "QuietHoursBegan", "IsQuietAway", "Ignored", "ExtraLogs", "SoundTheme", "ColorTheme", "SoundProfile", "OwnSoundProfiles", "DeletesClosedHistory", "OldPersonSounds"];

        // The proxy can't be turned on without one.
        var usual = new Preferences { ProxyHost = "proxy.test" };
        foreach (var option in Options.Program)
        {
            Assert.Matches("^[a-z][a-z0-9_.]*$", option.Name);
            Assert.True(option.Write(new Preferences(), option.Read(usual)) is null, option.Name);
        }

        Assert.Equal(Options.Program.Length, Options.Program.Select(o => o.Name).Distinct().Count());
        foreach (var property in typeof(Preferences).GetProperties().Where(p => p.CanWrite && !elsewhere.Contains(p.Name)))
        {
            var changed = new Preferences();
            Assert.True(Options.Program.Any(o => Values(o).Any(v =>
            {
                changed = new Preferences { ProxyHost = "proxy.test" };
                return o.Write(changed, v) is null && !Same(property.GetValue(changed), property.GetValue(usual));
            })), $"No command changes {property.Name}");
        }

        IEnumerable<string> Values(NamedSetting<Preferences> o) => [.. o.Choices, "1", "7", "60", "150", "300", Path.GetTempPath(), typeof(CommandTests).Assembly.Location, "https://files.example/upload", "cat", "JOINS", "0", "5000-5010", "203.0.113.5", "{name}.txt", "22:00-07:00", "ann = private", "/!", "custom nick"];
        static bool Same(object? a, object? b) => a is List<string> x && b is List<string> y ? x.SequenceEqual(y) : Equals(a, b);
    }

    [Fact]
    public void Every_network_setting_keeps_what_it_is_given()
    {
        foreach (var option in Options.Network)
        {
            var config = new NetworkConfig();
            foreach (var value in option.Choices.IsEmpty ? ["7", ""] : option.Choices)
            {
                if (option.Write(config, value) is null)
                {
                    Assert.Equal(value.Length == 0 && option.Name.EndsWith("_levels", StringComparison.Ordinal) ? option.Name == "speech_levels" ? "ALL" : "NONE" : value, option.Read(config));
                }
            }

            Assert.Null(option.Write(config, option.Read(new NetworkConfig())));
        }
    }

    [Fact]
    public void Every_command_has_one_name_and_says_what_it_does()
    {
        var names = Commands.All.SelectMany(c => c.Aliases.Prepend(c.Name)).ToList();
        Assert.Empty(names.GroupBy(n => n.ToUpperInvariant()).Where(g => g.Count() > 1).Select(g => g.Key));
        Assert.All(Commands.All, c => Assert.True(c.About.Length > 0 && !c.About.EndsWith('.'), c.Name));
    }

    [Fact]
    public void Sets_toggles_and_resets() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var here = t.App.Networks[0].Server;
        async Task<string> Type(string text, bool isDone = true)
        {
            Assert.Equal(isDone, await Commands.TypedAsync(t.App, here, text));
            return t.App.Announcer.Last;
        }

        const string Site = "https://files.example/upload";
        Assert.Equal("upload_site: " + Site, await Type("/set upload_site " + Site));
        Assert.Equal(Site, t.App.Preferences.UploadSite);
        Assert.Equal("upload_site: " + Site, await Type("/set upload_site"));
        Assert.Equal("upload_site: nothing", await Type("/set -default upload_site"));
        Assert.Empty(t.App.Preferences.UploadSite);
        Assert.Equal("zoom: 120", await Type("/set zoom 120"));
        Assert.Equal(1.2, t.App.Preferences.TextScale);
        Assert.Equal("message_size: 150", await Type("/set messagesize 150"));
        Assert.Equal((150, 100, 100, 100), (t.App.Preferences.MessageSize, t.App.Preferences.BoxSize, t.App.Preferences.TreeSize, t.App.Preferences.NickListSize));
        Assert.Equal("message_size: 100", await Type("/set -default message_size"));
        Assert.Equal("zoom is a number from 50 to 400", await Type("/set zoom 1", false));
        Assert.Equal("show_nicklist: off", await Type("/toggle show_nicklist"));
        Assert.Equal("sound.mention: off", await Type("/set sound.mention off"));
        Assert.Equal("quit_message: gone fishing", await Type("/set quit_message gone fishing"));
        Assert.Equal("quit_message: nothing", await Type("/set -clear quit_message"));
        Assert.StartsWith("Which one: speech_mentions, missed_mentions, color.mention, ", await Type("/set mention on", false), StringComparison.Ordinal);
        Assert.Equal("There is no setting cats", await Type("/set cats on", false));
        Assert.Equal("muted: on", await Type("/chanset muted on"));
        Assert.True(here.IsMuted);
        Assert.Equal("cat counts as a mention", await Type("/hilight cat"));
        Assert.Equal("cat no longer counts as a mention", await Type("/dehilight cat"));
        Assert.StartsWith("/kb stands for /kickban $*. /kickban [-host, -nick, -user, -domain, -normal or -account", await Type("/help kb"), StringComparison.Ordinal);
    });

    [Theory]
    [InlineData("/colors extra")]
    [InlineData("/lag extra")]
    [InlineData("/count extra")]
    [InlineData("/urls extra")]
    [InlineData("/catchup extra")]
    [InlineData("/save extra")]
    [InlineData("/cancel extra")]
    [InlineData("/keys extra")]
    [InlineData("/toggle speech extra")]
    [InlineData("/nick bad nick")]
    public void An_extra_word_gets_the_usage_instead_of_being_ignored(string text) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var here = t.App.Current = t.Network.Server;
        Assert.False(await Commands.TypedAsync(t.App, here, text));
        Assert.StartsWith(text.Split(' ')[0], here.Lines[^1].Text, StringComparison.Ordinal);
    });

    [Theory]
    [InlineData("#dogs", true)]
    [InlineData("#dog", false)]
    public void Clear_only_empties_the_named_buffer(string name, bool present) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var cats = t.App.Current = t.Network.Open("#cats", ConversationKind.Channel);
        var dogs = t.Network.Open("#dogs", ConversationKind.Channel);
        Assert.True(await Commands.TypedAsync(t.App, cats, "/echo meow"));
        Assert.True(await Commands.TypedAsync(t.App, dogs, "/echo woof"));
        Assert.Equal(present, await Commands.TypedAsync(t.App, cats, "/clear " + name));
        Assert.Contains(cats.Lines, l => l.Text == "meow");
        Assert.Equal(!present, dogs.Lines.Any(l => l.Text == "woof"));
        Assert.Same(cats, t.App.Current);
    });

    [Theory]
    [InlineData("Other Network", true)]
    [InlineData("Missing", false)]
    public void Reconnect_uses_the_network_that_was_named(string name, bool present) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        var settings = server.Config();
        settings.Name = "Other Network";
        var other = t.App.AddNetwork(settings);
        Assert.Equal(present, await Commands.TypedAsync(t.App, t.Network.Server, "/reconnect " + name));
        if (present)
        {
            await server.Accept();
            await t.Until(() => other.IsConnected || t.Network.IsConnected, "the connection");
            Assert.True(other.IsConnected);
        }

        Assert.Equal(Irc.Net.ConnectionState.Disconnected, t.Network.State);
    });

    [Fact]
    public void Adds_changes_and_removes_networks() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var here = t.App.Networks[0].Server;
        var count = t.App.Networks.Count;
        Assert.True(await Commands.TypedAsync(t.App, here, "/network add My net irc.example.org 6698"));
        var made = t.App.Networks[^1];
        Assert.Equal(("My net", "irc.example.org", 6698), (made.Title, made.Config.Host, made.Config.Port));
        Assert.False(await Commands.TypedAsync(t.App, here, "/network add my NET irc.example.org"));
        Assert.True(await Commands.TypedAsync(t.App, made.Server, "/network set playback everything"));
        Assert.Equal(Irc.Net.PlaybackRange.Everything, made.Config.Playback);
        Assert.Same(made.Config, t.App.Settings.Networks[^1]);
        Assert.False(await Commands.TypedAsync(t.App, here, "/network remove My"));
        Assert.True(await Commands.TypedAsync(t.App, here, "/network remove My net"));
        Assert.Equal(count, t.App.Networks.Count);
    });

    [Fact]
    public void For_each_still_runs_an_alias_that_calls_itself() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var here = t.App.Current = t.Network.OpenChat("ann");
        t.App.Settings.Aliases["echo"] = "echo again $*";
        Assert.True(await Commands.TypedAsync(t.App, here, "/foreach query echo hello"));
        Assert.Equal("again hello", here.Lines[^1].Text);
    });

    [Theory]
    [InlineData("larger")]
    [InlineData("echo first; /larger")]
    [InlineData("/other")]
    [InlineData("/^larger")]
    [InlineData("/$0")]
    public void An_alias_cannot_run_a_menu_command_in_other_buffers(string body) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var client = new Client();
        t.App.Client = client;
        var here = t.App.Current = t.Network.OpenChat("ann");
        t.App.Settings.Aliases["mine"] = body;
        t.App.Settings.Aliases["other"] = "larger";
        Assert.False(await Commands.TypedAsync(t.App, here, "/foreach buffer /mine larger"));
        Assert.Equal(0, client.Count);
        Assert.DoesNotContain(t.App.Conversations.SelectMany(c => c.Lines), line => line.Text.StartsWith("first", StringComparison.Ordinal));
        Assert.StartsWith("/larger is for the buffer", here.Lines[^1].Text, StringComparison.Ordinal);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_menu_command_waits_for_its_own_answer(bool quiet) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var here = t.App.Current = t.Network.OpenChat("ann");
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool? hushed = null;
        t.App.Client = new Client
        {
            RunForCommandAsync = async silent =>
            {
                hushed = silent;
                await resume.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
                t.App.Announcer.Answer("Found it");
                return true;
            },
        };

        var before = here.Lines.Count;
        var request = Commands.TypedAsync(t.App, here, quiet ? "/^larger" : "/larger");
        try
        {
            await t.Until(() => hushed.HasValue || request.IsCompleted, "the command to start");
            Assert.False(request.IsCompleted);
            Assert.Equal(quiet, hushed);
            Assert.True(await Commands.TypedAsync(t.App, here, "/echo other answer"));
            Assert.Equal(["other answer"], here.Lines.Skip(before).Where(l => l.Kind != LineKind.Day).Select(l => l.Text));
        }
        finally
        {
            resume.TrySetResult();
        }

        Assert.True(await request.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        string[] expected = quiet ? ["other answer"] : ["other answer", "Found it"];
        Assert.Equal(expected, here.Lines.Skip(before).Where(l => l.Kind != LineKind.Day).Select(l => l.Text));
    });

    [Fact]
    public void What_the_interface_can_do_is_a_command() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var here = t.App.Networks[0].Server;
        Assert.False(await Commands.TypedAsync(t.App, here, "/larger"));
        var client = new Client();
        t.App.Client = client;

        // What is in a menu is for what is open, so it isn't done again and again for others.
        Assert.False(await Commands.TypedAsync(t.App, t.Network.Server, "/foreach buffer /larger"));
        Assert.Equal(0, client.Count);
        Assert.True(await Commands.TypedAsync(t.App, here, "/larger"));
        Assert.Equal(1, client.Count);
        Assert.False(await Commands.TypedAsync(t.App, here, "/smaller"));
        Assert.True(await Commands.TypedAsync(t.App, here, "/bind larger F9"));
        Assert.Equal("larger: F9", t.App.Announcer.Last);
        Assert.True(await Commands.TypedAsync(t.App, here, "/bind larger none"));
        Assert.Equal("larger: no shortcut", t.App.Announcer.Last);
        Assert.Equal("/larger ", Complete(here, "/larg"));
    });

    [Theory]
    [InlineData("ctrl+n", "Ctrl+N")]
    [InlineData("ctrl+k,   c", "Ctrl+K, C")]
    public void A_command_on_a_key_keeps_its_spaces(string typed, string kept) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.App.Client = new KeyClient(t.App);
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/bind " + typed + "  /say a  b"));
        Assert.Equal("/say a  b", t.App.Preferences.CommandKeys[kept]);
    });

    [Theory]
    [InlineData("Command+Delete", "Ctrl+Backspace")]
    [InlineData("Command+Forward Delete", "Ctrl+Delete")]
    [InlineData("Command+Forward Delete, Forward Delete, Forward Delete, Forward Delete", "Ctrl+Delete, Delete, Delete, Delete")]
    [InlineData("Command+Return", "Ctrl+Enter")]
    public void A_binding_keeps_the_same_name_and_says_the_keys_of_the_mac(string shown, string kept) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var before = Needs.IsMac;
        try
        {
            Needs.IsMac = () => true;
            t.App.Client = new KeyClient(t.App);
            async Task<string> Bind(string text)
            {
                Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/bind " + text));
                return t.App.Announcer.Last;
            }

            Assert.Equal($"{shown}: /say Delete", await Bind($"{shown} /say Delete"));
            Assert.Equal("/say Delete", t.App.Preferences.CommandKeys[kept]);
            Assert.Equal($"{shown}: /say Delete", await Bind(shown));
            Assert.Contains($"{shown}: /say Delete", await Bind("-list"), StringComparison.Ordinal);
            Assert.Equal($"{shown}: no command", await Bind("-delete " + shown));
            Assert.Empty(t.App.Preferences.CommandKeys);
        }
        finally
        {
            Needs.IsMac = before;
        }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_command_stays_until_the_action_can_take_its_keys(bool reserved) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var client = new KeyClient(t.App) { IsReserved = reserved };
        t.App.Client = client;
        Assert.Null(client.BindCommand("Ctrl+N", "/say hello"));
        Assert.Equal(!reserved, await Commands.TypedAsync(t.App, t.Network.Server, "/bind Ctrl+N networks"));
        if (reserved)
        {
            Assert.Equal("/say hello", t.App.Preferences.CommandKeys["Ctrl+N"]);
            Assert.Empty(Assert.Single(client.Actions).Keys);
        }
        else
        {
            Assert.Empty(t.App.Preferences.CommandKeys);
            Assert.Equal("Ctrl+N", Assert.Single(client.Actions).Keys);
        }
    });

    [Fact]
    public void Free_keys_come_over_once_and_stay_apart_after_saving()
    {
        var saved = System.Text.Json.JsonSerializer.Deserialize(
            """{"Preferences":{"CommandKeys":{"F1":"/say desktop"}}}""", SettingsJson.Default.Settings)!;
        var p = saved.Preferences;
        Assert.False(p.HasTerminalCommands);
        p.CommandKeys["F9"] = "/say either";
        p.CommandKeys["Ctrl+K"] = "/say desktop too";
        p.CommandKeys["terminal/Ctrl+K, C"] = "/clear";
        Shortcuts.StartTerminal(p, keys => keys == "F1" ? null : keys);
        var terminal = Shortcuts.CommandsFor(p, ClientKind.Cli);
        Assert.Equal(2, terminal.Count);
        Assert.Equal("/say either", terminal["F9"]);
        Assert.Equal("/clear", terminal["Ctrl+K, C"]);
        terminal.Remove("F9");
        terminal["F8"] = "/say terminal";
        Shortcuts.SetCommands(p, ClientKind.Cli, terminal);
        var desktop = Shortcuts.CommandsFor(p, ClientKind.Gui);
        Assert.Equal(3, desktop.Count);
        Assert.Equal("/say either", desktop["F9"]);
        desktop["F8"] = "/say desktop";
        Shortcuts.SetCommands(p, ClientKind.Gui, desktop);

        var loaded = saved.Copy().Preferences;
        Assert.True(loaded.HasTerminalCommands);
        Shortcuts.StartTerminal(loaded, keys => keys);
        Assert.Equal(terminal, Shortcuts.CommandsFor(loaded, ClientKind.Cli));
        Assert.Equal(desktop, Shortcuts.CommandsFor(loaded, ClientKind.Gui));
    }

    [Theory]
    [InlineData(ClientKind.Gui, "desktop", "terminal")]
    [InlineData(ClientKind.Cli, "terminal", "desktop")]
    public void Bind_says_only_what_the_keys_do_in_this_program(ClientKind kind, string here, string other) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.App.Kind = kind;
        t.App.Client = new KeyClient(t.App);
        var keys = t.App.Preferences.CommandKeys;
        keys["F8"] = "/say desktop";
        keys["terminal/F8"] = "/say terminal";
        var server = t.Network.Server;
        Assert.True(await Commands.TypedAsync(t.App, server, "/bind -list"));
        Assert.Contains("F8: /say " + here, t.App.Announcer.Last, StringComparison.Ordinal);
        Assert.DoesNotContain("/say " + other, t.App.Announcer.Last, StringComparison.Ordinal);
        Assert.DoesNotContain("terminal/", t.App.Announcer.Last, StringComparison.Ordinal);
        Assert.True(await Commands.TypedAsync(t.App, server, "/bind F8"));
        Assert.Equal("F8: /say " + here, t.App.Announcer.Last);
    });

    [Theory]
    [InlineData("Ctrl+Left /away lunch", "Ctrl+Left: /away lunch. Ctrl+Left usually moves by a word")]
    [InlineData("Ctrl+Left networks", "Ctrl+Left: networks. Ctrl+Left usually moves by a word")]
    [InlineData("networks Ctrl+Left", "networks: Ctrl+Left. Ctrl+Left usually moves by a word")]
    [InlineData("F10 /back", "F10: /back. F10 usually opens the menu")]
    public void Binding_keys_says_once_what_they_usually_do(string bind, string answer) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var client = new KeyClient(t.App);
        t.App.Client = client;
        Assert.Null(client.Bind("networks", ""));
        var here = t.Network.Server;
        Assert.True(await Commands.TypedAsync(t.App, here, "/bind " + bind));
        // A Mac shows Command.
        Assert.Equal(answer, t.App.Announcer.Last.Replace("Command", "Ctrl", StringComparison.Ordinal));
        Assert.True(await Commands.TypedAsync(t.App, here, "/bind Ctrl+Left"));
        Assert.DoesNotContain("usually", t.App.Announcer.Last, StringComparison.Ordinal);
    });

    [Fact]
    public void Keys_run_commands_and_take_each_others_place() => OneThread.Run(async () =>
    {
        Needs.IsMac = () => false;
        await using var t = new TestApp();
        var here = t.App.Networks[0].Server;
        var client = new KeyClient(t.App);
        t.App.Client = client;
        async Task<string> Bind(string text, bool isGood = true)
        {
            Assert.Equal(isGood, await Commands.TypedAsync(t.App, here, "/bind " + text));
            return t.App.Announcer.Last;
        }

        // A command goes on any keys, and whatever had them hears that it lost them.
        Assert.Equal("Ctrl+N: networks", await Bind("ctrl+n"));
        Assert.Equal("Ctrl+N: /away Lunch, no longer networks", await Bind("ctrl+n /away Lunch"));
        Assert.Equal("Ctrl+N: /away Lunch", await Bind("Ctrl+N"));
        Assert.Equal("Ctrl+N: networks, no longer /away Lunch", await Bind("Ctrl+N networks"));

        // More keys for something that has some already.
        Assert.Equal("F9: /networks", await Bind("F9 networks"));
        Assert.Equal("networks: Ctrl+N", await Bind("networks"));

        // Two keys, with or without a space between them.
        Assert.Equal("Ctrl+K, C: /clear", await Bind("ctrl+k,c /clear"));
        Assert.Equal("Ctrl+K, D: /back", await Bind("ctrl+k, d /back"));
        Assert.Contains("Ctrl+K, C: /clear", await Bind("ctrl+k"), StringComparison.Ordinal);
        Assert.Equal("Ctrl+K, C: no command", await Bind("-delete ctrl+k, c"));
        Assert.Equal("F8: nothing", await Bind("F8"));

        Assert.Equal("networks: no shortcut", await Bind("-delete Ctrl+N"));
        Assert.Equal("networks: Ctrl+N", await Bind("-reset Ctrl+N"));
        Assert.Equal("networks: no shortcut", await Bind("networks none"));
        Assert.Equal("networks: Ctrl+N", await Bind("-reset networks"));
        Assert.Contains("nosuch", await Bind("F7 nosuch", isGood: false), StringComparison.Ordinal);
        Assert.False(await Commands.TypedAsync(t.App, here, "/bind -delete F7"));
        Assert.Contains("Ctrl+K, D: /back", await Bind("-list"), StringComparison.Ordinal);

        // Alone, only what has keys. With -list, all that could have some.
        await Bind("networks none");
        Assert.DoesNotContain("networks:", await Bind(""), StringComparison.Ordinal);
        Assert.Contains("networks: no shortcut", await Bind("-list"), StringComparison.Ordinal);
        await Bind("networks default");
        Assert.Contains("networks: Ctrl+N", await Bind(""), StringComparison.Ordinal);

        Assert.True(await Commands.TypedAsync(t.App, here, "/input be right back"));
        Assert.Equal("be right back", client.Input);
        Assert.True(await Commands.KeyedAsync(t.App, here, "/input  now; then; /input !"));
        Assert.Equal("be right backnow; then!", client.Input);
    });

    [Theory]
    [InlineData("Ctrl+K,C", "Ctrl+K|C")]
    [InlineData("Ctrl+K, Ctrl+C", "Ctrl+K|Ctrl+C")]
    [InlineData("Ctrl+,", "Ctrl+,")]
    [InlineData("Ctrl+,,C", "Ctrl+,|C")]
    [InlineData("Ctrl+K,,", "Ctrl+K|,")]
    [InlineData("F9", "F9")]
    public void Shortcuts_of_two_keys_are_split(string text, string parts) => Assert.Equal(parts.Split('|'), Shortcuts.Split(text));

    /// <summary>A program whose shortcuts are any texts that look like some.</summary>
    private sealed class KeyClient(ChatApp app) : IClientActions
    {
        private string _networks = "Ctrl+N";

        public string Input { get; set; } = "";

        public IReadOnlyList<ClientAction> Actions => [new("networks", "Networks", _networks, () => true)];

        public bool IsReserved { get; init; }

        public string? Bind(string action, string? keys)
        {
            if (IsReserved)
            {
                return $"{keys} is reserved";
            }

            _networks = keys ?? "Ctrl+N";
            app.Preferences.CommandKeys.Remove(_networks);
            return null;
        }

        public string? BindCommand(string keys, string? command)
        {
            app.Preferences.CommandKeys.Remove(keys);
            if (command is not null)
            {
                app.Preferences.CommandKeys[keys] = command;
                _networks = _networks == keys ? "" : _networks;
            }

            return null;
        }

        public string? UsualKeyUse(string keys) => keys switch
        {
            "Ctrl+Left" => (OperatingSystem.IsMacOS() ? "Command" : "Ctrl") + "+Left usually moves by a word",
            "F10" => "F10 usually opens the menu",
            _ => null,
        };

        public string? KeyOf(string text)
        {
            if (text == "Ctrl+Left")
            {
                return text;
            }

            if (text.StartsWith("Command+", StringComparison.Ordinal))
            {
                return text switch
                {
                    "Command+Delete" => "Ctrl+Backspace",
                    "Command+Forward Delete" => "Ctrl+Delete",
                    "Command+Forward Delete, Forward Delete, Forward Delete, Forward Delete" => "Ctrl+Delete, Delete, Delete, Delete",
                    "Command+Return" => "Ctrl+Enter",
                    _ => null,
                };
            }

            var parts = Shortcuts.Split(text);
            return Array.TrueForAll(parts, p => p.Length < 7 && !p.Contains(' ', StringComparison.Ordinal) && !p.Contains('/', StringComparison.Ordinal)
                && (p.Contains('+', StringComparison.Ordinal) || p.Length < 3)) && !text.StartsWith('-')
                ? string.Join(", ", parts.Select(p => string.Join('+', p.Split('+').Select(w => char.ToUpperInvariant(w[0]) + w[1..])))) : null;
        }

        public ClientAction? ActionWith(string keys) => keys == _networks ? Actions[0] : null;

        public ClientAction? ResetKeys(string keys)
        {
            if (keys != "Ctrl+N")
            {
                return null;
            }

            Bind("networks", null);
            return Actions[0];
        }
    }

    private sealed class Client : IClientActions
    {
        public string Input { get; set; } = "";

        private string _keys = "Ctrl++";

        public HelpText? Helped { get; private set; }

        public bool HasHelp { get; init; }

        public bool OpensHelp { get; set; }

        public bool ShowHelp(HelpText text)
        {
            Helped = text;
            return HasHelp;
        }

        public int Count { get; private set; }

        public Func<bool, Task<bool>>? RunForCommandAsync { get; init; }

        public IReadOnlyList<ClientAction> Actions =>
        [
            new("larger", "Larger text", _keys, () => ++Count > 0) { RunForCommandAsync = RunForCommandAsync }, new("smaller", "Smaller text", "", () => false),
        ];

        public string? Bind(string action, string? keys)
        {
            _keys = keys ?? "Ctrl++";
            return null;
        }
    }

    private static string? Complete(Conversation where, string text, int times = 1)
    {
        var completion = Completion.Start(where, text, text.Length);
        for (var i = 0; i < times; i++)
        {
            completion?.Move(1);
        }

        return completion?.Text;
    }

    [Theory]
    [InlineData("/help join", "Help for join", "/join ")]
    [InlineData("/help notifications", "Help for notifications", "/notifications ")]
    [InlineData("/help speech", "Help for speech", "")]
    [InlineData("/help timestamps", "Help for timestamps", "")]
    [InlineData("/help set timestamps", "Help for set timestamps", "timestamps: ")]
    [InlineData("/help topics", "Help for topics", "Topics: ")]
    [InlineData("/help screenreaders", "Help for screenreaders", "With a screen reader")]
    [InlineData("/help screen readers", "Help for screen readers", "With a screen reader")]
    [InlineData("/help nothing_like_this", null, null)]
    public void Help_is_read_apart_when_wanted(string typed, string? title, string? starts) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var client = new Client { HasHelp = true };
        t.App.Client = client;
        var a = t.Network.Open("#a", ConversationKind.Channel);
        await Commands.TypedAsync(t.App, a, typed);
        Assert.Null(client.Helped);
        var before = a.Lines.Count;
        var said = a.Lines.Where(l => l.Kind == LineKind.Info).Select(l => l.Text).ToList();
        Assert.NotEmpty(said);

        client.OpensHelp = true;
        await Commands.TypedAsync(t.App, a, typed);
        Assert.Equal(title, client.Helped?.Title);
        if (client.Helped is { } text)
        {
            Assert.StartsWith(starts!, text.Lines[0], StringComparison.Ordinal);
            Assert.Equal(before, a.Lines.Count);
            Assert.Equal(said, text.Lines);
        }
    });

    [Fact]
    public void The_terminal_has_subjects_of_its_own() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Assert.Null(Help.Topic("pager", t.App));
        t.App.Kind = ClientKind.Cli;
        Assert.Equal("Long texts in a pager", Help.Topic("pager", t.App)?.Title);
        Assert.Equal("Long texts in a pager", Commands.HelpAbout(t.App, t.Network.Server, "pager")?.Lines[0]);
        Assert.EndsWith("pager", Commands.HelpAbout(t.App, t.Network.Server, "screen readers")!.Lines[^1], StringComparison.Ordinal);
    });

    /// <summary>In a terminal the time on the screen is what counts, and a desktop's colors aren't known.</summary>
    [Fact]
    public void Settings_fit_a_terminal() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.App.Client = new ExtensionWindowTests.Program { HasWindows = false };
        t.App.Kind = ClientKind.Cli;
        async Task<string> Say(string line)
        {
            _ = await Commands.TypedAsync(t.App, t.Network.Server, line);
            return t.Network.Server.Lines[^1].Text;
        }

        var p = t.App.Preferences;
        Assert.Equal("timestamps: off", await Say("/set timestamps off"));
        Assert.Equal((TimePlace.None, TimePlace.None), (p.ShownTime, p.ListTime));
        Assert.Equal("timestamps: on", await Say("/toggle timestamps"));
        Assert.Equal((TimePlace.Before, TimePlace.Before), (p.ShownTime, p.ListTime));

        // Where it already is, on doesn't move it.
        _ = await Say("/set timestamp_screen after");
        _ = await Say("/set timestamps on");
        Assert.Equal(TimePlace.After, p.ShownTime);
        _ = await Say("/set -default timestamps");
        Assert.NotEqual(TimePlace.None, p.ShownTime);

        var offered = Options.Offered(t.App);
        Assert.DoesNotContain(offered, o => o.Name is "colortheme_day" or "colortheme_night");
        Assert.DoesNotContain("tabs", offered.Single(o => o.Name == "activity_colors").About, StringComparison.Ordinal);
        Assert.DoesNotContain("message box", offered.Single(o => o.Name == "autofocus_query").About, StringComparison.Ordinal);
        Assert.Contains("only for an AppleCat with windows", await Say("/colortheme night Twilight"), StringComparison.Ordinal);
        Assert.DoesNotContain(t.Network.Server.Lines, l => l.Text.Contains("night", StringComparison.Ordinal) && l.IsAnswer && l.Text.StartsWith("While", StringComparison.Ordinal));
        Assert.Empty(SettingWords.InTerminalNames.Except(Options.Program.Select(o => o.Name)));
    });

    /// <summary>The desktop and the terminal share a file, and what is changed in the terminal doesn't change the desktop.</summary>
    [Fact]
    public void The_terminal_keeps_its_own_settings() => OneThread.Run(async () =>
    {
        var through = Options.OfSystem("speech", "speech_through", "Which screen reader", "auto", "orca", "fenrir");
        async Task<TestApp> Terminal(Preferences preferences)
        {
            var next = new TestApp();
            await Task.Yield();
            next.App.Settings.Preferences = preferences;
            next.App.SystemSettings = [through];
            next.App.KeepTerminalSettings();
            return next;
        }

        static string Json(Preferences p)
        {
            var its = p.Copy();
            foreach (var key in its.OfSystem.Keys.Where(k => k.StartsWith("terminal.", StringComparison.Ordinal)).ToList())
            {
                its.OfSystem.Remove(key);
            }

            // A pattern that isn't in use is only remembered for the next time.
            its.TimePattern = its.TimeFormat == TimeFormat.Custom ? its.TimePattern : "";
            return System.Text.Json.JsonSerializer.Serialize(its, SettingsJson.Default.Preferences);
        }

        var desktop = new Preferences { Layout = MessageLayout.Columns, ColorTheme = new ColorTheme { Name = "Plum" }, DayColorTheme = "Plum" };
        Assert.Null(through.Write(desktop, "orca"));
        var before = Json(desktop);
        await using (var same = await Terminal(desktop.Copy()))
        {
            // Until something is changed, nothing is kept for the terminal.
            Assert.DoesNotContain(same.App.WithoutSecrets().Preferences.OfSystem.Keys, k => k.StartsWith("terminal.", StringComparison.Ordinal));
        }

        // Each by itself: the desktop has all as before, and the next start of the terminal has the change.
        List<string> wrong = [];
        var count = 0;
        await using (var t = await Terminal(desktop.Copy()))
        {
            foreach (var setting in TerminalPreferences.Use(desktop.Copy(), [through]).Own)
            {
                foreach (var value in setting.Choices.IsEmpty ? ["1", "7", "words"] : setting.Choices)
                {
                    t.App.Settings.Preferences = desktop.Copy();
                    if (setting.Write(t.App.Preferences, value) is not null)
                    {
                        continue;
                    }

                    count++;
                    var changed = Json(t.App.Preferences);
                    var saved = t.App.WithoutSecrets().Preferences;
                    if (Json(saved) != before)
                    {
                        wrong.Add($"{setting.Name} {value} changes the desktop");
                    }

                    TerminalPreferences.Use(saved, [through]);
                    if (Json(saved) != changed)
                    {
                        wrong.Add($"{setting.Name} {value} is lost");
                    }
                }
            }

            Assert.Empty(wrong);
            Assert.InRange(count, 200, 5000);
            t.App.Settings.Preferences = desktop.Copy();
            t.App.Client = new ExtensionWindowTests.Program { HasWindows = false };
            _ = await Commands.TypedAsync(t.App, t.Network.Server, "/colortheme default");
            _ = await Commands.TypedAsync(t.App, t.Network.Server, "/set quit_message Bye");
            var file = t.App.WithoutSecrets().Preferences;

            // Colors stay apart, and what is about you and others is shared.
            Assert.Equal(("Plum", "Plum"), (file.ColorTheme?.Name, file.DayColorTheme));
            Assert.Contains("Bye", Options.Program.Single(o => o.Name == "quit_message").Read(file), StringComparison.Ordinal);

            // The same as the desktop is a choice too, which stays when the desktop changes.
            file.ColorTheme = null;
            TerminalPreferences.Use(file, []);
            Assert.Null(file.ColorTheme);
        }
    });

    /// <summary>Every link in the help goes somewhere, and what it opens is what /help and that name says.</summary>
    [Fact]
    public void Links_in_the_help_open_other_help() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var a = t.Network.Open("#a", ConversationKind.Channel);
        List<string> wrong = [];
        var count = 0;
        foreach (var name in Commands.All.Select(c => c.Name).Concat(Help.AllTopics.Select(h => h.Name)).Concat(SettingSections.In(t.App)).Append("topics").Distinct())
        {
            if (Commands.HelpAbout(t.App, a, name) is not { } text)
            {
                continue;
            }

            foreach (var link in text.Body.Split("href=\"")[1..].Select(l => l[..l.IndexOf('"', StringComparison.Ordinal)]).Distinct())
            {
                count++;
                if (HelpText.AskedBy(link) is not { } asked || text.Find(asked) is not { Lines.IsEmpty: false })
                {
                    wrong.Add($"{name}: {link}");
                }
            }
        }

        Assert.True(wrong.Count == 0, string.Join("; ", wrong));
        Assert.InRange(count, 500, 20_000);
        Assert.Empty(a.Lines);
        Assert.Contains("See also <a href=\"#help-channel\">channel</a>, <a href=\"#help-part\">part</a>, ", Commands.HelpAbout(t.App, a, "join")!.Body, StringComparison.Ordinal);
        Assert.Contains("<p><a href=\"#help-timestamp_format\">timestamp_format</a>: ", Commands.HelpAbout(t.App, a, "timestamps")!.Body, StringComparison.Ordinal);
        Assert.Equal("set timestamps", HelpText.AskedBy("about:blank#help-set%20timestamps"));
        Assert.Null(HelpText.AskedBy("https://example.org/#join"));
    });

    [Fact]
    public void Help_answers_in_the_list_where_there_is_no_window_for_it() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var client = new Client();
        t.App.Client = client;
        client.OpensHelp = true;
        var a = t.Network.Open("#a", ConversationKind.Channel);
        await Commands.TypedAsync(t.App, a, "/help join");
        Assert.NotEmpty(a.Lines);
    });

    [Theory]
    [InlineData("/")]
    [InlineData("/set ")]
    [InlineData("/toggle ")]
    [InlineData("/help ")]
    [InlineData("/beep ")]
    [InlineData("/alias ")]
    [InlineData("/znc ")]
    [InlineData("/ns ")]
    public void Names_are_offered_in_the_order_of_the_alphabet(string typed) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var a = t.Network.Open("#a", ConversationKind.Channel);
        var names = Completion.Start(a, typed, typed.Length)!.Choices.Where(c => !c.StartsWith('-')).Select(c => c.ToLowerInvariant()).ToList();
        Assert.True(names.Count > 5);
        Assert.Equal(names.Order(StringComparer.Ordinal), names);
    });

    [Fact]
    public void Tab_puts_the_topic_after_its_command() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var a = t.Network.Open("#a", ConversationKind.Channel);
        Assert.Null(Complete(a, "/topic "));
        a.Topic = "Cats  and naps";
        a.FormattedTopic = "\u0002Cats\u0002  and naps";
        Assert.Equal("/topic \u0002Cats\u0002  and naps", Complete(a, "/topic "));
        Assert.Equal("/topic #A \u0002Cats\u0002  and naps", Complete(t.Network.Server, "/topic #A "));
        Assert.Null(Complete(t.Network.Server, "/topic "));
        Assert.Null(Completion.Start(a, "/topic new", 7));

        // The colors are left out of what is said, and are gone when the topic has changed since.
        var completion = Completion.Start(a, "/topic ", 7)!;
        completion.Move(1);
        Assert.Equal(("Cats  and naps", false), (completion.Chosen, completion.HasNext));
        a.Topic = "Dogs";
        Assert.Equal("/topic Dogs", Complete(a, "/topic "));

        // Tab after the name alone finishes it, and then goes on.
        Assert.True(Completion.Start(a, "/cycl", 5)!.HasNext);
    });

    [Fact]
    public void Tab_finishes_commands_and_what_goes_with_them() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var here = t.App.Networks[0].Server;
        Assert.Equal("/toggle ", Complete(here, "/togg"));
        Assert.Equal("/set speech_levels ", Complete(here, "/set speech_l"));
        Assert.Equal("/set theme system ", Complete(here, "/set theme "));
        Assert.Equal("/set theme dark ", Complete(here, "/set theme d"));
        Assert.Equal("/set hide_levels JOINS ", Complete(here, "/set hide_levels jo"));
        Assert.Equal("/set hide_levels JOINS PARTS ", Complete(here, "/set hide_levels JOINS pa"));
        Assert.Equal("/set zoom 100 ", Complete(here, "/set zoom "));
        Assert.Equal("/buffer hidelevel ", Complete(here, "/buffer hi"));
        Assert.Equal("/speech off ", Complete(here, "/speech of"));
        Assert.Equal("/network set playback none ", Complete(here, "/network set playback n"));
        Assert.True(await Commands.TypedAsync(t.App, here, "/network add My big net irc.example.org"));
        Assert.Equal("/connect My big net ", Complete(here, "/connect m"));
        Assert.Equal("/connect My big net ", Complete(here, "/connect My bi"));

        // Nothing to offer means that Tab goes on to the next control.
        Assert.Null(Complete(here, ""));
        Assert.Null(Complete(here, "/set nothing_like_it "));
    });

    [Theory]
    [InlineData("speak x")]
    [InlineData("/speak x")]
    [InlineData("tellme x")]
    public void A_timer_runs_its_command_with_or_without_a_slash(string command) => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config("#a"), clock: clock) { Server = server };
        _ = t.Network.ConnectAsync();
        await server.Accept();
        await server.Send(":me!u@h JOIN #a");
        await t.Until(() => t.Network.Find("#a")?.IsIn == true, "joined");
        var here = t.Conversation("#a");
        t.App.Settings.Aliases["Tellme"] = "/speak $*";
        Assert.True(await Commands.TypedAsync(t.App, here, $"/timer tea 1 60 {command}"));
        t.Listener.Take();
        clock.Advance(TimeSpan.FromMinutes(1));
        t.App.Tick();
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/raw END"));
        await server.Expect("END");
        Assert.DoesNotContain(server.Received, l => l.StartsWith("PRIVMSG", StringComparison.Ordinal));
        Assert.Contains(here.Lines, l => l.Text == "x");
        Assert.Contains(t.Listener.Take(), l => l.EndsWith('x'));
    });

    [Theory]
    [InlineData("hello all")]
    [InlineData("/noSuchCommand x")]
    [InlineData("//speak x")]
    public void A_timer_needs_a_command(string command) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var here = t.Network.OpenChat("ann");
        Assert.False(await Commands.TypedAsync(t.App, here, $"/timer tea 1 60 {command}"));
        Assert.Equal("Which command? To say something, use /say TEXT", here.Lines[^1].Text);
        Assert.Empty(t.App.Timers);
    });

    [Fact]
    public void A_timer_returns_to_a_channel_that_opens_again() => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var t = new TestApp(clock: clock);
        var first = t.Network.Open("#a", ConversationKind.Channel);
        Assert.True(await Commands.TypedAsync(t.App, first, "/timer tea 0 60 /echo Tea"));
        await t.Network.CloseAsync(first);
        clock.Advance(TimeSpan.FromMinutes(1));
        t.App.Tick();
        Assert.Contains(t.Network.Server.Lines, l => l.Text == "Tea");
        var again = t.Network.Open("#A", ConversationKind.Channel);
        clock.Advance(TimeSpan.FromMinutes(1));
        t.App.Tick();
        Assert.Contains(again.Lines, l => l.Text == "Tea");
        Assert.Single(t.Network.Server.Lines, l => l.Text == "Tea");
    });

    [Fact]
    public void A_timer_stops_when_its_own_buffer_closes() => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var t = new TestApp(clock: clock);
        var here = t.App.AddWindow("Pets", Levels.None)!;
        Assert.True(await Commands.TypedAsync(t.App, here, "/timer tea 0 60 /echo Tea"));
        t.App.CloseWindow(here);
        t.Listener.Take();
        clock.Advance(TimeSpan.FromMinutes(1));
        t.App.Tick();
        Assert.Empty(t.App.Timers);
        Assert.DoesNotContain(here.Lines, l => l.Text == "Tea");
        Assert.Contains(t.Listener.Take(), l => l.Contains("tea stopped", StringComparison.Ordinal));
    });

    [Fact]
    public void A_timer_runs_as_often_as_it_should() => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var t = new TestApp(clock: clock);
        var here = t.App.Networks[0].Server;
        Assert.True(await Commands.TypedAsync(t.App, here, "/timer tea 2 60 /echo tea time"));
        int Count() => here.Lines.Count(l => l.Text == "tea time");
        var changes = 0;
        t.App.TimersChanged += () => changes++;
        t.App.Tick();
        Assert.Equal((0, 0), (Count(), changes));
        for (var i = 1; i < 5; i++)
        {
            clock.Advance(TimeSpan.FromSeconds(61));
            t.App.Tick();
            Assert.Equal(Math.Min(i, 2), Count());
        }

        // A list of them is told each time that one runs, starts or stops.
        Assert.Empty(t.App.Timers);
        Assert.Equal(2, changes);
        Assert.False(await Commands.TypedAsync(t.App, here, "/timer tea off"));
        Assert.Equal(2, changes);
        Assert.True(await Commands.TypedAsync(t.App, here, "/timer tea 0 60 /echo tea time"));
        Assert.True(await Commands.TypedAsync(t.App, here, "/timer TEA off"));
        Assert.True(await Commands.TypedAsync(t.App, here, "/timer off"));
        Assert.Equal(5, changes);
    });
}
