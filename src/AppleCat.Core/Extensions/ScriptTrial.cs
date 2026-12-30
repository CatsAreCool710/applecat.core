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

using System.Collections.Concurrent;
using System.Globalization;
using AppleCat.Irc.Net;
using Jint.Runtime;

namespace AppleCat.Core.Extensions;

/// <summary>What was found when a script was tried out.</summary>
/// <param name="Examples">How many examples of its help were typed.</param>
/// <param name="Said">The messages that it sent, each with what was going on.</param>
/// <param name="Problems">What went wrong, each once.</param>
/// <param name="Notes">What may be right, but whoever wrote it should know.</param>
public sealed record TrialResult(int Examples, IReadOnlyList<string> Said, IReadOnlyList<string> Problems, IReadOnlyList<string> Notes)
{
    internal IReadOnlyList<string> Tried { get; init; } = [];
}

/// <summary>
/// Tries out a script in an AppleCat of its own, with a pretend channel, on a thread of its own. It types the examples of the
/// script's help, and has done to it what happens in every channel sooner or later: a bot, a new nick, a lost connection,
/// leaving in the middle, and unloading. Nothing of the user's is touched: there are no websites, no programs, and no
/// files but the script's own.
/// </summary>
internal sealed class ScriptTrial : IDisposable
{
    /// <summary>What people say in games, votes and the like, and what nobody thinks of.</summary>
    private static readonly string[] Talk =
    [
        "in", "yes", "1", "a", "cat", "hit", "stop", "help", "hello everyone", "7 of hearts", "pass", "__proto__", "constructor", "$(whoami) $nick ${text}", "\u0002\u000304bold red\u000f", "🎉 é ß İ",
        "x", "-1", "0", "999999999999999999999", "a very long message " + "that goes on and on ",
    ];

