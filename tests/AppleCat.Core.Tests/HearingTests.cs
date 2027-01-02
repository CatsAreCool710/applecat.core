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

using AppleCat.Irc.Protocol;
using AppleCat.Irc.Session;
using Microsoft.Extensions.Time.Testing;

namespace AppleCat.Core.Tests;

/// <summary>"I left it idle for a while. I heard no new messages." Each way in which that can be says why afterwards.</summary>
public sealed class HearingTests : IDisposable
{
    private static readonly DateTimeOffset Noon = new(2026, 7, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "applecat-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private static MessageEvent Said(string nick, string text, string where = "#a") => new()
    {
        Sender = new(nick, "u", "h"),
        Conversation = where,
        Text = text,
        Kind = MessageKind.Message,
        IsOwn = false,
        Time = Noon,
    };

    private TestApp InChannel(out Conversation a)
    {
        var t = new TestApp(clock: new FakeTimeProvider(Noon), folder: _folder);
        a = t.Network.Open("#a", ConversationKind.Channel);
        t.App.Current = a;
        return t;
    }

    private static async Task<List<string>> Ask(TestApp t, string command)
    {
        var here = t.App.Current!;
        var before = here.Lines.Count;
        Assert.True(await Commands.TypedAsync(t.App, here, command));
        return [.. here.Lines.Skip(before).Select(l => l.PlainText)];
    }

    private async Task Load(TestApp t, string text)
    {
        Directory.CreateDirectory(Path.Combine(_folder, "scripts"));
        await File.WriteAllTextAsync(Path.Combine(_folder, "scripts", "quiet.js"), text, TestContext.Current.CancellationToken);
        Assert.True(await Commands.TypedAsync(t.App, t.App.Current!, "/script load quiet"));
    }

    [Theory]
    [InlineData("speech", "the setting speech is off")]
    [InlineData("open", "the setting speech_open is off")]
    [InlineData("elsewhere", "another buffer is open, and the setting speech_channels is off")]
    [InlineData("not open", "another buffer is open, and speech_not_open is off for this one")]
    [InlineData("background", "AppleCat is in the background, and the setting speech_background is off")]
    [InlineData("background here", "AppleCat is in the background, and speech_background is off for this buffer or its network")]
    [InlineData("personal", "AppleCat is in the background, and the setting speech_background_personal is on")]
    [InlineData("here", "speech is off for this buffer")]
    [InlineData("network", "speech is off for its network")]
    [InlineData("muted", "the buffer is muted")]
    [InlineData("levels", "speech_levels leaves out PUBLIC")]
    [InlineData("quiet", "Do not disturb is on")]
    [InlineData("system", "the system is quiet, and the setting dnd_system_speech is on")]
    [InlineData("locked", "the computer is locked, and the setting speech_locked is off")]
    [InlineData("busy", "many came at once, so they are counted instead, as speech_busy_count says")]
    [InlineData("speech filter", "it has one of the texts in speech_filters")]
    [InlineData("script", "a script or plugin took its text away")]
    [InlineData("script event", "a script or plugin stopped the event")]
    [InlineData("script line", "a script or plugin keeps it from being spoken")]
    [InlineData("script hides", "a script or plugin hides it")]
    [InlineData("ignored", "they are ignored")]
    [InlineData("ignored speech", "they are ignored for speech")]
    [InlineData("filter", "it has one of the texts in filters, so it isn't shown")]
    [InlineData("hidden", "hide_levels keeps lines of its kind from being shown")]
    [InlineData("flood", "they wrote too much at once, so they are ignored for a while, as autoignore_level says")]
    [InlineData("old", "the network played it again, as something from before, 4 minutes old")]
    public void A_message_that_is_not_heard_says_why(string how, string why) => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a);
        var p = t.App.Preferences;
        var said = Said("ann", "hello all");
        switch (how)
        {
            case "speech": p.Speaks = false; break;
            case "open": p.SpeaksOpenConversation = false; break;
            case "elsewhere": (t.App.Current, p.SpeaksOtherChannels) = (t.Network.Server, false); break;
            case "not open": (t.App.Current, a.SpeaksWhenNotOpen) = (t.Network.Server, false); break;
            case "background": (t.App.IsActive, p.SpeaksInBackground) = (false, false); break;
            case "background here": (t.App.IsActive, a.SpeaksInBackground) = (false, false); break;
            case "personal": (t.App.IsActive, p.SpeaksOnlyPersonalInBackground) = (false, true); break;
            case "here": a.Speaks = false; break;
            case "network": t.Network.Config.Spoken.IsOn = false; break;
            case "muted": a.IsMuted = true; break;
            case "levels": a.SpokenLevels &= ~Levels.Public; break;
            case "quiet": t.App.Quiet.Set(DoNotDisturb.Always, isAway: false); break;
            case "system": t.App.Quiet.SystemMutesSpeech = true; break;
            case "locked": p.SpeaksWhenLocked = false; t.App.AutoAway.Locked(true); break;
            case "busy":
                (a.SumsUp, p.BusyCount) = (true, 1);
                t.Network.Handle(Said("bob", "first"));
                break;
            case "speech filter": p.SpeechFilters = ["hello"]; break;
            case "script": await Load(t, "applecat.on('spoken', e => { e.text = ''; });"); break;
            case "script event": await Load(t, "applecat.on('message', () => false);"); break;
            case "script line": await Load(t, "applecat.on('showing', e => { e.dontSpeak = true; });"); break;
            case "script hides": await Load(t, "applecat.on('showing', e => { e.hide = true; });"); break;
            case "ignored": t.Network.Config.Ignored.Add("ann"); break;
            case "ignored speech": t.Network.Config.Ignored.Add("ann ALL NO_SPEECH"); break;
            case "filter": p.Filters = ["hello"]; break;
            case "hidden": a.Hidden = Levels.Public; break;
            case "flood":
                (p.AutoIgnoreLevels, p.AutoIgnoreLines) = (Levels.Public, 1);
                t.Network.Handle(Said("ann", "first"));
                break;
            case "old": said = said with { IsHistory = true, Time = Noon.AddMinutes(-4) }; break;
        }

