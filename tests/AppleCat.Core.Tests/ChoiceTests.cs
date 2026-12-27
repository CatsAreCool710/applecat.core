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

using System.IO.Compression;
using AppleCat.Irc.Protocol;

namespace AppleCat.Core.Tests;

/// <summary>Settings that differ by network, private chats, sound presets and themes, and skin tones.</summary>
public sealed class ChoiceTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("applecat-themes").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void A_network_has_its_own_value_for_settings_of_the_program() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        async Task Type(string text) => Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, text), t.App.Announcer.Last);
        Assert.Same(t.App.Preferences, t.Network.Preferences);
        await Type("/network set speech_own off");
        Assert.False(t.Network.Preferences.SpeaksOwnMessages);
        Assert.True(t.App.Preferences.SpeaksOwnMessages);

        // What isn't its own still follows the program.
        await Type("/set speech_mentions off");
        Assert.False(t.Network.Preferences.SpeaksMentions);
        await Type("/network set speech_own default");
        Assert.True(t.Network.Preferences.SpeaksOwnMessages);
        Assert.Empty(t.Network.Config.Own);
    });

    [Fact]
    public void Settings_are_listed_by_section_and_put_back() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        async Task<string> Type(string text, bool isDone = true)
        {
            Assert.Equal(isDone, await Commands.TypedAsync(t.App, t.Network.Server, text));
            return t.App.Announcer.Last;
        }

        Assert.All(Options.Program, o => Assert.NotEmpty(o.Section));
        Assert.StartsWith("Sections: speech, timestamps, windows", await Type("/set -section"), StringComparison.Ordinal);
        Assert.EndsWith("settings listed", await Type("/set -section timestamps"), StringComparison.Ordinal);
        Assert.Contains(t.App.Current!.Lines, l => l.Text.StartsWith("time", StringComparison.Ordinal));
        Assert.Contains("There is no section cats", await Type("/set -section cats", false), StringComparison.Ordinal);
        Assert.Equal("sounds: off", await Type("/set -clear sounds"));
        Assert.Equal("sounds: on", await Type("/set -default sounds"));
        Assert.Contains("no default", await Type("/chanset -default muted", false), StringComparison.Ordinal);
    });

    [Fact]
    public void Writing_to_someone_opens_a_chat_only_if_wanted() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");
        t.App.Preferences.OpensOwnChats = false;
        await Commands.TypedAsync(t.App, t.Network.Server, "/msg ann hello");
        await server.Expect("PRIVMSG ann");
        await t.Until(() => t.Network.Server.Lines.Any(l => l.Text.Contains("hello", StringComparison.Ordinal)), "shown here");
        Assert.Null(t.Network.Find("ann"));
        t.App.Preferences.OpensOwnChats = true;
        await Commands.TypedAsync(t.App, t.Network.Server, "/msg ann again");
        await t.Until(() => t.Network.Find("ann") is not null, "its own chat");
    });

    [Fact]
    public void Old_private_chats_close() => OneThread.Run(async () =>
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var t = new TestApp(clock: clock);
        var (ann, bob) = (t.Network.OpenChat("ann"), t.Network.OpenChat("bob"));
        bob.Draft = "not sent yet";
        clock.Advance(TimeSpan.FromMinutes(61));
        t.App.Tick();
        Assert.NotNull(t.Network.Find("ann"));
        t.App.Preferences.ChatsCloseAfter = 60;
        t.App.Current = t.Network.Server;
        t.App.Tick();
        await t.Until(() => t.Network.Find("ann") is null, "closed");
        Assert.NotNull(t.Network.Find("bob"));
        Assert.Equal("ann", ann.Name);
    });

    [Fact]
    public void Presets_turn_on_what_belongs_together()
    {
        var p = new Preferences();
        Assert.Null(SoundPresets.Now(p));
        foreach (var preset in Enum.GetValues<SoundPreset>())
        {
            SoundPresets.Use(p, preset);
            Assert.Equal(preset, SoundPresets.Now(p));
            Assert.True(preset is SoundPreset.None or SoundPreset.Essentials || SoundPresets.Of(preset).IsProperSupersetOf(SoundPresets.Of(preset - 1)));
        }

        SoundPresets.Use(p, SoundPreset.Essentials);
        Assert.True(Sounds.IsOn(p, SoundEvent.ConnectFailed) && !Sounds.IsOn(p, SoundEvent.Message));
        SoundPresets.Use(p, SoundPreset.None);
        Assert.True(!p.PlaysSounds && Sounds.IsOn(p, SoundEvent.ConnectFailed));
    }

    [Fact]
    public void A_theme_comes_from_a_zip_file() => OneThread.Run(async () =>
    {
        string Zip(params (string Name, string Text)[] files)
        {
            var path = Path.Combine(_folder, Guid.NewGuid() + ".zip");
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            foreach (var (name, text) in files)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(text);
            }

            return path;
        }

        await using var t = new TestApp(folder: _folder);
        const string About = "Name: Beeps\nAuthor: Jane\nDescription: Short";
        var theme = SoundThemes.Add(_folder, Zip(("beeps/Theme.TXT", About), ("beeps/own_message.WAV", "one"), ("other/own_message.wav", "two"), ("../../join.ogg", "j"), ("cats.wav", "no"), ("part.exe", "no")));
        Assert.Equal(("Beeps, by Jane", "Short"), (theme.Title, theme.Description));
        Assert.Equal([SoundEvent.OwnMessage, SoundEvent.Join], theme.Files.Keys.Order());
        Assert.Equal("one", File.ReadAllText(theme.Files[SoundEvent.OwnMessage]));
        Assert.All(theme.Files.Values, f => Assert.StartsWith(Path.Combine(_folder, "themes", theme.Id), f, StringComparison.Ordinal));

        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/soundtheme beeps"));
        Assert.Equal(theme.Id, t.App.Preferences.SoundTheme);
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/soundtheme add " + Zip(("theme.txt", About.ToUpperInvariant()), ("kick.wav", "k"))));
        Assert.Equal([SoundEvent.Kick], Assert.Single(SoundThemes.List(_folder)).Files.Keys);
        Assert.Throws<InvalidDataException>(() => SoundThemes.Add(_folder, Zip(("kick.wav", "k"))));
        Assert.Throws<InvalidDataException>(() => SoundThemes.Add(_folder, Zip(("theme.txt", "Name: x"), ("kick.wav", "k"))));
        Assert.Throws<InvalidDataException>(() => SoundThemes.Add(_folder, Zip(("theme.txt", About), ("kick.wav", new string('k', (5 * 1024 * 1024) + 1)))));
        Assert.Single(SoundThemes.List(_folder));

        var shared = Path.Combine(_folder, "mine.zip");
        SoundThemes.Make(shared, "Mine", "Me", "", SoundThemes.List(_folder)[0].Files);
        Assert.Equal("Mine, by Me", SoundThemes.Add(_folder, shared).Title);
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/soundtheme remove beeps"));
        Assert.Equal("", t.App.Preferences.SoundTheme);
        Assert.Null(SoundThemes.Find(_folder, "..\\themes"));
    });

    [Theory]
    [InlineData("👍", "👍🏽")]
    [InlineData("✌️", "✌🏽")]
    [InlineData("👩‍💻", "👩🏽‍💻")]
    [InlineData("🤷‍♀️", "🤷🏽‍♀️")]
    [InlineData("🧑‍🤝‍🧑", "🧑🏽‍🤝‍🧑🏽")]
    [InlineData("👨‍👩‍👧", "👨‍👩‍👧")]
    [InlineData("👪", "👪")]
    [InlineData("❤️", "❤️")]
    [InlineData("🇺🇸", "🇺🇸")]
    public void Emoji_take_a_skin_tone(string emoji, string toned)
    {
        Assert.Equal(toned, SkinTones.Apply(emoji, SkinTone.Medium));
        Assert.Equal(emoji, SkinTones.Apply(emoji, SkinTone.None));
    }

    [Fact]
    public void A_name_becomes_an_emoji_with_the_tone() => Assert.Equal(("Hi 👋🏿", 7), Emoji.Finish("Hi :waving hand:".Replace(" h", "_h", StringComparison.Ordinal), 16, SkinTone.Dark) is { } done ? (done.Text, done.Caret) : default);
}
