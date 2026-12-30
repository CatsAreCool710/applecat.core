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

/// <summary>What scripts and plugins leave behind, and how it is deleted.</summary>
public sealed partial class ExtensionList
{
    /// <summary>What was deleted and what is still there of the one that was removed last, for the answer.</summary>
    private (string Name, string Words)? _parted;

    /// <summary>Scripts and plugins, where it isn't known which.</summary>
    private static readonly bool[] _both = [false, true];

    // ---- What there is.

    /// <summary>What AppleCat keeps for one that is here, loaded or not.</summary>
    public ExtensionData DataOf(string name, bool isPlugin)
    {
        name = Known(name, isPlugin) ?? name;

        // A script and a plugin of the same name, put here by hand, have the same settings. They belong to the one that stays.
        return Look(name, isPlugin, hasSettings: Known(name, !isPlugin) is null);
    }

    /// <summary>
    /// What is left of scripts and plugins that aren't here any more, whichever version removed them. Nothing of one that
    /// is only turned off or can't be loaded is in it.
    /// </summary>
    public LeftData LeftBehind()
    {
        try
        {
            var (scripts, plugins) = (Present(isPlugin: false), Present(isPlugin: true));
            var (ofScripts, ofPlugins) = (DataFolders(isPlugin: false).Where(n => !scripts.Contains(n)).ToList(), DataFolders(isPlugin: true).Where(n => !plugins.Contains(n)).ToList());
            var configs = app.Settings.Extensions.Keys.Concat(app.Secrets.Names.Select(OwnerOfSecret).OfType<string>())
                .Concat(Conversations().SelectMany(c => c.Added.Keys).Select(OwnerOfSetting).OfType<string>())
                .Where(n => !scripts.Contains(n) && !plugins.Contains(n)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            List<ExtensionData> left = [.. ofScripts.Concat(ofPlugins).Concat(configs).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).Select(name =>
            {
                var (isScript, isPlugin) = (ofScripts.Contains(name, StringComparer.OrdinalIgnoreCase), ofPlugins.Contains(name, StringComparer.OrdinalIgnoreCase));
                return Look(name, isScript == isPlugin ? isScript ? null : ConfigsOf(name).Select(c => c.Value.WasPlugin).FirstOrDefault(w => w is not null) : isPlugin, configs.Contains(name));
            }).Where(d => !d.IsEmpty)];
            var why = WhyNotCounted();
            return new(left, left.Count == 0 && why is not null ? $"Removed scripts and plugins left no settings or files behind. Nobody can tell about their passwords and keys, because {why}" : null)
            {
                Uncounted = why is null ? null : $"Their passwords and keys aren't counted here, because {why}",
            };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            app.Report(e);
            return new([], $"The folders of scripts and plugins can't be read, so nobody can tell what is left behind: {e.Message.TrimEnd('.')}");
        }
    }

    /// <summary>Why there can be saved passwords and keys that nobody knows about now, or null. Where nothing could ever be saved there are none.</summary>
    private string? WhyNotCounted() =>
        // No script has this name, so there can only be one when nobody can tell which there are.
        app.Secrets.MayHave("script//")
            ? "saved passwords can't be read now" + (app.Secrets.Problem is { Length: > 0 } problem ? ": " + problem.TrimEnd('.') : "") : null;

    private ExtensionData Look(string name, bool? isPlugin, bool hasSettings)
    {
        var configs = hasSettings ? ConfigsOf(name) : [];
        var files = (isPlugin is { } one ? [one] : _both).SelectMany(p => DataFoldersOf(name, p)).SelectMany(d => FilesIn(new DirectoryInfo(d))).ToList();
        return new(name, isPlugin)
        {
            IsOn = configs.Any(c => c.Value.IsOn),
            Settings = configs.Sum(c => c.Value.Values.Count),
            BufferSettings = hasSettings ? Conversations().Sum(c => c.Added.Keys.Count(k => IsNameOf(OwnerOfSetting(k), name))) : 0,
            Files = files.Count,
            Size = files.Sum(f => f.Size),
            ChangedAt = files.Count == 0 ? null : files.Max(f => f.At),
            Secrets = hasSettings ? SecretsOf(name).Count : 0,
            Shortcuts = hasSettings ? ShortcutsOf(name).Count : 0,
            RemovedAt = Known(name, isPlugin: false) is null && Known(name, isPlugin: true) is null ? configs.Max(c => c.Value.RemovedAt) : null,
        };
    }

