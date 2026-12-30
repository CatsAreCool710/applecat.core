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

using AppleCat.Core.Extensions;
using AppleCat.Irc.Protocol;
using AppleCat.Irc.Session;

namespace AppleCat.Core.Tests;

/// <summary>What scripts and plugins can show, ask and add to menus.</summary>
public sealed class ExtensionWindowTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "applecat-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private TestApp Start(string script, Program? program = null)
    {
        var t = new TestApp(folder: _folder);
        t.App.Client = program;
        t.Network.OpenChat("ann");
        t.App.Current = t.Network.Find("ann");
        Directory.CreateDirectory(t.App.Extensions.ScriptFolder);
        File.WriteAllText(Path.Combine(t.App.Extensions.ScriptFolder, "own.js"), script);
        Assert.Null(t.App.Extensions.Load("own", isPlugin: false));
        return t;
    }

    private static MessageEvent From(string nick, string text) => new()
    {
        Sender = new IrcSource(nick, "u", "h"),
        Conversation = nick,
        Text = text,
        Kind = MessageKind.Message,
    };

    private static Task<bool> Type(TestApp t, string text) => Commands.TypedAsync(t.App, t.App.Current!, text);

    private static string Last(TestApp t) => t.Conversation("ann").Lines[^1].PlainText;

    [Fact]
    public void An_open_list_tells_the_window_when_its_description_changes() => OneThread.Run(async () =>
    {
        var program = new Program();
        await using var t = Start("""
            const files = applecat.list("Files", {});
            applecat.command("files", () => { files.show([{ key: 1, text: "one" }]); });
            """, program);
        Assert.True(await Type(t, "/files"));
        var list = program.Shown!;
        Assert.True(list.IsOpen);
        List<string> changes = [];
        list.Changed += () => changes.Add(list.About);
        list.Explain("One of two files");
        Assert.Equal(["One of two files"], changes);
        Assert.Equal("one", Assert.Single(list.Rows).Text);
    });

    [Fact]
    public void A_script_shows_a_list_and_works_on_its_rows() => OneThread.Run(async () =>
    {
        var program = new Program();
        await using var t = Start("""
            const list = applecat.list("Files", {
              filter: true, several: true, closed: () => applecat.print("closed"),
              buttons: {
                "_Get": rows => applecat.print(rows.map(r => r.name).join()),
                "_Clear": { needsRow: false, run() { list.rows = []; } },
                "_Big": { isFor: row => row.size > 5, closes: true, run: rows => applecat.print("big " + rows.length) },
              },
            });
            applecat.command("files", { run() { list.show([{ key: 1, text: "one, 3 MB", name: "one", size: 3 }, { key: 2, text: "two, 9 MB", name: "two", size: 9 }]); } });
            """, program);
        Assert.True(await Type(t, "/files"));
        var list = program.Shown!;
        Assert.Equal(["one, 3 MB", "two, 9 MB"], list.Rows.Select(r => r.Text));
        Assert.Equal(["two, 9 MB"], list.Matching("mb TWO").Select(r => r.Text));
        list.Use(list.Buttons[0], list.Rows);
        Assert.Equal("one,two", Last(t));
        Assert.False(ListContent.CanUse(list.Buttons[2], list.Rows[0]));
        list.Use(list.Buttons[2], list.Rows);
        Assert.False(list.IsOpen);
        Assert.Equal(["big 1", "closed"], t.Conversation("ann").Lines.TakeLast(2).Select(l => l.PlainText));
        list.Use(list.Buttons[1], []);
        Assert.Empty(list.Rows);

        // It is the script's window, so it goes with the script.
        Assert.True(await Type(t, "/files"));
        Assert.True(list.IsOpen);
        t.App.Extensions.Unload(t.App.Extensions.Loaded.Single());
        Assert.False(list.IsOpen);
    });

    [Fact]
    public void Without_windows_lists_and_pages_are_lines() => OneThread.Run(async () =>
    {
        await using var t = Start("""
            applecat.command("files", { run() { applecat.list("Files", { rows: ["one", "two"] }).show(); } });
            applecat.command("about", { run() { applecat.page("About", "# Cats\n\nThey purr."); } });
            applecat.command("sure", { run: async () => String(await applecat.confirm("Sure?")) });
            """);
        Assert.True(await Type(t, "/files"));
        Assert.Equal(["Files:", "one", "two"], t.Conversation("ann").Lines.TakeLast(3).Select(l => l.PlainText));
        Assert.Contains("one", t.Listener.Said[^1], StringComparison.Ordinal);
        Assert.True(await Type(t, "/about"));
        Assert.Equal(["About", "# Cats", "They purr."], t.Conversation("ann").Lines.TakeLast(3).Select(l => l.PlainText));
        Assert.False(await Type(t, "/sure"));
        Assert.Equal("false", t.App.Announcer.Last);
    });

    [Fact]
    public void Scripts_show_pictures_and_play_their_own_sounds() => OneThread.Run(async () =>
    {
        var program = new Program();
        await using var t = Start("""
            applecat.command("cat", { run: async () => { await applecat.picture("cat.png", { title: "Cat", text: "A gray cat" }); } });
            applecat.command("blind", { run: async () => { await applecat.picture("cat.png"); } });
            applecat.command("card", { run() { applecat.print("Your card", { picture: "data:image/png;base64,AQID", pictureText: "Queen of hearts" }); } });
            applecat.command("ding", { run: () => String(applecat.play("ding.wav", "Your turn")) });
            applecat.command("nothing", { run: () => String(applecat.play("nothing.wav")) });
            """, program);
        List<(string Path, string About)> played = [];
        t.App.FileSounded += (path, about) => played.Add((path, about));

        // One came in the script's package, and the other is in its own folder.
        var packed = Path.Combine(t.App.Extensions.ScriptFolder, "own");
        var own = t.App.Extensions.Loaded.Single().DataFolder;
        Directory.CreateDirectory(packed);
        Directory.CreateDirectory(own);
        File.WriteAllBytes(Path.Combine(packed, "cat.png"), [1, 2]);
        File.WriteAllBytes(Path.Combine(own, "ding.wav"), [3]);
        Assert.True(await Type(t, "/cat"));
        Assert.Equal(("Cat", "A gray cat", 2), (program.Picture!.Title, program.Picture.Text, program.Picture.Image.Length));
        Assert.False(await Type(t, "/blind"));

        t.Listener.Take();
        Assert.True(await Type(t, "/card"));
        Assert.Contains(t.Listener.Take(), s => s == "Your card, picture: Queen of hearts");
        var line = t.Conversation("ann").Lines[^1];
        await t.Until(() => line.Preview!.Image.Length == 3, "the picture");
        Assert.True(await Type(t, "/picture 1"));
        Assert.Equal("Queen of hearts", program.Picture.Text);

        // Five in ten seconds, and none when sounds are off.
        for (var i = 0; i < 6; i++)
        {
            await Type(t, "/ding");
        }

        Assert.Equal(Enumerable.Repeat((Path.Combine(own, "ding.wav"), "Your turn"), 5), played);
        Assert.Equal("false", t.App.Announcer.Last);
        t.App.Preferences.PlaysSounds = false;
        Assert.False(t.App.Extensions.Loaded.Single().Play("ding.wav"));
        Assert.False(await Type(t, "/nothing"));
        Assert.Equal(2, t.Failures.Count);
        t.Failures.Clear();
    });

    [Fact]
    public void A_script_asks_and_gets_values_of_their_kind() => OneThread.Run(async () =>
    {
        var program = new Program { Answers = ["bob", "on", "7"] };
        await using var t = Start("""
            applecat.command("who", { async run() {
              const given = await applecat.ask("Who?", { nick: { about: "Nick" }, isLoud: { default: false }, count: { default: 3, least: 1, most: 9 } }, { text: "Say who", yes: "Go" });
              applecat.print(given ? `${given.nick} ${given.isLoud === true} ${given.count + 1}` : "nobody");
            } });
            """, program);
        Assert.True(await Type(t, "/who"));
        Assert.Equal("bob True 8", Last(t).Replace("true", "True", StringComparison.Ordinal));
        Assert.Equal(("Who?", "Say who", "Go"), (program.Asked!.Title, program.Asked.Text, program.Asked.Yes));
        Assert.Equal([ExtensionSettingKind.Text, ExtensionSettingKind.Switch, ExtensionSettingKind.Number], program.Asked.Fields.Select(f => f.Kind));
        Assert.NotNull(Question.WhyNot(program.Asked.Fields[2], "10"));
        program.Answers = null;
        Assert.True(await Type(t, "/who"));
        Assert.Equal("nobody", Last(t));
    });

    [Fact]
    public void Menu_items_know_where_they_belong_and_whether_they_are_on() => OneThread.Run(async () =>
    {
        await using var t = Start("""
            let isOn = false;
            applecat.action("loud", { title: "_Loud", menu: "nick", group: "Tricks", isOn: () => isOn, isFor: ({ nick }) => nick !== "ann", run() { isOn = !isOn; } });
            applecat.action("wide", { title: "_Wide", menu: "view", run() {} });
            applecat.command("less", { run() { applecat.removeAction("wide"); } });
            """);
        var ann = t.App.Current!;
        Assert.Empty(t.App.Extensions.ActionsFor(ActionPlace.Nick, new ActionTarget(ann, "ann")));
        var bob = new ActionTarget(ann, "bob");
        var loud = Assert.Single(t.App.Extensions.ActionsFor(ActionPlace.Nick, bob));
        Assert.Equal(("Tricks", false), (loud.Group, loud.IsOn!(bob)));
        Assert.True(loud.RunOn!(bob));
        Assert.True(loud.IsOn(bob));

        // The open chat is with ann, whom it isn't for.
        Assert.False(loud.Run());
        Assert.Equal(["wide"], t.App.Extensions.Actions.Where(a => a.Place == ActionPlace.View).Select(a => a.Name));
        Assert.True(await Type(t, "/less"));
        Assert.Equal(["loud"], t.App.Extensions.Actions.Select(a => a.Name));
    });

    [Fact]
    public void Messages_can_be_shown_without_speech_or_sound_or_not_at_all() => OneThread.Run(async () =>
    {
        await using var t = Start("""
            applecat.on("showing", e => {
              if (e.line.text === "hidden") return false;
              e.dontSpeak = e.dontSound = e.line.text.startsWith("quiet");
            });
            """);
        t.Listener.Take();
        t.Sounds.Clear();
        t.Network.Handle(From("ann", "quiet please"));
        Assert.Empty(t.Listener.Take());
        Assert.Empty(t.Sounds);
        Assert.Equal("quiet please", Last(t));
        t.Network.Handle(From("ann", "hidden"));
        Assert.Equal("quiet please", Last(t));
        t.Network.Handle(From("ann", "hello"));
        Assert.Contains("hello", Assert.Single(t.Listener.Take()), StringComparison.Ordinal);
        Assert.NotEmpty(t.Sounds);
    });

    [Fact]
    public void The_status_bar_and_changed_settings_reach_scripts() => OneThread.Run(async () =>
    {
        await using var t = Start("""
            const size = applecat.setting("size", { default: 3, least: 1, most: 9 });
            applecat.on("settingChanged", e => applecat.status(`${e.name} is ${size.value}`));
            """);
        var changes = 0;
        t.App.Extensions.StatusChanged += () => changes++;
        Assert.True(await Type(t, "/set own.size 5"));
        Assert.Equal(["size is 5"], t.App.Extensions.StatusTexts);
        Assert.True(await Type(t, "/set own.size 5"));
        Assert.Equal(1, changes);
        t.App.Extensions.Unload(t.App.Extensions.Loaded.Single());
        Assert.Empty(t.App.Extensions.StatusTexts);
        Assert.Equal(2, changes);
    });

    private const string Counter = """
        let count = 0, closed = 0;
        const screen = applecat.screen("Counter", { closed: () => closed++ });
        const draw = () => screen.parts = [
          "Press the button",
          { key: "count", heading: "Count", text: `${count}`, live: true, buttons: { _More: () => { count++; draw(); }, Less: { run: () => {}, enabled: count > 1 }, Fail: () => { throw new Error("no"); } } },
        ];
        draw();
        applecat.command("counter", () => { screen.show(); });
        applecat.command("closed", (text, where) => where.print(`closed ${closed}`));
        applecat.action("count", { title: "Count", menu: "extras", run() {} });
        """;

    [Fact]
    public void Scripts_show_screens_with_buttons_that_change() => OneThread.Run(async () =>
    {
        var program = new Program();
        await using var t = Start(Counter, program);
        await Type(t, "/counter");
        var screen = program.Screen!;
        Assert.Equal(["Press the button", "Count\n0"], screen.Parts.Select(p => p.Whole));
        Assert.False(screen.Parts[1].Buttons[1].IsEnabled);
        t.Listener.Take();
        screen.Use(screen.Parts[1].Buttons[0]);
        screen.Use(screen.Parts[1].Buttons[0]);
        Assert.Equal(["1", "2"], t.Listener.Take());
        Assert.True(screen.Parts[1].Buttons[1].IsEnabled);
        screen.Use(screen.Parts[1].Buttons[2]);
        Assert.Contains(t.Listener.Take(), s => s.Contains("no", StringComparison.Ordinal));
        Assert.Single(t.Failures);
        t.Failures.Clear();
        screen.Close();
        await Type(t, "/closed");
        Assert.Equal("closed 1", Last(t));
        Assert.Equal(ActionPlace.Extras, t.App.Extensions.Actions.Single().Place);
        Assert.Contains(Commands.ForKeys(t.App), c => c.Command == "/counter" && c.From == "own");
    });

    [Fact]
    public void Without_windows_a_screen_is_text() => OneThread.Run(async () =>
    {
        await using var t = Start(Counter);
        await Type(t, "/counter");
        Assert.Equal("0", Last(t));
    });

    [Fact]
    public void A_script_gets_older_messages_and_what_they_answer() => OneThread.Run(async () =>
    {
        await using var history = new HistoryStore(null);
        await using var t = new TestApp(folder: _folder, history: history);
        var id = t.Network.Config.Id;
        for (var i = 0; i < 450; i++)
        {
            history.Add(id, "#cats", new StoredLine(DateTimeOffset.UnixEpoch.AddYears(50).AddMinutes(i), LineKind.Message, "ann", $"text {i}", $"m{i}", i == 449 ? "m0" : null));
        }

        Directory.CreateDirectory(t.App.Extensions.ScriptFolder);
        await File.WriteAllTextAsync(Path.Combine(t.App.Extensions.ScriptFolder, "own.js"), """
            applecat.command("older", { run: async (_, where) => {
              const before = where.lines(5000).length;
              const came = [await where.loadOlder(), await where.loadOlder(), await where.loadOlder(), await where.loadOlder()];
              const all = where.lines(5000).filter(l => l.id);
              applecat.print([came.some(c => c > 0), came.at(-1), all.length, all[0].text, all[0].replyTo, all.at(-1).replyTo].join("|"));
            } });
            """, TestContext.Current.CancellationToken);
        Assert.Null(t.App.Extensions.Load("own", isPlugin: false));
        var cats = t.Network.Open("#cats", ConversationKind.Channel);
        await cats.Loading;
        t.App.Current = cats;
        await Type(t, "/older");
        await t.Until(() => cats.Lines[^1].PlainText.Contains('|', StringComparison.Ordinal), "older messages");
        Assert.Equal("true|0|450|text 0||m0", cats.Lines[^1].PlainText);
    });

    [Fact]
    public void In_a_terminal_pictures_are_told_and_menus_are_commands() => OneThread.Run(async () =>
    {
        await using var t = Start("""
            applecat.command("cat", { run: async () => { applecat.print(await applecat.picture("https://example.org/cat.png", { title: "Cat", text: "A gray cat" }) ? "shown" : "told"); } });
            applecat.command("able", { run: (_, where) => where.print(["windows", "menus", "pictures"].map(applecat.can).join(" ")) });
            applecat.command("unable", { run: () => { applecat.can("smells"); } });
            applecat.action("keep_it", { title: "Keep it", menu: "message", isFor: ({ message }) => message?.text !== "no", run: ({ nick, message }) => applecat.print(`kept ${message.text} of ${nick}`) });
            applecat.action("greet_them", { title: "Greet", menu: "nick", run: ({ nick }) => applecat.print(`hi ${nick || "nobody"}`) });
            """);
        var here = t.App.Current ?? t.Network.Server;
        t.App.Current = here;
        t.App.Kind = ClientKind.Cli;
        t.App.Client = new Program { HasWindows = false };
        await Type(t, "/able");
        Assert.Equal("false false false", Last(t));
        Assert.False(await Type(t, "/unable"));
        Assert.Contains("windows, menus, pictures or updates", string.Join(' ', t.Listener.Said), StringComparison.Ordinal);

        // The error log gets where it was, and none of the script's words.
        Assert.Matches("^Script own: [A-Za-z]+( in line 3)?$", Assert.Single(t.Failures).Message);
        t.Failures.Clear();

        // Nothing is asked for that isn't shown.
        await Type(t, "/cat");
        await t.Until(() => Last(t) == "told", "the picture");
        Assert.Equal("Cat, picture: A gray cat https://example.org/cat.png", here.Lines[^2].Text);

        // Which one it is about comes after the command.
        t.Network.Print(here, LineKind.Message, Levels.Msgs, "first");
        t.Network.Print(here, LineKind.Message, Levels.Msgs, "no");
        Assert.False(await Type(t, "/keep_it"));
        Assert.True(await Type(t, "/keep_it 3"), Last(t));
        t.Network.Print(here, LineKind.Message, Levels.Msgs, "last");
        t.Network.Print(here, LineKind.Info, Levels.ClientNotice, "not someone's");
        Assert.True(await Type(t, "/keep_it"), Last(t));
        Assert.StartsWith("kept last of", Last(t), StringComparison.Ordinal);
        Assert.True(await Type(t, "/keep_it 7"), Last(t));
        Assert.StartsWith("kept first of", Last(t), StringComparison.Ordinal);
        Assert.False(await Type(t, "/keep_it 900"));
        Assert.False(await Type(t, "/keep_it that"));
        Assert.True(await Type(t, "/greet_them bob"));
        Assert.Equal("hi bob", Last(t));
        Assert.True(await Type(t, "/greet_them"));
        Assert.Equal("hi ann", Last(t));
        Assert.False(await Commands.TypedAsync(t.App, t.Network.Server, "/greet_them"));

        t.App.Client = new Program();
        await Type(t, "/able");
        Assert.Equal("true true true", Last(t));
    });

    /// <summary>A program that has windows, as far as the core can tell.</summary>
    internal sealed class Program : IClientActions
    {
        public IReadOnlyList<ClientAction> Actions => [];

        public string Input { get; set; } = "";

        public bool HasWindows { get; init; } = true;

        public string? Notifications { get; init; }

        public string? DescribeNotifications() => Notifications;

        public bool Can(ClientAbility ability) => HasWindows;

        public ListContent? Shown { get; private set; }

        public ScreenContent? Screen { get; private set; }

        public bool ShowScreen(ScreenContent screen)
        {
            if (Screen != screen)
            {
                Screen = screen;
                screen.Closing += screen.WasClosed;
            }

            screen.Opened();
            return true;
        }

        public Question? Asked { get; private set; }

        public IReadOnlyList<string>? Answers { get; set; }

        public Task<IReadOnlyList<string>?>? Pending { get; init; }

        public string? Bind(string action, string? keys) => null;

        public ShownPicture? Picture { get; private set; }

        public bool ShowPicture(ShownPicture picture)
        {
            Picture = picture;
            return true;
        }

        public bool ShowList(ListContent list)
        {
            if (Shown != list)
            {
                Shown = list;
                list.Closing += list.WasClosed;
            }

            list.Opened();
            return true;
        }

        public Task<IReadOnlyList<string>?> AskAsync(Question question)
        {
            Asked = question;
            return Pending ?? Task.FromResult(Answers);
        }
    }
}
