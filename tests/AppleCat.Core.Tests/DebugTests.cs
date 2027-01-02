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
using AppleCat.Core.Extensions;

namespace AppleCat.Core.Tests;

/// <summary>What helps to find faults, and to make scripts, plugins and sound themes.</summary>
public sealed class DebugTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "applecat-tests-" + Guid.NewGuid().ToString("N"));

    public DebugTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static List<string> Lines(TestApp t) => [.. t.Network.Server.Lines.Where(l => l.Kind != LineKind.Day).Select(l => l.PlainText)];

    private static Task<bool> Type(TestApp t, string text) => Commands.TypedAsync(t.App, t.Network.Server, text);

    private string Script(string name, string text)
    {
        Directory.CreateDirectory(Path.Combine(_folder, "scripts"));
        var path = Path.Combine(_folder, "scripts", name + ".js");
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void Lines_can_be_pretended_shown_as_events_and_written_down() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config(), folder: _folder) { Server = server };
        Assert.False(await Type(t, "/recv :ann!u@h PRIVMSG me :hi"));
        await t.App.StartAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");

        var log = Path.Combine(_folder, "raw.log");
        Assert.True(await Type(t, "/rawlog open " + log));
        Assert.True(await Type(t, "/debug events message"));
        Assert.True(await Type(t, "/recv :ann!u@h PRIVMSG me :hi there"));
        await t.Until(() => t.Network.Find("ann")?.Lines.Any(l => l.PlainText == "hi there") == true, "the message");
        var shown = Assert.Single(Lines(t), l => l.StartsWith("message on Net: ", StringComparison.Ordinal));
        Assert.Contains("\"text\":\"hi there\"", shown, StringComparison.Ordinal);

        Assert.True(await Type(t, "/debug off"));
        Assert.True(await Type(t, "/recv :ann!u@h PRIVMSG me :again"));
        await t.Until(() => t.Network.Find("ann")!.Lines.Any(l => l.PlainText == "again"), "the next one");
        Assert.Single(Lines(t), l => l.StartsWith("message on Net: ", StringComparison.Ordinal));
        Assert.False(await Type(t, "/recv :"));

        Assert.True(await Type(t, "/rawlog close"));
        Assert.False(await Type(t, "/rawlog close"));
        Assert.Contains("Net in: :ann!u@h PRIVMSG me :hi there", await File.ReadAllTextAsync(log, TestContext.Current.CancellationToken), StringComparison.Ordinal);
    });

    [Fact]
    public void It_tells_why_a_sound_did_not_play() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: _folder);
        Assert.True(await Type(t, "/debug sounds"));
        Assert.True(t.App.Sound(SoundEvent.Connected, null));
        Assert.Equal("Sound connected played", Lines(t)[^1]);
        t.App.HoldsSound = s => s == SoundEvent.Connected ? "you are elsewhere" : null;
        Assert.False(t.App.Sound(SoundEvent.Connected, null));
        Assert.Equal("Sound connected didn't play: you are elsewhere", Lines(t)[^1]);
        t.App.IsActive = false;
        t.App.Preferences.PlaysSoundsInBackground = false;
        Assert.False(t.App.Sound(SoundEvent.Disconnected, null));
        Assert.Equal("Sound disconnected didn't play: AppleCat is in the background", Lines(t)[^1]);
        t.App.Preferences.PlaysSounds = false;
        Assert.False(t.App.Sound(SoundEvent.Disconnected, null));
        Assert.Equal("Sound disconnected didn't play: sounds are off", Lines(t)[^1]);
    });

    [Fact]
    public void It_tells_about_lines_texts_and_scripts() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: _folder);
        Assert.True(await Type(t, "/debug text cat"));
        Assert.Equal("3 characters, all of them ordinary", Lines(t)[^1]);
        Assert.True(await Type(t, "/debug text c\u0430t\u200B"));
        Assert.Equal(["4 characters, 2 worth a look", "2: U+0430, \u0430, Cyrillic", "4: U+200B, a space without width, hidden"], Lines(t).TakeLast(3));
        Assert.True(await Type(t, "/debug line"));
        Assert.Contains(Lines(t), l => l.StartsWith("Levels: ", StringComparison.Ordinal));

        Script("adds", "applecat.command('hey', { run() { boom(); } }); applecat.on('message', () => {});");
        Assert.True(await Type(t, "/script load adds"));
        await Type(t, "/hey");
        Assert.True(await Type(t, "/debug hooks adds"));
        Assert.Contains(Lines(t), l => l.StartsWith("adds: commands /hey; listens to message", StringComparison.Ordinal) && l.Contains("run", StringComparison.Ordinal));
        Assert.True(await Type(t, "/debug errors"));
        Assert.Contains(Lines(t), l => l.Contains("adds: ", StringComparison.Ordinal) && l.Contains("boom", StringComparison.Ordinal));
        Assert.True(await Type(t, "/debug memory"));
        Assert.True(OwnMemory.Used() > 1 << 20);
        Assert.Equal(12 << 10, OwnMemory.OfStatus(["VmHWM:\t    99 kB", "VmRSS:\t    50 kB", "RssAnon:\t     8 kB", "RssFile:\t  40 kB", "RssShmem:\t  1 kB", "VmSwap:\t  3 kB"]));
        Assert.True(await Type(t, "/debug time /debug"));
        Assert.EndsWith(" ms", Lines(t)[^1], StringComparison.Ordinal);
        t.Failures.Clear();
    });

    [Fact]
    public void A_script_is_checked_and_loaded_again_when_saved() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: _folder);
        var path = Script("one", "applecat.on('mesage', () => {}); applecat.password(() => null);");
        Assert.True(await Type(t, "/script check one"));
        var told = string.Join('\n', Lines(t));
        foreach (var part in new[] { "There is no event mesage. Did you mean message?", "It has no // @version", "// @needs 0.1.0, API 4", "It doesn't say what it does" })
        {
            Assert.Contains(part, told, StringComparison.Ordinal);
        }

        Script("one", "// Says hello.\n// @version 1.0.0\n// @author Ann\n// @license MIT\napplecat.command('hello', { run() {} });\n");
        Assert.True(await Type(t, "/script check one"));
        Assert.Equal("one: nothing to mend", Lines(t)[^1]);

        Assert.True(await Type(t, "/script watch one"));
        t.App.Extensions.Reload();
        Assert.Null(t.App.Extensions.Find("one"));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
        t.App.Extensions.Reload();
        Assert.Null(t.App.Extensions.Find("one"));
        t.App.Extensions.Reload();
        Assert.NotNull(t.App.Extensions.Find("one"));
        Assert.Equal("one loaded again", Lines(t)[^1]);
        Assert.True(await Type(t, "/script watch off one"));
        Assert.True(await Type(t, "/script watch"));
        Assert.Equal("No script is watched", Lines(t)[^1]);
    });

    [Fact]
    public void A_plugin_can_be_begun() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: _folder);
        var folder = Path.Combine(_folder, "source");
        Assert.True(await Type(t, $"/plugin new Hello {folder}"));
        Assert.Equal(["Hello.csproj", "HelloPlugin.cs", "package.json"], Directory.EnumerateFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Contains("AppleCat.Core.dll", await File.ReadAllTextAsync(Path.Combine(folder, "Hello.csproj"), TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.False(await Type(t, $"/plugin new Hello {folder}"));
        Assert.False(await Type(t, $"/plugin new 2x {folder}2"));
    });

    /// <summary>A wav file of one channel: silence, and then a tone that is so loud.</summary>
    private static byte[] Wav(double seconds, double silence = 0, double loud = 0.5)
    {
        const int Rate = 8000;
        var count = (int)(seconds * Rate);
        var file = new byte[44 + (count * 2)];
        "RIFF"u8.CopyTo(file);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(4), file.Length - 8);
        "WAVEfmt "u8.CopyTo(file.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(20), 1);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(22), 1);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(24), Rate);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(28), Rate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(32), 2);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(34), 16);
        "data"u8.CopyTo(file.AsSpan(36));
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(40), count * 2);
        for (var i = (int)(silence * Rate); i < count; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(44 + (i * 2)), (short)(loud * 32767 * (i % 2 == 0 ? 1 : -1)));
        }

        return file;
    }

    [Fact]
    public void A_sound_theme_is_begun_checked_and_used() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: Path.Combine(_folder, "data"));
        var theme = Path.Combine(_folder, "My bells");
        Assert.True(await Type(t, $"/soundtheme new {theme}"));
        Assert.Contains("own_message: Your message", await File.ReadAllTextAsync(Path.Combine(theme, "names.txt"), TestContext.Current.CancellationToken), StringComparison.Ordinal);
        void Put(string name, byte[] sound) => File.WriteAllBytes(Path.Combine(theme, name), sound);
        Put("message.wav", Wav(0.3));
        Put("mention.wav", Wav(4));
        Put("join.wav", Wav(0.5, silence: 0.2));
        Put("part.wav", Wav(0.3, loud: 0.02));
        Put("quit.wav", Wav(0.3, loud: 0));
        Put("metion.wav", Wav(0.3));
        Put("topic.wav", [1, 2, 3]);

        Assert.True(await Type(t, $"/soundtheme check {theme}"));
        var told = string.Join('\n', Lines(t));
        foreach (var part in new[]
        {
            $"6 sounds of {Sounds.All.Length}", "mention is 4.0 seconds long", "join begins with 0.2 seconds of silence", "part is much quieter than most of them", "quit is silent",
            "metion.wav isn't the name of an event, so it is left out. Did you mean mention?", "topic can't be read as a wav file", "AppleCat's own sounds stay for ",
        })
        {
            Assert.Contains(part, told, StringComparison.Ordinal);
        }

        Assert.True(await Type(t, $"/soundtheme add {theme}"));
        var used = Assert.Single(SoundThemes.List(t.App.DataFolder));
        Assert.Equal(("My bells", 6, used.Id), (used.Name, used.Files.Count, t.App.Preferences.SoundTheme));
        Assert.True(await Type(t, $"/soundtheme pack {theme} {Path.Combine(_folder, "bells.zip")}"));
        Assert.True(File.Exists(Path.Combine(_folder, "bells.zip")));

        t.Sounds.Clear();
        Assert.True(await Type(t, "/soundtheme play mention"));
        Assert.Equal([SoundEvent.Mention], t.Sounds);
        Assert.False(await Type(t, "/soundtheme play nothing"));
        Assert.True(await Type(t, "/soundtheme play Channels"));
        Assert.True(await Type(t, "/soundtheme play stop"));
    });
}
