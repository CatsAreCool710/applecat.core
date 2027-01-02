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

using System.Collections.Immutable;
using AppleCat.Core.Extensions;

namespace AppleCat.Core;

/// <summary>Asks the user about the place for saved passwords.</summary>
public sealed partial class ChatApp
{
    private const string PasswordTitle = "Saved passwords";
    private const string AboutOwnPassword = "AppleCat asks for this password at each start. If you forget it, your saved passwords are lost.";

    /// <summary>Where saved passwords can be kept, when the user can choose that here.</summary>
    public MovableSecrets? PasswordChoice => Secrets is MovableSecrets { CanChange: true } movable ? movable : null;

    /// <summary>Before anything needs a saved password: opens them, or asks where they can be saved.</summary>
    private async Task OpenPasswordsAsync()
    {
        try
        {
            await AskForPasswordsAsync();
        }
        finally
        {
            _hasAskedForPasswords = true;
        }
    }

    /// <summary>Until then, the question says what is wrong with them.</summary>
    private bool _hasAskedForPasswords;

    private async Task AskForPasswordsAsync()
    {
        if (Secrets is not MovableSecrets movable || Client is not { } client)
        {
            return;
        }

        if (movable.IsLocked)
        {
            await OpenLockedAsync(movable, client, "If you cancel, AppleCat starts without them.");
        }

        // That is so too after someone forgot their password and begins again.
        if (movable.NeedsChoice)
        {
            var none = new ExtensionSetting("place", "Where to save them", "folder")
            {
                Kind = ExtensionSettingKind.Choice,
                Choices = ["folder", "password", "none"],
                ChoiceLabels = ["In AppleCat's folder. Anyone who gets a copy of it can use them", "In AppleCat's folder, locked with a password of your own", "Nowhere. They are forgotten when AppleCat closes"],
            };
            if (await client.AskAsync(new(PasswordTitle, "This system has no keyring that AppleCat can use. Where should it save your passwords? /set secret_storage changes this later.", [none])) is not [var place])
            {
                // The next start asks again.
                return;
            }

            if (place == "none")
            {
                movable.SaveNone();
            }
            else if ((await KeepPasswordsInAsync(place == "folder" ? PasswordStorage.Folder : PasswordStorage.Password)).Problem is { } problem)
            {
                Announcer.Problem(problem);
            }
        }
    }

    /// <summary>Asks for the password until it is the right one. False when the user gave up. Who forgot it can begin again without them.</summary>
    private async Task<bool> OpenLockedAsync(MovableSecrets movable, IClientActions client, string cancel)
    {
        var text = $"Type the password for your saved passwords. {cancel}";
        var fields = new List<ExtensionSetting> { PasswordField("Password") };
        while (await client.AskAsync(new(PasswordTitle, text, fields) { Yes = "Unlock" }) is { Count: > 0 } answers)
        {
            if (answers is [_, "on"])
            {
                var (problem, aside) = await Task.Run(movable.StartOver);
                if (problem is null)
                {
                    TellProblem($"Your old saved passwords were put aside in {aside}, in AppleCat's folder. Type your passwords again where they are needed");
                    return true;
                }

                text = $"{problem}. {cancel}";
                continue;
            }

            if (await Task.Run(() => movable.Unlock(answers[0])))
            {
                FindSecrets();
                foreach (var network in Networks)
                {
                    network.Fish.Load();
                    network.RefreshSettings();
                }

                return true;
            }

            text = $"That isn't the password. Try again. {cancel}";
            fields =
            [
                new("password", "Password") { Kind = ExtensionSettingKind.Secret },
                new("forgotten", "I forgot it. Put these passwords aside and start without them", "off") { Kind = ExtensionSettingKind.Switch },
            ];
        }

        return false;
    }

