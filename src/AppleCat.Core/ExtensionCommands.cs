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
        new("script", "[list, load NAME, unload NAME, reload NAME, about NAME, install FILE, remove NAME, pack NAME, or folder]",
            "Loads, installs and packs scripts, and says what they do and use", c => Extension(c, isPlugin: false), "scripts"),
        new("plugin", "[list, load NAME, unload NAME, reload NAME, about NAME, install FILE, remove NAME, pack NAME, or folder]",
            "Loads, installs and packs plugins, which can do anything that AppleCat can", c => Extension(c, isPlugin: true), "plugins"),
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

            return Answer(c, names.Count == 0 ? $"No {kind}s in {(isPlugin ? all.PluginFolder : all.ScriptFolder)}" : $"{Wording.Count(names.Count, kind, kind + "s")} listed");
        }

        if (what == "FOLDER")
        {
            var folder = isPlugin ? all.PluginFolder : all.ScriptFolder;
            Directory.CreateDirectory(folder);
            Show(c, folder);
            return Answer(c, folder);
        }

        if (name.Length == 0)
        {
            return Usage(c, kind);
        }

        switch (what)
        {
            case "INSTALL":
                return Install(c, rest);
            case "REMOVE":
                return all.Remove(name, isPlugin) is { } kept ? Problem(c, kept) : Answer(c, $"{name} removed");
            case "PACK":
                return Pack(c, name, isPlugin);
            case "LOAD" or "RELOAD":
                return all.Load(name, isPlugin) is { } problem ? Problem(c, problem) : Answer(c, all.Greeting(name));
            case "UNLOAD":
                if (all.Find(name) is not { } loaded || loaded.IsPlugin != isPlugin)
                {
                    return Problem(c, $"{name} isn't loaded");
                }

                all.TurnOff(loaded.Name);
                return Answer(c, $"{loaded.Name} unloaded");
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

    private static Task<bool> Install(CommandCall c, string file)
    {
        try
        {
            var package = ExtensionPackage.Open(Uploads.PathOf(file));
            return c.App.Extensions.Install(package, loads: true) is { } problem ? Problem(c, problem) : Answer(c, "Installed. " + c.App.Extensions.Greeting(package.Info.Name));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return Problem(c, e.Message);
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
