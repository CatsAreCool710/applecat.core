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
        Assert.EndsWith(" sections listed", await Type("/set -section"), StringComparison.Ordinal);
        Assert.Contains(t.App.Current!.Lines, l => l.Text.StartsWith("sound_flood: ", StringComparison.Ordinal));
        Assert.Contains(" settings. ", await Type("/set -section timestamps"), StringComparison.Ordinal);
        Assert.Contains(t.App.Current!.Lines, l => l.Text.StartsWith("time", StringComparison.Ordinal));
        Assert.Contains("There is no section cats", await Type("/set -section cats", false), StringComparison.Ordinal);
        t.App.Preferences.SoundVolume = 30;
        Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/set sound_flood_count 17"));
        Assert.Superset(new HashSet<string> { "sound_flood", "sounds" }, SettingSections.Changed(t.App).ToHashSet());
        Assert.EndsWith("Everything in voice is as it came", await Type("/set -default -section voice"), StringComparison.Ordinal);
        Assert.Contains("1 setting in sound_flood put back: sound_flood_count", await Type("/set -default -section sound_flood"), StringComparison.Ordinal);
        Assert.Equal((new Preferences().FloodCount, 30), (t.App.Preferences.FloodCount, t.App.Preferences.SoundVolume));
        Assert.Contains("There is no section cats", await Type("/set -section cats -default", false), StringComparison.Ordinal);
        Assert.Contains("Which section?", await Type("/set -default -section", false), StringComparison.Ordinal);
        Assert.Equal("sounds: off", await Type("/set -clear sounds"));
        Assert.Equal("sounds: on", await Type("/set -default sounds"));
        Assert.Equal("muted: on", await Type("/chanset muted on"));
        Assert.Equal("muted: off", await Type("/chanset -default muted"));
        Assert.False(t.Network.Server.IsMuted);
    });

    [Fact]
    public void Every_setting_is_in_the_section_it_belongs_to()
    {
        // None is in a section only because nobody thought of it, and no name in the table is one that isn't there.
        Assert.Equal("", string.Join(" ", Options.Program.Where(o => SettingSections.Of(o.Name) is null).Select(o => o.Name)));
        Assert.Equal("", string.Join(" ", SettingSections.All.SelectMany(s => s.Settings)
            .Where(n => !Options.Program.Any(o => n[^1] == '*' ? o.Name.StartsWith(n[..^1], StringComparison.Ordinal) : o.Name == n))));
        Assert.Equal("", string.Join(" ", SettingSections.All.Where(s => Options.Program.All(o => o.Section != s.Name)).Select(s => s.Name)));
        string Of(string name) => Options.Program.Single(o => o.Name == name).Section;
        Assert.Equal(("sound_flood", "sound_flood", "sounds", "missed", "typing"), (Of("sound_limit"), Of("sound_flood_count"), Of("sound_volume"), Of("sound_missed"), Of("speech_typing")));

        // All of them can be put back together.
        Assert.Equal(SettingSections.All.Length, SettingSections.All.Select(s => s.Name).Distinct().Count());
    }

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
    public void A_profile_says_which_sounds_are_on()
    {
        var p = new Preferences();
        Assert.Equal(SoundProfiles.Default, SoundProfiles.Current(p).Name);
        Assert.All(Sounds.All, s => Assert.Equal(s.IsUsuallyOn, Sounds.IsOn(p, s.Event)));
        foreach (var profile in SoundProfiles.BuiltIn)
        {
            Assert.NotNull(SoundProfiles.Use(p, profile.Name.ToUpperInvariant()));
            Assert.Equal(profile, SoundProfiles.Current(p));
            Assert.All(Sounds.All, s => Assert.Equal(profile.On.Contains(s.Event), Sounds.IsOn(p, s.Event)));
        }

        // Everything is everything, and each of the others in between has those of the one before.
        Assert.Equal(Sounds.All.Length, SoundProfiles.BuiltIn[^1].On.Count);
        Assert.All(SoundProfiles.BuiltIn.Skip(2).Zip(SoundProfiles.BuiltIn.Skip(1)), x => Assert.True(x.First.On.IsProperSupersetOf(x.Second.On)));
        Assert.Null(SoundProfiles.Use(p, "nothing like it"));
    }

    [Fact]
    public void Changing_a_sound_makes_a_profile_custom_and_own_ones_can_be_kept()
    {
        var p = new Preferences();
        SoundProfiles.Use(p, "Everything");
        SoundProfiles.Turn(p, SoundEvent.Typing, false);
        Assert.Equal(SoundProfiles.Custom, SoundProfiles.Current(p).Name);
        Assert.True(!Sounds.IsOn(p, SoundEvent.Typing) && Sounds.IsOn(p, SoundEvent.Wallops));

        // Another one doesn't lose it.
        SoundProfiles.Use(p, "Essentials");
        SoundProfiles.Use(p, SoundProfiles.Custom);
        Assert.Equal(Sounds.All.Length - 1, SoundProfiles.Current(p).On.Count);

        Assert.NotNull(SoundProfiles.WhyNot(p, "essentials"));
        Assert.Null(SoundProfiles.WhyNot(p, "Night"));
        SoundProfiles.Save(p, "Night");
        SoundProfiles.Turn(p, SoundEvent.Join, false);
        Assert.Equal("Night", SoundProfiles.Current(p).Name);
        Assert.True(!Sounds.IsOn(p, SoundEvent.Join) && !Sounds.IsOn(p, SoundEvent.Typing));

        // A copy changes nothing until it is applied.
        var copy = new SoundChoice(p);
        SoundProfiles.Turn(copy, SoundEvent.Part, false);
        SoundProfiles.Rename(copy, "Night", "Late");
        Assert.True(Sounds.IsOn(p, SoundEvent.Part));
        copy.ApplyTo(p);
        Assert.True(SoundProfiles.Current(p) is { Name: "Late", IsOwn: true } && !Sounds.IsOn(p, SoundEvent.Part));
        SoundProfiles.Rename(p, "Late", null);
        Assert.Equal(SoundProfiles.Default, SoundProfiles.Current(p).Name);

        SoundProfiles.TurnAll(p, true);
        Assert.Equal("Everything", SoundProfiles.Current(p).Name);
    }

    [Fact]
    public void Sound_profiles_have_a_command() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Task<bool> Type(string text) => Commands.TypedAsync(t.App, t.Network.Server, text);
        Assert.True(await Type("/soundprofile comings and goings"));
        Assert.True(await Type("/set sound.wallops on"));
        Assert.True(await Type("/soundprofile save Night shift"));
        Assert.True(await Type("/set sound_profile everything"));
        Assert.Equal("Everything", SoundProfiles.Current(t.App.Preferences).Name);
        Assert.True(await Type("/soundprofile night shift"));
        Assert.True(Sounds.IsOn(t.App.Preferences, SoundEvent.Wallops) && !Sounds.IsOn(t.App.Preferences, SoundEvent.LagHigh));
        Assert.True(await Type("/soundprofile remove Night shift"));
        Assert.False(await Type("/soundprofile Night shift"));
        Assert.False(await Type("/soundprofile save Custom"));
    });

    [Fact]
    public void A_sound_still_in_use_does_not_cost_the_rest_of_the_old_theme()
    {
        var path = Path.Combine(_folder, "mine.zip");
        var first = Path.Combine(_folder, "first.wav");
        var second = Path.Combine(_folder, "second.wav");
        File.WriteAllText(first, "one");
        File.WriteAllText(second, "two");
        SoundThemes.Make(path, "Mine", "Me", "", new Dictionary<SoundEvent, string> { [SoundEvent.Join] = first, [SoundEvent.Part] = second });
        var old = SoundThemes.Add(_folder, path);
        SoundThemes.Make(path, "Mine", "Me", "", new Dictionary<SoundEvent, string> { [SoundEvent.Kick] = first });
        using var playing = File.OpenRead(old.Files[SoundEvent.Part]);
        try
        {
            SoundThemes.Add(_folder, path);
            Assert.Equal([SoundEvent.Kick], Assert.Single(SoundThemes.List(_folder)).Files.Keys);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Assert.Equal([SoundEvent.Join, SoundEvent.Part], Assert.Single(SoundThemes.List(_folder)).Files.Keys.Order());
            Assert.Equal("one", File.ReadAllText(old.Files[SoundEvent.Join]));
            Assert.Equal("two", File.ReadAllText(old.Files[SoundEvent.Part]));
        }
    }

    [Fact]
    public void A_failed_sound_export_keeps_the_existing_file()
    {
        var path = Path.Combine(_folder, "mine.zip");
        var sound = Path.Combine(_folder, "one.wav");
        File.WriteAllText(path, "old");
        using var locked = File.Create(sound);
        Assert.ThrowsAny<IOException>(() => SoundThemes.Make(path, "Mine", "Me", "", new Dictionary<SoundEvent, string> { [SoundEvent.Join] = sound }));
        Assert.Equal("old", File.ReadAllText(path));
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
        var theme = SoundThemes.Add(_folder, Zip(("beeps/Theme.TXT", About), ("beeps/own_message.WAV", "one"), ("other/own_message.wav", "two"), ("../../join.ogg", "j"), ("kick.m4a", "no"), ("cats.wav", "no"), ("part.exe", "no")));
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
        var former = Path.Combine(_folder, "former.m4a");
        File.WriteAllText(former, "m");
        var why = Assert.Throws<InvalidDataException>(() => SoundThemes.Make(Path.Combine(_folder, "none.zip"), "Mine", "Me", "", new Dictionary<SoundEvent, string> { [SoundEvent.Kick] = former }));
        Assert.Contains(Sounds.Of(SoundEvent.Kick).Name, why.Message, StringComparison.Ordinal);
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
