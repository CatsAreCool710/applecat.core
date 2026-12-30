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

namespace AppleCat.Core.Tests;

/// <summary>What scripts and plugins leave behind, and that exactly this is deleted.</summary>
public sealed class LeftDataTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("applecat-left-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private const string Greet = """
        // Greets.
        applecat.setting("word", { about: "Word", default: "hello" });
        applecat.conversationSetting("loud", { about: "Loud", default: false });
        applecat.command("keep", text => { store.set("a", text); secrets.set("key", "abc"); });
        applecat.command("known", (text, where) => where.print(secrets.get("key") ?? "none"));
        """;

    private string Data => Path.Combine(_folder, "data");

    private string Scripts => Path.Combine(Data, "scripts");

    private static Task<bool> Type(TestApp t, string text) => Commands.TypedAsync(t.App, t.Network.Server, text);

    private static string Last(TestApp t) => t.Network.Server.Lines[^1].Text;

    private void Write(string name, string source = Greet) => File.WriteAllText(Path.Combine(Directory.CreateDirectory(Scripts).FullName, name + ".js"), source);

    private string Kept(string name, string file = "store.json", string text = "{}", string kind = "scripts")
    {
        var path = Path.Combine(Data, kind, "data", name, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    /// <summary>Everything that one can have, left by an older version that noted nothing of it.</summary>
    private static void Fill(TestApp t, string name)
    {
        t.App.Settings.Extensions[name] = new() { Values = new() { ["word"] = "hi" } };
        t.App.Secrets.Keep($"script/{name}/key", "abc");
        var chat = t.Network.Config.Conversations.Find(c => c.Name == "ann");
        if (chat is null)
        {
            t.Network.Config.Conversations.Add(chat = new() { Name = "ann" });
        }

        chat.Added = new(chat.Added) { [name + ".loud"] = "on" };
    }

    private static string Names(TestApp t) => string.Join(" ", t.App.Extensions.LeftBehind().Left.Select(d => d.Name));

    [Fact]
    public void Removing_says_what_stays_and_does_what_is_chosen() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: Data);
        t.Network.OpenChat("ann");
        Write("greet");
        Assert.True(await Type(t, "/script load greet"));
        Assert.True(await Type(t, "/keep x"));
        Assert.True(await Type(t, "/set greet.word hi"));
        Assert.True(await Commands.TypedAsync(t.App, t.Conversation("ann"), "/chanset greet.loud on"));

        Assert.True(await Type(t, "/script remove GREET"));
        Assert.Matches(@"^When you remove greet, 1 setting, 1 setting for a single buffer and 1 file \(\d+ bytes\) stay behind unless you delete that too, and its 1 password or key is deleted in any case\. To remove it and keep its data, type /script remove greet -yes\. To delete all of it, type /script remove greet -data -yes$", Last(t));
        Assert.NotNull(t.App.Extensions.Find("greet"));
        Assert.True(await Type(t, "/script remove greet -data"));
        Assert.Contains("can't be undone", Last(t), StringComparison.Ordinal);
        Assert.NotNull(t.App.Extensions.Find("greet"));

        // Kept, and there again with the next one of that name. The key isn't.
        Assert.True(await Type(t, "/script remove greet -yes"));
        Assert.Matches(@"^greet removed\. Deleted with it: 1 password or key\. Still there: 1 setting, 1 setting for a single buffer and 1 file \(\d+ bytes\)\. To delete that too, type /script cleanup greet$", Last(t));
        Assert.Empty(t.Secrets.Names);
        var left = Assert.Single(t.App.Extensions.LeftBehind().Left);
        Assert.Equal((false, 1, 1, 1, 0), (left.IsPlugin, left.Settings, left.BufferSettings, left.Files, left.Secrets));
        Assert.NotNull(left.RemovedAt);
        Write("greet");
        Assert.True(await Type(t, "/script load greet"));
        Assert.Empty(t.App.Extensions.LeftBehind().Left);
        Assert.True(await Type(t, "/set greet.word"));
        Assert.Contains("hi", Last(t), StringComparison.Ordinal);
        Assert.True(await Type(t, "/known"));
        Assert.Equal("none", Last(t));

        // All of it, and nothing of it is left anywhere.
        Assert.True(await Type(t, "/keep x"));
        Assert.True(await Type(t, "/script remove -data -yes greet"));
        Assert.StartsWith("greet removed. Deleted with it: 1 setting, ", Last(t), StringComparison.Ordinal);
        Assert.Empty(t.App.Extensions.LeftBehind().Left);
        Assert.DoesNotContain("greet", t.App.Settings.Extensions.Keys);
        Assert.Empty(t.Network.Config.Conversations.SelectMany(c => c.Added.Keys));
        Assert.Empty(t.Secrets.Names);
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(Scripts, "data")));
    });

    [Fact]
    public void One_without_data_is_removed_at_once() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: Data);
        Write("greet");
        Assert.True(await Type(t, "/script load greet"));
        var question = t.App.Extensions.AskRemoval("greet", isPlugin: false);
        Assert.Equal(("When you remove greet, nothing of it stays behind", "Remove", null), (question.Text, question.Keep, question.Delete));
        Assert.True(await Type(t, "/script remove greet"));
        Assert.Equal("greet removed", Last(t));
        Assert.Empty(t.App.Extensions.LeftBehind().Left);
    });

    [Fact]
    public void What_was_left_long_ago_is_found_and_nothing_else() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: Data);
        foreach (var name in new[] { "cat", "cat-2", "Cats", "a.b", "off", "broken", "aside", "half" })
        {
            Fill(t, name);
            Kept(name);
        }

        // These are here: turned off, with a mistake in it, put aside, only a folder of it, and in other letters.
        Write("OFF");
        Write("broken", "oops(");
        File.WriteAllText(Path.Combine(Scripts, "aside.js.off"), Greet);
        Directory.CreateDirectory(Path.Combine(Scripts, "half"));
        t.App.Secrets.Keep("script/eval/key", "abc");
        t.App.Secrets.Keep(Secrets.Account(t.Network.Config.Id), "abc");
        Kept("eval");
        Assert.Equal("a.b cat cat-2 Cats", Names(t));
        Assert.All(t.App.Extensions.LeftBehind().Left, d => Assert.Equal((false, 1, 1, 1, 2L, 1), (d.IsPlugin, d.Settings, d.BufferSettings, d.Files, d.Size, d.Secrets)));
        Assert.True(await Type(t, "/plugin cleanup"));
        Assert.Equal("No removed plugin left anything behind", Last(t));

        Assert.True(await Type(t, "/script cleanup"));
        Assert.Contains("4 removed scripts left something behind", Last(t), StringComparison.Ordinal);
        Assert.False(await Type(t, "/script cleanup broken -yes"));
        Assert.False(await Type(t, "/script cleanup ../cat -yes"));
        Assert.False(await Type(t, "/script cleanup .. -yes"));
        Assert.True(await Type(t, "/script cleanup CAT"));
        Assert.Contains("type /script cleanup cat -yes", Last(t), StringComparison.Ordinal);
        Assert.Equal("a.b cat cat-2 Cats", Names(t));
        Assert.True(await Type(t, "/script cleanup CAT -yes"));
        Assert.StartsWith("Deleted for good. cat: 1 setting, ", Last(t), StringComparison.Ordinal);
        Assert.Equal("a.b cat-2 Cats", Names(t));
        Assert.All(t.App.Extensions.LeftBehind().Left, d => Assert.Equal((1, 1, 1, 1), (d.Settings, d.BufferSettings, d.Files, d.Secrets)));

        Assert.True(await Type(t, "/script cleanup -yes"));
        Assert.True(await Type(t, "/script cleanup -all"));
        Assert.Equal("a.b cat-2 Cats", Names(t));
        Assert.True(await Type(t, "/script cleanup -all -yes"));
        Assert.Equal("", Names(t));
        Assert.Equal(["aside.loud", "broken.loud", "half.loud", "off.loud"], t.Network.Config.Conversations.SelectMany(c => c.Added.Keys).Order(StringComparer.Ordinal));
        Assert.Equal(["aside", "broken", "eval", "half", "off"], Directory.EnumerateDirectories(Path.Combine(Scripts, "data")).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal(6, t.Secrets.Names.Count);
        Assert.Equal(["aside", "broken", "half", "off"], t.App.Settings.Extensions.Keys.Order(StringComparer.Ordinal));
    });

    [Fact]
    public void One_that_is_of_no_known_kind_is_listed_with_both() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: Data);
        t.App.Settings.Extensions["gone"] = new() { Values = new() { ["word"] = "hi" } };
        Kept("Player", kind: "plugins");
        Assert.True(await Type(t, "/script cleanup"));
        Assert.Contains(t.Network.Server.Lines, l => l.Text == "gone, a script or plugin: 1 setting");
        Assert.True(await Type(t, "/plugin cleanup"));
        Assert.Contains(t.Network.Server.Lines, l => l.Text.StartsWith("Player, a plugin, last changed on ", StringComparison.Ordinal));
        Assert.Contains("2 removed plugins", Last(t), StringComparison.Ordinal);
        Assert.Contains("gone", CommandCompletion.After(t.Network.Server, ["plugin", "cleanup"], "")!);

        // A script of the same name isn't the plugin that left the files, but the settings are its own now.
        Write("player");
        t.App.Settings.Extensions["player"] = new() { Values = new() { ["word"] = "hi" } };
        var plugin = t.App.Extensions.LeftBehind().Left.Single(d => d.Name == "Player");
        Assert.Equal((0, 1), (plugin.Settings, plugin.Files));
        Assert.Null(t.App.Extensions.DeleteLeft([plugin]));
        Assert.Single(t.App.Settings.Extensions["player"].Values);
    });

    [Fact]
    public void What_links_lead_to_stays() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: Data);
        var outside = Directory.CreateDirectory(Path.Combine(_folder, "outside")).FullName;
        File.WriteAllText(Path.Combine(outside, "mine.txt"), "mine");
        Kept("cat", "deep/er/x.txt");
        if (!Link(Path.Combine(Scripts, "data", "cat", "deep", "way"), outside))
        {
            Assert.False(OperatingSystem.IsWindows());
            return;
        }

        // One whose whole folder is a link, too.
        Assert.True(Link(Path.Combine(Scripts, "data", "dog"), outside));
        Assert.Equal((2, 2L), t.App.Extensions.LeftBehind().Left.Where(d => d.Name == "cat").Select(d => (d.Files, d.Size)).Single());
        Assert.True(await Type(t, "/script cleanup -all -yes"));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(Scripts, "data")));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(outside, "mine.txt")));

        // When all of it is somewhere else, it isn't AppleCat's to delete.
        Directory.Delete(Path.Combine(Scripts, "data"));
        Directory.CreateDirectory(Path.Combine(outside, "cat"));
        File.WriteAllText(Path.Combine(outside, "cat", "x.txt"), "x");
        Assert.True(Link(Path.Combine(Scripts, "data"), outside));
        Assert.False(await Type(t, "/script cleanup cat -yes"));
        Assert.Contains("is a link to another place", Last(t), StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(outside, "cat", "x.txt")));
        Directory.Delete(Path.Combine(Scripts, "data"));
    });

    /// <summary>On Windows a junction, which needs no rights. False where neither works.</summary>
    private static bool Link(string from, string to)
    {
        if (OperatingSystem.IsWindows())
        {
            var start = new System.Diagnostics.ProcessStartInfo("cmd.exe") { CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var word in new[] { "/c", "mklink", "/J", from, to })
            {
                start.ArgumentList.Add(word);
            }

            using var made = System.Diagnostics.Process.Start(start)!;
            made.WaitForExit(10_000);
        }
        else
        {
            Directory.CreateSymbolicLink(from, to);
        }

        return new DirectoryInfo(from).LinkTarget is not null;
    }

    [Fact]
    public void What_cannot_be_deleted_is_told() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: Data);
        Write("greet");
        t.App.Settings.Extensions["greet"] = new() { Values = new() { ["word"] = "hi" } };
        Kept("greet", "a.txt");
        var held = Path.GetFullPath(Kept("greet", "b/held.txt"));
        if (!OperatingSystem.IsWindows())
        {
            // Files in use can be deleted there.
            return;
        }

        using (new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.False(await Type(t, "/script remove greet -data -yes"));
            Assert.Equal($"greet was removed, but not all of its data. {held} couldn't be deleted. Another program may be using it. To try again, type /script cleanup greet", Last(t));
            Assert.Equal((0, 1), t.App.Extensions.LeftBehind().Left.Select(d => (d.Settings, d.Files)).Single());
            Assert.False(await Type(t, "/script cleanup greet -yes"));
        }

        Assert.True(await Type(t, "/script cleanup greet -yes"));
        Assert.Empty(t.App.Extensions.LeftBehind().Left);
        Assert.DoesNotContain("greet", t.App.Settings.Extensions.Keys);
    });

    [Fact]
    public void Nothing_is_deleted_of_one_that_came_back() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: Data);
        Fill(t, "greet");
        Kept("greet");
        var listed = t.App.Extensions.LeftBehind().Left;
        Write("Greet");
        Assert.Equal("greet is installed again, so its data stays", t.App.Extensions.DeleteLeft(listed));
        Assert.Single(t.Secrets.Names);

        // An update isn't a removal.
        var package = Path.Combine(_folder, "Greet.applecat");
        ExtensionPackage.OfScript(Path.Combine(Scripts, "Greet.js")).Save(package);
        Assert.Null(t.App.Extensions.Install(ExtensionPackage.Open(package), loads: true));
        var data = t.App.Extensions.DataOf("greet", isPlugin: false);
        Assert.Equal((1, 1, 1, 1), (data.Settings, data.BufferSettings, data.Files, data.Secrets));
    });

    [Fact]
    public void Passwords_that_cannot_be_read_now_are_not_taken_for_none() => OneThread.Run(async () =>
    {
        var keyring = new Keyring { Kept = { "script/greet/key", "script/cat/key" } };
        await using var t = new TestApp(folder: Data, secrets: keyring);
        Assert.Equal(["cat", "greet"], t.App.Extensions.LeftBehind().Left.Select(d => d.Name));
        Assert.Null(t.App.Extensions.LeftBehind().Uncounted);

        // Nothing else is there, so the list is empty, and that isn't all.
        keyring.Problem = "The keyring is locked.";
        var found = t.App.Extensions.LeftBehind();
        Assert.Empty(found.Left);
        Assert.Equal("Their passwords and keys aren't counted here, because saved passwords can't be read now: The keyring is locked", found.Uncounted);
        Assert.Equal("Removed scripts and plugins left no settings or files behind. Nobody can tell about their passwords and keys, because saved passwords can't be read now: The keyring is locked", found.Problem);
        Assert.True(await Type(t, "/script cleanup"));
        Assert.Equal("No removed script left settings or files behind. " + found.Uncounted, Last(t));
        Assert.False(await Type(t, "/script cleanup greet"));
        Assert.Equal("No script greet left settings or files behind. " + found.Uncounted, Last(t));

        // What else there is can be deleted as always.
        Kept("greet");
        Assert.Null(t.App.Extensions.LeftBehind().Problem);
        Assert.True(await Type(t, "/script cleanup"));
        Assert.Contains(found.Uncounted!, Last(t), StringComparison.Ordinal);
        Assert.True(await Type(t, "/script cleanup greet -yes"));
        Assert.StartsWith("Deleted for good. greet: 1 file", Last(t), StringComparison.Ordinal);
        Assert.EndsWith(found.Uncounted!, Last(t), StringComparison.Ordinal);
        Assert.Null(t.App.Extensions.DeleteLeft([new("greet", false)]));
        Write("greet");
        Assert.Equal("greet is installed again, so its data stays", t.App.Extensions.DeleteLeft([new("greet", false)]));

        // Its key is found once it can be read again. Where nothing was ever saved, nobody has to be told.
        File.Delete(Path.Combine(Scripts, "greet.js"));
        keyring.Problem = null;
        Assert.Equal(1, t.App.Extensions.LeftBehind().Left.Single(d => d.Name == "greet").Secrets);
        (keyring.Problem, keyring.HasNone) = ("There is no keyring", true);
        Assert.Equal((null, null), (t.App.Extensions.LeftBehind().Problem, t.App.Extensions.LeftBehind().Uncounted));
        Assert.True(await Type(t, "/script cleanup"));
        Assert.Equal("No removed script left anything behind", Last(t));
    });

    /// <summary>What a system has that can't always give the key to the saved passwords.</summary>
    private sealed class Keyring : ISecretStore
    {
        public HashSet<string> Kept { get; } = [];

        public string? Problem { get; set; }

        /// <summary>There never was one, so nothing can have been saved.</summary>
        public bool HasNone { get; set; }

        public IReadOnlyCollection<string> Names => Problem is null ? Kept : [];

        public string? Find(string name) => Names.Contains(name) ? "abc" : null;

        public bool MayHave(string name) => (Problem is not null && !HasNone) || Names.Contains(name);

        public void Keep(string name, string? value)
        {
            _ = Problem is null && (value is null ? Kept.Remove(name) : Kept.Add(name));
        }
    }

    [Fact]
    public void Shortcuts_of_its_actions_go_with_it() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: Data);
        t.App.Client = new Actions(t.App);
        const string Script = "applecat.action(\"say-hi\", { title: \"Say hi\", run: () => {} }); applecat.action(\"find\", { title: \"Find a cat\", run: () => {} });";
        Write("greet", Script);
        Assert.Null(t.App.Extensions.Load("greet", isPlugin: false));
        t.App.Preferences.Keys = new() { ["say_hi"] = "Ctrl+1", ["find"] = "Ctrl+2", ["say_hi_all"] = "Ctrl+3" };
        Assert.Equal(1, t.App.Extensions.DataOf("greet", isPlugin: false).Shortcuts);
        Assert.Null(t.App.Extensions.Remove("greet", isPlugin: false));
        Assert.Equal(3, t.App.Preferences.Keys.Count);
        Assert.Equal(1, t.App.Extensions.LeftBehind().Left.Single().Shortcuts);
        Assert.True(await Type(t, "/script cleanup greet -yes"));
        Assert.Equal(["find", "say_hi_all"], t.App.Preferences.Keys.Keys);
    });

    /// <summary>A program with one action of its own.</summary>
    private sealed class Actions(ChatApp app) : IClientActions
    {
        IReadOnlyList<ClientAction> IClientActions.Actions => [new("find", "Find", "Ctrl+F", () => true), .. app.Extensions.Actions.Where(a => a.Name != "find")];

        public string Input { get; set; } = "";

        public string? Bind(string action, string? keys) => null;
    }
}
