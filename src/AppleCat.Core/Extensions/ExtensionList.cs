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
using AppleCat.Irc.Session;

namespace AppleCat.Core.Extensions;

/// <summary>Where a system keeps deleted files, such as the Recycle Bin.</summary>
/// <param name="Name">As in "from the Recycle Bin".</param>
/// <param name="Take">Puts a file there. Without a place for it, it stays where it is, and the answer is false.</param>
public sealed record ScriptTrash(string Name, Func<string, bool> Take);

/// <summary>The scripts and plugins that are loaded, and the places where they hear of things.</summary>
public sealed partial class ExtensionList(ChatApp app)
{
    private readonly List<(Extension Extension, IDisposable Runner)> _loaded = [];
    private readonly AsyncLocal<ImmutableHashSet<string>?> _running = new();
    private readonly Dictionary<string, List<(string Text, long At)>> _reported = new(StringComparer.OrdinalIgnoreCase);
    private bool _isSending;
    private bool _isSpeaking;
    private bool _isOnLine;

    internal ChatApp App => app;

    public IEnumerable<Extension> Loaded => _loaded.Select(l => l.Extension);

    /// <summary>Commands, actions or settings came or went.</summary>
    public event Action? Changed;

    private bool _isTrying;

    public string ScriptFolder => Path.Combine(app.DataFolder, "scripts");

    public string PluginFolder => Path.Combine(app.DataFolder, "plugins");

    public IEnumerable<ClientAction> Actions => Loaded.SelectMany(e => e.Actions);

    /// <summary>
    /// All actions for this place, kept for plugins using the older API. To build a menu use
    /// <see cref="ActionsFor(ActionPlace, ActionTarget)"/> so each action can check what it is for.
    /// </summary>
    public IReadOnlyList<ClientAction> ActionsFor(ActionPlace place, Conversation where)
    {
        ArgumentNullException.ThrowIfNull(where);
        return where.Network.IsHiddenFromScripts(where.Name) ? [] : [.. Actions.Where(a => a.Place == place)];
    }

    /// <summary>Those for what the menu was opened on.</summary>
    public IReadOnlyList<ClientAction> ActionsFor(ActionPlace place, ActionTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return target.Conversation is not { } where ? [] : [.. ActionsFor(place, where).Where(a => a.IsFor?.Invoke(target) != false)];
    }

    /// <summary>What scripts and plugins want in the status bar, each a short text.</summary>
    public IReadOnlyList<string> StatusTexts => [.. Loaded.SelectMany(e => e.StatusTexts)];

    /// <summary>One of the <see cref="StatusTexts"/> is another now.</summary>
    public event Action? StatusChanged;

    internal void ChangeStatus() => StatusChanged?.Invoke();

    internal IEnumerable<NamedSetting<Preferences>> Settings => Loaded.SelectMany(e => e.Settings);

    /// <summary>The commands that scripts and plugins added.</summary>
    public IEnumerable<ExtensionCommand> Commands => Loaded.SelectMany(e => e.Commands);

    internal ExtensionConfig ConfigOf(string name)
    {
        if (!app.Settings.Extensions.TryGetValue(name, out var config))
        {
            app.Settings.Extensions[name] = config = new ExtensionConfig();
        }

        return config;
    }

    // ---- Loading.

    /// <summary>The names of what is in the folder, loaded or not.</summary>
    public IReadOnlyList<string> Available(bool isPlugin)
    {
        try
        {
            return isPlugin
                ? [.. Directory.EnumerateDirectories(PluginFolder).Select(d => Path.GetFileName(d)).Where(n => !ExtensionInfo.IsReserved(n) && File.Exists(PluginPath(n))).Order(StringComparer.OrdinalIgnoreCase)]
                : [.. Directory.EnumerateFiles(ScriptFolder, "*.js").Select(f => Path.GetFileNameWithoutExtension(f)).Where(n => !ExtensionInfo.IsReserved(n)).Order(StringComparer.OrdinalIgnoreCase)];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Mostly because there is no such folder yet.
            return [];
        }
    }

    public Extension? Find(string name) => Loaded.FirstOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Loads those that were on the last time.</summary>
    public void Start()
    {
        // Left behind when AppleCat ended in the middle of loading one. It would only do that again.
        var marker = Path.Combine(app.DataFolder, "loading.txt");
        if (TakeMarker(marker) is { } last && app.Settings.Extensions.GetValueOrDefault(last) is { IsOn: true } its)
        {
            its.IsOn = false;
            app.SaveSoon();
            app.TellProblem($"{last} is off now, because AppleCat ended while it was loading. You can turn it on again under Scripts and plugins");
        }

        foreach (var isPlugin in new[] { true, false })
        {
            foreach (var name in Available(isPlugin).Where(n => app.Settings.Extensions.GetValueOrDefault(n)?.IsOn == true).ToList())
            {
                // Two kinds of AppleCat can share these, so one for the other kind stays on and isn't worth a word.
                if (!InfoOf(name, isPlugin).WorksIn(app.Kind))
                {
                    continue;
                }

                TryFile(() => File.WriteAllText(marker, name));
                if (Load(name, isPlugin) is { } problem)
                {
                    app.TellProblem($"{name} couldn't be loaded. {problem}");
                }

                TryFile(() => File.Delete(marker));
            }
        }

        var here = Available(isPlugin: true).Concat(Available(isPlugin: false)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var name in app.Settings.Extensions.Where(e => e.Value.IsOn && !here.Contains(e.Key)).Select(e => e.Key).ToList())
        {
            // Once: someone who deleted the file knows from then on.
            app.Settings.Extensions[name].IsOn = false;
            app.SaveSoon();
            app.TellProblem($"{name} couldn't be loaded. Its file isn't there any more");
        }
    }

    private static string? TakeMarker(string path)
    {
        string? name = null;
        TryFile(() =>
        {
            if (File.Exists(path))
            {
                name = File.ReadAllText(path).Trim();
                File.Delete(path);
            }
        });
        return name;
    }

    /// <summary>The file is only for the next start, so nothing has to wait or fail for it.</summary>
    private static void TryFile(Action action)
    {
        try
        {
            action();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Then a crash while loading isn't noticed, which is how it was without it.
        }
    }