    /// <summary>The names of those that are here in any state: also ones that can't be loaded, or of which only a part is there.</summary>
    private HashSet<string> Present(bool isPlugin)
    {
        var folder = new DirectoryInfo(FolderOf(isPlugin));
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        if (!isPlugin)
        {
            // What "eval" keeps is of a script that nobody installed.
            names.Add("eval");
        }

        if (!folder.Exists)
        {
            return names;
        }

        foreach (var entry in folder.EnumerateFileSystemInfos())
        {
            // Someone can have put one aside as greet.js.off, so that one is still theirs.
            var end = entry is DirectoryInfo || isPlugin ? -1 : entry.Name.IndexOf(".js", StringComparison.OrdinalIgnoreCase);
            if (end > 0 || entry is DirectoryInfo && !ExtensionInfo.IsReserved(entry.Name))
            {
                names.Add(end > 0 ? entry.Name[..end] : entry.Name);
            }
        }

        return names;
    }

    private IEnumerable<ConversationConfig> Conversations() => app.Networks.Select(n => n.Config).Concat(app.Settings.Networks).Distinct().SelectMany(n => n.Conversations);

    /// <summary>What a name in the settings or among the secrets belongs to: names differ in more than their capitals, unless both are here.</summary>
    private bool IsNameOf(string? key, string name) => key is not null && (key == name || key.Equals(name, StringComparison.OrdinalIgnoreCase)
        && !Available(isPlugin: false).Concat(Available(isPlugin: true)).Any(n => n != name && n.Equals(name, StringComparison.OrdinalIgnoreCase)));

    private List<KeyValuePair<string, ExtensionConfig>> ConfigsOf(string name) => [.. app.Settings.Extensions.Where(e => IsNameOf(e.Key, name))];

    private List<string> SecretsOf(string name) => [.. app.Secrets.Names.Where(s => IsNameOf(OwnerOfSecret(s), name))];

    /// <summary>The name in script/NAME/what, which is how <see cref="Extension.SecretName"/> writes it.</summary>
    private static string? OwnerOfSecret(string secret) => secret.Split('/', 3) is ["script", { Length: > 0 } name, _] ? name : null;

    /// <summary>The name in NAME.setting. No setting has a dot in its own name, but a script can.</summary>
    private static string? OwnerOfSetting(string setting) => setting.LastIndexOf('.') is > 0 and var at ? setting[..at] : null;

    // ---- Shortcuts. They are kept by the names of the actions alone, so whose they are is noted while it is loaded.

    private void NoteShortcuts(Extension extension)
    {
        if (app.Client is not { } client || extension.Name == "eval")
        {
            return;
        }

        // An action of AppleCat itself can have the same name, and those keys are its own.
        var own = extension.Actions.Where(a => client.Actions.FirstOrDefault(o => IsSameAction(o.Name, a.Name))?.About == a.About
            && !Loaded.Any(e => e != extension && e.Actions.Any(o => IsSameAction(o.Name, a.Name)))).ToList();
        var keys = app.Preferences.Keys.Keys.Where(k => own.Exists(a => IsSameAction(k[(k.LastIndexOf('/') + 1)..], a.Name))).ToList();
        if (keys.Count > 0 || app.Settings.Extensions.GetValueOrDefault(extension.Name)?.Shortcuts is not null)
        {
            ConfigOf(extension.Name).Shortcuts = keys.Count > 0 ? keys : null;
            app.SaveSoon();
        }
    }

    /// <summary>They are saved with _ in place of -.</summary>
    private static bool IsSameAction(string one, string other) => one.Replace('-', '_').Equals(other.Replace('-', '_'), StringComparison.OrdinalIgnoreCase);

    private List<string> ShortcutsOf(string name)
    {
        if (Loaded.FirstOrDefault(e => e.Name == name) is { } loaded)
        {
            NoteShortcuts(loaded);
        }

        return [.. ConfigsOf(name).SelectMany(c => c.Value.Shortcuts ?? []).Distinct().Where(app.Preferences.Keys.ContainsKey)];
    }

    // ---- Files.

    private string DataFolder(bool isPlugin) => Path.Combine(FolderOf(isPlugin), "data");

    /// <summary>The names of the folders in which they keep things.</summary>
    private List<string> DataFolders(bool isPlugin)
    {
        var folder = DataFolder(isPlugin);
        return Directory.Exists(folder) ? [.. Directory.EnumerateDirectories(folder).Select(d => Path.GetFileName(d))] : [];
    }

