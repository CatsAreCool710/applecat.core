// AppleCat, an accessible IRC client for Linux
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
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AppleCat.Core;

/// <summary>Where the key to the saved passwords is.</summary>
public enum PasswordStorage
{
    /// <summary>The system has it, for this user on this computer.</summary>
    System,

    /// <summary>In the data folder, for anyone who has that. It goes along when the folder is copied.</summary>
    Folder,

    /// <summary>In the data folder, locked with a password that is asked for at each start.</summary>
    Password,
}

/// <summary>A place of the system for one key.</summary>
public interface IKeyPlace
{
    /// <summary>What it is called in the file that says where the key is.</summary>
    string Name { get; }

    /// <summary>Puts a key there. Gives what to remember in order to find it again, or null when this place isn't there.</summary>
    string? Keep(byte[] key);

    /// <summary>The key, or null when it can't be had now.</summary>
    byte[]? Find(string where);

    /// <summary>It works, and surely doesn't have this key. False when that can't be told, as when it is locked.</summary>
    bool Lacks(string where);
}

/// <summary>What a system has for passwords.</summary>
/// <param name="Name">What <see cref="PasswordStorage.System"/> is called in the setting, such as "keyring".</param>
/// <param name="Label">What it is called in the settings window.</param>
/// <param name="Places">Its places for a key, the best one first.</param>
public sealed record SystemKeys(string Name, string Label, IReadOnlyList<IKeyPlace> Places)
{
    /// <summary>Why the key can't be reached now in the place of that name, as the end of "because".</summary>
    public Func<string, string> WhyUnreachable { get; init; } = static _ => "the system didn't give the key to them";

    /// <summary>Opens passwords that the system encrypted one by one, without a key of ours. They are read until each has been saved again.</summary>
    public Func<string, SecretFile>? OneByOne { get; init; }

    /// <summary>The user is offered the choice. Without it, only a choice that was made elsewhere can be changed.</summary>
    public bool HasChoice { get; init; } = true;

    /// <summary>The system itself has no place for the key, so the user isn't offered one there.</summary>
    public bool IsOnlyInFolder { get; init; }

    /// <summary>
    /// Where the key goes at first. In the folder makes sense for a program that is carried around. What
    /// is saved with the system already stays there until the user changes it.
    /// </summary>
    public PasswordStorage Usual { get; init; }
}

/// <summary>
/// Keeps passwords in a file, encrypted with one key. The user chooses where that key is, and the
/// same key goes there, so what is saved stays as it is. Without a place for it, passwords are kept
/// in memory only, and the user is told.
/// </summary>
public sealed class MovableSecrets : ISecretStore
{
    private const string FileName = "secrets.key";
    private const string SecretsName = "secrets.json";
    private const string FolderPlace = "folder";
    private const string PasswordPlace = "password";
    private const string NoPlace = "none";
    private const int KeySize = 32;
    private const string Forgets = "This system has no keyring that AppleCat can use, so passwords are forgotten when it closes. /set secret_storage changes that";
    private static readonly byte[] _beforeName = "secrets.key"u8.ToArray();
    private readonly string _folder;
    private readonly Lock _changing = new();
    private volatile ISecretStore _now;

    /// <summary>Opens the passwords of a data folder.</summary>
    public MovableSecrets(string folder, SystemKeys system)
    {
        ArgumentNullException.ThrowIfNull(system);
        (_folder, System) = (folder, system);
        _now = Read();
    }

    public SystemKeys System { get; }

    public PasswordStorage Storage { get; private set; }

    /// <summary>The user's own password is needed before anything can be read.</summary>
    public bool IsLocked { get; private set; }

    /// <summary>The system has no place for the key, and nobody has been asked for another one yet.</summary>
    public bool NeedsChoice { get; private set; }

    public bool CanChange => System.HasChoice || Storage != PasswordStorage.System;

    /// <summary>Nothing is saved, and nothing is there from before.</summary>
    private bool _hasNoPlace;

    public string? Problem => _now.Problem;

    public IReadOnlyCollection<string> Names => _now.Names;

    public string? Find(string name) => _now.Find(name);

    public void Keep(string name, string? value) => _now.Keep(name, value);