    /// <summary>Loads a script or plugin, anew if it is loaded already. Returns what is wrong, or null.</summary>
    public string? Load(string name, bool isPlugin)
    {
        if (ExtensionInfo.IsReserved(name))
        {
            return $"A {(isPlugin ? "plugin" : "script")} can't be called {name}. Give its file another name";
        }

        if (Available(isPlugin).FirstOrDefault(n => n.Equals(name, StringComparison.OrdinalIgnoreCase)) is not { } known)
        {
            return $"There is no {(isPlugin ? "plugin" : "script")} {name} in {(isPlugin ? PluginFolder : ScriptFolder)}";
        }

        var info = InfoOf(known, isPlugin);
        if (WhyNotHere(info) is { } why)
        {
            return why;
        }

        if (info.IsLibrary)
        {
            return ReloadUsersOf(known);
        }

        if (info.Libraries.Select(WhyNoLibrary).FirstOrDefault(p => p is not null) is { } missing)
        {
            return missing;
        }

        var old = Find(known);
        if (old is not null && old.IsPlugin != isPlugin)
        {
            return $"There is a {(old.IsPlugin ? "plugin" : "script")} called {known} already";
        }

        var extension = new Extension(this, known, isPlugin, Path.Combine(isPlugin ? PluginFolder : ScriptFolder, "data", known));
        IDisposable? runner = null;
        try
        {
            var source = isPlugin ? "" : File.ReadAllText(ScriptPath(known));
            if (old is not null)
            {
                // A typing mistake in the editor mustn't take the running one away.
                if (!isPlugin && FindMistake(source) is { } wrong)
                {
                    var problem = $"{wrong.What} in line {wrong.Line}";
                    Note(known, problem);
                    return problem;
                }

                Unload(old);
            }

            runner = isPlugin ? new PluginRunner(PluginPath(known)) : new ScriptRunner(extension, source);

            // It is in the list before it starts, since what it does then can reach it.
            _reported.Remove(known);
            _loaded.Add((extension, runner));
            if (runner is ScriptRunner script)
            {
                extension.Uses.UnionWith(FactsOf(known).Uses);
                script.Start();
            }
            else
            {
                ((PluginRunner)runner).Start(extension);
            }
        }
#pragma warning disable CA1031 // Whatever it does wrong, AppleCat has to go on.
        catch (Exception e)
#pragma warning restore CA1031
        {
            app.Report(e);
            Note(known, Words(e));
            _loaded.RemoveAll(l => l.Extension == extension);
            extension.Unload();
            runner?.Dispose();
            app.UpdateRawLines();
            UpdateConnecting();
            Change();
            return Words(e);
        }

        extension.Config.IsOn = true;
        app.SaveSoon();
        Change();
        return null;
    }

    // ---- Libraries.

    /// <summary>The scripts here that need a library, loaded or not.</summary>
    public IReadOnlyList<string> UsersOf(string library) =>
        [.. Available(isPlugin: false).Where(n => InfoOf(n, isPlugin: false).Libraries.Any(l => l.Name.Equals(library, StringComparison.OrdinalIgnoreCase)))];

    /// <summary>The spelling of a library's name on disk, which matters on some systems.</summary>
    internal string? LibraryName(string name) => Available(isPlugin: false).FirstOrDefault(n => n.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Why a library that a script needs can't be used, with what to do, or null when all is well.</summary>
    public string? WhyNoLibrary(LibraryNeed need) => WhyNoLibrary(need, out _);

    internal string? WhyNoLibrary(LibraryNeed need, out string known)
    {
        known = LibraryName(need.Name) ?? "";
        if (known.Length == 0)
        {
            return $"It needs the library {need}, which isn't here. To get it, type /script install {need.Name}";
        }

        var info = InfoOf(known, isPlugin: false);
        return !info.IsLibrary ? $"It needs the library {need}, but you have another script that is called {known}. Give that one another name"
            : need.Version.Length > 0 && !ProgramVersion.IsAtLeast(info.Version, need.Version) ? $"It needs the library {need}, and {(info.Version.Length > 0 ? info.Version : "one without a version")} is here. To update it, type /script update {need.Name}"
            : null;
    }

    /// <summary>Loads those again that have a library in use, since each of them has a copy of its own. Returns what is wrong with the first that fails, or null.</summary>
    private string? ReloadUsersOf(string library)
    {
        string? problem = null;
        foreach (var user in UsersOf(library).Where(u => Find(u) is { IsPlugin: false }).ToList())
        {
            if (Load(user, isPlugin: false) is { } mistake)
            {
                problem ??= $"{user} couldn't be loaded with {library}: {mistake}";
            }
        }

        return problem;
    }

    /// <summary>Where the system keeps deleted files for a while. A script can be the only copy of what somebody wrote.</summary>
    public ScriptTrash? Trash { get; set; }

    private string? _trashed;

    /// <summary>What to say when a script was removed: also which libraries nobody needs any more.</summary>
    public string Farewell(ExtensionInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        var left = info.Libraries.IsDefaultOrEmpty ? [] : info.Libraries.Where(l => Available(isPlugin: false).Contains(l.Name, StringComparer.OrdinalIgnoreCase) && UsersOf(l.Name).Count == 0).Select(l => l.Name).ToList();
        var parted = _parted is { } last && last.Name.Equals(info.Name, StringComparison.OrdinalIgnoreCase) && last.Words.Length > 0 ? ". " + last.Words : "";
        var back = Trash is { } trash && info.Name.Equals(_trashed, StringComparison.OrdinalIgnoreCase) ? $". You can get the script back from {trash.Name}" : "";
        return $"{info.Name} removed{parted}{back}" + (left.Count == 0 ? "" : $". No other script needs {Wording.And(left)}. To remove {(left.Count == 1 ? "it" : "them")} too, type {string.Join(" and ", left.Select(l => "/script remove " + l))}");
    }

    /// <summary>Where a script is, or would be.</summary>
    public string ScriptPath(string name) => Path.Combine(ScriptFolder, name + ".js");

    /// <summary>
    /// Makes a new script with a little in it to begin with, which isn't loaded. Returns what is wrong, or null.
    /// </summary>
    public string? Make(string name)
    {
        if (!ExtensionInfo.IsName(name))
        {
            return "A name can have letters, digits, - and _, and begins with a letter or digit";
        }

        if (Available(isPlugin: false).Concat(Available(isPlugin: true)).FirstOrDefault(n => n.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } same)
        {
            return $"There is already {(Available(isPlugin: true).Contains(same) ? "a plugin" : "a script")} called {same}";
        }

        ForgetOrigin(name);

        return Save(name, $$"""
            // Says what it does, for the list of scripts.
            // @version 1.0.0

            applecat.command("{{name.ToLowerInvariant().Replace('-', '_')}}", {
              usage: "[TEXT]",
              about: "Says a text twice",
              run(text, where) {
                if (!text) return false;
                where.say(`${text} ${text}`);
              },
            });

            """.ReplaceLineEndings("\n"));
    }

    /// <summary>
    /// Makes the project of a new plugin in a folder, which is built against this AppleCat and into the
    /// folder of plugins. Returns what is wrong, or null.
    /// </summary>
    internal string? MakePlugin(string name, string folder)
    {
        if (!ExtensionInfo.IsName(name) || !(char.IsAsciiLetter(name[0]) && name.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '_')))
        {
            return "The name of a plugin can have letters, digits and _, and begins with a letter";
        }

        if (Available(isPlugin: false).Concat(Available(isPlugin: true)).Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            return $"There is already something called {name}";
        }

        var core = Path.Combine(AppContext.BaseDirectory, "AppleCat.Core.dll");
        if (!File.Exists(core))
        {
            return "This AppleCat has no library to build plugins with. Begin with github.com/CatsAreCool710/applecat-plugin-template";
        }

        static string Xml(string text) => System.Security.SecurityElement.Escape(text);
        try
        {
            if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any())
            {
                return $"There is something in {folder} already";
            }

            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, name + ".csproj"), $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net{Environment.Version.Major}.0</TargetFramework>
                    <Nullable>enable</Nullable>
                    <ImplicitUsings>enable</ImplicitUsings>
                    <!-- Straight to where AppleCat looks for plugins. -->
                    <OutDir>{Xml(Path.Combine(PluginFolder, name) + Path.DirectorySeparatorChar)}</OutDir>
                    <GenerateDependencyFile>false</GenerateDependencyFile>
                  </PropertyGroup>
                  <ItemGroup>
                    <!-- AppleCat has these already, so they stay out of the plugin. -->
                    <Reference Include="AppleCat.Core" HintPath="{Xml(core)}" Private="false" />
                    <Reference Include="AppleCat.Irc" HintPath="{Xml(Path.Combine(AppContext.BaseDirectory, "AppleCat.Irc.dll"))}" Private="false" />
                    <None Include="package.json" CopyToOutputDirectory="PreserveNewest" />
                  </ItemGroup>
                </Project>

