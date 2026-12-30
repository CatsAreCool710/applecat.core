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

namespace AppleCat.Core;

/// <summary>The commands for scripts and plugins.</summary>
public static partial class Commands
{
    private static IEnumerable<Command> ExtensionCommands() =>
    [
        new("script", "[list, load NAME, unload NAME, reload NAME, about NAME, help NAME, new NAME, edit NAME, test NAME, find [TEXT], install NAME or FILE, refresh, update [NAME [-yes]], news [NAME], page NAME, remove NAME [-data] [-yes], cleanup [NAME or -all] [-yes], check [NAME], watch [NAME or off NAME], pack NAME, or folder]",
            "Loads, writes, installs, updates and packs scripts, and says what they do and use", c => Extension(c, isPlugin: false), "scripts"),
        new("plugin", "[list, load NAME, unload NAME, reload NAME, about NAME, help NAME, new NAME [FOLDER], find [TEXT], install NAME or FILE, refresh, update [NAME [-yes]], news [NAME], page NAME, remove NAME [-data] [-yes], cleanup [NAME or -all] [-yes], check [NAME], watch [NAME or off NAME], pack NAME, or folder]",
            "Loads, installs, updates and packs plugins, which can do anything that AppleCat can", c => Extension(c, isPlugin: true), "plugins"),
        new("eval", "SCRIPT", "Runs a piece of JavaScript and shows what comes of it", c =>
        {
            if (c.Rest.Length == 0)
            {
                return Usage(c, "eval");
            }

            try
            {
                var result = c.App.Extensions.Evaluate(c.Rest);
                if (result.Length > 0)
                {
                    Show(c, result);
                }

                return Answer(c, result.Length > 0 ? result : "Done");
            }
#pragma warning disable CA1031 // Whatever is wrong with it is the answer.
            catch (Exception e)
#pragma warning restore CA1031
            {
                return Problem(c, ExtensionList.WordsOf(e));
            }
        }),
    ];

    private static Task<bool> Extension(CommandCall c, bool isPlugin)
    {
        var all = c.App.Extensions;
        var kind = isPlugin ? "plugin" : "script";
        var (what, rest) = CommandCall.Split(c.Rest);
        var isSure = what.ToUpperInvariant() is "INSTALL" or "UPDATE" or "REMOVE" or "CLEANUP" && TakeYes(ref rest);
        var isAll = what.ToUpperInvariant() is "REMOVE" && TakeWord(ref rest, "-data") || what.ToUpperInvariant() is "CLEANUP" && TakeWord(ref rest, "-all");
        var name = rest;
        name = !isPlugin && name.EndsWith(".js", StringComparison.OrdinalIgnoreCase) ? name[..^3] : name;
        what = what.ToUpperInvariant();
        if (what is "" or "LIST")
        {
            var names = all.Available(isPlugin);
            foreach (var one in names)
            {
                Show(c, $"{one}: {all.Describe(one, isPlugin)}");
            }

            return Answer(c, names.Count == 0 ? $"No {kind}s in {(isPlugin ? all.PluginFolder : all.ScriptFolder)}" : Listed(c, Wording.Count(names.Count, kind, kind + "s")));
        }

        if (what == "FOLDER")
        {
            var folder = isPlugin ? all.PluginFolder : all.ScriptFolder;
            Directory.CreateDirectory(folder);
            Show(c, folder);
            return Answer(c, folder);
        }

        if (what == "FIND")
        {
            return FindInCatalog(c, rest, isPlugin);
        }

        if (what == "REFRESH")
        {
            return Refresh(c, isPlugin);
        }

        if (what == "UPDATE")
        {
            return Update(c, name, isPlugin, isSure);
        }

        if (what == "CLEANUP")
        {
            return CleanUp(c, name, isPlugin, isAll, isSure);
        }

        if (what == "PAGE" && name.Length > 0)
        {
            return OpenExtensionPage(c, name, isPlugin);
        }

        if (what == "NEWS")
        {
            return News(c, name, isPlugin);
        }

        if (what == "WATCH")
        {
            return Watch(c, name, isPlugin);
        }

        if (what == "CHECK")
        {
            return Check(c, name, isPlugin);
        }

        if (name.Length == 0)
        {
            return Usage(c, kind);
        }

        switch (what)
        {
            case "TEST" when !isPlugin:
                return TryOut(c, name);
            case "NEW" when isPlugin:
                return BeginPlugin(c, rest);
            case "INSTALL":
                return ExtensionInfo.IsName(rest) && !File.Exists(Uploads.PathOf(rest)) ? InstallFromCatalog(c, rest, isPlugin, isSure) : Install(c, rest, isPlugin, isSure);
            case "REMOVE":
                return Remove(c, name, isPlugin, isAll, isSure);
            case "PACK":
                return Pack(c, name, isPlugin);
            case "NEW" when !isPlugin:
                return all.Make(name) is { } wrong ? Problem(c, wrong) : Edit(c, name, $"{name} is new");
            case "EDIT" when !isPlugin:
                return all.Available(isPlugin: false).FirstOrDefault(n => n.Equals(name, StringComparison.OrdinalIgnoreCase)) is not { } there
                    ? Problem(c, $"There is no script {name}. /script new {name} makes one") : Edit(c, there, there);
            case "LOAD" or "RELOAD":
                return all.Load(name, isPlugin) is { } problem ? Problem(c, problem) : Answer(c, all.Greeting(name));
            case "UNLOAD":
                if (all.Find(name) is not { } loaded || loaded.IsPlugin != isPlugin)
                {
                    if (all.Find(name) is null && all.Available(isPlugin).FirstOrDefault(n => n.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } off
                        && c.App.Settings.Extensions.GetValueOrDefault(off) is { IsOn: true })
                    {
                        all.TurnOff(off);
                        return Answer(c, $"{off} won't be loaded at the start any more");
                    }

                    return Problem(c, $"{name} isn't loaded");
                }

                all.TurnOff(loaded.Name);
                return Answer(c, $"{loaded.Name} unloaded");
            case "HELP":
                return HelpOf(c, name, isPlugin);
            case "ABOUT":
                if (all.Available(isPlugin).FirstOrDefault(n => n.Equals(name, StringComparison.OrdinalIgnoreCase)) is not { } known)
                {
                    return Problem(c, $"There is no {kind} {name}");
                }

                var about = $"{known}: {all.Describe(known, isPlugin)}";
                Show(c, about);
                return Answer(c, about);
            default:
                return Usage(c, kind);
        }
    }

