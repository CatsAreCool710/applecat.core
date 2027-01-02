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

/// <summary>The commands for what is kept: the histories of all conversations, backups, portable copies and updates.</summary>
public sealed class KeptCommandTests : IDisposable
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

    private static void Keep(TestApp t, string network, string conversation, params string[] texts)
    {
        foreach (var text in texts)
        {
            t.App.History.Add(network, conversation, StoredLine.Of(new ChatLine(t.App.Wording)
            {
                Kind = LineKind.Message,
                Level = Levels.Public,
                Sender = "ann",
                Text = text,
                Time = t.App.Clock.GetUtcNow(),
            }));
        }
    }

    private TestApp App()
    {
        var history = new HistoryStore(Path.Combine(_folder, "history.db"));
        return new(history: history, folder: Path.Combine(_folder, "data"), settings: new Settings
        {
            Networks = [new() { Name = "Net", Host = "irc.test", Nick = "me" }, new() { Name = "Other net", Host = "irc2.test", Nick = "me" }],
        });
    }

    [Theory]
    [InlineData("-all -buffer #a", "-all and -buffer")]
    [InlineData("-from 2026-12-01 -days 7", "-days and -from")]
    [InlineData("-closed -conversation #a", "-closed and -conversation")]
    [InlineData("-messages -only joins", "-messages and -only")]
    public void Conflicting_export_options_write_nothing(string text, string options) => OneThread.Run(async () =>
    {
        await using var t = App();
        var path = Path.Combine(_folder, "export");
        Assert.False(await Type(t, $"/export {text} {path}"));
        Assert.Contains(options + " can't go together", Last(t), StringComparison.Ordinal);
        Assert.False(File.Exists(path));
        Assert.False(Directory.Exists(path));
    });

    [Fact]
    public void Everything_kept_is_listed_also_of_removed_networks() => OneThread.Run(async () =>
    {
        await using var t = App();
        await t.App.History.ReadyAsync();
        Assert.False(await Type(t, "/history list"));
        Assert.Equal("No history is saved", Last(t));
        Keep(t, t.Network.Config.Id, "#cats", "one", "two");
        Keep(t, "0123456789", "#dogs", "three");
        Assert.True(await Type(t, "/history list"));
        Assert.Contains(t.Network.Server.Lines, l => l.Text.StartsWith("#cats on Net, 2 lines, last ", StringComparison.Ordinal));
        Assert.Contains(t.Network.Server.Lines, l => l.Text.StartsWith("#dogs on a removed network, 1 line, last ", StringComparison.Ordinal));
        Assert.Contains("2 buffers with 3 lines. ", t.Listener.Said[^1], StringComparison.Ordinal);
        Assert.False(await Type(t, "/history list birds"));
        Assert.False(await Type(t, "/history dogs"));
        Assert.Equal("/history list ", Complete(t, "/history "));
    });

    [Fact]
    public void Histories_of_other_networks_are_exported_and_deleted() => OneThread.Run(async () =>
    {
        await using var t = App();
        await t.App.History.ReadyAsync();
        var other = t.App.Networks[1];
        Keep(t, other.Config.Id, "#cats", "one", "two");
        Keep(t, "0123456789", "#dogs", "three");
        Keep(t, "9876543210", "#dogs", "four", "five");
        var file = Path.Combine(_folder, "my cats.txt");
        Assert.True(await Type(t, $"/export -network \"Other net\" -conversation #cats {file}"));
        Assert.Equal($"2 lines written to {file}", Last(t));
        Assert.Equal(2, (await File.ReadAllLinesAsync(file)).Length);
        Assert.False(await Type(t, $"/export -network \"Other net\" -conversation #cats {file}"));
        Assert.False(await Type(t, "/export -network \"Other net\""));
        Assert.False(await Type(t, "/export -network Nowhere -conversation #cats"));
        Assert.False(await Type(t, "/export -conversation #cats"));
        Assert.Equal("No history for #cats", Last(t));
        Assert.True(await Type(t, $"/export -network 0123 -all {Path.Combine(_folder, "all")}"));
        Assert.Single(Directory.GetFiles(Path.Combine(_folder, "all")));

        // Two that are gone can have had the same channel.
        Assert.False(await Type(t, "/deletehistory -network removed #dogs -yes"));
        Assert.Contains("9876543210", Last(t), StringComparison.Ordinal);
        Assert.True(await Type(t, "/deletehistory -yes -network 9876 #dogs"));
        Assert.Equal("2 lines deleted from the history of #dogs on a removed network", Last(t));
        Assert.True(await Type(t, "/deletehistory #cats -network \"Other net\""));
        Assert.EndsWith("type /deletehistory -network \"Other net\" #cats -yes. Text logs and bookmarks stay", Last(t), StringComparison.Ordinal);
        Assert.Equal(2, (await t.App.KeptAsync()).Count);
        Assert.True(await Type(t, "/deletehistory -network \"Other net\" -yes #cats"));
        Assert.Equal("#dogs", Assert.Single(await t.App.KeptAsync()).Name);
        Assert.False(await Type(t, "/deletehistory -network removed -yes"));
        Assert.Equal("/deletehistory -network \"Other net\" ", Complete(t, "/deletehistory -network \"O"));
    });

    [Fact]
    public void A_backup_is_made_and_restored() => OneThread.Run(async () =>
    {
        await using var t = App();
        await t.App.History.ReadyAsync();
        t.Secrets.Keep("net/account", "correct horse");
        var file = Path.Combine(_folder, "my backup.zip");
        Assert.True(await Type(t, $"/backup create -nohistory {file}"));
        Assert.Equal($"Backup saved to {file}, without saved passwords", Last(t));
        Assert.Equal(new BackupContents(false, false, false), Backup.Look(file));
        Assert.False(await Type(t, $"/backup create {file}"));
        var safe = Path.Combine(_folder, "safe.zip");
        Assert.True(await Type(t, $"/backup create -password hunter2 {safe}"));
        Assert.Equal((true, true), (Backup.Look(safe).HasHistory, Backup.Look(safe).HasPasswords));
        Assert.DoesNotContain(t.Network.Server.Lines, l => l.Text.Contains("hunter2", StringComparison.Ordinal));

        Assert.True(await Type(t, $"/backup restore {safe}"));
        Assert.Contains("This replaces: settings, history", Last(t), StringComparison.Ordinal);
        Assert.False(await Type(t, $"/backup restore -yes {safe}"));
        Assert.Equal("This program can't restore backups", Last(t));
        var client = new Client();
        t.App.Client = client;
        Assert.True(await Type(t, $"/backup restore -password hunter2 {file} -yes"));
        Assert.Equal($"restore {file} hunter2", client.Did[^1]);
        Assert.False(await Type(t, $"/backup restore -password wrong -yes {safe}"));
        Assert.Equal("That isn't the password of this backup", Last(t));
        Assert.False(await Type(t, $"/backup restore -yes {Path.Combine(_folder, "nothing.zip")}"));
        Assert.False(await Type(t, "/backup restore -yes"));
        Assert.False(await Type(t, "/backup remove"));

        // Alone, it is what the menu has.
        Assert.True(await Type(t, "/backup"));
        Assert.Equal("backup window", client.Did[^1]);

        // Another on the same day gets a number.
        var usual = Backup.UsualPath(t.App, _folder);
        await File.WriteAllTextAsync(usual, "");
        Assert.EndsWith(" (2).zip", Backup.UsualPath(t.App, _folder), StringComparison.Ordinal);
    });

    [Fact]
    public void Portable_copies_and_updates_are_up_to_the_program() => OneThread.Run(async () =>
    {
        await using var t = App();
        Assert.False(await Type(t, "/portable_copy x"));
        Assert.False(await Type(t, "/update -install"));
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var client = new Client();
        t.App.Client = client;
        var folder = Path.Combine(_folder, "My stick");
        Assert.True(await Type(t, $"/portable_copy -data {folder}"));
        Assert.Equal($"copy {folder} True", client.Did[^1]);
        Assert.True(await Type(t, "/portable_copy"));
        Assert.Equal("portable_copy window", client.Did[^1]);
        Assert.False(await Type(t, "/portable_copy -data"));
        Assert.True(await Type(t, $"/portable_copy -data -passwords folder {folder}"));
        Assert.Equal($"copy {folder} True Folder", client.Did[^1]);
        Assert.False(await Type(t, $"/portable_copy -data -passwords somewhere {folder}"));
        Assert.False(await Type(t, $"/portable_copy -passwords folder {folder}"));
        Assert.True(await Type(t, "/update -install"));
        Assert.Equal("install", client.Did[^1]);
        Assert.True(await Type(t, "/update -skip"));
        Assert.Equal("skip", client.Did[^1]);
        Assert.True(await Type(t, "/update"));
        Assert.Equal("update window", client.Did[^1]);
        Assert.False(await Type(t, "/update now"));
        Assert.True(await Type(t, "/rawlog -window"));
        Assert.Equal("raw window", client.Did[^1]);
        Assert.Equal("/update -install ", Complete(t, "/update -"));
        Assert.Equal("/backup create -nohistory ", Complete(t, "/backup create -n"));

        client.Has = false;
        Assert.False(await Type(t, "/update -install"));
        Assert.Contains("isn't needed here", Last(t), StringComparison.Ordinal);
    });

    [Theory]
    [InlineData("/backup create -password hunter2 cats.zip", true)]
    [InlineData("/backup restore cats.zip -p hunter2", true)]
    [InlineData("/backup restore -yes cats.zip", false)]
    [InlineData("/backup", false)]
    public void The_password_of_a_backup_is_kept_safe(string text, bool isSecret) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Assert.Equal(isSecret, Commands.HasSecret(t.App, t.Network.Server, text));
    });

    private sealed class Client : IClientActions
    {
        public List<string> Did { get; } = [];

        public bool Has { get; set; } = true;

        public string Input { get; set; } = "";

        public bool Can(ClientAbility ability) => Has;

        public IReadOnlyList<ClientAction> Actions => !Has ? [] : [.. new[] { "backup", "portable_copy", "update", "raw" }.Select(n => new ClientAction(n, n, "", () => Do($"{n} window").IsDone))];

        public string? Bind(string action, string? keys) => null;

        public Task<ClientAnswer> RestoreBackupAsync(string path, string password) =>
            password == "wrong" ? throw new WrongPasswordException() : Task.FromResult(Do($"restore {path} {password}"));

        public Task<ClientAnswer> CopyPortableAsync(string folder, bool hasData, PasswordStorage? passwords) =>
            Task.FromResult(Do($"copy {folder} {hasData}{(passwords is null ? "" : " " + passwords)}"));

        public Task<ClientAnswer> UpdateAsync() => Task.FromResult(Do("install"));

        public Task<ClientAnswer> SkipUpdateAsync() => Task.FromResult(Do("skip"));

        private ClientAnswer Do(string what)
        {
            Did.Add(what);
            return new(true, "Done");
        }
    }
}