                """);
            File.WriteAllText(Path.Combine(folder, "package.json"), $$"""
                {
                  "kind": "plugin",
                  "name": "{{name}}",
                  "version": "1.0.0",
                  "about": "Says what it does",
                  "author": "",
                  "license": "",
                  "needs": "0.1.0, API {{ProgramVersion.Api}}",
                  "changes": [
                    { "version": "1.0.0", "what": ["The first version"] }
                  ]
                }

                """);
            File.WriteAllText(Path.Combine(folder, name + "Plugin.cs"), $$"""
                using AppleCat.Core;
                using AppleCat.Core.Extensions;

                namespace {{name}};

                public sealed class {{name}}Plugin : IPlugin
                {
                    public void Start(Extension applecat)
                    {
                        applecat.AddCommand("{{name.ToLowerInvariant()}}", "[TEXT]", "Says a text twice", call =>
                        {
                            if (call.Rest.Length == 0)
                            {
                                return Task.FromResult(false);
                            }

                            return call.TellAsync($"{call.Rest} {call.Rest}");
                        });
                    }
                }

                """);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return e.Message;
        }
    }

    /// <summary>Writes a script, all of it or nothing. A loaded one goes on as it was until it is loaded again. Returns what is wrong, or null.</summary>
    public string? Save(string name, string text)
    {
        if (!ExtensionInfo.IsName(name) && !Available(isPlugin: false).Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            return $"{name} can't be the name of a script";
        }

        var path = ScriptPath(name);
        try
        {
            Directory.CreateDirectory(ScriptFolder);
            var half = path + ".new";
            File.WriteAllText(half, text);
            File.Move(half, path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            app.Report(e);
            return $"{name} couldn't be saved: {e.Message}";
        }

        Change();
        return null;
    }

    /// <summary>
    /// The first place where a text isn't JavaScript, or null when all of it is. Only running it
    /// shows whether it does what it should. Lines and columns start at 1.
    /// </summary>
    public static (int Line, int Column, string What)? FindMistake(string text)
    {
        try
        {
            _ = new Acornima.Parser(new Acornima.ParserOptions { Tolerant = false }).ParseScript(text);
            return null;
        }
        catch (Acornima.ParseErrorException wrong)
        {
            return (Math.Max(1, wrong.LineNumber), wrong.Column + 1, wrong.Description);
        }
        catch (InsufficientExecutionStackException)
        {
            return (1, 1, ScriptFacts.TooDeep);
        }
    }

    /// <summary>Unloads it, and doesn't load it the next time either.</summary>
    public void TurnOff(string name)
    {
        if (Find(name) is { } extension)
        {
            extension.Config.IsOn = false;
            Unload(extension);
            app.SaveSoon();
        }
        else if (app.Settings.Extensions.GetValueOrDefault(name) is { IsOn: true } config)
        {
            config.IsOn = false;
            app.SaveSoon();
            Change();
        }
    }

    /// <summary>What it is, does and uses, for the user to read.</summary>
    public string Describe(string name, bool isPlugin)
    {
        var loaded = Find(name) is { } found && found.IsPlugin == isPlugin ? found : null;
        var info = InfoOf(name, isPlugin);
        var parts = new List<string> { info.IsLibrary ? UsersOf(name) is { Count: > 0 } users ? $"A library for {Wording.And(users)}" : "A library, which no script here needs" : loaded is null ? "Not loaded" : "Loaded" };
        if (info.Version.Length + info.Author.Length + info.License.Length > 0)
        {
            var version = info.Version.Length > 0 ? "Version " + info.Version : "Made";
            parts.Insert(0, version + (info.Author.Length > 0 ? " by " + info.Author : "") + (info.License.Length > 0 ? $", license {info.License}" : ""));
        }

        if (info.About.Length > 0)
        {
            parts.Insert(0, info.About.TrimEnd('.'));
        }

        if (isPlugin)
        {
            parts.Add("A plugin can do anything that AppleCat can");
        }
        else
        {
            var facts = FactsOf(name);
            var uses = facts.Uses.Union(loaded?.Uses ?? []);
            parts.Add(facts.Problem is { } problem ? "It has a mistake: " + problem : "Uses " + ExtensionPackage.UsesInWords(uses));
        }

        if (info.Places.Length > 0)
        {
            parts.Add(info.Places);
        }

        parts.AddRange(info.Files.Select(f => $"Comes with {f}"));
        if (!info.Libraries.IsDefaultOrEmpty)
        {
            parts.Add($"Needs the {(info.Libraries.Length == 1 ? "library" : "libraries")} {Wording.And(info.Libraries.Select(l => l.ToString()))}");
        }

        if (loaded is not null)
        {
            void Add(string what, IEnumerable<string> names)
            {
                if (string.Join(", ", names.Distinct(StringComparer.OrdinalIgnoreCase)) is { Length: > 0 } all)
                {
                    parts.Add($"{what}: {all}");
                }
            }

            Add("Commands", loaded.Commands.Select(c => "/" + c.Command.Name));

            // Where there are no menus, each is only a command, which is named above.
            foreach (var place in app.Kind == ClientKind.Cli ? [] : Enum.GetValues<ActionPlace>())
            {
                Add(place switch
                {
                    ActionPlace.Message => "In the menu of messages",
                    ActionPlace.Nick => "In the menu of nicks",
                    ActionPlace.Conversation => "In the menu of buffers",
                    ActionPlace.Program => "In the AppleCat menu",
                    _ => $"In the {place} menu",
                },
                    loaded.Actions.Where(a => a.Place == place).Select(a => a.Keys.Length > 0 ? $"{a.About} ({a.Keys})" : a.About));
            }

            Add("Settings", loaded.Settings.Select(s => s.Name));
            Add("Listens to", loaded.ListensTo);
        }

        return string.Join(". ", parts) + ".";
    }

    /// <summary>What to say once it is loaded.</summary>
    public string Greeting(string name) => InfoOf(name, isPlugin: false) is { IsLibrary: true } ? $"{name} is a library. The scripts that need it load it by themselves"
        : Find(name) is not { } loaded ? name
        : loaded.IsPlugin || loaded.Uses.Count == 0 ? $"{loaded.Name} loaded" : $"{loaded.Name} loaded. It uses {Wording.And(loaded.Uses)}";

    private ScriptFacts FactsOf(string name)
    {
        try
        {
            var source = File.ReadAllText(ScriptPath(name));
            var own = ScriptFacts.Of(source);

            // What its libraries do, it does. Even a circle of names must be possible to describe.
            var read = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { name };
            var left = new Queue<LibraryNeed>(ExtensionInfo.OfScript(name, source).Libraries);
            var uses = own.Uses.ToBuilder();
            while (left.TryDequeue(out var need))
            {
                if (!read.Add(need.Name) || LibraryName(need.Name) is not { } known)
                {
                    continue;
                }

                try
                {
                    var text = File.ReadAllText(ScriptPath(known));
                    if (ExtensionInfo.OfScript(known, text) is { IsLibrary: true } library)
                    {
                        uses.UnionWith(ScriptFacts.Of(text).Uses);
                        foreach (var more in library.Libraries)
                        {
                            left.Enqueue(more);
                        }
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // A missing library is told of when the script is loaded.
                }
            }

            return own with { Uses = uses.ToImmutable() };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new([], e.Message);
        }
    }

    /// <summary>What it says about itself. All of it is empty when it says nothing.</summary>
    public ExtensionInfo InfoOf(string name, bool isPlugin)
    {
        try
        {
            return isPlugin ? ExtensionInfo.Read(File.ReadAllBytes(Path.Combine(PluginFolder, name, ExtensionInfo.FileName)))
                : ExtensionInfo.OfScript(name, File.ReadAllText(Path.Combine(ScriptFolder, name + ".js")));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return new() { Name = name, Kind = isPlugin ? "plugin" : "script" };
        }
    }

    // ---- Installing.

    /// <summary>Whether something of that name is there, which installing the package replaces.</summary>
    public bool Has(ExtensionPackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        return Available(package.Info.IsPlugin).Contains(package.Info.Name, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Why a package can't be installed here, or null.</summary>
    public string? WhyNot(ExtensionPackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        return WhyNot(package.Info);
    }

    private string? WhyNotHere(ExtensionInfo info)
    {
        return !info.WorksHere ? $"{info.Name} works only on {info.SystemNames}"
            : !info.WorksIn(app.Kind) ? NotFor(info.Name)
            : info.Needs.Length > 0 && !ProgramVersion.Meets(info.Needs, ChatApp.Version) ? $"{info.Name} needs a newer AppleCat than this one. Update AppleCat first"
            : info.IsLibrary && !info.Libraries.IsDefaultOrEmpty ? $"{info.Name} is a library that needs another one, which can't be"
            : null;
    }

    internal string? WhyNot(ExtensionInfo info)
    {
        return WhyNotHere(info) is { } why ? why
            : !info.IsPlugin && LibraryName(info.Name) is { } known && info.IsLibrary != InfoOf(known, isPlugin: false).IsLibrary
                ? $"You have {(info.IsLibrary ? "a script that is" : "a library")} called {info.Name} already. Give it another name first"
            : Available(!info.IsPlugin).Contains(info.Name, StringComparer.OrdinalIgnoreCase) ? $"There is a {(info.IsPlugin ? "script" : "plugin")} called {info.Name} already"
            : null;
    }

    private string NotFor(string name) => $"{name} works only in {(app.Kind == ClientKind.Cli ? "the desktop version of AppleCat" : "the terminal version of AppleCat")}";

    private Task _installing = Task.CompletedTask;

    /// <summary>Installs a package, keeping its settings. Use InstallAsync from the window.</summary>
    public string? Install(ExtensionPackage package, bool loads) => Install(package, loads, [], replaces: false);

    internal string? Install(ExtensionPackage package, bool loads, IReadOnlyList<ExtensionPackage> libraries, bool replaces) =>
        !_installing.IsCompleted ? "Another extension is being installed" : InstallAsync(package, loads, libraries, replaces, inBackground: false).GetAwaiter().GetResult();

    /// <summary>Installs a package, and loads it if requested or if it was on. Returns what went wrong, or null.</summary>
    public Task<string?> InstallAsync(ExtensionPackage package, bool loads) => InstallAsync(package, loads, [], replaces: false);

    /// <summary>The same together with the libraries that it needs. Either all of them are there afterwards, or everything is as it was.</summary>
    /// <param name="replaces">The user agreed that the package takes the place of what they made or changed. That doesn't count for the libraries.</param>
    internal async Task<string?> InstallAsync(ExtensionPackage package, bool loads, IReadOnlyList<ExtensionPackage> libraries, bool replaces, bool inBackground = true)
    {
        // Two different scripts can bring along the same library. Give each install its turn.
        var before = _installing;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _installing = done.Task;
        try
        {
            await before;
            return app.IsLeaving ? "AppleCat is closing" : await PutInAsync(package, loads, libraries, replaces, inBackground);
        }
        finally
        {
            done.SetResult();
        }
    }

    private async Task<string?> PutInAsync(ExtensionPackage package, bool loads, IReadOnlyList<ExtensionPackage> libraries, bool replaces, bool inBackground)
    {
        List<ExtensionPackage> all = [.. libraries, package];
        if (all.Select(WhyNot).FirstOrDefault(p => p is not null) is { } problem)
        {
            return problem;
        }

        if (!replaces && Question(package) is { } question)
        {
            return $"{question}. To do that, type /script install FILE -yes, with the name of the file";
        }

        // Looked at again here, since a file can change while a package is on its way.
        if (all.Where(p => p.Sha256OnSite.Length > 0 && !(replaces && p == package)).Select(p => Refusal(p.Info)).FirstOrDefault(p => p is not null) is { } asked)
        {
            return asked;
        }

        if (all.Select(p => Keep(p.Info)).FirstOrDefault(p => p is not null) is { } unkept)
        {
            return unkept;
        }

        Task Files(Action change)
        {
            if (inBackground)
            {
                return Task.Run(change);
            }

            change();
            return Task.CompletedTask;
        }

        var changed = new Stack<Action<bool>>();
        var running = new HashSet<(string Name, bool IsPlugin)>();
        var before = new Dictionary<ExtensionConfig, (ExtensionOrigin? Origin, DateTimeOffset? RemovedAt, bool? WasPlugin)>();
        async Task<string?> Finish(bool undo, string? why, string? previous = null)
        {
            while (changed.TryPop(out var finish))
            {
                try
                {
                    await Files(() => finish(undo));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    app.Report(e);
                    previous = null;
                    why = $"{why} {(undo ? "The previous files couldn't be put back" : "The old files couldn't be taken away")}: {e.Message}";
                }
            }

            if (previous is not null)
            {
                why += $". So the {previous} from before is still there";
            }

            if (undo)
            {
                foreach (var (config, was) in before)
                {
                    (config.Origin, config.RemovedAt, config.WasPlugin) = was;
                }

                app.SaveSoon();
            }

            if (undo && !app.IsLeaving)
            {
                foreach (var (name, plugin) in running)
                {
                    if (app.Settings.Extensions.GetValueOrDefault(name) is { IsOn: true } && Load(name, plugin) is { } error)
                    {
                        why += $" {name} couldn't be loaded again: {error}";
                    }
                }
            }

            return why;
        }

        foreach (var part in libraries.Append(package))
        {
            var info = part.Info;
            if (info.Libraries.Select(WhyNoLibrary).FirstOrDefault(p => p is not null) is { } missing)
            {
                return await Finish(true, $"{info.Name} can't be installed. {missing}");
            }

            // A package may spell the same name differently. Keep the name used for its files and settings.
            var known = Available(info.IsPlugin).FirstOrDefault(n => n.Equals(info.Name, StringComparison.OrdinalIgnoreCase));
            var name = known ?? info.Name;
            if (info.IsPlugin && name != info.Name)
            {
                return await Finish(true, $"The plugin is called {name} here. Use a package with the same capital letters");
            }

            if (Find(name) is { } old)
            {
                running.Add((old.Name, old.IsPlugin));
                Unload(old);
            }

            var folder = info.IsPlugin ? PluginFolder : ScriptFolder;
            try
            {
                await Files(() => changed.Push(part.ReplaceIn(folder, name, waits: inBackground)));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                app.Report(e);
                return await Finish(true, $"{info.Name} couldn't be installed: {e.Message}");
            }

            var noted = ConfigOf(name);
            before.TryAdd(noted, (noted.Origin, noted.RemovedAt, noted.WasPlugin));
            NoteOrigin(part);
            if (app.IsLeaving)
            {
                return await Finish(true, "AppleCat is closing");
            }

            if (info.IsLibrary)
            {
                foreach (var user in UsersOf(info.Name).Where(u => Find(u) is { IsPlugin: false }))
                {
                    running.Add((user, false));
                }

                if (ReloadUsersOf(info.Name) is { } mistake)
                {
                    return await Finish(true, mistake, info.Name);
                }

                Change();
            }
            else if (loads || app.Settings.Extensions.GetValueOrDefault(name) is { IsOn: true })
            {
                if (Load(name, info.IsPlugin) is { } wrong)
                {
                    return known is not null
                        ? await Finish(true, $"{name} couldn't be loaded: {wrong}", name)
                        : await Finish(false, $"{info.Name} is installed, but couldn't be loaded: {wrong}");
                }
            }
            else
            {
                Change();
            }
        }

        return await Finish(false, null);
    }

    /// <summary>Unloads it and deletes its files. Its settings and what it kept stay. Returns what is wrong, or null.</summary>
    public string? Remove(string name, bool isPlugin) => Remove(name, isPlugin, deletesData: false);

    /// <summary>
    /// Turns it off and deletes its files and its secrets, after <see cref="AskRemoval"/> was asked. Its other data goes too
    /// if that is wanted. Returns what went wrong, or null. <see cref="Farewell"/> says what was deleted and what is still there.
    /// </summary>
    public string? Remove(string name, bool isPlugin, bool deletesData)
    {
        if (ExtensionInfo.IsReserved(name) || Available(isPlugin).FirstOrDefault(n => n.Equals(name, StringComparison.OrdinalIgnoreCase)) is not { } known)
        {
            return $"There is no {(isPlugin ? "plugin" : "script")} {name}";
        }

        if (!isPlugin && InfoOf(known, isPlugin).IsLibrary && UsersOf(known) is { Count: > 0 } users)
        {
            return $"{known} can't be removed, because {Wording.And(users)} {(users.Count == 1 ? "needs" : "need")} it";
        }

        if (Find(known) is { } loaded && loaded.IsPlugin == isPlugin)
        {
            TurnOff(known);
        }

        // One that couldn't be loaded isn't tried again either.
        if (app.Settings.Extensions.GetValueOrDefault(known) is { IsOn: true } kept)
        {
            kept.IsOn = false;
            app.SaveSoon();
        }

        var isInTrash = false;
        try
        {
            if (isPlugin)
            {
                Directory.Delete(Path.Combine(PluginFolder, known), recursive: true);
            }
            else
            {
                // The script last, so that it can be removed again when this doesn't work.
                ExtensionPackage.Delete(Path.Combine(ScriptFolder, known));
                var script = Path.Combine(ScriptFolder, known + ".js");
                isInTrash = Trash?.Take(script) == true;
                if (!isInTrash)
                {
                    File.Delete(script);
                }
            }

            var problem = Part(known, isPlugin, deletesData);
            _trashed = isInTrash ? known : null;
            return problem;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            app.Report(e);
            return $"{known} couldn't be removed: {e.Message}";
        }
        finally
        {
            Change();
        }
    }

    public void Unload(Extension extension)
    {
        ArgumentNullException.ThrowIfNull(extension);
        var at = _loaded.FindIndex(l => l.Extension == extension);
        if (at < 0)
        {
            return;
        }

        NoteShortcuts(extension);
        var runner = _loaded[at].Runner;
        _loaded.RemoveAt(at);
        extension.Unload();
        try
        {
            runner.Dispose();
        }
#pragma warning disable CA1031 // A plugin does this too.
        catch (Exception e)
#pragma warning restore CA1031
        {
            Report(extension, e);
        }

        app.UpdateRawLines();
        UpdateConnecting();
        Change();
    }

    /// <summary>Runs a piece of script by itself. What it makes stays, for the next piece.</summary>
    internal string Evaluate(string text)
    {
        const string Name = "eval";
        if (Find(Name) is null)
        {
            var extension = new Extension(this, Name, isPlugin: false, Path.Combine(ScriptFolder, "data", Name));
            var runner = new ScriptRunner(extension, "");
            _loaded.Add((extension, runner));
            runner.Start();
        }

        return _loaded.Find(l => l.Extension.Name == Name).Runner is ScriptRunner own ? own.Evaluate(text) : throw new InvalidOperationException("A plugin is called eval");
    }

    internal bool WantsRawLines => Loaded.Any(e => e.WantsRawLines);

    internal static string WordsOf(Exception e) => Words(e);

    internal void UnloadAll()
    {
        foreach (var extension in Loaded.Reverse().ToList())
        {
            Unload(extension);
        }
    }

    /// <summary>The library of a plugin: the one for this system, when it has one of its own, or else the one for all.</summary>
    private string PluginPath(string name)
    {
        var folder = Path.Combine(PluginFolder, name);
        return ExtensionInfo.Here is { } system && Path.Combine(folder, system, name + ".dll") is var own && File.Exists(own) ? own : Path.Combine(folder, name + ".dll");
    }

    internal void Change() => Changed?.Invoke();

    /// <summary>What went wrong in them since AppleCat started, the latest last.</summary>
    internal ImmutableArray<(DateTimeOffset At, string Name, string Text)> Mistakes { get; private set; } = [];

    private void Note(string name, string text) => Mistakes = [.. Mistakes.TakeLast(99), (app.Clock.GetUtcNow(), name, text)];

    internal void Report(Extension extension, Exception mistake)
    {
        if (!extension.IsPlugin && ScriptRunner.IsRunaway(mistake) && !extension.IsUnloaded)
        {
            extension.Config.IsOn = false;
            Unload(extension);
        }

        // Two mistakes can take turns, and one can have different words each time.
        var text = Words(mistake);
        if (!_reported.TryGetValue(extension.Name, out var recent))
        {
            _reported[extension.Name] = recent = [];
        }

        recent.RemoveAll(last => app.Clock.GetElapsedTime(last.At) >= TimeSpan.FromMinutes(10));
        if (recent.Count >= 3 || recent.Any(last => last.Text == text))
        {
            return;
        }

        recent.Add((text, app.Clock.GetTimestamp()));
        Note(extension.Name, text);
        app.Report(new ExtensionMistake(extension, mistake));
        app.Announcer.Problem($"{extension.Name}: {text}");
    }

    private static string Words(Exception e) => ScriptRunner.Words(e) ?? (e is System.Reflection.TargetInvocationException { InnerException: { } inner } ? inner.Message : e.Message);

    // ---- Listening.

    private List<(Extension Extension, T Run)> Hooks<T>(Func<Extension, List<Hook<T>>> which)
    {
        // A copy, since any of them can load, unload and add.
        var all = new List<(Extension, T, int)>();
        foreach (var (extension, _) in _loaded)
        {
            foreach (var hook in which(extension))
            {
                all.Add((extension, hook.Run, hook.Priority));
            }
        }

        return all.Count == 0 ? [] : [.. all.OrderByDescending(h => h.Item3).Select(h => (h.Item1, h.Item2))];
    }

    /// <summary>Lets them see and change an event. Null when one of them stopped it. Passwords are out of it by now.</summary>
    internal IrcEvent? Filter(ChatNetwork network, IrcEvent happened)
    {
        app.Debugging.Happened(network, happened);
        foreach (var (extension, run) in Hooks(e => e.Events))
        {
            if (extension.Guard(() => run(network, happened), happened) is not { } next)
            {
                return null;
            }

            happened = next;
        }

        return happened;
    }

    // ---- Loading again what its maker saves.

    private readonly Dictionary<(string Name, bool IsPlugin), (DateTime Loaded, DateTime Seen, Conversation Where)> _watched = [];

    /// <summary>What is loaded again whenever its file changes.</summary>
    public IEnumerable<string> Watched(bool isPlugin) => _watched.Keys.Where(k => k.IsPlugin == isPlugin).Select(k => k.Name).Order(StringComparer.OrdinalIgnoreCase);

    /// <summary>Loads it again whenever its file changes from now on, and tells there. Gives its name, or null when there is none.</summary>
    public string? Watch(string name, bool isPlugin, Conversation where)
    {
        if (Available(isPlugin).FirstOrDefault(n => n.Equals(name, StringComparison.OrdinalIgnoreCase)) is not { } known)
        {
            return null;
        }

        var time = TimeOf(known, isPlugin);
        _watched[(known, isPlugin)] = (time, time, where);
        return known;
    }

    public bool Unwatch(string name, bool isPlugin) =>
        _watched.Keys.FirstOrDefault(k => k.IsPlugin == isPlugin && k.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { Name: not null } known && _watched.Remove(known);

    /// <summary>Why a script can't be tried out now, or null when it can.</summary>
    public string? WhyNoTrial(string name) =>
        !Available(isPlugin: false).Contains(name, StringComparer.OrdinalIgnoreCase) ? $"There is no script {name}"
        : InfoOf(name, isPlugin: false).IsLibrary ? $"{name} is a library, which does nothing by itself. Test a script that uses it"
        : _isTrying ? "Another test still runs" : null;

    /// <summary>
    /// Tries out a script in a pretend channel, with an AppleCat of its own that reaches nothing of the user's, and tells what went
    /// wrong, one thing in a line. That takes a few seconds, or about a minute at most, on another thread.
    /// </summary>
    /// <exception cref="IOException">It couldn't be tried out.</exception>
    public async Task<IReadOnlyList<string>> TryOutAsync(string name)
    {
        if (WhyNoTrial(name) is { } why)
        {
            throw new IOException(why);
        }

        _isTrying = true;
        try
        {
            var one = Available(isPlugin: false).First(n => n.Equals(name, StringComparison.OrdinalIgnoreCase));
            var result = await ScriptTrial.RunAsync(app, one);
            var tried = result.Tried.ToList();
            if (result.Examples > 0)
            {
                tried.Insert(0, $"{Wording.Count(result.Examples, "example", "examples")} from its help");
            }

            var summary = tried.Count == 0 ? "It couldn't be loaded" : $"It was tried with {Wording.And(tried)}";
            return
            [
                result.Problems.Count == 0 ? $"{one}: nothing went wrong" : $"{one}: {Wording.Count(result.Problems.Count, "thing", "things")} to mend",
                .. result.Problems,
                .. result.Notes,
                $"{summary} and sent {Wording.Count(result.Said.Count, "message", "messages")}. "
                    + "Websites and programs weren't there, and whether it is fun or right only people can tell",
            ];
        }
        finally
        {
            _isTrying = false;
        }
    }

    /// <summary>What its maker would want to mend in one of them, or nothing.</summary>
    public IReadOnlyList<string> Check(string name, bool isPlugin)
    {
        try
        {
            List<string> found = isPlugin ? ExtensionCheck.Plugin(Path.Combine(PluginFolder, name)) : ExtensionCheck.Script(ScriptPath(name));

            // What it adds is only known once it is loaded.
            return Find(name) is { } loaded && loaded.IsPlugin == isPlugin ? [.. found, .. ExtensionHelp.Missing(loaded)] : found;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return [e.Message];
        }
    }

    internal void Reload()
    {
        foreach (var (key, (loaded, seen, where)) in _watched.ToList())
        {
            var now = TimeOf(key.Name, key.IsPlugin);
            _watched[key] = (loaded, now, where);

            // Once it stays the same, since an editor or a compiler can take a while to write it.
            if (now != loaded && now == seen && now != default)
            {
                _watched[key] = (now, now, where);
                app.Write(where, [Load(key.Name, key.IsPlugin) is { } wrong ? $"{key.Name} wasn't loaded again: {wrong}" : $"{key.Name} loaded again"], interrupts: false);
            }
        }
    }

    private DateTime TimeOf(string name, bool isPlugin)
    {
        var path = isPlugin ? PluginPath(name) : ScriptPath(name);
        return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : default;
    }

    internal string? OnTyped(Conversation where, string text) => Change(Hooks(e => e.Typed), h => t => h(where, t), text);

    internal string? OnSending(Conversation where, string text)
    {
        if (_isSending)
        {
            // Said by one of them because of what is being said. That can't go on forever.
            return text;
        }

        _isSending = true;
        try
        {
            return Change(Hooks(e => e.Sending), h => t => h(where, t), text);
        }
        finally
        {
            _isSending = false;
        }
    }

    internal string? OnSpoken(string text)
    {
        if (_isSpeaking)
        {
            return text;
        }

        _isSpeaking = true;
        try
        {
            return Change(Hooks(e => e.Spoken), h => h, text);
        }
        finally
        {
            _isSpeaking = false;
        }
    }

    internal bool OnSound(SoundEvent sound) => Hooks(e => e.Sounds).TrueForAll(h => h.Extension.Guard(() => h.Run(sound), true));

    internal void OnLine(Conversation where, ChatLine line)
    {
        // What one of them adds because of a line is no news to any of them.
        if (_isOnLine)
        {
            return;
        }

        _isOnLine = true;
        try
        {
            Tell(Hooks(e => e.Lines), h => h(where, line));
        }
        finally
        {
            _isOnLine = false;
        }
    }

    /// <summary>What they want done with a message that is about to be shown.</summary>
    internal Treatment OnShowing(Conversation where, ChatLine line)
    {
        var all = Treatment.Usual;
        foreach (var (extension, run) in Hooks(e => e.Showing))
        {
            all |= extension.Guard(() => run(where, line), Treatment.Usual);
        }

        return all;
    }

    // Networks ask from threads of their own, so they get copies.
    private volatile ImmutableHashSet<string> _capabilities = ImmutableHashSet<string>.Empty;
    private volatile bool _makesSecrets;

    internal void UpdateConnecting()
    {
        _capabilities = Loaded.SelectMany(e => e.Capabilities).ToImmutableHashSet(StringComparer.OrdinalIgnoreCase);
        _makesSecrets = Loaded.Any(e => e.Connecting.Count > 0);
    }

    private static readonly TimeSpan MostPreparing = TimeSpan.FromSeconds(10);

    /// <summary>Lets extensions look up what their variables in a text stand for, before it is filled in.</summary>
    /// <param name="space">Whose text it is. That extension has looked already.</param>
    internal async Task PrepareAsync(string text, string? space = null)
    {
        if (!text.Contains('$', StringComparison.Ordinal) || !Loaded.Any(e => e.Preparing.Count > 0))
        {
            return;
        }

        var wanted = Variables.NamesIn(text).Select(n => n.Split('.', 2)).Where(n => n.Length == 2).ToLookup(n => n[0], n => n[1], StringComparer.OrdinalIgnoreCase);
        List<Task> all = [];
        foreach (var (extension, run) in Hooks(e => e.Preparing))
        {
            var names = extension.VariableSpace.Equals(space, StringComparison.OrdinalIgnoreCase) ? [] : wanted[extension.VariableSpace].Where(extension.HasVariable).ToHashSet(StringComparer.Ordinal);
            if (names.Count > 0)
            {
                all.Add(RunAsync(extension, run, names));
            }
        }

        if (all.Count > 0)
        {
            try
            {
                await Task.WhenAll(all).WaitAsync(MostPreparing, app.Clock);
            }
            catch (TimeoutException)
            {
                // There is what was known before, or nothing.
            }
        }

        static async Task RunAsync(Extension extension, Func<IReadOnlySet<string>, Task> run, IReadOnlySet<string> names)
        {
            try
            {
                await run(names);
            }
#pragma warning disable CA1031 // The text is filled in all the same.
            catch (Exception e)
#pragma warning restore CA1031
            {
                extension.Report(e);
            }
        }
    }

    internal bool WantsCapability(string name) => _capabilities.Contains(name);

    /// <summary>Asks for a network's password on AppleCat's own thread, whichever this is called from.</summary>
    internal Func<CancellationToken, Task<FreshSecrets?>> SecretsFor(ChatNetwork network)
    {
        var here = SynchronizationContext.Current;
        return cancellation =>
        {
            if (!_makesSecrets)
            {
                return Task.FromResult<FreshSecrets?>(null);
            }

            if (here is null)
            {
                return AskAsync(network, cancellation);
            }

            var answer = new TaskCompletionSource<FreshSecrets?>(TaskCreationOptions.RunContinuationsAsynchronously);
            here.Post(_ => _ = PassOnAsync(), null);
            return answer.Task;

            async Task PassOnAsync()
            {
                try
                {
                    answer.TrySetResult(await AskAsync(network, cancellation));
                }
#pragma warning disable CA1031 // The network tells what went wrong.
                catch (Exception e)
#pragma warning restore CA1031
                {
                    answer.TrySetException(e);
                }
            }
        };
    }

    private async Task<FreshSecrets?> AskAsync(ChatNetwork network, CancellationToken cancellation)
    {
        foreach (var (extension, run) in Hooks(e => e.Connecting))
        {
            if (!extension.IsUnloaded && await run(network, cancellation) is { } fresh)
            {
                return fresh;
            }
        }

        return null;
    }

    internal void OnFile(FileTransfer transfer) => Tell(Hooks(e => e.Files), h => h(transfer));

    internal IReadOnlyList<string> OnComplete(Conversation where, string before, string word, IReadOnlyList<string> choices)
    {
        foreach (var (extension, run) in Hooks(e => e.Completing))
        {
            var now = choices;
            choices = extension.Guard(() => run(where, before, word, now), now);
        }

        return choices;
    }

    internal void OnSwitched(Conversation? where) => Tell(Hooks(e => e.Switched), h => h(where));

    private static string? Change<T>(List<(Extension Extension, T Run)> hooks, Func<T, Func<string, string?>> with, string text)
    {
        string? now = text;
        foreach (var (extension, run) in hooks)
        {
            var before = now;
            now = extension.Guard(() => with(run)(before), before);
            if (now is null)
            {
                return null;
            }
        }

        return now;
    }

    private static void Tell<T>(List<(Extension Extension, T Run)> hooks, Action<T> with)
    {
        foreach (var (extension, run) in hooks)
        {
            extension.Guard(() =>
            {
                with(run);
                return true;
            }, false);
        }
    }

    // ---- Commands and time.

    /// <summary>A command by its name, unless it is that command asking, which means AppleCat's own.</summary>
    internal Command? FindCommand(string name, Extension? owner = null)
    {
        if (_running.Value?.Contains(name) == true)
        {
            return null;
        }

        foreach (var extension in Loaded)
        {
            if ((owner is null || owner == extension)
                && extension.OwnCommands.Find(c => c.Command.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } found)
            {
                return found.Command with { Run = c => Run(extension, found.Command, c) };
            }
        }

        return null;
    }

    private Task<bool> Run(Extension extension, Command command, CommandCall call)
    {
        // Goes along with whatever the command waits for, but not back to who runs it.
        var before = _running.Value;
        _running.Value = (before ?? ImmutableHashSet.Create<string>(StringComparer.OrdinalIgnoreCase)).Add(command.Name);
        try
        {
            return Watch(extension, extension.Guard(() => command.Run(call), Task.FromResult(false)));
        }
        finally
        {
            _running.Value = before;
        }
    }

    private static async Task<bool> Watch(Extension extension, Task<bool> running)
    {
        try
        {
            return await running;
        }
#pragma warning disable CA1031 // As in Guard.
        catch (Exception e)
#pragma warning restore CA1031
        {
            extension.Report(e);
            return false;
        }
    }

    internal void Tick()
    {
        foreach (var extension in Loaded.ToList())
        {
            foreach (var timer in extension.Timers.Where(t => app.Clock.GetElapsedTime(t.At) >= t.Time).ToList())
            {
                if (!extension.Timers.Contains(timer))
                {
                    continue;
                }

                timer.At = app.Clock.GetTimestamp();
                if (!timer.IsRepeated)
                {
                    extension.Timers.Remove(timer);
                }

                extension.Guard(() =>
                {
                    timer.Run();
                    return true;
                }, false);
            }
        }
    }
}
