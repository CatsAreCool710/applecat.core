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
using Acornima;
using Acornima.Ast;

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
        found.AddRange(FileTag().Matches(source).Select(m => m.Groups["name"].Value).Where(n => !ExtensionFile.IsBelow(n))
            .Select(n => $"{n} isn't below the script's own folder, so it can't come with it"));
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
        var used = Twelfth().IsMatch(source) ? 12 : Eleventh().IsMatch(source) || info.IsLibrary || !info.Libraries.IsEmpty || HasCommandForms(source) ? 11 : Tenth().IsMatch(source) ? 10 : Eighth().IsMatch(source) ? 8 : Seventh().IsMatch(source) ? 7 : Sixth().IsMatch(source) ? 6 : Fifth().IsMatch(source) ? 5 : Fourth().IsMatch(source) ? 4 : Third().IsMatch(source) ? 3 : Second().IsMatch(source) ? 2 : 1;
        if (used > NeededBy(info))
        {
            found.Add($"It uses what came with API {used}. Write // @needs 0.1.0, API {used}, so that people with an older AppleCat are told to update");
        }

        Libraries(info, source, package.FilesBeside.Any(), found);
        return found;
    }

    // In complete(words, where), words is just a parameter. Only the names of the command's own options count.
    private static bool HasCommandForms(string source)
    {
        if (!source.Contains("command", StringComparison.Ordinal)
            || !(source.Contains("forms", StringComparison.Ordinal) || source.Contains("words", StringComparison.Ordinal)))
        {
            return false;
        }

        static Expression? OptionsOf(CallExpression call) =>
            call.Arguments.Count > 1 && call.Callee is MemberExpression { Object: Identifier { Name: "applecat" } } member
                && member is { Computed: false, Property: Identifier { Name: "command" } } or { Property: StringLiteral { Value: "command" } }
                ? call.Arguments[1] : null;

        static bool HasNames(ObjectExpression options) => options.Properties.Any(item =>
            item is ObjectProperty { Computed: false, Key: Identifier { Name: "forms" or "words" } }
                or ObjectProperty { Key: StringLiteral { Value: "forms" or "words" } });

        var left = new Stack<Node>();
        left.Push(new Parser().ParseScript(source));
        while (left.TryPop(out var parent))
        {
            // Also recognize const options = { forms, ... } followed by applecat.command(name, options).
            // Stay in that block. The same name in a function can mean something else.
            HashSet<string>? names = null;
            foreach (var child in parent.ChildNodes)
            {
                if (child is CallExpression call && OptionsOf(call) is ObjectExpression direct && HasNames(direct))
                {
                    return true;
                }

                if (child is VariableDeclaration { Kind: VariableDeclarationKind.Const } declaration)
                {
                    foreach (var part in declaration.Declarations)
                    {
                        if (part is { Id: Identifier name, Init: ObjectExpression options } && HasNames(options))
                        {
                            (names ??= new(StringComparer.Ordinal)).Add(name.Name);
                        }
                    }
                }
                else if (names is not null && child is ExpressionStatement { Expression: CallExpression use }
                    && OptionsOf(use) is Identifier id && names.Contains(id.Name))
                {
                    return true;
                }

                left.Push(child);
            }
        }

        return false;
    }

    private static void Libraries(ExtensionInfo info, string source, bool hasFiles, List<string> found)
    {
        var read = Reading().Matches(source).Select(m => m.Groups["name"].Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (info.IsLibrary)
        {
            if (read.Count > 0 || !info.Libraries.IsEmpty)
            {
                found.Add("It is a library that uses another one, which can't be");
            }

            if (!Providing().IsMatch(source))
            {
                found.Add("It is a library, but it provides nothing. End it with applecat.provide({ ... })");
            }

            if (hasFiles)
            {
                found.Add("It is a library with files of its own, which the scripts that use it couldn't read");
            }

            if (!Whole().IsMatch(info.Version))
            {
                found.Add("A library needs a version of numbers, such as 1.0.0, since scripts name the first one that will do");
            }

            return;
        }

        found.AddRange(read.Where(r => !info.Libraries.Any(l => l.Name.Equals(r, StringComparison.OrdinalIgnoreCase))).Select(r => $"It uses the library {r} without saying so. Write // @uses {r} 1.0.0 at the start"));
        found.AddRange(info.Libraries.Where(l => !read.Contains(l.Name, StringComparer.OrdinalIgnoreCase)).Select(l => $"It says that it uses the library {l.Name}, but doesn't"));
        found.AddRange(info.Libraries.Where(l => !Whole().IsMatch(l.Version)).Select(l => $"Say from which version of {l.Name} on it works, such as // @uses {l.Name} 1.0.0"));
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

    [GeneratedRegex(@"^\s*//\s*@file\s+(?<name>\S+)", RegexOptions.Multiline)]
    private static partial Regex FileTag();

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

    [GeneratedRegex(@"\bapplecat\.(?:key|rekey|phrases|convert|unit|letters)\b|\bvariableSpace\b|\bkeepsHistory\b|\.(?:fold|isPublic)\b|\bredirect\s*:")]
    private static partial Regex Second();

    [GeneratedRegex(@"\.traffic\b")]
    private static partial Regex Third();

    [GeneratedRegex(@"\bapplecat\.(?:password|wantCapability)\b|\.(?:host|tags|senderRoles|note|parameters)\b|\bapplecat\.on\(\s*[""']serverReply[""']|\{\s*(?:\w+\s*,\s*)*(?:tags|senderRoles|note|parameters)\s*[,}:]")]
    private static partial Regex Fourth();

    [GeneratedRegex(@"\bapplecat\.can\b")]
    private static partial Regex Fifth();

    [GeneratedRegex(@"\bapplecat\.use\(\s*[""'](?<name>[\w-]+)[""']")]
    private static partial Regex Reading();

    [GeneratedRegex(@"\bapplecat\.provide\(")]
    private static partial Regex Providing();

    [GeneratedRegex(@"^\d+(\.\d+){1,2}$")]
    private static partial Regex Whole();

    [GeneratedRegex(@"\bapplecat\.(?:use|provide|limit|waitFor|seconds|messages|openLink)\b|\.whisper\(|\bisTalk\b|\bnew\s+URL\s*\(|\bURL\.canParse\b")]
    private static partial Regex Eleventh();

    [GeneratedRegex(@"\bapplecat\.leadsTo\b|\.run\([^\n]*\bown:\s*true\b")]
    private static partial Regex Twelfth();

    [GeneratedRegex(@"\.(?:loadOlder|replyTo)\b")]
    private static partial Regex Sixth();

    [GeneratedRegex(@"\.line\s*\(|\bnetwork\.keepsHistory\b|\.keepsHistory\s*\(")]
    private static partial Regex Seventh();

    [GeneratedRegex(@"\bapplecat\.(?:hash|uuid)\(")]
    private static partial Regex Eighth();

    // The ninth only has something for plugins.
    [GeneratedRegex(@"\bapplecat\.help\(")]
    private static partial Regex Tenth();
}
