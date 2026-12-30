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
using AppleCat.Irc.Session;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace AppleCat.Core.Tests;

/// <summary>Sounds for messages of certain people, and the sounds that the user imported.</summary>
public sealed class PeopleSoundTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("applecat-sounds-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string In(params string[] parts) => Path.Combine([_folder, .. parts]);

    private string Made(string name, string text = "a sound")
    {
        File.WriteAllText(In(name), text);
        return In(name);
    }

    private static Task<bool> Type(TestApp t, string text) => Commands.TypedAsync(t.App, t.App.Current!, text);

    [Theory]
    [InlineData("muted")]
    [InlineData("sounds off")]
    [InlineData("network quiet")]
    public void Reactions_are_only_heard_where_sounds_are_on(string quiet) => OneThread.Run(async () =>
    {
        await using var t = ModelTests.InChannel(out var a);
        var sounds = new List<SoundEvent>();
        t.App.Sounded += sounds.Add;
        t.Network.Handle(ModelTests.Said("me", "hello", id: "1", isOwn: true));
        a.IsMuted = quiet == "muted";
        a.SoundsMutedUntil = quiet == "sounds off" ? DoNotDisturb.Always : null;
        t.Network.Config.MutesSounds = quiet == "network quiet";
        t.Network.Handle(new ReactionEvent(new IrcSource("ann"), "#a", "1", "x", true, false));
        Assert.DoesNotContain(SoundEvent.Reacted, sounds);

        a.IsMuted = false;
        a.SoundsMutedUntil = null;
        t.Network.Config.MutesSounds = false;
        t.Network.Handle(new ReactionEvent(new IrcSource("bob"), "#a", "1", "y", true, false));
        Assert.Single(sounds, s => s == SoundEvent.Reacted);
    });

    [Fact]
    public void Someone_let_through_Do_not_disturb_can_also_be_heard_reacting() => OneThread.Run(async () =>
    {
        await using var t = ModelTests.InChannel(out var a);
        t.Network.Handle(ModelTests.Said("me", "hello", id: "1", isOwn: true));
        t.App.Quiet.Set(DoNotDisturb.Always);
        t.App.Quiet.Let("ann", isAllowed: true);
        var sounds = new List<SoundEvent>();
        t.App.Sounded += sounds.Add;
        t.Network.Handle(new ReactionEvent(new IrcSource("bob"), a.Name, "1", "x", true, false));
        Assert.DoesNotContain(SoundEvent.Reacted, sounds);
        t.Network.Handle(new ReactionEvent(new IrcSource("ann"), a.Name, "1", "y", true, false));
        Assert.Single(sounds, s => s == SoundEvent.Reacted);
    });

    [Fact]
    public void One_person_can_have_sounds_for_some_places_only() => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var t = new TestApp(folder: In("data"), clock: clock);
        var (cats, dogs) = (t.Network.Open("#cats", ConversationKind.Channel), t.Network.Open("#dogs", ConversationKind.Channel));
        t.App.Preferences.SoundPlace = SoundPlace.All;
        var heard = new List<SoundEvent>();
        t.App.Sounded += heard.Add;
        SoundEvent From(string nick, string where)
        {
            clock.Advance(TimeSpan.FromMinutes(1));
            heard.Clear();
            t.Network.Handle(new MessageEvent { Sender = new(nick, "u", "example.org"), Conversation = where, Text = "hi", Kind = MessageKind.Message, Time = clock.GetUtcNow() });
            return Assert.Single(heard);
        }

        t.App.Current = dogs;
        Assert.True(await Type(t, "/personsound ann topic -private"));
        Assert.Equal((SoundEvent.Topic, SoundEvent.Message), (From("ann", "ann"), From("ann", "#cats")));
        Assert.True(await Type(t, "/personsound ann nick -in #cats,#birds"));
        Assert.Equal((SoundEvent.Topic, SoundEvent.Nick, SoundEvent.Message), (From("ann", "ann"), From("Ann", "#cats"), From("ann", "#dogs")));

        // One for all fills the gaps, and one for a mask only counts for whom there is nothing closer.
        Assert.True(await Type(t, "/personsound ann part"));
        Assert.True(await Type(t, "/personsound *!*@example.org quit"));
        Assert.Equal((SoundEvent.Topic, SoundEvent.Nick, SoundEvent.Part, SoundEvent.Quit), (From("ann", "ann"), From("ann", "#cats"), From("ann", "#dogs"), From("bob", "#dogs")));
        Assert.Equal(4, t.App.Preferences.SoundsOfPeople.Count);

        // Pausing and removing are about one place, or all.
        Assert.True(await Type(t, "/personsound ann pause -in #cats,#birds"));
        Assert.Equal((SoundEvent.Part, SoundEvent.Topic), (From("ann", "#cats"), From("ann", "ann")));
        Assert.True(await Type(t, "/personsound ann resume"));
        Assert.Equal(SoundEvent.Nick, From("ann", "#cats"));
        Assert.True(await Type(t, "/personsound ann off -private"));
        Assert.Equal((SoundEvent.Part, SoundEvent.Nick), (From("ann", "ann"), From("ann", "#cats")));
        Assert.True(await Type(t, "/personsound ann off"));
        Assert.Equal(SoundEvent.Quit, From("ann", "#cats"));

        // Another network has nothing to do with it.
        Assert.True(await Type(t, "/personsound ann topic -network \"Some Other\""));
        Assert.Equal(SoundEvent.Quit, From("ann", "#cats"));
        Assert.True(await Type(t, $"/personsound ann topic -network \"{t.Network.Title}\""));
        Assert.Equal(SoundEvent.Topic, From("ann", "#cats"));
        Assert.False(await Type(t, "/personsound ann topic -private -channels"));
        Assert.False(await Type(t, "/personsound carol off"));
        Assert.False(await Type(t, "/personsound ann nothing_like_it"));
    });

    [Fact]
    public void They_are_told_and_written_in_words_that_can_be_read_again()
    {
        const string Text = "ann = private -private; bob = C:\\My -in sounds\\a - b.wav -in #a,#b -network \"My Net\" -paused; c* = topic -channels";
        Assert.Null(PersonSounds.Read(Text, out var all));
        Assert.Equal(Text, PersonSounds.Write(all, "; "));
        Assert.Equal(["ann: Private message sound, only in private messages", "bob: a - b.wav, only in #a and #b on My Net, paused", "c*: Topic change sound, only in channels"], all.Select(p => p.ToString()).Select(p => p.Replace(@"C:\My -in sounds\", "", StringComparison.Ordinal)));
        Assert.NotNull(PersonSounds.Read("ann private", out _));
        Assert.NotNull(PersonSounds.Read("ann = -private", out _));
    }

    [Fact]
    public void Those_from_before_are_taken_over()
    {
        File.WriteAllText(In("settings.json"), """{ "Preferences": { "PersonSounds": { "ann": "private", "bob": "C:\\a.wav" } } }""");
        var store = new SettingsStore(_folder);
        var settings = store.Load();
        Assert.Equal("ann = private; bob = C:\\a.wav", PersonSounds.Write(settings.Preferences.SoundsOfPeople, "; "));
        store.Save(settings);
        Assert.DoesNotContain("\"PersonSounds\"", File.ReadAllText(In("settings.json")), StringComparison.Ordinal);
        Assert.Equal(2, new SettingsStore(_folder).Load().Preferences.SoundsOfPeople.Count);
    }

    [Fact]
    public void Own_sounds_are_copied_named_and_removed() => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var t = new TestApp(folder: In("data"), clock: clock);
        var cats = t.Network.Open("#cats", ConversationKind.Channel);
        t.App.Current = cats;
        var played = new List<string>();
        t.App.FileSounded += (path, _) => played.Add(Path.GetFileName(path));
        string[] Names() => [.. OwnSounds.List(In("data")).Select(s => s.Name)];

        Assert.True(await Type(t, $"/own_sounds add {Made("door bell (loud).wav")}"));
        Assert.True(await Type(t, $"/own_sounds add {Made("private.mp3", "another")}"));
        Assert.Equal(["door_bell_loud", "private_2"], Names());
        File.Delete(In("door bell (loud).wav"));
        Assert.True(await Type(t, "/personsound ann door_bell_loud"));
        Assert.True(await Type(t, "/personsound ann play"));
        Assert.Equal(["door_bell_loud.wav", "private_2.mp3", "door_bell_loud.wav", "door_bell_loud.wav"], played);

        // The same one isn't kept twice, and another with its name gets a number.
        Assert.True(await Type(t, $"/own_sounds add {Made("private_2.mp3", "another")}"));
        Assert.True(await Type(t, $"/own_sounds add {Made("private_2.mp3", "yet another")}"));
        Assert.Equal(["door_bell_loud", "private_2", "private_2_2"], Names());

        // A new name goes along to who has it, and it stays as long as someone does.
        Assert.False(await Type(t, "/own_sounds rename door_bell_loud mention"));
        Assert.False(await Type(t, @"/own_sounds rename door_bell_loud ..\bell"));
        Assert.False(await Type(t, "/own_sounds rename door_bell_loud private_2"));
        Assert.True(await Type(t, "/own_sounds rename door_bell_loud bell"));
        Assert.Equal("bell", t.App.Preferences.SoundsOfPeople.Single().Sound);
        Assert.False(await Type(t, "/own_sounds remove bell"));

        // Many messages at once don't play it for each.
        played.Clear();
        for (var i = 0; i < 20; i++)
        {
            t.Network.Handle(new MessageEvent { Sender = new("ann", "u", "h"), Conversation = "#cats", Text = $"line {i}", Kind = MessageKind.Message, Time = clock.GetUtcNow() });
        }

        Assert.Single(played);
        Assert.True(await Type(t, "/personsound ann off"));
        Assert.True(await Type(t, "/own_sounds remove bell"));
        Assert.Equal(["private_2", "private_2_2"], Names());
        Assert.False(await Type(t, $"/own_sounds add {Made("notes.txt")}"));
        Assert.False(await Type(t, $"/own_sounds add {In("gone.wav")}"));
        Assert.False(await Type(t, "/own_sounds add"));
        Assert.False(await Type(t, "/own_sounds play nothing"));

        // One for an event is of the same kinds, whether it is a copy or not.
        Assert.False(await Type(t, $"/set sound_file.mention {Made("cats.wma")}"));
        Assert.True(await Type(t, $"/set sound_file.mention {Made("cats.opus")}"));
    });

    [Fact]
    public void A_zip_file_brings_all_sounds_in_it_and_nothing_else()
    {
        using (var zip = ZipFile.Open(In("all.zip"), ZipArchiveMode.Create))
        {
            foreach (var name in new[] { "a/meow.wav", "../../out.wav", "readme.txt", "purr.ogg", "hiss.m4a" })
            {
                using var to = new StreamWriter(zip.CreateEntry(name).Open());
                to.Write(name);
            }

            using var large = zip.CreateEntry("large.wav").Open();
            large.Write(new byte[6 * 1024 * 1024]);
        }

        Assert.Equal(["meow", "out", "purr"], OwnSounds.Add(In("data"), In("all.zip")).Select(s => s.Name).Order(StringComparer.Ordinal));
        Assert.Equal(3, Directory.GetFiles(In("data"), "*", SearchOption.AllDirectories).Length);
        Assert.False(File.Exists(In("out.wav")));

        // What came in before stays, but no more of that kind, which not every system plays.
        File.WriteAllText(In("hiss.m4a"), "hiss");
        Assert.Throws<InvalidDataException>(() => OwnSounds.Add(In("data"), In("hiss.m4a")));
        File.Copy(In("hiss.m4a"), Path.Combine(Path.GetDirectoryName(OwnSounds.List(In("data"))[0].Path)!, "hiss.m4a"));
        Assert.Contains("hiss", OwnSounds.List(In("data")).Select(s => s.Name));
        ZipFile.Open(In("none.zip"), ZipArchiveMode.Create).Dispose();
        Assert.Throws<InvalidDataException>(() => OwnSounds.Add(In("data"), In("none.zip")));
    }
}
