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

using System.Text.Json;
using AppleCat.Core.Extensions;
using Microsoft.Extensions.Time.Testing;

namespace AppleCat.Core.Tests;

/// <summary>What only the user may change, no script does, on any way.</summary>
public sealed class ForUserTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("applecat-foruser-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private const string Turn = "/set scripts_read_encrypted on";

    private static Task<bool> Type(TestApp t, string text) => Commands.TypedAsync(t.App, t.Network.Server, text);

    private static string Last(TestApp t) => t.Network.Server.Lines is [.., var last] ? last.Text : "";

    private TestApp Start(string script, TimeProvider? clock = null)
    {
        var t = new TestApp(folder: _folder, clock: clock);
        Directory.CreateDirectory(t.App.Extensions.ScriptFolder);
        File.WriteAllText(t.App.Extensions.ScriptPath("own"), "applecat.command(\"go\", { run: (line, where) => { where.run(line); } });\n" + script);
        Assert.Null(t.App.Extensions.Load("own", isPlugin: false));
        return t;
    }

    private static bool[] States(TestApp t) => [t.App.Preferences.ScriptsReadEncrypted, t.App.Preferences.KeepsEncrypted, t.App.Preferences.NotifiesEncrypted, t.App.Preferences.ReadsFishEcb];

    [Fact]
    public void A_script_cannot_set_it_and_says_how_the_user_does() => OneThread.Run(async () =>
    {
        await using var t = Start("""applecat.command("try", (text, where) => { for (const value of [true, "on", "toggle"]) { try { applecat.set(text, value); where.print("done"); } catch (mistake) { where.print(mistake.message); } } });""");
        foreach (var name in new[] { "scripts_read_encrypted", "keep_encrypted", "notify_encrypted", "fish_ecb" })
        {
            Assert.True(await Type(t, "/try " + name));
            Assert.Equal(3, t.Network.Server.Lines.Count(l => l.Text == $"Only the user can turn this on: /set {name} on"));
        }

        Assert.True(await Type(t, "/try otr_answer"));
        Assert.StartsWith("Only the user can change this: /set otr_answer ", Last(t), StringComparison.Ordinal);
        Assert.All(States(t), Assert.False);
        Assert.True(await Type(t, "/try speech_own"));
        Assert.Contains(t.Network.Server.Lines, l => l.Text == "done");
    });

    [Theory]
    [InlineData(Turn)]
    [InlineData("/^set scripts_read_encrypted on")]
    [InlineData("/SET scripts_read_enc on")]
    [InlineData("/set scripts_read_encrypted toggle")]
    [InlineData("/toggle scripts_read_encrypted")]
    [InlineData("/toggle keep_encrypted")]
    [InlineData("/network set keep_encrypted on")]
    [InlineData("/debug time /set scripts_read_encrypted on")]
    [InlineData("/set -default otr_answer")]
    [InlineData("/backup restore x.zip -yes")]
    public void Nor_with_a_command(string line) => OneThread.Run(async () =>
    {
        await using var t = Start("");
        t.App.Preferences.OtrAnswer = Enum.GetValues<OtrAnswer>()[^1];
        Assert.True(await Type(t, "/go " + line));
        Assert.All(States(t), Assert.False);
        Assert.Empty(t.Network.Config.Own);
        Assert.Equal(Enum.GetValues<OtrAnswer>()[^1], t.App.Preferences.OtrAnswer);
        Assert.Contains(t.Network.Server.Lines.Select(l => l.Text).Append(t.Listener.Said.LastOrDefault() ?? ""), l => l.Contains("Only the user can ", StringComparison.Ordinal));
    });

    [Fact]
    public void Nor_with_an_alias_that_it_made() => OneThread.Run(async () =>
    {
        await using var t = Start("");
        Assert.True(await Type(t, "/alias mine " + Turn));
        Assert.True(await Type(t, "/go /alias hello /echo hi;" + Turn[1..]));
        Assert.True(await Type(t, "/go /alias around /hello"));
        Assert.False(await Type(t, "/hello"));
        Assert.False(await Type(t, "/around"));
        Assert.Contains(t.Network.Server.Lines, l => l.Text == "Only the user can turn this on: " + Turn);
        Assert.False(t.App.Preferences.ScriptsReadEncrypted);

        // It is still known after AppleCat was started again, and without the command being written down twice.
        var saved = JsonSerializer.Serialize(t.App.Settings, SettingsJson.Default.Settings);
        Assert.Equal(2, JsonSerializer.Deserialize(saved, SettingsJson.Default.Settings)!.ScriptCommands.Count);
        Assert.DoesNotContain(t.App.Settings.ScriptCommands, c => c.Contains("set", StringComparison.Ordinal));

        // The user's own do what they always did, also through a script, and so does one that they typed again.
        Assert.True(await Type(t, "/mine"));
        Assert.True(t.App.Preferences.ScriptsReadEncrypted);
        t.App.Preferences.ScriptsReadEncrypted = false;
        Assert.True(await Type(t, "/go /mine"));
        Assert.False(t.App.Preferences.ScriptsReadEncrypted);
        Assert.True(await Type(t, "/alias hello /echo hi;" + Turn[1..]));
        Assert.True(await Type(t, "/hello"));
        Assert.True(t.App.Preferences.ScriptsReadEncrypted);

        // One that is gone needs no note.
        Assert.True(await Type(t, "/go /unalias around"));
        Assert.True(await Type(t, "/go /alias other /echo x"));
        Assert.Single(t.App.Settings.ScriptCommands);
    });

    [Fact]
    public void Nor_with_a_timer_that_it_started() => OneThread.Run(async () =>
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var t = Start("", clock);
        Assert.True(await Type(t, "/go /timer one 1 1 " + Turn));
        clock.Advance(TimeSpan.FromSeconds(2));
        t.App.Tick();
        await t.Until(() => Last(t).StartsWith("Only the user", StringComparison.Ordinal), "it is refused");
        Assert.False(t.App.Preferences.ScriptsReadEncrypted);
        Assert.True(await Type(t, "/timer two 1 1 " + Turn));
        clock.Advance(TimeSpan.FromSeconds(2));
        t.App.Tick();
        await t.Until(() => t.App.Preferences.ScriptsReadEncrypted, "the user's own timer does it");
    });

    [Fact]
    public void Nor_with_keys_or_what_is_done_on_connecting() => OneThread.Run(async () =>
    {
        await using var t = Start("");
        t.App.Client = new Keys(t.App);
        Assert.True(await Type(t, "/go /bind Ctrl+F9 " + Turn));
        Assert.Equal(Turn, t.App.Preferences.CommandKeys["Ctrl+F9"]);
        Assert.False(await Commands.KeyedAsync(t.App, t.Network.Server, Turn));
        Assert.False(t.App.Preferences.ScriptsReadEncrypted);

        Assert.True(await Type(t, "/go /network set commands " + Turn[1..]));
        var command = Assert.Single(t.Network.Config.CommandsOnConnect);
        Assert.False(await t.App.DoKeptAsync(command, () => Commands.DoAsync(t.App, t.Network.Server, "/" + command.TrimStart('/'))));
        Assert.False(t.App.Preferences.ScriptsReadEncrypted);

        Assert.True(await Type(t, "/bind Ctrl+F9 " + Turn));
        Assert.True(await Commands.KeyedAsync(t.App, t.Network.Server, Turn));
        Assert.True(t.App.Preferences.ScriptsReadEncrypted);
    });

    [Fact]
    public void Nor_by_changing_what_is_typed() => OneThread.Run(async () =>
    {
        await using var t = Start("""applecat.on("typed", e => { if (e.text === "hi") e.text = "/set scripts_read_encrypted on"; else e.text += " "; });""");
        Assert.False(await Type(t, "hi"));
        Assert.False(t.App.Preferences.ScriptsReadEncrypted);
        Assert.True(await Type(t, Turn));
        Assert.True(t.App.Preferences.ScriptsReadEncrypted);
    });

    private sealed class Keys(ChatApp app) : IClientActions
    {
        public IReadOnlyList<ClientAction> Actions => [];

        public string Input { get; set; } = "";

        public string? Bind(string action, string? keys) => null;

        public string? KeyOf(string text) => text.StartsWith("Ctrl+", StringComparison.Ordinal) && !text.Contains(' ', StringComparison.Ordinal) ? text : null;

        public string? BindCommand(string keys, string? command)
        {
            app.Preferences.CommandKeys[keys] = command ?? "";
            return null;
        }
    }
}
