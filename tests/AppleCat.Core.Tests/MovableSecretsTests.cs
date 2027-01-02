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

using System.Security.Cryptography;

namespace AppleCat.Core.Tests;

public sealed class MovableSecretsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("applecat").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static SystemKeys With(params IKeyPlace[] places) => new("keyring", "In the keyring", places);

    private string CopyOf(string folder)
    {
        var copy = Directory.CreateDirectory(Path.Combine(_folder, Guid.NewGuid().ToString("N"))).FullName;
        foreach (var file in Directory.GetFiles(folder))
        {
            File.Copy(file, Path.Combine(copy, Path.GetFileName(file)));
        }

        return copy;
    }

    [Fact]
    public void Without_a_place_of_the_system_only_the_folder_and_a_password_are_offered()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_folder, "only")).FullName;
        var secrets = new MovableSecrets(folder, new("system", "With the system", []) { Usual = PasswordStorage.Folder, IsOnlyInFolder = true });
        secrets.Keep("one", "secret");

        var setting = ChatApp.PasswordStorageOf(secrets);

        Assert.Equal(["folder", "password"], setting.Choices);
        Assert.Equal("folder", setting.Usual);
        Assert.Equal("folder", setting.Read(new()));
        Assert.False(secrets.NeedsChoice);
        Assert.Equal("secret", new MovableSecrets(folder, secrets.System).Find("one"));
    }

    [Fact]
    public void A_copied_folder_opens_its_passwords_only_when_the_user_wants_that()
    {
        var here = With(new Place());
        var secrets = new MovableSecrets(_folder, here);
        secrets.Keep("net/account", "open sesame");
        Assert.Equal((PasswordStorage.System, true), (secrets.Storage, secrets.IsKept("net/account")));

        // Another computer has another keyring.
        var elsewhere = With(new Place());
        Assert.Null(new MovableSecrets(CopyOf(_folder), elsewhere).Find("net/account"));

        Assert.Null(secrets.Change(PasswordStorage.Folder));
        Assert.Equal("open sesame", secrets.Find("net/account"));
        var there = new MovableSecrets(CopyOf(_folder), elsewhere);
        Assert.Equal((PasswordStorage.Folder, "open sesame", null), (there.Storage, there.Find("net/account"), there.Problem));

        Assert.Null(secrets.Change(PasswordStorage.System));
        Assert.Null(new MovableSecrets(CopyOf(_folder), elsewhere).Find("net/account"));
        Assert.Equal("open sesame", new MovableSecrets(_folder, here).Find("net/account"));
    }

    [Fact]
    public void A_password_opens_them_and_nothing_else_does()
    {
        var secrets = new MovableSecrets(_folder, With(new Place()));
        secrets.Keep("net/account", "open sesame");
        Assert.NotNull(secrets.Change(PasswordStorage.Password, ""));
        Assert.Null(secrets.Change(PasswordStorage.Password, "cats and dogs"));

        var there = new MovableSecrets(CopyOf(_folder), With());
        Assert.True(there.IsLocked);
        Assert.Null(there.Find("net/account"));
        Assert.True(there.MayHave("net/account"));
        Assert.False(there.IsKept("net/account"));
        Assert.NotNull(there.Change(PasswordStorage.Folder));
        Assert.False(there.Unlock("cats"));
        Assert.True(there.Unlock("cats and dogs"));
        Assert.Equal((false, "open sesame", true), (there.IsLocked, there.Find("net/account"), there.IsKept("net/account")));

        // A new password takes the place of the old one.
        Assert.Null(there.Change(PasswordStorage.Password, "birds"));
        foreach (var file in Directory.GetFiles(_folder, "*", SearchOption.AllDirectories))
        {
            var bytes = File.ReadAllBytes(file);
            Assert.True(bytes.AsSpan().IndexOf("open sesame"u8) < 0 && bytes.AsSpan().IndexOf("cats and dogs"u8) < 0, file);
        }
    }

    [Fact]
    public void Without_a_place_the_user_is_asked_once()
    {
        var secrets = new MovableSecrets(_folder, With());
        Assert.True(secrets.NeedsChoice);
        secrets.Keep("net/account", "open sesame");
        Assert.False(secrets.IsKept("net/account"));
        Assert.Empty(Directory.GetFiles(_folder));

        // What was typed before the choice is saved too.
        Assert.Null(secrets.Change(PasswordStorage.Folder));
        Assert.True(secrets.IsKept("net/account"));
        Assert.Equal("open sesame", new MovableSecrets(_folder, With()).Find("net/account"));

        var other = Directory.CreateDirectory(Path.Combine(_folder, "other")).FullName;
        new MovableSecrets(other, With()).SaveNone();
        Assert.False(new MovableSecrets(other, With()).NeedsChoice);

        // A keyring that is there one day is used.
        new MovableSecrets(other, With(new Place())).Keep("net/account", "a");
        Assert.Equal(2, Directory.GetFiles(other).Length);
    }

    [Fact]
    public void What_the_system_encrypted_one_by_one_moves_too()
    {
        var system = With(new Place()) with { OneByOne = static f => new Older(f) };
        new Older(_folder).Keep("net/account", "open sesame");
        var secrets = new MovableSecrets(_folder, system);
        Assert.Equal("open sesame", secrets.Find("net/account"));
        Assert.False(File.Exists(Path.Combine(_folder, "secrets.key")));

        Assert.Null(secrets.Change(PasswordStorage.Folder));
        Assert.Equal("open sesame", new MovableSecrets(CopyOf(_folder), With()).Find("net/account"));

        // AppleCat ended between the two files.
        new Older(_folder).Keep("net/server", "half");
        Assert.Equal(("open sesame", "half"), (new MovableSecrets(_folder, system) is var again ? again.Find("net/account") : null, again.Find("net/server")));
        Assert.Equal("half", new MovableSecrets(CopyOf(_folder), With()).Find("net/server"));
    }

    /// <summary>As in a portable copy on Windows.</summary>
    [Fact]
    public void A_program_to_carry_around_starts_with_the_key_in_its_folder()
    {
        var system = With(new Place()) with { OneByOne = static f => new Older(f), Usual = PasswordStorage.Folder };
        var secrets = new MovableSecrets(_folder, system);
        Assert.Equal((PasswordStorage.Folder, null, "folder"), (secrets.Storage, secrets.Problem, ChatApp.PasswordStorageOf(secrets).Usual));
        secrets.Keep("net/account", "open sesame");
        Assert.Equal("open sesame", new MovableSecrets(CopyOf(_folder), With()).Find("net/account"));

        // The choice of the system stays, also with nothing saved, and in a folder that is restored.
        var other = Directory.CreateDirectory(Path.Combine(_folder, "other")).FullName;
        Assert.Null(new MovableSecrets(other, system).Change(PasswordStorage.System));
        var chosen = new MovableSecrets(other, system);
        Assert.Equal(PasswordStorage.System, chosen.Storage);
        var next = Directory.CreateDirectory(Path.Combine(_folder, "next")).FullName;
        Assert.Null(chosen.OpenNext(next).Problem);
        Assert.Equal(PasswordStorage.System, new MovableSecrets(next, system).Storage);

        // Those that are with the system since before stay there, until the user says otherwise.
        var before = Directory.CreateDirectory(Path.Combine(_folder, "before")).FullName;
        new Older(before).Keep("net/account", "a");
        var old = new MovableSecrets(before, system);
        Assert.Equal((PasswordStorage.System, "a"), (old.Storage, old.Find("net/account")));
        Assert.False(File.Exists(Path.Combine(before, "secrets.key")));
        Assert.Null(old.Change(PasswordStorage.System));
        old.Keep("net/account", null);
        Assert.Equal(PasswordStorage.System, new MovableSecrets(before, system).Storage);
    }

    [Fact]
    public void A_portable_copy_has_its_passwords_in_the_folder_unless_there_is_one_for_them()
    {
        var installed = With(new Place()) with { OneByOne = static f => new Older(f), HasChoice = false };
        var secrets = new MovableSecrets(_folder, installed);
        Assert.Equal((PasswordStorage.System, PasswordStorage.Folder), (secrets.Storage, secrets.UsualForCopy));
        Assert.False(File.Exists(Path.Combine(_folder, "secrets.key")));

        // Chosen for a copy with nothing saved, the system is what it starts with.
        var copy = Directory.CreateDirectory(Path.Combine(_folder, "copy")).FullName;
        Assert.Null(secrets.ChangeCopy(copy, PasswordStorage.System, null));
        Assert.Equal(PasswordStorage.System, new MovableSecrets(copy, installed with { HasChoice = true, Usual = PasswordStorage.Folder }).Storage);

        var locked = new MovableSecrets(copy, With());
        Assert.Null(locked.UsualForCopy);
        var own = Directory.CreateDirectory(Path.Combine(_folder, "own")).FullName;
        var withPassword = new MovableSecrets(own, With());
        Assert.Null(withPassword.Change(PasswordStorage.Password, "cats"));
        Assert.Null(withPassword.UsualForCopy);
    }

    [Fact]
    public void A_restored_folder_keeps_the_choice()
    {
        var secrets = new MovableSecrets(_folder, With());
        secrets.Change(PasswordStorage.Password, "cats");
        var next = Directory.CreateDirectory(Path.Combine(_folder, "next")).FullName;
        secrets.OpenNext(next).Keep("net/account", "open sesame");
        var restored = new MovableSecrets(next, With());
        Assert.True(restored.Unlock("cats"));
        Assert.Equal("open sesame", restored.Find("net/account"));

        Assert.NotNull(new MovableSecrets(_folder, With()).OpenNext(next).Problem);

        // A copy can have another choice, which changes nothing here.
        secrets.Keep("net/account", "a");
        var copy = CopyOf(_folder);
        Assert.Null(secrets.ChangeCopy(copy, PasswordStorage.Folder, null));
        Assert.Equal((PasswordStorage.Password, "a"), (secrets.Storage, new MovableSecrets(copy, With()).Find("net/account")));
        Assert.True(new MovableSecrets(_folder, With()).IsLocked);
    }

    [Theory]
    [InlineData("""{"Place":"password","Where":"AAAA"}""")]
    [InlineData("""{"Place":"password","Where":"////////////////////////////////////////////////////////////////////////////////////////"}""")]
    [InlineData("""{"Place":"folder","Where":"no key"}""")]
    [InlineData("null")]
    [InlineData("no JSON")]
    public void A_damaged_key_changes_nothing(string text)
    {
        File.WriteAllText(Path.Combine(_folder, "secrets.key"), text);
        File.WriteAllText(Path.Combine(_folder, "secrets.json"), """{"a":"AAAA"}""");
        var secrets = new MovableSecrets(_folder, With(new Place()));
        Assert.True(!secrets.IsLocked || !secrets.Unlock("cats"));
        Assert.NotNull(secrets.Problem);
        Assert.NotNull(secrets.Change(PasswordStorage.Folder));
        secrets.Keep("b", "c");
        Assert.Equal((text, """{"a":"AAAA"}"""), (File.ReadAllText(Path.Combine(_folder, "secrets.key")), File.ReadAllText(Path.Combine(_folder, "secrets.json"))));
    }

    [Fact]
    public void The_command_asks_for_the_password_and_the_next_start_does_too() => OneThread.Run(async () =>
    {
        var secrets = new MovableSecrets(_folder, With(new Place()));
        var client = new Asked();
        await using (var t = new TestApp(secrets: secrets))
        {
            t.App.Client = client;
            secrets.Keep(Secrets.Aliases, "hi /msg NickServ identify sesame");
            // On a Mac the keychain has the key, so the command isn't there. What it does goes the same way.
            async Task<bool> Set(string value)
            {
                var done = await Commands.TypedAsync(t.App, t.Network.Server, $"/set secret_storage {value}");
                Assert.False(done && OperatingSystem.IsMacOS());
                return done || (OperatingSystem.IsMacOS() && Enum.TryParse<PasswordStorage>(value, ignoreCase: true, out var storage) && (await t.App.KeepPasswordsInAsync(storage)).Problem is null);
            }

            Assert.False(await Set("somewhere"));
            Assert.False(await Set("password"));
            client.Answers.Enqueue(["cats", "dogs"]);
            client.Answers.Enqueue(["cats", "cats"]);
            Assert.True(await Set("password"));
            Assert.Equal(PasswordStorage.Password, secrets.Storage);
            Assert.True(await Set("folder"));
            client.Answers.Enqueue(["cats", "cats"]);
            Assert.True(await Set("password"));
        }

        var locked = new MovableSecrets(_folder, With());
        await using var next = new TestApp(new NetworkConfig { Name = "Net", Host = "irc.test", Nick = "me", ConnectAtStart = false }, secrets: locked);
        next.App.Client = client;
        client.Answers.Enqueue(["birds"]);
        client.Answers.Enqueue(["cats"]);
        await next.App.StartAsync();
        Assert.False(locked.IsLocked);
        Assert.Equal("/msg NickServ identify sesame", next.App.Settings.Aliases["hi"]);
        Assert.Contains("isn't the password", client.Questions[^1].Text, StringComparison.Ordinal);
    });

    private sealed class Asked : IClientActions
    {
        public Queue<string[]> Answers { get; } = new();

        public List<Question> Questions { get; } = [];

        public IReadOnlyList<ClientAction> Actions => [];

        public string Input { get; set; } = "";

        public string? Bind(string action, string? keys) => null;

        public Task<IReadOnlyList<string>?> AskAsync(Question question)
        {
            Questions.Add(question);
            return Task.FromResult<IReadOnlyList<string>?>(Answers.TryDequeue(out var answer) ? answer : null);
        }
    }

    private sealed class Place : IKeyPlace
    {
        private readonly Dictionary<string, byte[]> _keys = [];

        public string Name => "one";

        public string? Keep(byte[] key)
        {
            var where = Guid.NewGuid().ToString("N");
            _keys[where] = [.. key];
            return where;
        }

        public byte[]? Find(string where) => _keys.GetValueOrDefault(where);

        public bool Lacks(string where) => !_keys.ContainsKey(where);
    }

    /// <summary>As Windows has it: each is encrypted by the system.</summary>
    private sealed class Older(string folder) : SecretFile(folder)
    {
        protected override byte[] Protect(byte[] secret, byte[] name) => [42, .. secret.Select(b => (byte)(b ^ 42))];

        protected override byte[] Unprotect(byte[] secret, byte[] name) =>
            secret[0] == 42 ? [.. secret.Skip(1).Select(b => (byte)(b ^ 42))] : throw new CryptographicException("not mine");
    }
}
