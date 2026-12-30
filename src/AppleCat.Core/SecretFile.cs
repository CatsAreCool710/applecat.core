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
using System.Text;
using System.Text.Json;

namespace AppleCat.Core;

/// <summary>
/// Keeps passwords in a file, each protected in the way of the system that AppleCat runs on. What
/// protects them goes by their name too, so that one can't be put in place of another.
/// </summary>
public abstract class SecretFile : ISecretStore
{
    private readonly string _path;
    private readonly Dictionary<string, string> _secrets;
    private readonly bool _canWrite = true;
    private readonly bool _isWhole = true;
    private bool _isWritten = true;

    /// <summary>Connections read them too, on threads of their own.</summary>
    private readonly Lock _lock = new();

    protected SecretFile(string folder)
    {
        _path = Path.Combine(folder, "secrets.json");
        try
        {
            // A file that was edited by hand can have a name without a value, which is as good as none.
            _secrets = File.Exists(_path) ? new((JsonSerializer.Deserialize<Dictionary<string, string?>>(File.ReadAllText(_path)) ?? [])
                .Where(s => s.Value is not null).Select(s => KeyValuePair.Create(s.Key, s.Value!))) : [];
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            // Nothing is written over what may still be good. The next start can go better.
            ErrorLog.Write(e);
            Problem = "Your saved passwords couldn't be read: " + e.Message;
            _canWrite = e is JsonException && MoveAway();
            _secrets = [];
            _isWhole = false;
        }
    }

    public string? Problem { get; private set; }

    public IReadOnlyCollection<string> Names
    {
        get
        {
            lock (_lock)
            {
                return [.. _secrets.Keys];
            }
        }
    }

    protected abstract byte[] Protect(byte[] secret, byte[] name);

    /// <summary>Throws a <see cref="CryptographicException"/> for a secret from another computer or user.</summary>
    protected abstract byte[] Unprotect(byte[] secret, byte[] name);

    private bool MoveAway()
    {
        try
        {
            File.Copy(_path, _path + ".broken", overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ErrorLog.Write(e);
            return false;
        }
    }

    public string? Find(string name)
    {
        string? secret;
        lock (_lock)
        {
            if (!_secrets.TryGetValue(name, out secret))
            {
                return null;
            }
        }

        try
        {
            return Encoding.UTF8.GetString(Unprotect(Convert.FromBase64String(secret), Encoding.UTF8.GetBytes(name)));
        }
        catch (Exception e) when (e is CryptographicException or FormatException)
        {
            // From another computer or user. It has to be typed again.
            ErrorLog.Write($"A saved password couldn't be read: {e.Message}");
            Problem = "A saved password can't be read on this computer, so it has to be typed again";
            return null;
        }
    }

    /// <summary>One as it is in the file, or null when it isn't there or is damaged.</summary>
    private protected byte[]? Raw(string name)
    {
        lock (_lock)
        {
            return _secrets.TryGetValue(name, out var secret) ? KeyLock.Read(secret) : null;
        }
    }

    public bool MayHave(string name)
    {
        lock (_lock)
        {
            return !_isWhole || _secrets.ContainsKey(name);
        }
    }

    public bool IsKept(string name)
    {
        lock (_lock)
        {
            return _canWrite && _isWritten && _secrets.ContainsKey(name);
        }
    }

    public void Keep(string name, string? value)
    {
        lock (_lock)
        {
            KeepLocked(name, value);
        }
    }

    private void KeepLocked(string name, string? value)
    {
        try
        {
            if (string.IsNullOrEmpty(value))
            {
                if (!_secrets.Remove(name))
                {
                    return;
                }
            }
            else
            {
                _secrets[name] = Convert.ToBase64String(Protect(Encoding.UTF8.GetBytes(value), Encoding.UTF8.GetBytes(name)));
            }

            if (!_canWrite)
            {
                Problem = "Passwords aren't saved, because the file with the old ones couldn't be read";
                return;
            }

            var newer = _path + ".new";
            using (var file = PrivateFile.Create(newer))
            {
                JsonSerializer.Serialize(file, _secrets);
                file.Flush(flushToDisk: true);
            }

            File.Move(newer, _path, overwrite: true);
            _isWritten = true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
        {
            ErrorLog.Write(e);
            Problem = "A password couldn't be saved: " + e.Message;
            _isWritten = false;
        }
    }
}