    /// <summary>
    /// Has saved passwords kept somewhere else, and asks for the new password when one is needed. Gives
    /// what went wrong, or null, and what to say when nothing did.
    /// </summary>
    public async Task<(string? Problem, string Said)> KeepPasswordsInAsync(PasswordStorage storage)
    {
        if (PasswordChoice is not { } movable)
        {
            return ("Where saved passwords are kept can't be changed here", "");
        }

        if (movable.IsLocked && (Client is not { } client || !await OpenLockedAsync(movable, client, "If you cancel, nothing changes.")))
        {
            return ("Nothing changed. Your saved passwords are still locked", "");
        }

        if (movable.WhyNotChange is { } problem)
        {
            return (problem, "");
        }

        string? password = null;
        if (storage == PasswordStorage.Password && (password = await AskNewPasswordAsync(Client)) is null)
        {
            return ("Nothing changed. Saved passwords stay where they were", "");
        }

        return (await Task.Run(() => movable.Change(storage, password)), storage switch
        {
            PasswordStorage.Folder => "Saved passwords go along when you copy AppleCat's folder. Anyone who has a copy can use them",
            PasswordStorage.Password => "Saved passwords are locked with your password. AppleCat asks for it at each start",
            _ => "Saved passwords only work for you on this computer",
        });
    }

    /// <summary>The same after a window has closed, with the answer said.</summary>
    /// <param name="chosen">One of <see cref="MovableSecrets.Choices"/>. The one that there is already changes nothing.</param>
    public async Task ChoosePasswordsAsync(int chosen)
    {
        if (PasswordChoice is { } movable && chosen >= 0 && chosen < movable.Choices.Count && chosen != (int)movable.Storage)
        {
            var (problem, said) = await KeepPasswordsInAsync(movable.Choices[chosen].Storage);
            Announcer.Answer(problem ?? said);
        }
    }

    /// <summary>Asks for a new password, twice, as nobody sees what is typed. Null when it was canceled.</summary>
    public static async Task<string?> AskNewPasswordAsync(IClientActions? client)
    {
        var text = AboutOwnPassword;
        while (client is not null && await client.AskAsync(new(PasswordTitle, text, [PasswordField("New password"), PasswordField("The same password again")])) is [var first, var second])
        {
            if (first == second)
            {
                return first;
            }

            text = "The two weren't the same. Type them again. " + AboutOwnPassword;
        }

        return null;
    }

    private static ExtensionSetting PasswordField(string label) =>
        new("password", label) { Kind = ExtensionSettingKind.Secret, WhyNot = static v => v.Length == 0 ? "Type a password" : null };

    /// <summary>The setting for it. It isn't in the settings file, but shows where the key is.</summary>
    public static NamedSetting<Preferences> PasswordStorageOf(MovableSecrets secrets)
    {
        ArgumentNullException.ThrowIfNull(secrets);
        var isOnlyInFolder = secrets.System.IsOnlyInFolder;
        ImmutableArray<string> names = [.. Enum.GetValues<PasswordStorage>().Where(p => !isOnlyInFolder || p != PasswordStorage.System).Select(secrets.NameOf)];
        var setting = PasswordStorageOf(names, secrets.NameOf(secrets.System.Usual), () => secrets.NameOf(secrets.Storage));
        return isOnlyInFolder ? setting with { About = "Where the key to your saved passwords and keys is, also those of scripts and plugins: in AppleCat's folder, or there and locked with a password" } : setting;
    }

    internal static NamedSetting<Preferences> PasswordStorageOf(ImmutableArray<string> names, string usual, Func<string> now) =>
        new(SecretStorageName, "Where the key to your saved passwords and keys is, also those of scripts and plugins: with the system, in AppleCat's folder, or there and locked with a password", names, _ => now(),
            (_, v) => v.Equals(now(), StringComparison.OrdinalIgnoreCase) ? null : $"Type /set {SecretStorageName} {v}")
        { Section = "encryption", IsForUser = true, IsFixed = true, Usual = usual };

    /// <summary>What the setting for it is called. It is there only where the user has the choice.</summary>
    public const string SecretStorageName = "secret_storage";
}
