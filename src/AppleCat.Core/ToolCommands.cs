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

namespace AppleCat.Core;

/// <summary>Backups, portable copies and updates. Typed alone, each opens the program's own window for it.</summary>
public static partial class Commands
{
    private static readonly ImmutableDictionary<string, bool> BackupOptions = ImmutableDictionary<string, bool>.Empty.Add("nohistory", false).Add("password", true).Add("yes", false);
    /// <summary>A script can't have passwords work elsewhere, whosever copy it is.</summary>
    private static PasswordStorage? UsualPlace(ChatApp app) =>
        (app.Secrets as MovableSecrets)?.UsualForCopy is { } usual ? app.IsScriptActing ? PasswordStorage.System : usual : null;

    private static readonly ImmutableDictionary<string, bool> CopyFolderOptions = ImmutableDictionary<string, bool>.Empty.Add("data", false).Add("passwords", true);

    private static ImmutableArray<Command> ToolCommands() =>
    [
        new("backup", "[create [-nohistory] [-password PASSWORD] [FILE], or restore [-password PASSWORD] -yes FILE]",
            "Keeps your settings, scripts and history in a file, or takes them back from one. Saved passwords are only in it with a password", BackupOf),
        new("portable_copy", "[[-data [-passwords windows, folder or password]] FOLDER]", "Creates a copy of AppleCat that keeps everything in its own folder. With -data it has your settings, history and passwords", async c =>
        {
            var typed = CommandOptions.Read(c.Rest, CopyFolderOptions);
            var place = typed["passwords"].ToUpperInvariant() switch
            {
                "WINDOWS" => PasswordStorage.System,
                "FOLDER" => PasswordStorage.Folder,
                "PASSWORD" => PasswordStorage.Password,
                _ => (PasswordStorage?)null,
            };
            return typed.Problem is { } wrong ? await Problem(c, wrong)
                : typed.Has("passwords") && place is null ? await Problem(c, "-passwords is windows, folder or password")
                : place is PasswordStorage.Folder or PasswordStorage.Password && c.App.IsScriptActing ? await Problem(c, "Only the user can make a copy whose saved passwords work elsewhere")
                : typed.Has("passwords") && !typed.Has("data") ? await Problem(c, "-passwords needs -data, as only then the copy gets saved passwords")
                : typed.Words.Count > 0 ? await Told(c, c.App.Client?.CopyPortableAsync(Path.GetFullPath(Uploads.PathOf(Given(typed))), typed.Has("data"), place ?? UsualPlace(c.App)), "This program can't make portable copies")
                : typed.Has("data") ? await Usage(c, "portable_copy")
                : await OpenWindow(c, "portable_copy", "portable_copy");
        }),
        new("update", "[-install or -skip]", "Looks for a newer AppleCat, installs it, or no longer tells you of it", async c => c.Rest.ToUpperInvariant() switch
        {
            "" => await OpenWindow(c, "update", "update"),
            "-INSTALL" => await Told(c, c.App.Client?.UpdateAsync(), "This program can't update itself"),
            "-SKIP" => await Told(c, c.App.Client?.SkipUpdateAsync(), "This program can't update itself"),
            _ => await Usage(c, "update"),
        }),
    ];

    private static async Task<bool> BackupOf(CommandCall c)
    {
        var (word, rest) = CommandCall.Split(c.Rest);
        var typed = CommandOptions.Read(rest, BackupOptions);
        var isNew = word.Equals("create", StringComparison.OrdinalIgnoreCase);
        if (word.Length == 0)
        {
            return await OpenWindow(c, "backup", "backup");
        }

        if (!isNew && !word.Equals("restore", StringComparison.OrdinalIgnoreCase))
        {
            return await Usage(c, "backup");
        }

        if (typed.Problem is { } wrong)
        {
            return await Problem(c, wrong);
        }

        var file = Given(typed) is { Length: > 0 } given ? Path.GetFullPath(Uploads.PathOf(given)) : "";
        try
        {
            return isNew ? await CreateBackup(c, typed, file.Length > 0 ? file : Backup.UsualPath(c.App))
                : file.Length > 0 ? await RestoreBackup(c, typed, file) : await Usage(c, "backup");
        }
        catch (WrongPasswordException)
        {
            return await Problem(c, "That isn't the password of this backup");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException)
        {
            return await Problem(c, (isNew ? "The backup couldn't be made: " : "The backup can't be used, and nothing was changed: ") + e.Message);
        }
    }

    private static async Task<bool> CreateBackup(CommandCall c, CommandOptions typed, string path)
    {
        if (typed.Has("yes"))
        {
            return await Usage(c, "backup");
        }

        if (File.Exists(path) || Directory.Exists(path))
        {
            return await Problem(c, Directory.Exists(path) ? $"{path} is a folder. Type the name of a file" : $"There is a file {path} already");
        }

        var (_, leftOut) = await Backup.CreateWithReportAsync(c.App, path, !typed.Has("nohistory"), typed["password"]);
        return await Answer(c, $"Backup saved to {path}, {(typed["password"].Length > 0 ? "with" : "without")} saved passwords"
            + leftOut);
    }

    private static async Task<bool> RestoreBackup(CommandCall c, CommandOptions typed, string path)
    {
        if (typed.Has("nohistory"))
        {
            return await Usage(c, "backup");
        }

        var contents = Backup.Look(path);
        return typed.Has("yes") ? await Told(c, c.App.Client?.RestoreBackupAsync(path, typed["password"]), "This program can't restore backups")
            : await Answer(c, $"{contents.Replaces} AppleCat restarts to do it. To restore it, type /backup restore -yes {CommandOptions.Quoted(path)}"
                + (contents.HasPasswords ? ", with -password and the password of the backup for its saved passwords too" : ""));
    }
}