    /// <summary>Its own ones, found by looking, so that no name can lead anywhere else.</summary>
    private List<string> DataFoldersOf(string name, bool isPlugin)
    {
        try
        {
            return [.. DataFolders(isPlugin).Where(d => IsNameOf(d, name)).Select(d => Path.Combine(DataFolder(isPlugin), d))];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            app.Report(e);
            return [];
        }
    }

    private static bool IsLink(FileSystemInfo entry) => entry.LinkTarget is not null || entry is DirectoryInfo && entry.Attributes.HasFlag(FileAttributes.ReparsePoint);

    private static IEnumerable<(long Size, DateTimeOffset At)> FilesIn(DirectoryInfo folder)
    {
        try
        {
            return IsLink(folder) ? [(0, folder.LastWriteTimeUtc)]
                : [.. folder.EnumerateFileSystemInfos().SelectMany(e => e is DirectoryInfo inner ? FilesIn(inner) : [(IsLink(e) ? 0 : ((FileInfo)e).Length, (DateTimeOffset)e.LastWriteTimeUtc)])];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // There is something, and that is all that can be told.
            return [(0, folder.LastWriteTimeUtc)];
        }
    }

    /// <summary>Deletes a folder with all that is in it. Of a link only the link goes, and what it leads to stays. What can't be deleted is told.</summary>
    private static void DeleteAll(DirectoryInfo folder, List<string> left)
    {
        void Try(FileSystemInfo entry, Action delete)
        {
            try
            {
                delete();
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
            {
                // Somebody was faster.
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                left.Add(entry.FullName);
            }
        }

        var before = left.Count;
        Try(folder, () =>
        {
            foreach (var entry in IsLink(folder) ? [] : folder.GetFileSystemInfos())
            {
                if (entry is DirectoryInfo inner)
                {
                    DeleteAll(inner, left);
                }
                else
                {
                    Try(entry, entry.Delete);
                }
            }
        });
        if (left.Count == before)
        {
            Try(folder, () => folder.Delete(recursive: false));
        }
    }

    /// <summary>Returns what couldn't be deleted, and why, or null.</summary>
    private string? DeleteFiles(string name, bool isPlugin)
    {
        var folders = DataFoldersOf(name, isPlugin);
        if (folders.Count == 0)
        {
            return null;
        }

        // Then its files lie somewhere else, where other things can be too.
        if (new[] { FolderOf(isPlugin), DataFolder(isPlugin) }.FirstOrDefault(f => IsLink(new DirectoryInfo(f))) is { } link)
        {
            return $"{link} is a link to another place, so its files there stay. You can delete them yourself in {Wording.And(folders)}";
        }

        List<string> left = [];
        folders.ForEach(f => DeleteAll(new DirectoryInfo(f), left));
        return left.Count == 0 ? null : $"{Wording.And(left.Take(3))}{(left.Count > 3 ? $" and {left.Count - 3} more" : "")} couldn't be deleted. Another program may be using {(left.Count == 1 ? "it" : "them")}";
    }

    // ---- Deleting.

    /// <summary>What to ask before one is removed.</summary>
    public ExtensionQuestion AskRemoval(string name, bool isPlugin)
    {
        var data = DataOf(name, isPlugin);
        var secrets = data.Secrets == 0 ? "" : $"its {data.SecretWords} {(data.Secrets == 1 ? "is" : "are")} deleted";
        return new(data.HasData ? $"When you remove {data.Name}, {data.DataWords} {(data.Settings + data.BufferSettings + data.Files + data.Shortcuts == 1 ? "stays" : "stay")} behind unless you delete that too{(secrets.Length > 0 ? $", and {secrets} in any case" : "")}"
            : secrets.Length > 0 ? $"When you remove {data.Name}, {secrets} too" : $"When you remove {data.Name}, nothing of it stays behind", data);
    }

    /// <summary>Deletes what is left of some that aren't here any more, for good. Returns what went wrong, or null.</summary>
    /// <param name="which">Some of <see cref="LeftBehind"/>.</param>
    public string? DeleteLeft(IEnumerable<ExtensionData> which)
    {
        ArgumentNullException.ThrowIfNull(which);
        var found = LeftBehind();
        if (found is { Problem: { } problem, Uncounted: null })
        {
            return problem;
        }

        var left = found.Left;

        List<string> wrong = [];
        foreach (var data in which.ToList())
        {
            // It can have come back since it was listed, or have been deleted already.
            if (left.FirstOrDefault(d => d.Name.Equals(data.Name, StringComparison.OrdinalIgnoreCase)) is { } still)
            {
                var hasSettings = Known(still.Name, isPlugin: false) is null && Known(still.Name, isPlugin: true) is null;
                wrong.AddRange((still.IsPlugin is { } one ? [one] : _both).Select(p => DeleteFiles(still.Name, p)).OfType<string>());
                if (hasSettings)
                {
                    wrong.AddRange(DeleteSettings(still.Name, keepsEmpty: wrong.Count > 0) ?? []);
                }
            }
            else if (Known(data.Name, isPlugin: false) is not null || Known(data.Name, isPlugin: true) is not null)
            {
                wrong.Add($"{data.Name} is installed again, so its data stays");
            }
        }

        return wrong.Count == 0 ? null : string.Join(". ", wrong);
    }

    /// <summary>Deletes its settings everywhere, its shortcuts and its secrets.</summary>
    private List<string>? DeleteSettings(string name, bool keepsEmpty)
    {
        foreach (var key in ShortcutsOf(name).Where(k => !Actions.Any(a => IsSameAction(k[(k.LastIndexOf('/') + 1)..], a.Name))))
        {
            app.Preferences.Keys.Remove(key);
        }

        foreach (var where in Conversations().Where(c => c.Added.Keys.Any(k => IsNameOf(OwnerOfSetting(k), name))).ToList())
        {
            // A new list, because another thread may be reading the old one.
            where.Added = where.Added.Where(a => !IsNameOf(OwnerOfSetting(a.Key), name)).ToDictionary();
        }

        foreach (var (key, config) in ConfigsOf(name))
        {
            if (keepsEmpty)
            {
                // Its files couldn't all be deleted, so when it was removed is still worth knowing.
                (config.Values, config.Shortcuts) = ([], null);
            }
            else
            {
                app.Settings.Extensions.Remove(key);
            }
        }

        app.SaveSoon();
        return DeleteSecrets(name) is { } wrong ? [wrong] : null;
    }

    private string? DeleteSecrets(string name)
    {
        var before = app.Secrets.Problem;
        var all = SecretsOf(name);
        all.ForEach(s => app.Secrets.Keep(s, null));
        return all.Count == 0 ? null
            : !ReferenceEquals(app.Secrets.Problem, before) && app.Secrets.Problem is { } problem ? $"Its passwords and keys may still be on this computer: {problem}"
            : SecretsOf(name).Count > 0 ? "Its passwords and keys couldn't be deleted" : null;
    }

    /// <summary>What happens to the data of one whose files were just deleted. Returns what went wrong, or null.</summary>
    private string? Part(string name, bool isPlugin, bool deletesData)
    {
        var isShared = Known(name, !isPlugin) is not null;
        var data = Look(name, isPlugin, hasSettings: !isShared);
        List<string> wrong = [];
        if (deletesData && DeleteFiles(name, isPlugin) is { } files)
        {
            wrong.Add(files);
        }

        if (!isShared && (deletesData || !data.HasData))
        {
            wrong.AddRange(DeleteSettings(name, keepsEmpty: !deletesData || wrong.Count > 0) ?? []);
        }
        else if (!isShared && DeleteSecrets(name) is { } secrets)
        {
            wrong.Add(secrets);
        }

        if (!isShared && (wrong.Count > 0 || !deletesData) && (!data.IsEmpty || app.Settings.Extensions.ContainsKey(name)))
        {
            var config = ConfigOf(name);
            (config.IsOn, config.Origin, config.RemovedAt, config.WasPlugin) = (false, null, app.Clock.GetUtcNow(), isPlugin);
            app.SaveSoon();
        }

        var again = $"/{(isPlugin ? "plugin" : "script")} cleanup {name}";
        var gone = deletesData ? data.IsEmpty ? "" : $"Deleted with it: {data.Words}" : data.Secrets > 0 ? $"Deleted with it: {data.SecretWords}" : "";
        _parted = (name, string.Join(". ", new[] { gone, deletesData || !data.HasData ? "" : $"Still there: {data.DataWords}. To delete that too, type {again}" }.Where(s => s.Length > 0)));
        return wrong.Count == 0 ? null : $"{name} was removed, but not all of its data. {string.Join(". ", wrong)}. To try again, type {again}";
    }
}