    public bool MayHave(string name) => _now.MayHave(name);

    public bool IsKept(string name) => _now.IsKept(name);

    /// <summary>What a choice is called in the setting.</summary>
    public string NameOf(PasswordStorage storage) => storage switch
    {
        PasswordStorage.Folder => FolderPlace,
        PasswordStorage.Password => PasswordPlace,
        _ => System.Name,
    };

    /// <summary>What the user can choose from, in words, for a window. With a password, another one can be chosen too.</summary>
    public IReadOnlyList<(string Label, PasswordStorage Storage)> Choices =>
    [
        (System.Label, PasswordStorage.System),
        ("In AppleCat's folder, for anyone who copies it", PasswordStorage.Folder),
        ("In AppleCat's folder, locked with a password", PasswordStorage.Password),
        .. Storage == PasswordStorage.Password ? [("In AppleCat's folder, locked with a new password", PasswordStorage.Password)] : Array.Empty<(string, PasswordStorage)>(),
    ];

    private ISecretStore Read()
    {
        try
        {
            var note = ReadNote();
            if (note is not null && note.Place != NoPlace)
            {
                return Read(note);
            }

            if (note is null)
            {
                var older = System.OneByOne?.Invoke(_folder);
                if (System.Usual == PasswordStorage.Folder && older is null or { Names.Count: 0, Problem: null } && StartInFolder() is { } open)
                {
                    return open;
                }

                if (older is not null)
                {
                    return older;
                }
            }

            // One that had no place before can have one now.
            var key = RandomNumberGenerator.GetBytes(KeySize);
            if (KeepInSystem(key) is { } made)
            {
                Write(made);
                return new KeyedSecrets(_folder, key);
            }

            (_hasNoPlace, NeedsChoice) = (true, note is null);
            return new ForgetfulSecrets(note is null ? Forgets : null, mayHaveOlder: false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            ErrorLog.Write(e);
            return new ForgetfulSecrets("Your saved passwords couldn't be read: " + e.Message);
        }
    }

    /// <summary>Null when nothing can be written there, as on a stick that is locked.</summary>
    private KeyedSecrets? StartInFolder()
    {
        try
        {
            var key = RandomNumberGenerator.GetBytes(KeySize);
            Write(NoteFor(key, PasswordStorage.Folder, null)!);
            Storage = PasswordStorage.Folder;
            return new KeyedSecrets(_folder, key);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ErrorLog.Write(e);
            return null;
        }
    }

    private KeyNote? ReadNote(string? folder = null) =>
        Path.Combine(folder ?? _folder, FileName) is var file && File.Exists(file) ? JsonSerializer.Deserialize<KeyNote>(File.ReadAllText(file)) ?? new("", "") : null;

    private ISecretStore Read(KeyNote note)
    {
        switch (note.Place)
        {
            case FolderPlace:
                Storage = PasswordStorage.Folder;
                return KeyLock.Read(note.Where) is { Length: KeySize } open ? Keyed(open)
                    : new ForgetfulSecrets("Your saved passwords can't be read, because the key to them in secrets.key is damaged. New ones are forgotten when AppleCat closes");
            case PasswordPlace:
                (Storage, IsLocked) = (PasswordStorage.Password, true);
                return new ForgetfulSecrets("Your saved passwords are locked. Start AppleCat again to type the password for them. Until then, new ones are forgotten when AppleCat closes");
        }

        var its = System.Places.FirstOrDefault(p => p.Name == note.Place);
        return its?.Find(note.Where) is { Length: KeySize } known ? Keyed(known)
            : its?.Lacks(note.Where) == true ? new ForgetfulSecrets("Your saved passwords can't be read, because the key to them isn't on this computer. The folder with AppleCat's data seems to come from another one. "
                + $"New passwords are forgotten when AppleCat closes. To save them again, close AppleCat, take secrets.key and secrets.json out of {_folder}, and type your passwords again. "
                + "To take passwords along, type /set secret_storage folder or /backup create -password on the other computer first")
            : new ForgetfulSecrets($"Your saved passwords can't be reached, because {System.WhyUnreachable(note.Place)}. Until it is there, new ones are forgotten when AppleCat closes");
    }

    /// <summary>Takes the user's own password. False when it is another one. What was kept since the start is saved too.</summary>
    public bool Unlock(string password)
    {
        lock (_changing)
        {
            if (!IsLocked)
            {
                return true;
            }

            if (ReadNote() is not { Place: PasswordPlace } note || KeyLock.Open(note.Where, password) is not { Length: KeySize } key)
            {
                return false;
            }

            var typed = _now;
            if (note.Before is { } before && KeyedSecrets.Open(key, KeyLock.Read(before) ?? [], _beforeName) is { Length: KeySize } older)
            {
                // The change to this key was broken off.
                Use(key, new KeyedSecrets(_folder, older));
                TryForgetBefore(note);
            }

            Use(key, typed);
            IsLocked = false;
            return true;
        }
    }

    /// <summary>
    /// For someone who forgot the password: puts the locked passwords aside, and begins as in an empty
    /// folder. Gives what went wrong, or null, and the name of the file that has them now.
    /// </summary>
    public (string? Problem, string Aside) StartOver()
    {
        lock (_changing)
        {
            if (!IsLocked)
            {
                return ("Your saved passwords aren't locked", "");
            }

            var (key, secrets) = (Path.Combine(_folder, FileName), Path.Combine(_folder, SecretsName));
            var end = ".locked";
            for (var number = 2; File.Exists(key + end) || File.Exists(secrets + end); number++)
            {
                end = $".locked{number}";
            }

            try
            {
                if (File.Exists(secrets))
                {
                    File.Move(secrets, secrets + end);
                }

                File.Move(key, key + end);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                ErrorLog.Write(e);
                if (!File.Exists(secrets) && File.Exists(secrets + end))
                {
                    File.Move(secrets + end, secrets);
                }

                return ("The locked passwords couldn't be put aside: " + e.Message, "");
            }

            var typed = _now;
            (Storage, IsLocked) = (PasswordStorage.System, false);
            _now = Read();
            Take(_now, typed, static _ => true);
            return (null, SecretsName + end);
        }
    }

    /// <summary>Why the key can't be put somewhere else now, or null.</summary>
    public string? WhyNotChange => _now is SecretFile || _hasNoPlace ? null : "Your saved passwords can't be read now, so where they are kept can't be changed";

    /// <summary>Puts the key somewhere else. Gives what went wrong, or null. Nothing is changed when something did.</summary>
    /// <param name="password">The new password, for <see cref="PasswordStorage.Password"/>.</param>
    public string? Change(PasswordStorage storage, string? password = null)
    {
        lock (_changing)
        {
            if (storage == PasswordStorage.Password && string.IsNullOrEmpty(password))
            {
                return "Type a password";
            }

            var old = _now as KeyedSecrets;
            if (WhyNotChange is { } problem)
            {
                return problem;
            }

            // One without a key of ours has nothing that says so yet, and could start in the folder next time.
            if (storage == Storage && storage != PasswordStorage.Password && old is not null)
            {
                return null;
            }

            // A copy of the folder from before can have the key open in it. What is locked from now on gets another one.
            var older = storage == PasswordStorage.Password ? old?.Key : null;
            var key = older is null && old is not null ? old.Key : RandomNumberGenerator.GetBytes(KeySize);
            KeyNote note;
            try
            {
                if (NoteFor(key, storage, password) is not { } made)
                {
                    return "This system has no place for passwords that AppleCat can use";
                }

                // Until all are saved with the new key, the new password opens the old one too.
                note = older is null ? made : made with { Before = Convert.ToBase64String(KeyedSecrets.Close(key, older, _beforeName)) };
                Write(note);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                ErrorLog.Write(e);
                return "The key to your saved passwords couldn't be written: " + e.Message;
            }

            (Storage, _hasNoPlace, NeedsChoice) = (storage, false, false);
            if (older is not null || old is null)
            {
                Use(key, _now);
            }

            if (older is not null)
            {
                TryForgetBefore(note);
                LockReplaced(password!);
            }

            return null;
        }
    }

    /// <summary>Takes the old key out of the file, once nothing needs it any more.</summary>
    private void TryForgetBefore(KeyNote note)
    {
        try
        {
            if (_now.Problem is null)
            {
                Write(note with { Before = null });
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // It is locked there too, and the next change or start tries again.
            ErrorLog.Write(e);
        }
    }

    /// <summary>What a restored backup took the place of is still there, with a key that may be open. It gets the same password.</summary>
    private void LockReplaced(string password)
    {
        var folder = Path.Combine(_folder, Backup.Replaced);
        try
        {
            if (ReadNote(folder) is { Place: FolderPlace } note && KeyLock.Read(note.Where) is { Length: KeySize } key)
            {
                Write(new(PasswordPlace, KeyLock.Close(key, password)), folder);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            ErrorLog.Write(e);
        }
    }

    /// <summary>
    /// Where a portable copy of this folder has its key when the user doesn't say. A copy is made to be
    /// used elsewhere. Null is the same as here: with the user's password, or when nothing can be read now.
    /// </summary>
    public PasswordStorage? UsualForCopy =>
        Storage == PasswordStorage.Password || (_now is not SecretFile && !_hasNoPlace) ? null : PasswordStorage.Folder;

    /// <summary>
    /// Changes where the key is in a copy of this folder, and leaves this one as it is. Gives what went
    /// wrong, or null.
    /// </summary>
    public string? ChangeCopy(string folder, PasswordStorage storage, string? password)
    {
        lock (_changing)
        {
            if (_now is not KeyedSecrets now)
            {
                return new MovableSecrets(folder, System).Change(storage, password);
            }

            // With a key of its own, as whoever gets the copy mustn't be able to open this one too.
            var key = RandomNumberGenerator.GetBytes(KeySize);
            if (NoteFor(key, storage, password) is not { } note)
            {
                return "This system has no place for passwords that AppleCat can use";
            }

            var copy = new KeyedSecrets(folder, key);
            Take(copy, now, static _ => true);
            if (copy.Problem is { } problem)
            {
                return problem;
            }

            Write(note, folder);
            return null;
        }
    }

    private KeyNote? NoteFor(byte[] key, PasswordStorage storage, string? password) => storage switch
    {
        PasswordStorage.Folder => new(FolderPlace, Convert.ToBase64String(key)),
        PasswordStorage.Password => new(PasswordPlace, KeyLock.Close(key, password!)),
        _ => KeepInSystem(key),
    };

    /// <summary>The user wants none to be saved, and isn't asked again. A place that the system has later is used all the same.</summary>
    public void SaveNone()
    {
        NeedsChoice = false;
        try
        {
            Write(new(NoPlace, ""));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Then the next start asks again.
            ErrorLog.Write(e);
        }
    }

    /// <summary>
    /// Opens the passwords of a folder that takes the place of this one, as for a backup that is
    /// restored. A key that is in the folder by the user's choice goes along.
    /// </summary>
    public ISecretStore OpenNext(string folder)
    {
        lock (_changing)
        {
            if (Storage == PasswordStorage.System)
            {
                // Passwords that have to be saved mustn't get lost without a word.
                var next = new MovableSecrets(folder, System);
                return next._hasNoPlace ? new ForgetfulSecrets(Forgets)
                    // It was the user's choice, so it isn't as at first again.
                    : System.Usual != PasswordStorage.System && next.Change(PasswordStorage.System) is { } problem ? new ForgetfulSecrets(problem)
                    : next;
            }

            if (_now is not KeyedSecrets now)
            {
                return _now;
            }

            using (var copy = PrivateFile.Create(Path.Combine(folder, FileName)))
            {
                copy.Write(File.ReadAllBytes(Path.Combine(_folder, FileName)));
                copy.Flush(flushToDisk: true);
            }

            return new KeyedSecrets(folder, now.Key);
        }
    }

    /// <summary>Those that the system encrypted one by one are saved again with the key, or a copy of the folder couldn't be read elsewhere.</summary>
    private KeyedSecrets Keyed(byte[] key)
    {
        if (System.OneByOne is not { } open)
        {
            return new(_folder, key);
        }

        var all = new KeyedSecrets(_folder, key);
        if (all.Names.Any(n => !all.Opens(n)))
        {
            Take(all, open(_folder), n => !all.Opens(n));
        }

        return all;
    }

    private void Use(byte[] key, ISecretStore from)
    {
        var next = new KeyedSecrets(_folder, key);
        Take(next, from, static _ => true);
        _now = next;
    }

    /// <summary>One that can't be read stays as it is.</summary>
    private static void Take(ISecretStore to, ISecretStore from, Func<string, bool> which)
    {
        foreach (var name in from.Names.Where(which))
        {
            if (from.Find(name) is { } value)
            {
                to.Keep(name, value);
            }
        }
    }

    private KeyNote? KeepInSystem(byte[] key) =>
        System.Places.Select(p => (p.Name, Where: p.Keep(key))).Where(p => p.Where is not null).Select(p => new KeyNote(p.Name, p.Where!)).FirstOrDefault();

    /// <summary>The old one stays until the new one is whole, as nothing opens the passwords without it.</summary>
    private void Write(KeyNote note, string? folder = null)
    {
        var file = Path.Combine(folder ?? _folder, FileName);
        using (var stream = PrivateFile.Create(file + ".new"))
        {
            JsonSerializer.Serialize(stream, note);
            stream.Flush(flushToDisk: true);
        }

        File.Move(file + ".new", file, overwrite: true);
    }

    /// <param name="Before">The key from before, locked with the new one, while the passwords are saved again.</param>
    private sealed record KeyNote(string Place, string Where, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Before = null);

    /// <summary>The passwords in their file, with the key at hand.</summary>
    private sealed class KeyedSecrets(string folder, byte[] key) : SecretFile(folder)
    {
        private const int NonceSize = 12;
        private const int TagSize = 16;

        public byte[] Key => key;

        /// <summary>It was encrypted with this key.</summary>
        public bool Opens(string name)
        {
            try
            {
                return Raw(name) is { } secret && Unprotect(secret, Encoding.UTF8.GetBytes(name)).Length >= 0;
            }
            catch (CryptographicException)
            {
                return false;
            }
        }

        protected override byte[] Protect(byte[] secret, byte[] name) => Close(key, secret, name);

        protected override byte[] Unprotect(byte[] secret, byte[] name) => Open(key, secret, name);

        public static byte[] Close(byte[] key, byte[] secret, byte[] name)
        {
            ArgumentNullException.ThrowIfNull(secret);
            var whole = new byte[NonceSize + TagSize + secret.Length];
            RandomNumberGenerator.Fill(whole.AsSpan(0, NonceSize));
            using var cipher = new AesGcm(key, TagSize);
            cipher.Encrypt(whole.AsSpan(0, NonceSize), secret, whole.AsSpan(NonceSize + TagSize), whole.AsSpan(NonceSize, TagSize), name);
            return whole;
        }

        public static byte[] Open(byte[] key, byte[] secret, byte[] name)
        {
            ArgumentNullException.ThrowIfNull(secret);
            if (secret.Length < NonceSize + TagSize)
            {
                throw new CryptographicException("It is too short");
            }

            var plain = new byte[secret.Length - NonceSize - TagSize];
            using var cipher = new AesGcm(key, TagSize);
            cipher.Decrypt(secret.AsSpan(0, NonceSize), secret.AsSpan(NonceSize + TagSize), secret.AsSpan(NonceSize, TagSize), plain, name);
            return plain;
        }
    }

    /// <summary>For a system without a safe place, or one that can't be reached now. Nothing is written anywhere.</summary>
    /// <param name="mayHaveOlder">There are some from before that can't be read now, so nobody can tell which there are.</param>
    private sealed class ForgetfulSecrets(string? problem, bool mayHaveOlder = true) : ISecretStore
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _secrets = new();

        public string? Problem => problem;

        public IReadOnlyCollection<string> Names => [.. _secrets.Keys];

        public string? Find(string name) => _secrets.GetValueOrDefault(name);

        public bool MayHave(string name) => mayHaveOlder || _secrets.ContainsKey(name);

        public bool IsKept(string name) => false;

        public void Keep(string name, string? value)
        {
            if (string.IsNullOrEmpty(value))
            {
                _secrets.TryRemove(name, out _);
            }
            else
            {
                _secrets[name] = value;
            }
        }
    }
}
