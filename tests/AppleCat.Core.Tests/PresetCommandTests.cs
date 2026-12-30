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

namespace AppleCat.Core.Tests;

/// <summary>What the settings have a button for: presets, themes of one's own, and putting all back.</summary>
public sealed class PresetCommandTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("applecat-test-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static Task<bool> Type(TestApp t, string text) => Commands.TypedAsync(t.App, t.Network.Server, text);

    private static string Last(TestApp t) => t.Network.Server.Lines[^1].Text;

    private static string? Complete(TestApp t, string text)
    {
        var completion = Completion.Start(t.Network.Server, text, text.Length);
        completion?.Move(1);
        return completion?.Text;
    }

    [Fact]
    public void Formats_are_chosen_from_presets() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var p = t.App.Preferences;
        Assert.True(await Type(t, "/format speech 2"));
        Assert.Equal("{nick} says {message}", p.SpeechFormats.Message);
        Assert.Equal("What is spoken: With says, ann says hello", Last(t));
        Assert.True(await Type(t, "/format messages classic"));
        Assert.Equal((MessageLayout.Custom, "{time} <{sign}{nick}> {message}"), (p.Layout, p.ListFormats.Message));
        Assert.True(await Type(t, "/format reading \"Without roles\""));
        Assert.Equal("{nick}: {message}[, {mention}]", p.ReadFormats.Message);
        Assert.True(await Type(t, "/format"));
        Assert.Contains(t.Network.Server.Lines, l => l.Text.StartsWith("What messages look like, /format messages: Classic", StringComparison.Ordinal));
        Assert.True(await Type(t, "/format list"));
        Assert.Contains(t.Network.Server.Lines, l => l.Text.StartsWith("4. Time last", StringComparison.Ordinal));

        // What the user wrote isn't lost by mistake.
        p.SpeechFormats.Message = "{nick} purrs {message}";
        Assert.False(await Type(t, "/format speech 1"));
        Assert.Equal("{nick} purrs {message}", p.SpeechFormats.Message);
        Assert.True(await Type(t, "/format speech 1 -yes"));
        Assert.Equal("", p.SpeechFormats.Message);
        Assert.False(await Type(t, "/format speech 99"));
        Assert.False(await Type(t, "/format smell 1"));
        Assert.Equal("/format speech ", Complete(t, "/format sp"));
        Assert.Equal("/format messages Time in brackets, [14:05] ann: hello ", Complete(t, "/format messages Time i"));
    });

    [Fact]
    public void All_colors_go_back_at_once() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.App.Preferences.Colors["irc4"] = "#FF6060";
        Assert.True(await Type(t, "/colors -reset"));
        Assert.Single(t.App.Preferences.Colors);
        Assert.Contains("1 color that you chose", Last(t), StringComparison.Ordinal);
        Assert.True(await Type(t, "/colors -reset -yes"));
        Assert.Empty(t.App.Preferences.Colors);
        Assert.Equal("All colors are the default ones", Last(t));
        Assert.True(await Type(t, "/colors -all"));
    });

    [Fact]
    public void All_shortcuts_go_back_at_once() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var p = t.App.Preferences;
        t.App.Client = new Client(p);
        Assert.True(await Type(t, "/bind -reset -all"));
        Assert.Equal("All shortcuts are the usual ones", Last(t));
        (p.Keys["search"], p.Keys["networks"]) = ("F7", "");
        p.CommandKeys["Ctrl+N"] = "/away";
        Assert.True(await Type(t, "/bind -reset -all"));
        Assert.StartsWith("1 shortcut that you changed", Last(t), StringComparison.Ordinal);
        Assert.Equal("F7", p.Keys["search"]);
        Assert.True(await Type(t, "/bind -reset -all -yes"));
        Assert.Equal("1 shortcut is the usual again", Last(t));

        // A command keeps the keys that it has.
        Assert.Equal(("networks", ""), (p.Keys.Single().Key, p.Keys.Single().Value));
        Assert.Equal("/away", p.CommandKeys["Ctrl+N"]);
    });

    [Theory]
    [InlineData(ClientKind.Gui, "", "terminal/")]
    [InlineData(ClientKind.Cli, "terminal/", "")]
    public void A_reset_leaves_the_other_programs_shortcuts_alone(ClientKind kind, string own, string other) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var p = t.App.Preferences;
        t.App.Kind = kind;
        t.App.Client = new Client(p, own);
        p.Keys[own + "search"] = "F7";
        p.Keys[own + "networks"] = "";
        p.Keys[other + "search"] = "F9";
        p.Keys["unloaded"] = "F8";
        p.CommandKeys[own + "Ctrl+N, C"] = "/away";
        p.CommandKeys[other + "Ctrl+F"] = "/back";
        Assert.True(await Type(t, "/bind -reset -all"));
        Assert.StartsWith("1 shortcut that you changed", Last(t), StringComparison.Ordinal);
        Assert.Equal("F7", p.Keys[own + "search"]);
        Assert.Equal("F9", p.Keys[other + "search"]);
        Assert.True(await Type(t, "/bind -reset -all -yes"));
        Assert.Equal("1 shortcut is the usual again", Last(t));
        Assert.False(p.Keys.ContainsKey(own + "search"));
        Assert.Empty(p.Keys[own + "networks"]);
        Assert.Equal("F9", p.Keys[other + "search"]);
        Assert.Equal("F8", p.Keys["unloaded"]);
        Assert.Equal("/away", p.CommandKeys[own + "Ctrl+N, C"]);
        Assert.Equal("/back", p.CommandKeys[other + "Ctrl+F"]);
    });

    [Fact]
    public void Sound_profiles_are_renamed() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Assert.True(await Type(t, "/soundprofile save Late night"));
        Assert.True(await Type(t, "/soundprofile rename Late night Evening"));
        Assert.Equal("Late night renamed to Evening", Last(t));
        Assert.Equal("Evening", SoundProfiles.Current(t.App.Preferences).Name);
        Assert.True(await Type(t, "/soundprofile rename Evening \"Very late\""));
        Assert.False(await Type(t, "/soundprofile rename Essentials Mine"));
        Assert.False(await Type(t, "/soundprofile rename \"Very late\" Essentials"));
        Assert.False(await Type(t, "/soundprofile rename \"Very late\""));
        Assert.Equal(["Very late"], t.App.Preferences.OwnSoundProfiles.Keys);
        Assert.Equal("/soundprofile rename Very late ", Complete(t, "/soundprofile rename "));
    });

    [Fact]
    public void Own_sounds_become_a_theme_that_can_be_tried() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: _folder);
        Assert.False(await Type(t, "/soundtheme save Mine"));
        var sound = Path.Combine(_folder, "purr.wav");
        await File.WriteAllTextAsync(sound, "purr");
        t.App.Preferences.SoundFiles[SoundEvent.Mention] = sound;
        var file = Path.Combine(_folder, "my theme.zip");
        Assert.True(await Type(t, $"/soundtheme save -author \"Ann Cat\" My sounds \"{file}\""));
        Assert.False(await Type(t, $"/soundtheme save My sounds \"{file}\""));
        Assert.True(await Type(t, "/soundtheme save My sounds"));
        Assert.True(File.Exists(Path.Combine(t.App.LogFolder, "My sounds.zip")));
        var theme = SoundThemes.Add(_folder, file);
        Assert.Equal("My sounds, by Ann Cat", theme.Title);

        t.Sounds.Clear();
        List<(SoundEvent, int)> tried = [];
        t.App.SoundTried += (its, files) => tried.Add((its, files.Count));
        Assert.True(await Type(t, "/soundtheme play -theme \"My sounds\" mention"));
        Assert.True(await Type(t, "/soundtheme play -theme default mention"));
        Assert.Equal([(SoundEvent.Mention, 1), (SoundEvent.Mention, 0)], tried);
        Assert.Empty(t.Sounds);
        Assert.False(await Type(t, "/soundtheme play -theme Nothing mention"));
        Assert.Equal("/soundtheme play -theme \"My sounds\" ", Complete(t, "/soundtheme play -theme "));
    });

    [Fact]
    public void Options_do_what_the_words_did() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var cats = t.Network.Open("#cats", ConversationKind.Channel);
        Assert.True(await Commands.TypedAsync(t.App, cats, "/filter -here free coins"));
        Assert.True(await Commands.TypedAsync(t.App, cats, "/filter -here lottery"));
        Assert.Equal(["free coins", "lottery"], cats.Filters);
        Assert.True(await Commands.TypedAsync(t.App, cats, "/filter -here -lottery"));
        Assert.Equal(["free coins"], cats.Filters);
        Assert.True(await Commands.TypedAsync(t.App, cats, "/filter here"));
        Assert.Equal(["here"], t.App.Preferences.Filters);
        Assert.True(await Commands.TypedAsync(t.App, cats, "/filter -here"));
        Assert.Equal(["here"], t.App.Preferences.Filters);
        Assert.True(await Commands.TypedAsync(t.App, cats, "/filter - here"));
        Assert.Empty(t.App.Preferences.Filters);
        Assert.True(await Type(t, "/markread -all"));
        Assert.True(await Type(t, "/clear -all"));
        Assert.Empty(cats.Lines);
    });

    private sealed class Client(Preferences preferences, string prefix = "") : IClientActions
    {
        private static readonly (string Name, string Keys)[] Usual = [("networks", "Ctrl+N"), ("search", "Ctrl+F")];

        public string Input { get; set; } = "";

        public IReadOnlyList<ClientAction> Actions => [.. Usual.Select(u => new ClientAction(u.Name, u.Name, preferences.Keys.GetValueOrDefault(prefix + u.Name, u.Keys), () => true))];

        public string? Bind(string action, string? keys) => null;

        public ClientAction? ActionWith(string keys) => Actions.FirstOrDefault(a => a.Keys == keys);
    }
}
