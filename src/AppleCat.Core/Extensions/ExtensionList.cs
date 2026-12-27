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

using AppleCat.Irc.Session;

namespace AppleCat.Core.Extensions;

/// <summary>The scripts and plugins that are loaded, and the places where they hear of things.</summary>
public sealed class ExtensionList(ChatApp app)
{
    private readonly List<(Extension Extension, IDisposable Runner)> _loaded = [];
    private readonly HashSet<string> _running = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string Text, long At)> _reported = [];
    private bool _isSending;
    private bool _isSpeaking;
    private bool _isOnLine;

    internal ChatApp App => app;

    public IEnumerable<Extension> Loaded => _loaded.Select(l => l.Extension);

    /// <summary>Commands, actions or settings came or went.</summary>
    public event Action? Changed;

    public string ScriptFolder => Path.Combine(app.DataFolder, "scripts");

    public string PluginFolder => Path.Combine(app.DataFolder, "plugins");

    /// <summary>Where the plugins are that come with the program, or empty. The user's own go before them.</summary>
    public string OwnPluginFolder { get; set; } = "";

    public IEnumerable<ClientAction> Actions => Loaded.SelectMany(e => e.Actions);

    internal IEnumerable<NamedSetting<Preferences>> Settings => Loaded.SelectMany(e => e.Settings);

    internal IEnumerable<ExtensionCommand> Commands => Loaded.SelectMany(e => e.Commands);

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
        if (isPlugin)
        {
            return [.. PluginsIn(PluginFolder).Union(PluginsIn(OwnPluginFolder), StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];
        }

        try
        {
            return [.. Directory.EnumerateFiles(ScriptFolder, "*.js").Select(f => Path.GetFileNameWithoutExtension(f)).Order(StringComparer.OrdinalIgnoreCase)];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Mostly because there is no such folder yet.
            return [];
        }
    }

    private static List<string> PluginsIn(string folder)
    {
        try
        {
            return folder.Length == 0 ? [] : [.. Directory.EnumerateDirectories(folder).Select(d => Path.GetFileName(d)).Where(n => File.Exists(Path.Combine(folder, n, n + ".dll")))];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public Extension? Find(string name) => Loaded.FirstOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Loads those that were on the last time.</summary>
    public void Start()
    {
        foreach (var isPlugin in new[] { true, false })
        {
            foreach (var name in Available(isPlugin).Where(n => app.Settings.Extensions.GetValueOrDefault(n)?.IsOn == true).ToList())
            {
                Load(name, isPlugin);
            }
        }
    }

    /// <summary>Loads a script or plugin, anew if it is loaded already. Returns what is wrong, or null.</summary>
    public string? Load(string name, bool isPlugin)
    {
        if (Available(isPlugin).FirstOrDefault(n => n.Equals(name, StringComparison.OrdinalIgnoreCase)) is not { } known)
        {
            return $"There is no {(isPlugin ? "plugin" : "script")} {name} in {(isPlugin ? PluginFolder : ScriptFolder)}";
        }

        if (Find(known) is { } old)
        {
            if (old.IsPlugin != isPlugin)
            {
                return $"There is a {(old.IsPlugin ? "plugin" : "script")} called {known} already";
            }

            Unload(old);
        }

        var extension = new Extension(this, known, isPlugin, Path.Combine(isPlugin ? PluginFolder : ScriptFolder, "data", known));
        IDisposable? runner = null;
        try
        {
            runner = isPlugin ? new PluginRunner(PluginPath(known)) : new ScriptRunner(extension, File.ReadAllText(Path.Combine(ScriptFolder, known + ".js")));

            // It is in the list before it starts, since what it does then can reach it.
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
            _loaded.RemoveAll(l => l.Extension == extension);
            extension.Unload();
            runner?.Dispose();
            Change();
            return Words(e);
        }

        extension.Config.IsOn = true;
        app.SaveSoon();
        Change();
        return null;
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
    }

    /// <summary>What it is, does and uses, for the user to read.</summary>
    public string Describe(string name, bool isPlugin)
    {
        var loaded = Find(name) is { } found && found.IsPlugin == isPlugin ? found : null;
        var parts = new List<string> { loaded is null ? "Not loaded" : "Loaded" };
        if (isPlugin)
        {
            var path = PluginPath(name);
            if (File.Exists(path) && System.Diagnostics.FileVersionInfo.GetVersionInfo(path).Comments is { Length: > 0 } about)
            {
                parts.Insert(0, about.TrimEnd('.'));
            }

            parts.Add(OwnPluginFolder.Length > 0 && path.StartsWith(OwnPluginFolder, StringComparison.Ordinal) ? "Comes with AppleCat" : "A plugin can do anything that AppleCat can");
        }
        else
        {
            var facts = FactsOf(name);
            if (facts.About.Length > 0)
            {
                parts.Insert(0, facts.About.TrimEnd('.'));
            }

            var uses = facts.Uses.Union(loaded?.Uses ?? []);
            parts.Add(facts.Problem is { } problem ? "It has a mistake: " + problem : uses.Count == 0 ? "Uses nothing outside AppleCat" : "Uses " + Wording.And(uses));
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
            Add("In the Tools menu", loaded.Actions.Select(a => a.Keys.Length > 0 ? $"{a.About} ({a.Keys})" : a.About));
            Add("Settings", loaded.Settings.Select(s => s.Name));
            Add("Listens to", loaded.ListensTo);
        }

        return string.Join(". ", parts) + ".";
    }

    /// <summary>What to say once it is loaded.</summary>
    public string Greeting(string name) => Find(name) is not { } loaded ? name
        : loaded.IsPlugin || loaded.Uses.Count == 0 ? $"{loaded.Name} loaded" : $"{loaded.Name} loaded. It uses {Wording.And(loaded.Uses)}";

    private ScriptFacts FactsOf(string name)
    {
        try
        {
            return ScriptFacts.Of(File.ReadAllText(Path.Combine(ScriptFolder, name + ".js")));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new("", [], e.Message);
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

    private string PluginPath(string name) =>
        Path.Combine(PluginFolder, name, name + ".dll") is var path && (OwnPluginFolder.Length == 0 || File.Exists(path)) ? path : Path.Combine(OwnPluginFolder, name, name + ".dll");

    internal void Change() => Changed?.Invoke();

    internal void Report(Extension extension, Exception mistake)
    {
        // The same one again and again is only told once in a while.
        var text = Words(mistake);
        if (_reported.TryGetValue(extension.Name, out var last) && last.Text == text && app.Clock.GetElapsedTime(last.At) < TimeSpan.FromMinutes(1))
        {
            return;
        }

        _reported[extension.Name] = (text, app.Clock.GetTimestamp());
        app.Report(mistake);
        if (!extension.IsPlugin && ScriptRunner.IsRunaway(mistake) && !extension.IsUnloaded)
        {
            extension.Config.IsOn = false;
            Unload(extension);
        }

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
    internal Command? FindCommand(string name)
    {
        if (_running.Contains(name))
        {
            return null;
        }

        foreach (var extension in Loaded)
        {
            if (extension.Commands.Find(c => c.Command.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } found)
            {
                return found.Command with { Run = c => Run(extension, found.Command, c) };
            }
        }

        return null;
    }

    private Task<bool> Run(Extension extension, Command command, CommandCall call)
    {
        _running.Add(command.Name);
        try
        {
            return Watch(extension, extension.Guard(() => command.Run(call), Task.FromResult(false)));
        }
        finally
        {
            _running.Remove(command.Name);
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