    private static readonly TimeSpan Longest = TimeSpan.FromSeconds(75);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"applecat-trial-{Guid.NewGuid():N}");
    private readonly string _name;
    private readonly TrialClock _clock = new();
    private readonly Silent _silent = new();
    private readonly TrialServer _server = new();
    private readonly ChatApp _app;
    private readonly long _began = TimeProvider.System.GetTimestamp();
    private readonly List<string> _problems = [];
    private readonly List<string> _notes = [];
    private string _doing = "it is loaded";
    private int _examples;
    private readonly List<string> _tried = [];
    private readonly List<string> _said = [];

    private ScriptTrial(string from, string name, ClientKind kind, IEnumerable<string> libraries)
    {
        _name = name;
        try
        {
            CopyScripts(from, libraries.Prepend(name));
            _app = MakeApp(kind);
        }
        catch
        {
            Dispose();
            throw;
        }

        _app.Failed += Failed;
    }

    private void CopyScripts(string from, IEnumerable<string> scriptsToCopy)
    {
        var scripts = Directory.CreateDirectory(Path.Combine(_folder, "scripts")).FullName;
        foreach (var one in scriptsToCopy)
        {
            File.Copy(Path.Combine(from, one + ".js"), Path.Combine(scripts, one + ".js"));
            foreach (var file in ExtensionInfo.OfScript(one, File.ReadAllText(Path.Combine(from, one + ".js"))).Files.Select(f => f.Name))
            {
                // What comes with it, such as a list of words. What it saved for the user stays with the user.
                var (source, target) = (Path.Combine(from, one, file), Path.Combine(scripts, one, file));
                if (File.Exists(source))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Copy(source, target);
                }
            }
        }
    }

    private ChatApp MakeApp(ClientKind kind)
    {
        var settings = new Settings
        {
            Networks =
            [
                new NetworkConfig { Name = "Trial", Host = "127.0.0.1", Port = _server.Port, UseTls = false, Nick = "me", Channels = [new ChannelConfig { Name = TrialServer.Channel }] },
            ],
        };
        return new ChatApp(settings, null, new MemorySecretStore(), new MemorySecurePromiseStore(), new HistoryStore(null), _silent, _clock)
        {
            IsActive = true,
            Kind = kind,
            TrialPort = _server.Port,
            Pace = SendPace.None,
            WebHandler = new NoWeb(),
            DataFolder = _folder,
            UsualLogFolder = Path.Combine(_folder, "logs"),
        };
    }

    private ChatNetwork Network => _app.Networks[0];

    private bool IsLate => TimeProvider.System.GetElapsedTime(_began) > Longest;

    /// <summary>Tries out one of the user's scripts. The user's own AppleCat goes on meanwhile.</summary>
    public static Task<TrialResult> RunAsync(ChatApp user, string name)
    {
        var all = user.Extensions;
        var info = all.InfoOf(name, isPlugin: false);
        var (folder, kind) = (all.ScriptFolder, user.Kind);
        string[] libraries = [.. info.Libraries.Select(l => all.LibraryName(l.Name)).OfType<string>().Where(l => !l.Equals(name, StringComparison.OrdinalIgnoreCase))];
        return OwnThread.Run(async () =>
        {
            using var trial = new ScriptTrial(folder, name, kind, libraries);
            try
            {
                return await trial.TryAsync();
            }
            finally
            {
                trial._server.Hang();
                trial._app.Failed -= trial.Failed;
                await trial._app.DisposeAsync();
            }
        });
    }

    public void Dispose()
    {
        _server.Dispose();
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Something is still open in the temporary folder, which the system empties by itself.
        }
    }

    private async Task<TrialResult> TryAsync()
    {
        _problems.AddRange(_app.Extensions.Check(_name, isPlugin: false));
        await Network.ConnectAsync();
        if (!await UntilAsync(() => Channel is { IsIn: true } && Network.IsConnected))
        {
            throw new IOException("The pretend channel couldn't be opened");
        }

        _app.Current = Channel;
        if (_app.Extensions.Load(_name, isPlugin: false) is { } mistake)
        {
            Problem(mistake);
            return Result();
        }

        if (Script is not { } script)
        {
            return Result();
        }

        // Nobody has asked it for anything yet.
        _doing = "others talk";
        _tried.Add("people who talk");
        await TalkAsync();
        if (Stopped())
        {
            return Result();
        }
        await PassAsync(60);
        if (Stopped())
        {
            return Result();
        }
        if (Sent() is { Count: > 0 } unasked)
        {
            _notes.Add($"It says something before you ask it to, such as {Quoted(unasked[0].Text)}. Say so in its help, and let people turn that off");
        }

        var games = await ExamplesAsync(script);
        if (Stopped())
        {
            return Result();
        }
        foreach (var example in games.Take(2))
        {
            await SituationsAsync(example);
            if (Stopped())
            {
                return Result();
            }
        }

        if (games.Count == 0)
        {
            await LoseAsync();
            if (Stopped())
            {
                return Result();
            }
        }

        _doing = "it is unloaded";
        _tried.Add("unloading");
        if (Script is { } loaded)
        {
            _app.Extensions.Unload(loaded);
        }

        await SettleAsync();
        Sent();
        await TalkAsync();
        await PassAsync(120);
        if (Sent().Count > 0)
        {
            Problem("It still sends messages after it was unloaded");
        }

        return Result();
    }

    private Conversation? Channel => Network.Find(TrialServer.Channel);

    private Extension? Script => _app.Extensions.Find(_name);

    private bool Stopped()
    {
        if (Script is not null)
        {
            return false;
        }

        if (!_problems.Exists(p => p.Contains("too long", StringComparison.OrdinalIgnoreCase)))
        {
            Problem($"While {_doing}: it was unloaded because it took too long");
        }

        return true;
    }

    private TrialResult Result()
    {
        if (IsLate)
        {
            _notes.Add("The time was up before everything was tried");
        }

        return new(_examples, _said, [.. _problems.Distinct()], [.. _notes.Distinct()]) { Tried = [.. _tried.Distinct()] };
    }

    /// <summary>Types each example of its help, in the channel and in a private chat. Gives those that something goes on after, such as a game.</summary>
    private async Task<List<string>> ExamplesAsync(Extension script)
    {
        var games = new List<string>();
        var own = script.Commands.Select(c => c.Command).ToList();
        var chat = Network.OpenChat("ann");
        foreach (var command in own)
        {
            // Without an example the command alone has to do.
            var examples = ExtensionHelp.OfCommand(script, command)?.Examples.Select(e => e.Text).Where(t => t.StartsWith('/')).ToList() is { Count: > 0 } some ? some : ["/" + command.Name];
            foreach (var example in examples.Where(e => IsOwn(e, own)).Distinct())
            {
                if (IsLate)
                {
                    return games;
                }

                _examples++;
                foreach (var where in new[] { Channel, chat }.OfType<Conversation>())
                {
                    _app.Current = where;
                    _doing = $"you type {example} in {where.Name}";
                    Sent();
                    var lines = Lines();
                    var timers = script.Timers.Select(t => t.Number).ToHashSet();
                    var done = await TypeAsync(example, where);
                    await SettleAsync();
                    if (Stopped())
                    {
                        return games;
                    }
                    if (done == false && Lines() == lines)
                    {
                        Problem($"{example} does nothing in {where.Name}, and doesn't say why");
                    }

                    // Something goes on now when it waits, or when it answers what others say.
                    CountFlood(example);
                    var goesOn = script.Timers.Any(t => !timers.Contains(t.Number));
                    _doing = $"others answer {example}";
                    await TalkAsync();
                    if (Stopped())
                    {
                        return games;
                    }
                    await PassAsync(2);
                    if (Stopped())
                    {
                        return games;
                    }
                    goesOn |= CountFlood(example) > 0;
                    if (where == Channel && goesOn && !games.Exists(g => Head(g) == Head(example)))
                    {
                        games.Add(example);
                    }

                    await PassAsync(30);
                    if (Stopped())
                    {
                        return games;
                    }
                    CountFlood(example);
                    foreach (var ending in new[] { " stop", " off" })
                    {
                        if (goesOn)
                        {
                            await TypeAsync($"/{command.Name}{ending}", where);
                            await SettleAsync();
                            if (Stopped())
                            {
                                return games;
                            }
                        }
                    }

                    CountFlood(example);
                }
            }
        }

        _app.Current = Channel;
        await PassAsync(1200);
        CountFlood("the examples");
        return games;
    }

    /// <summary>What happens in the middle of a game or the like, which one example begins.</summary>
    private async Task SituationsAsync(string example)
    {
        if (!await BeginAsync(example))
        {
            return;
        }

        // Two bots that answer each other never stop, and a bot is no player.
        _doing = $"a bot talks after {example}";
        _tried.Add("a bot");
        var answers = 0;
        var isReached = true;
        foreach (var text in Talk.Take(12).Concat(Sent().Select(s => s.Text).Take(3)))
        {
            await _server.SayAsync(TrialServer.Bot, text);
            // Give the reply time to reach the server before the next timer runs.
            await SettleAsync();
            isReached = !Stopped() && await _server.SentAsync(Network);
            answers += Sent().Count;
            if (!isReached)
            {
                break;
            }

            await PassAsync(1);
            isReached = !Stopped() && await _server.SentAsync(Network);
            Sent();
            if (!isReached)
            {
                break;
            }
        }

        if (answers > 2)
        {
            Problem($"It answers a bot after {example}. Two bots that answer each other never stop. message.isTalk is true only for what people say");
        }

        if (!isReached)
        {
            // What was found until here counts all the same.
            if (!Stopped())
            {
                _notes.Add($"The pretend network took too long to answer, so not everything was tried after {example}. Try again when the computer has less to do");
            }

            return;
        }

        _doing = $"someone changes their nick after {example}";
        _tried.Add("a new nick");
        await _server.SayAsync("ann", "in");
        await _server.SayAsync("ann", "1");
        await _server.RenameAsync("ann", "anna");
        await _server.SayAsync("anna", "2");
        await _server.QuitAsync("carol");
        await PassAsync(20);
        if (Stopped())
        {
            return;
        }
        await _server.RenameAsync("anna", "ann");
        await _server.JoinAsync("carol");
        await SettleAsync();
        if (Stopped())
        {
            return;
        }

        CountFlood(example);
        await LoseAsync();
        if (Stopped())
        {
            return;
        }
        await TypeAsync($"/{Head(example)} stop", Channel!);
        await PassAsync(1200);
        if (Stopped())
        {
            return;
        }

        // Left in the middle, it has nobody to talk to any more.
        if (await BeginAsync(example))
        {
            _doing = $"you leave the channel after {example}";
            _tried.Add("leaving");
            await TypeAsync($"/part {TrialServer.Channel}", Channel!);
            await UntilAsync(() => Channel is not { IsIn: true });
            Sent();
            await PassAsync(900);
            if (Stopped())
            {
                return;
            }
            if (Sent().Any(s => s.Where.Equals(TrialServer.Channel, StringComparison.OrdinalIgnoreCase)))
            {
                Problem($"It goes on in a channel that you left after {example}");
            }

            await TypeAsync($"/join {TrialServer.Channel}", Network.Server);
            await UntilAsync(() => Channel is { IsIn: true });
            _app.Current = Channel;
        }

        // The next part unloads it in the middle of one.
        await BeginAsync(example);
    }

    private async Task<bool> BeginAsync(string example)
    {
        if (IsLate || Channel is not { IsIn: true } channel)
        {
            return false;
        }

        _doing = $"you type {example}";
        _app.Current = channel;
        await PassAsync(120);
        if (Stopped())
        {
            return false;
        }
        var done = await TypeAsync(example, channel);
        await SettleAsync();
        return !Stopped() && done == true;
    }

    /// <summary>The connection is gone for a while, and comes back.</summary>
    private async Task LoseAsync()
    {
        _doing = "the connection is lost";
        _tried.Add("a lost connection");
        _server.Hang();
        await UntilAsync(() => !Network.IsConnected);
        for (var i = 0; i < 40 && !Network.IsConnected; i++)
        {
            _clock.Pass(TimeSpan.FromSeconds(1));
            _app.Tick();
            if (i == 20)
            {
                // Its own waiting is by the real clock, so the trial doesn't sit through it.
                await Network.ConnectAsync();
            }

            await Task.Delay(i < 20 ? 1 : 25);
        }

        _doing = "the connection is back";
        if (await UntilAsync(() => Channel is { IsIn: true } && Network.IsConnected))
        {
            await TalkAsync();
            await PassAsync(60);
        }

        Sent();
    }

    private async Task TalkAsync()
    {
        for (var i = 0; i < Talk.Length; i++)
        {
            await _server.SayAsync(i % 3 == 0 ? "ann" : i % 3 == 1 ? "bob" : "carol", Talk[i]);
        }

        await _server.SayAsync("ann", "hello, only to you", "me");
        await _server.SendAsync($":bob!bob@example.org NOTICE {TrialServer.Channel} :a notice");
        await _server.SendAsync($":bob!bob@example.org PRIVMSG {TrialServer.Channel} :\u0001ACTION waves\u0001");
        await SettleAsync();
    }

    /// <summary>Types something. Null when it still waits for something after a moment, such as for an answer in a window.</summary>
    private async Task<bool?> TypeAsync(string text, Conversation where)
    {
        var typed = Commands.TypedAsync(_app, where, text);
        for (var i = 0; i < 20 && !typed.IsCompleted; i++)
        {
            await SettleAsync();
            if (i > 5)
            {
                await Task.Delay(5);
                _clock.Pass(TimeSpan.FromSeconds(1));
                _app.Tick();
            }
        }

        return typed.IsCompletedSuccessfully ? await typed : null;
    }

    /// <summary>Lets time go by for the script, which takes nearly none.</summary>
    private async Task PassAsync(int seconds)
    {
        for (var passed = 0; passed < seconds && !IsLate;)
        {
            var step = passed < 60 ? 1 : 10;
            passed += step;
            _clock.Pass(TimeSpan.FromSeconds(step));
            _app.Tick();
            await SettleAsync();
        }
    }

    private async Task SettleAsync()
    {
        await _server.ReachAsync();
        for (var i = 0; i < 3; i++)
        {
            await Task.Yield();
        }
    }

    private static async Task<bool> UntilAsync(Func<bool> isSo)
    {
        for (var i = 0; i < 400 && !isSo(); i++)
        {
            await Task.Delay(10);
        }

        return isSo();
    }

    private IReadOnlyList<(string Where, string Text)> Sent()
    {
        var sent = _server.Take();
        _said.AddRange(sent.Select(s => $"{_doing}: {s.Where} {s.Text}"));
        return sent;
    }

    /// <summary>Whether it said too much. Gives how many messages there were since the last time.</summary>
    private int CountFlood(string example)
    {
        // Half a minute with twenty people talking is the most that an example has to answer.
        var many = Sent().Count;
        if (many > 40)
        {
            Problem($"It sends {many.ToString(CultureInfo.InvariantCulture)} messages within a short time after {example}. Networks throw people out for that. applecat.limit counts how often something may happen, and applecat.messages puts sentences together");
        }

        return many;
    }

    private int Lines() => _app.Conversations.Concat(_app.Networks.Select(n => n.Server)).Distinct().Sum(c => c.Lines.Count) + _silent.Count;

    private static string Head(string example) => example.TrimStart('/').Split(' ')[0];

    private static bool IsOwn(string example, List<Command> own) => own.Exists(c => c.Name.Equals(Head(example), StringComparison.OrdinalIgnoreCase));

    private static string Quoted(string text) => $"\"{Wording.Shorten(IrcTextOf(text), 60)}\"";

    private static string IrcTextOf(string text) => Irc.Text.FormattedText.Strip(text);

    private void Failed(Exception mistake) => Problem($"While {_doing}: {(mistake is ExtensionMistake && _app.Extensions.Mistakes is [.., var (_, _, text)] ? text : mistake.Message)}");

    private void Problem(string text)
    {
        if (_problems.Count < 30)
        {
            _problems.Add(text);
        }
    }

    /// <summary>The time of the trial, which goes by as fast as it says.</summary>
    private sealed class TrialClock : TimeProvider
    {
        private long _ahead;

        public void Pass(TimeSpan time) => Interlocked.Add(ref _ahead, time.Ticks);

        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + TimeSpan.FromTicks(Interlocked.Read(ref _ahead));

        public override long GetTimestamp() => base.GetTimestamp() + (long)(Interlocked.Read(ref _ahead) * ((double)TimestampFrequency / TimeSpan.TicksPerSecond));
    }

    /// <summary>Nobody listens, but it counts whether something was said.</summary>
    private sealed class Silent : ISpeaker
    {
        public int Count { get; private set; }

        public void Say(string text, bool interrupts) => Count++;
    }

    private sealed class NoWeb : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromException<HttpResponseMessage>(new HttpRequestException("There are no websites in a trial"));
    }

    /// <summary>A thread where everything comes one after another, as in the window of AppleCat.</summary>
    private sealed class OwnThread : SynchronizationContext, IDisposable
    {
        private readonly BlockingCollection<(SendOrPostCallback Run, object? State)> _work = [];

        public static Task<T> Run<T>(Func<Task<T>> work)
        {
            var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                using var here = new OwnThread();
                SetSynchronizationContext(here);
                var task = work();
                task.ContinueWith(_ => here._work.CompleteAdding(), TaskScheduler.Default);
                foreach (var (run, state) in here._work.GetConsumingEnumerable())
                {
                    run(state);
                }

                result.TrySetFromTask(task);
            }, 4 << 20)
            { IsBackground = true, Name = "Script trial", Priority = ThreadPriority.BelowNormal };
            thread.Start();
            return result.Task;
        }

        public override void Post(SendOrPostCallback d, object? state)
        {
            try
            {
                _work.Add((d, state));
            }
            catch (InvalidOperationException)
            {
                // The trial is over.
            }
        }

        public void Dispose() => _work.Dispose();
    }
}

/// <summary>Dates in a script are by AppleCat's clock, as its timers are.</summary>
internal sealed class ScriptTime(TimeProvider clock) : ITimeSystem
{
    private readonly DefaultTimeSystem _usual = new(TimeZoneInfo.Local, CultureInfo.InvariantCulture);

    public TimeZoneInfo DefaultTimeZone => _usual.DefaultTimeZone;

    public DateTimeOffset GetUtcNow() => clock.GetUtcNow();

    public TimeSpan GetUtcOffset(long epochMilliseconds) => _usual.GetUtcOffset(epochMilliseconds);

    public bool TryParse(string date, out long epochMilliseconds) => _usual.TryParse(date, out epochMilliseconds);
}