    /// <summary>Deletes one. When it has data, it is said first what becomes of that.</summary>
    private static Task<bool> Remove(CommandCall c, string name, bool isPlugin, bool deletesData, bool isSure)
    {
        var (all, kind) = (c.App.Extensions, isPlugin ? "plugin" : "script");
        var known = all.Available(isPlugin).FirstOrDefault(n => n.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (known is not null && !isSure && all.AskRemoval(known, isPlugin) is { Data: { IsEmpty: false } data } question)
        {
            var command = $"/{kind} remove {known}";
            return Answer(c, !data.HasData ? $"{question.Text}. To remove it, type {command} -yes"
                : deletesData ? $"This removes {known} with {data.Words}, and can't be undone. To do it, type {command} -data -yes"
                : $"{question.Text}. To remove it and keep its data, type {command} -yes. To delete all of it, type {command} -data -yes");
        }

        var gone = all.InfoOf(known ?? name, isPlugin) with { Name = known ?? name };
        return all.Remove(name, isPlugin, deletesData) is { } kept ? Problem(c, kept) : Answer(c, all.Farewell(gone));
    }

    /// <summary>Lists what removed ones left behind, and deletes it for one or all.</summary>
    private static Task<bool> CleanUp(CommandCall c, string name, bool isPlugin, bool isAll, bool isSure)
    {
        var (all, kind) = (c.App.Extensions, isPlugin ? "plugin" : "script");
        var found = all.LeftBehind();
        if (found is { Problem: { } problem, Uncounted: null })
        {
            return Problem(c, problem);
        }

        var left = found.Left;
        var uncounted = found.Uncounted is { } missing ? ". " + missing : "";

        // What nobody can tell the kind of is with both.
        var its = left.Where(d => name.Length > 0 ? d.Name.Equals(name, StringComparison.OrdinalIgnoreCase) : d.IsPlugin is null || d.IsPlugin == isPlugin).ToList();
        if (name.Length > 0 && (isAll || its.Count == 0))
        {
            return isAll ? Usage(c, kind)
                : all.Available(isPlugin).FirstOrDefault(n => n.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } here
                    ? Problem(c, $"{here} is still here, and so is its data. To remove both, type /{kind} remove {here} -data")
                    : Problem(c, $"No {kind} {name} left {(uncounted.Length > 0 ? "settings or files" : "anything")} behind{uncounted}");
        }

        if (its.Count == 0)
        {
            return Answer(c, $"No removed {kind} left {(uncounted.Length > 0 ? "settings or files" : "anything")} behind{uncounted}");
        }

        if (isSure && (name.Length > 0 || isAll))
        {
            var words = string.Join(". ", its.Select(d => $"{d.Name}: {d.Words}"));
            return all.DeleteLeft(its) is { } wrong ? Problem(c, wrong) : Answer(c, "Deleted for good. " + words + uncounted);
        }

        foreach (var data in its)
        {
            var when = data.RemovedAt is { } removed ? $", removed on {Wording.Day(removed)}" : data.ChangedAt is { } changed ? $", last changed on {Wording.Day(changed)}" : "";
            Show(c, $"{data.Name}, a {data.Kind}{when}: {data.Words}");
        }

        var each = name.Length > 0 ? its[0].Name : isAll ? "-all" : null;
        return Answer(c, Listed(c, Wording.Count(its.Count, $"removed {kind} left something behind", $"removed {kind}s left something behind") + uncounted,
            each is not null ? $". To delete it for good, type /{kind} cleanup {each} -yes" : $". To delete it for good, type /{kind} cleanup NAME, or /{kind} cleanup -all for all"));
    }

    /// <summary>Takes an option out of what was typed, wherever it is, and tells whether it was there.</summary>
    private static bool TakeWord(ref string text, string option)
    {
        var words = text.Split(' ');
        var left = words.Where(w => !w.Equals(option, StringComparison.OrdinalIgnoreCase)).ToList();
        text = string.Join(' ', left).Trim();
        return left.Count < words.Length;
    }

    /// <summary>Loads a script or plugin again each time that its maker saves it.</summary>
    private static Task<bool> Watch(CommandCall c, string name, bool isPlugin)
    {
        var all = c.App.Extensions;
        var (first, after) = CommandCall.Split(name);
        if (name.Length == 0)
        {
            var watched = all.Watched(isPlugin).ToList();
            return Answer(c, watched.Count == 0 ? $"No {(isPlugin ? "plugin" : "script")} is watched" : "Loaded again when they change: " + Phrases.Join(watched));
        }

        if (first.Equals("off", StringComparison.OrdinalIgnoreCase) && after.Length > 0)
        {
            return all.Unwatch(after, isPlugin) ? Answer(c, $"{after} isn't watched any more") : Problem(c, $"{after} isn't watched");
        }

        return all.Watch(name, isPlugin, c.Conversation) is { } known ? Answer(c, $"{known} is loaded again each time that its file changes, until AppleCat closes")
            : Problem(c, $"There is no {(isPlugin ? "plugin" : "script")} {name}");
    }

    /// <summary>Says what to mend in one of them, or in all.</summary>
    private static Task<bool> Check(CommandCall c, string name, bool isPlugin)
    {
        var all = c.App.Extensions;
        var names = all.Available(isPlugin).Where(n => name.Length == 0 || n.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (names.Count == 0)
        {
            return Problem(c, name.Length > 0 ? $"There is no {(isPlugin ? "plugin" : "script")} {name}" : $"There are no {(isPlugin ? "plugins" : "scripts")}");
        }

        List<string> lines = [];
        foreach (var one in names)
        {
            var found = all.Check(one, isPlugin);
            lines.Add(found.Count == 0 ? $"{one}: nothing to mend" : $"{one}: {Wording.Count(found.Count, "thing", "things")} to mend");
            lines.AddRange(found);
        }

        c.App.Write(c.Conversation, lines);
        return Yes;
    }

    /// <summary>Tries out a script in a pretend channel, and tells what went wrong there.</summary>
    private static async Task<bool> TryOut(CommandCall c, string name)
    {
        var all = c.App.Extensions;
        if (all.WhyNoTrial(name) is { } why)
        {
            return await Problem(c, why);
        }

        await Answer(c, $"Trying out {name} in a pretend channel. This can take a minute, and you can go on meanwhile");
        try
        {
            c.App.Write(c.Conversation, await all.TryOutAsync(name));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return await Problem(c, $"{name} couldn't be tried out: {e.Message}");
        }
    }

    private static Task<bool> BeginPlugin(CommandCall c, string text)
    {
        var (name, folder) = CommandCall.Split(text);
        folder = Uploads.PathOf(folder.Length > 0 ? folder.Trim('"') : name);
        return c.App.Extensions.MakePlugin(name, folder) is { } wrong ? Problem(c, wrong)
            : Answer(c, $"{name} is in {folder}. With the .NET {Environment.Version.Major} SDK, dotnet build there puts it among your plugins. Then /plugin load {name}, and /plugin watch {name} loads it again after each build");
    }

    /// <summary>Opens the editor, or tells where the file is.</summary>
    private static Task<bool> Edit(CommandCall c, string name, string what)
    {
        if (c.App.Client?.EditScript(name) == true)
        {
            return Yes;
        }

        var path = c.App.Extensions.ScriptPath(name);
        Show(c, path);
        return Answer(c, $"{what}. Its file is {path}");
    }

    /// <summary>Lists what is on AppleCat's site, all of it or what has a text in its name or what it does.</summary>
    private static async Task<bool> FindInCatalog(CommandCall c, string text, bool isPlugin)
    {
        var catalog = c.App.Catalog;
        if (await catalog.RefreshAsync() is { } problem)
        {
            return await Problem(c, problem);
        }

        var (one, many) = isPlugin ? ("plugin", "plugins") : ("script", "scripts");
        IReadOnlyList<string?> categories = [null];
        if (CommandCall.Split(text) is var (option, wanted) && option.Equals("-category", StringComparison.OrdinalIgnoreCase))
        {
            var has = catalog.Items.Where(i => i.Info.IsPlugin == isPlugin).CountBy(i => i.Info.Group).ToDictionary();
            if (wanted.Trim().Length == 0)
            {
                foreach (var category in Categories.All.Where(has.ContainsKey))
                {
                    Show(c, $"{category}: {Wording.Count(has[category], one, many)}, /{one} find -category {Categories.TypedAs(category)}");
                }

                return await Answer(c, Listed(c, Wording.Count(Categories.All.Count(has.ContainsKey), "category", "categories")));
            }

            categories = [.. Categories.Find(wanted).Where(has.ContainsKey)];
            if (categories.Count == 0)
            {
                return await Problem(c, $"There is no category {wanted.Trim()} with {many}. /{one} find -category lists them");
            }

            text = "";
        }

        bool Has(string where) => where.Contains(text, StringComparison.CurrentCultureIgnoreCase);
        var found = catalog.Items.Where(i => i.Info.IsPlugin == isPlugin && categories.Any(g => Categories.IsListed(i.Info, g, text, catalog.IsUpdate(i))))
            .OrderBy(i => categories is [null] ? 0 : Categories.RankOf(i.Info.Group)).ToList();
        foreach (var item in found)
        {
            var state = catalog.IsUpdate(item) ? ", update available" : catalog.VersionHere(item) is not null ? ", installed" : "";
            Show(c, $"{item.Info.Name} {item.Info.Version}{state}: {item.Info.About}");
        }

        // Whoever looks for one by name wants to know why it isn't there.
        foreach (var item in catalog.Elsewhere.Where(i => text.Length > 0 && i.Info.IsPlugin == isPlugin && Has(i.Info.Name)))
        {
            Show(c, c.App.Extensions.WhyNot(item.Info) ?? item.Info.Name);
        }

        return await Answer(c, found.Count == 0 ? $"No {many} found" : Listed(c, Wording.Count(found.Count, one, many)));
    }

    /// <summary>Asks AppleCat's site for the list again, and tells what is newer in it.</summary>
    private static async Task<bool> Refresh(CommandCall c, bool isPlugin)
    {
        var catalog = c.App.Catalog;
        var before = catalog.Items;
        if (await catalog.RefreshAsync() is { } problem)
        {
            return await Problem(c, problem);
        }

        var kind = isPlugin ? "plugin" : "script";
        var now = catalog.Items.Where(i => i.Info.IsPlugin == isPlugin).ToList();
        var added = before.IsEmpty ? [] : now.Where(i => !before.Any(b => b.Info.IsPlugin == isPlugin && b.Info.Name.Equals(i.Info.Name, StringComparison.OrdinalIgnoreCase))).Select(i => i.Info.Name).ToList();
        var updates = catalog.Updates.Where(u => u.Info.IsPlugin == isPlugin).Select(u => $"{u.Info.Name} {u.Info.Version}").ToList();
        var own = catalog.UpdatesToAsk.Where(u => u.Info.IsPlugin == isPlugin).ToList();
        var text = $"{Wording.Count(now.Count, kind, kind + "s")} on AppleCat's site"
            + (added.Count > 0 ? $", new: {string.Join(", ", added)}" : "")
            + (updates.Count > 0 ? $". {(updates.Count == 1 ? "Update" : "Updates")} for yours: {string.Join(", ", updates)}. /{kind} update installs {(updates.Count == 1 ? "it" : "them")}" : own.Count > 0 ? "" : ". Yours are up to date")
            + (own.Count > 0 ? ". " + c.App.Extensions.StayWords(own) : "");
        Show(c, text);
        return await Answer(c, text);
    }

    private static async Task<bool> InstallFromCatalog(CommandCall c, string name, bool isPlugin, bool isSure)
    {
        var catalog = c.App.Catalog;
        if (await catalog.RefreshAsync() is { } problem)
        {
            return await Problem(c, problem);
        }

        return (catalog.Find(name, isPlugin) ?? catalog.FindElsewhere(name, isPlugin)) is not { } item ? await Problem(c, $"There is no {(isPlugin ? "plugin" : "script")} {name} on AppleCat's site, and no such file")
            : await catalog.InstallAsync(item, loads: true, replaces: isSure) is { } mistake ? await Problem(c, mistake)
            : await Answer(c, "Installed. " + c.App.Extensions.Greeting(item.Info.Name));
    }

    /// <summary>Says what updates bring. For one without an update, what changed in the versions up to the one here.</summary>
    private static async Task<bool> News(CommandCall c, string name, bool isPlugin)
    {
        var (catalog, all) = (c.App.Catalog, c.App.Extensions);
        if (await catalog.RefreshAsync() is { } problem)
        {
            return await Problem(c, problem);
        }

        var known = all.Available(isPlugin).FirstOrDefault(n => n.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (name.Length > 0 && known is null)
        {
            return await Problem(c, $"There is no {(isPlugin ? "plugin" : "script")} {name} here");
        }

        var updates = catalog.Updates.Concat(catalog.UpdatesToAsk).Where(u => u.Info.IsPlugin == isPlugin && (known is null || u.Info.Name.Equals(known, StringComparison.OrdinalIgnoreCase))).ToList();
        foreach (var item in updates)
        {
            var news = catalog.News(item);
            Show(c, $"{item.Info.Name} {item.Info.Version}{(news.Count == 0 ? ": nobody wrote what is new" : "")}");
            Tell(news, isOne: news.Count == 1);
        }

        if (updates.Count == 0 && known is not null)
        {
            Tell(ExtensionChange.For(all.InfoOf(known, isPlugin).Changes, c.App.Kind), isOne: false);
        }

        return await Answer(c, updates.Count > 0 ? Listed(c, Wording.Count(updates.Count, "update", "updates"))
            : known is null ? $"No updates for {(isPlugin ? "plugins" : "scripts")}" : Listed(c, $"No update for {known}"));

        void Tell(IEnumerable<ExtensionChange> changes, bool isOne)
        {
            foreach (var change in changes)
            {
                foreach (var what in change.What)
                {
                    Show(c, isOne ? what : $"{change.Version}: {what}");
                }
            }
        }
    }

    /// <summary>Opens the page about one on AppleCat's site.</summary>
    private static async Task<bool> OpenExtensionPage(CommandCall c, string name, bool isPlugin)
    {
        var catalog = c.App.Catalog;
        if (catalog.Find(name, isPlugin) is null && await catalog.RefreshAsync() is { } problem)
        {
            return await Problem(c, problem);
        }

        return (catalog.Find(name, isPlugin) ?? catalog.FindElsewhere(name, isPlugin)) is { } item ? await Ask(c.With(Catalog.PageOf(item.Info).AbsoluteUri), WindowRequest.Browse)
            : await Problem(c, $"There is no {(isPlugin ? "plugin" : "script")} {name} on the site");
    }

    /// <summary>Updates one, or all of a kind. What the user made or changed stays, unless they named it and said yes.</summary>
    private static async Task<bool> Update(CommandCall c, string name, bool isPlugin, bool isSure)
    {
        var catalog = c.App.Catalog;
        if (isSure && name.Length == 0)
        {
            return await Problem(c, $"-yes needs the name of one {(isPlugin ? "plugin" : "script")}, since it puts another in place of yours");
        }

        if (await catalog.RefreshAsync() is { } problem)
        {
            return await Problem(c, problem);
        }

        bool IsMeant(CatalogItem item) => item.Info.IsPlugin == isPlugin && (name.Length == 0 || item.Info.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        var (updates, own) = (catalog.Updates.Where(IsMeant).ToList(), catalog.UpdatesToAsk.Where(IsMeant).ToList());
        if (isSure)
        {
            (updates, own) = ([.. updates, .. own], []);
        }

        var done = new List<string>();
        var mistakes = new List<string>();
        foreach (var item in updates)
        {
            if (await catalog.InstallAsync(item, loads: false, replaces: isSure) is { } mistake)
            {
                mistakes.Add(mistake);
            }
            else
            {
                done.Add($"{item.Info.Name} {item.Info.Version}");
            }
        }

        // One of the user's own that is only called like one of the site's.
        if (updates.Count + own.Count == 0 && name.Length > 0 && catalog.Find(name, isPlugin) is { } other && !c.App.Extensions.IsOfSite(other.Info) && c.App.Extensions.Refusal(other.Info) is { } stays)
        {
            return await Problem(c, stays);
        }

        var answer = done.Count > 0 ? "Updated " + string.Join(", ", done) : "";
        if (own.Count > 0)
        {
            // Asked for by its name, it is told that nothing was done. With all the others, it is only left out.
            var stay = name.Length > 0 ? $"{c.App.Extensions.Question(own[0].Info)}. To do it, type /{own[0].Info.Kind} update {own[0].Info.Name} -yes" : c.App.Extensions.StayWords(own);
            answer = answer.Length > 0 ? $"{answer}. {stay}" : stay;
            if (name.Length > 0 && mistakes.Count == 0)
            {
                return await Problem(c, answer);
            }
        }

        return mistakes.Count > 0 ? await Problem(c, string.Join(". ", mistakes.Prepend(answer).Where(m => m.Length > 0)))
            : await Answer(c, answer.Length > 0 ? answer : name.Length > 0 ? $"There is no update for {name}" : $"No updates for {(isPlugin ? "plugins" : "scripts")}");
    }

    private static async Task<bool> Install(CommandCall c, string file, bool isPlugin, bool isSure)
    {
        try
        {
            var package = ExtensionPackage.Open(Uploads.PathOf(file));
            if (package.Info.IsPlugin != isPlugin)
            {
                // A plugin can do anything, which who asks for a script doesn't expect.
                return await Problem(c, $"That is a {package.Info.Kind}. To install it, type /{package.Info.Kind} install {file}");
            }

            var all = c.App.Extensions;
            if (!isSure && all.Question(package) is { } question)
            {
                return await Problem(c, $"{question}. To do that, type /script install {file} -yes");
            }

            var before = package.Info.IsLibrary && all.Has(package) ? all.InfoOf(package.Info.Name, isPlugin: false) : null;
            return await c.App.Catalog.InstallAsync(package, loads: true, replaces: isSure) is { } problem ? await Problem(c, problem)
                : await Answer(c, (before is null ? "Installed. " : $"Installed {package.Info.Name} {package.Info.Version} in place of {before.Version}, for every script that needs it. ") + all.Greeting(package.Info.Name));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return await Problem(c, e.Message);
        }
    }

    /// <summary>Makes a package of a script or plugin, for passing on.</summary>
    private static Task<bool> Pack(CommandCall c, string name, bool isPlugin)
    {
        var all = c.App.Extensions;
        if (all.Available(isPlugin).FirstOrDefault(n => n.Equals(name, StringComparison.OrdinalIgnoreCase)) is not { } known)
        {
            return Problem(c, $"There is no {(isPlugin ? "plugin" : "script")} {name}");
        }

        try
        {
            var folder = isPlugin ? all.PluginFolder : all.ScriptFolder;
            var package = isPlugin ? ExtensionPackage.OfPlugin(Path.Combine(folder, known)) : ExtensionPackage.OfScript(Path.Combine(folder, known + ".js"));
            var file = Path.Combine(folder, "packages", known + ExtensionPackage.Ending);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            package.Save(file);
            Show(c, file);
            return Answer(c, "Packed as " + file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            return Problem(c, e.Message);
        }
    }
}