        t.Listener.Said.Clear();
        t.Network.Handle(said);
        Assert.DoesNotContain(t.Listener.Said, s => s.Contains("hello all", StringComparison.Ordinal));
        if (how == "locked")
        {
            t.App.AutoAway.Locked(false);
        }

        // Asked for afterwards, without having been turned on.
        var line = Assert.Single(await Ask(t, "/debug speech"), l => l.Contains("#a: Not spoken: message from ann", StringComparison.Ordinal) || l.Contains("#a: Not spoken: a message from ann", StringComparison.Ordinal));
        Assert.Contains($". Why: {why}", line, StringComparison.Ordinal);

        // What isn't even shown isn't told either.
        Assert.Equal(how is not ("script event" or "script hides" or "ignored" or "filter" or "hidden" or "flood"), line.Contains("hello all", StringComparison.Ordinal));
        Assert.DoesNotContain("hello all", DebugReport.Of(t.App), StringComparison.Ordinal);
    });

    [Fact]
    public void A_hidden_command_says_why_nothing_was_heard() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out _);
        await Ask(t, "/^speak quietly");
        Assert.Contains(await Ask(t, "/debug speech"), l => l.Contains("quietly. Why: it belongs to a command that a script or a ^ before it hides", StringComparison.Ordinal));
    });

    [Theory]
    [InlineData("off", "sounds are off")]
    [InlineData("profile", "it is off in the sound profile")]
    [InlineData("elsewhere", "#a isn't open")]
    [InlineData("system", "the system is quiet")]
    [InlineData("many", "too many sounds at once, or it is about something old")]
    [InlineData("reading", "you are reading its buffer, and the setting sound_reading is off")]
    public void A_sound_that_is_held_back_says_why(string how, string why) => OneThread.Run(async () =>
    {
        await using var t = InChannel(out _);
        var p = t.App.Preferences;
        var said = Said("ann", "hello all");
        switch (how)
        {
            case "off": p.PlaysSounds = false; break;
            case "profile": Sounds.Switch(p.SoundSwitches, SoundEvent.Message, false); break;
            case "elsewhere": (t.App.Current, p.SoundPlace) = (t.Network.Server, SoundPlace.Current); break;
            case "system": t.App.Quiet.SystemMutesSounds = true; break;
            case "many": t.Network.Handle(said); break;
            case "reading": (p.PlaysWhenReading, said) = (false, said with { Text = "hello me" }); break;
        }

        t.Sounds.Clear();
        t.Network.Handle(said);
        Assert.Empty(t.Sounds);
        var line = Assert.Single(await Ask(t, "/debug speech"), l => l.Contains("#a: Sound ", StringComparison.Ordinal));
        Assert.Contains($"{(how == "reading" ? "mention" : "message")} not played. Why: {why}", line, StringComparison.Ordinal);
    });

    [Fact]
    public void Each_further_one_is_shown_as_it_happens_when_that_is_on() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a);
        Assert.Contains("Nothing was held back since AppleCat started", await Ask(t, "/debug speech"));
        await Ask(t, "/debug speech on");
        a.Speaks = false;
        t.Listener.Said.Clear();
        t.Network.Handle(Said("ann", "one"));
        t.Network.Handle(Said("ann", "two"));
        Assert.Equal("#a: Not spoken: message from ann, two. Why: speech is off for this buffer", a.Lines.Last(l => !l.IsChat && l.PlainText.Contains("Not spoken", StringComparison.Ordinal)).PlainText);
        Assert.Empty(t.Listener.Said);
        await Ask(t, "/debug off");
        t.Network.Handle(Said("ann", "three"));
        Assert.Equal("three", a.Lines[^1].PlainText);

        // Many of a kind are one line with how many there were.
        Assert.Contains(await Ask(t, "/debug speech"), l => l.Contains("message from ann, three. Why: speech is off for this buffer. 3 times since ", StringComparison.Ordinal));
        Assert.False(await Commands.TypedAsync(t.App, a, "/debug speech what"));
    });

    [Fact]
    public void What_is_encrypted_is_not_told() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a);
        a.Speaks = false;
        t.Network.Handle(Said("ann", "the secret") with { IsEncrypted = true });
        var told = await Ask(t, "/debug speech");
        Assert.Contains(told, l => l.Contains("an encrypted message from ann. Why: ", StringComparison.Ordinal));
        Assert.DoesNotContain(told, l => l.Contains("the secret", StringComparison.Ordinal));
    });

    [Fact]
    public void The_program_reports_what_took_a_text_and_what_did_not() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out _);
        t.App.Announcer.Say("hello");
        Assert.Contains(await Ask(t, "/debug speech"), l => l.EndsWith("This program doesn't say what took it", StringComparison.Ordinal));
        await Task.Run(() =>
        {
            t.App.Hearing.TakenBy("NVDA");
            t.App.Hearing.NotTaken("hello", "no screen reader is running");
            t.App.Hearing.NotTaken("never said", "no screen reader is running at all");
            t.App.Hearing.NotPlayed("mention", "the sound card is in use");
        }, TestContext.Current.CancellationToken);
        t.App.Quiet.SystemMutesSounds = true;
        var told = await Ask(t, "/debug speech");
        foreach (var part in new[]
        {
            "NVDA took a text at ", "The system is quiet, which holds back sounds", "Not spoken: hello. Why: no screen reader is running", "Sound mention not played. Why: the sound card is in use",
        })
        {
            Assert.Contains(told, l => l.Contains(part, StringComparison.Ordinal));
        }

        // One that isn't known could be from an encrypted chat.
        Assert.DoesNotContain(told, l => l.Contains("never said", StringComparison.Ordinal));
        var report = DebugReport.Of(t.App);
        Assert.Contains("NVDA took a text at ", report, StringComparison.Ordinal);
        Assert.Contains("The system is quiet, which holds back sounds", report, StringComparison.Ordinal);
        Assert.DoesNotContain("hello", report, StringComparison.Ordinal);
    });

    [Fact]
    public void A_busy_channel_does_not_crowd_out_the_other_reasons() => OneThread.Run(async () =>
    {
        await using var t = InChannel(out var a);
        a.IsMuted = true;
        t.Network.Handle(Said("ann", "the one"));
        for (var i = 0; i < 600; i++)
        {
            t.App.Hearing.NotSpoken(t.Network, Said("bob", "x", $"#b{i}"), "they are ignored");
        }

        var told = await Ask(t, "/debug speech 3");
        Assert.Contains(told, l => l.Contains("message from ann, the one. Why: the buffer is muted", StringComparison.Ordinal));
        Assert.Equal(3, told.Count(l => l.Contains(" not played", StringComparison.Ordinal) || l.Contains("Not spoken", StringComparison.Ordinal)));
    });
}
