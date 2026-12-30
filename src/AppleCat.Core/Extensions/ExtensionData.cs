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

namespace AppleCat.Core.Extensions;

/// <summary>
/// What AppleCat keeps for a script or plugin besides its own files. <see cref="ExtensionList.DataOf"/> has it for one that
/// is here, and <see cref="ExtensionList.LeftBehind"/> for those that aren't any more.
/// </summary>
/// <param name="Name">What it is or was called.</param>
/// <param name="IsPlugin">Null for one that is gone when nothing tells which it was.</param>
public sealed record ExtensionData(string Name, bool? IsPlugin)
{
    /// <summary>It is loaded when AppleCat starts.</summary>
    public bool IsOn { get; init; }

    /// <summary>How many of its settings aren't as usual. What it shows in the status bar is one of these.</summary>
    public int Settings { get; init; }

    /// <summary>The same for the settings that single channels and private chats have from it.</summary>
    public int BufferSettings { get; init; }

    /// <summary>How many files it has written into its own folder. A link counts as one, and what it leads to doesn't count.</summary>
    public int Files { get; init; }

    /// <summary>The bytes of these.</summary>
    public long Size { get; init; }

    /// <summary>How many passwords and keys it has kept.</summary>
    public int Secrets { get; init; }

    /// <summary>How many of its actions have keys that the user chose.</summary>
    public int Shortcuts { get; init; }

    /// <summary>When it was removed, if AppleCat noted that.</summary>
    public DateTimeOffset? RemovedAt { get; init; }

    /// <summary>When it last wrote one of its files.</summary>
    public DateTimeOffset? ChangedAt { get; init; }

    /// <summary>There is something that can be kept for when it is installed again. Passwords and keys never are.</summary>
    public bool HasData => Settings + BufferSettings + Files + Shortcuts > 0;

    public bool IsEmpty => !HasData && Secrets == 0;

    /// <summary>What it is, in a word or three.</summary>
    public string Kind => IsPlugin switch { true => "plugin", false => "script", null => "script or plugin" };

    /// <summary>What can be kept, such as "3 settings and 2 files (12 KB)".</summary>
    public string DataWords => Wording.And(Parts());

    /// <summary>All of it, with the passwords and keys.</summary>
    public string Words => Wording.And([.. Parts(), .. Secrets > 0 ? [SecretWords] : (string[])[]]);

    internal string SecretWords => Wording.Count(Secrets, "password or key", "passwords and keys");

    private IEnumerable<string> Parts()
    {
        if (Settings > 0)
        {
            yield return Wording.Count(Settings, "setting", "settings");
        }

        if (BufferSettings > 0)
        {
            yield return Wording.Count(BufferSettings, "setting for a single buffer", "settings for single buffers");
        }

        if (Shortcuts > 0)
        {
            yield return Wording.Count(Shortcuts, "shortcut", "shortcuts");
        }

        if (Files > 0)
        {
            yield return $"{Wording.Count(Files, "file", "files")} ({Uploads.Size(Size)})";
        }
    }
}

/// <summary>What removed scripts and plugins left behind.</summary>
/// <param name="Left">What was found.</param>
/// <param name="Problem">Why nobody can tell what is left, or null. Never with something in the list.</param>
public sealed record LeftData(IReadOnlyList<ExtensionData> Left, string? Problem)
{
    /// <summary>
    /// What to say with the list when their passwords and keys can't be counted, as saved passwords can't be read now, such
    /// as with a locked keyring. There can be more then than what is in the list. Null when all is counted.
    /// </summary>
    public string? Uncounted { get; init; }
}

/// <summary>What to ask before a script or plugin is removed.</summary>
/// <param name="Text">What would be left, and what is deleted in any case, in one sentence.</param>
/// <param name="Data">What it has.</param>
public sealed record ExtensionQuestion(string Text, ExtensionData Data)
{
    /// <summary>The first choice. When there is no data to keep, it is the only one beside Cancel.</summary>
    public string Keep => Data.HasData ? "Remove, and keep its data" : "Remove";

    /// <summary>The second one, or null when there is no data.</summary>
    public string? Delete => Data.HasData ? "Remove, and delete its data" : null;
}
