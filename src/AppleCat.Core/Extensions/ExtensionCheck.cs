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

using System.Text.RegularExpressions;

namespace AppleCat.Core.Extensions;

/// <summary>Looks through a script or plugin for what its maker would want to mend before others get it.</summary>
internal static partial class ExtensionCheck
{
    private static readonly string[] OwnEvents = ["typed", "sending", "spoken", "sound", "line", "switched", "complete", "showing", "file", "settingChanged", "unload", EventKinds.Any];

    /// <summary>What to mend, or nothing. Throws when it isn't there or can't be packed at all.</summary>
    public static List<string> Script(string file)
    {
        var source = File.ReadAllText(file);
        var found = new List<string>();
        if (ScriptFacts.Of(source).Problem is { } problem)
        {
            found.Add($"It has a mistake: {problem}");
        }

        foreach (var name in Listening().Matches(source).Select(m => m.Groups["name"].Value).Distinct())
        {
            if (!OwnEvents.Contains(name) && EventKinds.Find(name) is null)
            {
                var near = OwnEvents.Concat(EventKinds.All).MinBy(e => Distance(e, name));
                found.Add($"There is no event {name}{(near is not null && Distance(near, name) <= 3 ? $". Did you mean {near}?" : "")}");
            }
        }

        var package = ExtensionPackage.OfScript(file);
        var info = package.Info;
        Common(package, "// @", found);
        var used = Tenth().IsMatch(source) ? 10 : Eighth().IsMatch(source) ? 8 : Seventh().IsMatch(source) ? 7 : Sixth().IsMatch(source) ? 6 : Fifth().IsMatch(source) ? 5 : Fourth().IsMatch(source) ? 4 : Third().IsMatch(source) ? 3 : Second().IsMatch(source) ? 2 : 1;
        if (used > NeededBy(info))
        {
            found.Add($"It uses what came with API {used}. Write // @needs 0.1.0, API {used}, so that people with an older AppleCat are told to update");
        }

        return found;
    }

    public static List<string> Plugin(string folder)
    {
        var package = ExtensionPackage.OfPlugin(folder);
        var info = package.Info;
        var found = new List<string>();
        Common(package, "", found);
        if (!info.Name.Equals(Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)), StringComparison.Ordinal))
        {
            found.Add($"It is called {info.Name} in package.json, but its folder is called {Path.GetFileName(Path.TrimEndingDirectorySeparator(folder))}");
        }

        return found;
    }

    private static void Common(ExtensionPackage package, string mark, List<string> found)
    {
        var info = package.Info;
        void Need(string value, string name, string why)
        {
            if (value.Length == 0)
            {
                found.Add($"It has no {mark}{name}, {why}");
            }
        }

        if (info.About.Length == 0)
        {
            found.Add("It doesn't say what it does. That is " + (mark.Length > 0 ? "the first comment" : "about, in package.json"));
        }

        Need(info.Version, "version", "so nobody gets updates");
        Need(info.Author, "author", "for whom it is by");
        Need(info.License, "license", "which says what others may do with it");
        if (info.Version.Length > 0 && !info.Changes.IsDefaultOrEmpty && info.Changes[0].Version != info.Version)
        {
            found.Add($"What is new is told for {info.Changes[0].Version}, but this is {info.Version}");
        }

        foreach (var file in package.FilesBeside.Where(f => !info.Files.Any(i => i.Name.Equals(f, StringComparison.OrdinalIgnoreCase))).Order(StringComparer.OrdinalIgnoreCase))
        {
            found.Add($"{file} comes with it, but it doesn't say what that is. {(mark.Length > 0 ? $"Write // @file {file} What it is; where it is from; its license" : "Name it in files, in package.json")}");
        }

        foreach (var file in info.Files.Where(f => f.Source.Length > 0 && f.License.Length == 0))
        {
            found.Add($"{file.Name} is from {file.Source}, but it doesn't say under which license");
        }

        foreach (var app in info.UnknownApps)
        {
            found.Add($"There is no kind of AppleCat called {app}. {(mark.Length > 0 ? "@apps" : "apps")} can have gui and cli");
        }

        if (!info.WorksHere)
        {
            found.Add("By what it says, it doesn't work on this system");
        }

        if (info.Needs.Length > 0 && !ProgramVersion.Meets(info.Needs, ChatApp.Version))
        {
            found.Add($"It needs AppleCat {info.NeedsInWords}, and this is {ChatApp.Version} with API {ProgramVersion.Api}");
        }
    }

    private static int NeededBy(ExtensionInfo info) => info.Needs.Split(", API ", 2) is [_, var api] && int.TryParse(api, out var number) ? number : 1;

    /// <summary>How many letters one name is from another.</summary>
    internal static int Distance(string one, string other)
    {
        var row = Enumerable.Range(0, other.Length + 1).ToArray();
        for (var i = 1; i <= one.Length; i++)
        {
            var before = row[0];
            row[0] = i;
            for (var j = 1; j <= other.Length; j++)
            {
                var above = row[j];
                row[j] = Math.Min(Math.Min(row[j], row[j - 1]) + 1, before + (char.ToUpperInvariant(one[i - 1]) == char.ToUpperInvariant(other[j - 1]) ? 0 : 1));
                before = above;
            }
        }

        return row[^1];
    }

    [GeneratedRegex(@"\bapplecat\.on\(\s*[""'](?<name>\w+)[""']")]
    private static partial Regex Listening();

    [GeneratedRegex(@"\bapplecat\.(?:key|rekey|phrases|convert|unit|letters)\b|\bvariableSpace\b|\bkeepsHistory\b")]
    private static partial Regex Second();

    [GeneratedRegex(@"\.traffic\b")]
    private static partial Regex Third();

    [GeneratedRegex(@"\bapplecat\.(?:password|wantCapability)\b|\.senderRoles\b")]
    private static partial Regex Fourth();

    [GeneratedRegex(@"\bapplecat\.can\b")]
    private static partial Regex Fifth();

    [GeneratedRegex(@"\.loadOlder\b")]
    private static partial Regex Sixth();

    [GeneratedRegex(@"\.line\(|\bnetwork\.keepsHistory\b")]
    private static partial Regex Seventh();

    [GeneratedRegex(@"\bapplecat\.(?:hash|uuid)\(")]
    private static partial Regex Eighth();

    // The ninth only has something for plugins.
    [GeneratedRegex(@"\bapplecat\.help\(")]
    private static partial Regex Tenth();
}
