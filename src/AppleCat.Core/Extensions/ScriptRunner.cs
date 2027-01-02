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

using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using AppleCat.Irc.Net;
using AppleCat.Irc.Protocol;
using AppleCat.Irc.Session;
using AppleCat.Irc.Text;
using Jint;
using Jint.Native;
using Jint.Native.Promise;
using Jint.Runtime;
using Jint.Runtime.Interop;

namespace AppleCat.Core.Extensions;

/// <summary>
/// Runs one script. It gets values and functions only, never an object of AppleCat's, so that it
/// has nothing but what is here. Endless ones are stopped, since the interface waits for them.
/// </summary>
internal sealed class ScriptRunner : IDisposable
{
    internal static readonly TimeSpan LongestRun = TimeSpan.FromSeconds(2);

    /// <summary>A slow computer that has just started needs longer to read a script, though nothing is wrong with it.</summary>
    internal static readonly TimeSpan LongestStart = TimeSpan.FromSeconds(5);

    private const long MostMemory = 256 * 1024 * 1024;

    private static readonly Lazy<Prepared<Acornima.Ast.Script>> Prelude = new(() =>
    {
        using var source = typeof(ScriptRunner).Assembly.GetManifestResourceStream("Prelude.js")!;
        using var reader = new StreamReader(source);
        return Engine.PrepareScript(reader.ReadToEnd(), "AppleCat");
    });

    private static readonly Lazy<HttpClient> Web = new(() => Extension.ClientOf(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }));

    private readonly Extension _extension;
    private readonly string _source;
    private readonly Engine _engine;
    private readonly RunLimit _limit = new();
    private readonly CancellationTokenSource _ending = new();
    private readonly ConditionalWeakTable<object, StrongBox<int>> _numbers = [];
    private readonly Dictionary<int, WeakReference<object>> _things = [];
    private readonly List<int> _gone = [];

    /// <summary>What each conversation was called last. A script can still hold one that was closed, and asks it then.</summary>
    private readonly Dictionary<int, Known> _known = [];

    private sealed record Known(string Name, string Key, string Title, string Kind, JsValue Network);
    private int _last;
    private readonly Dictionary<JsValue, JsValue> _refused = new(ReferenceEqualityComparer.Instance);
    private Dictionary<string, string>? _store;
    private JsValue _show = JsValue.Undefined;
    private bool _isUnloaded;

    /// <summary>The library that is being read, which mustn't do anything then.</summary>
    private string? _library;

    public ScriptRunner(Extension extension, string source)
    {
        _extension = extension;
        _source = source;
        _engine = new Engine(options =>
        {
            options.Constraint(_limit)
                .LimitMemory(MostMemory)
                .LimitRecursion(500)
                .MaxArraySize(5_000_000)
                .RegexTimeoutInterval(TimeSpan.FromSeconds(1))
                .CatchClrExceptions(e => e is not (TimeoutException or JintException));

            // The other limit counts each function apart, and several that call each other could use up the stack.
            options.Constraints.StackOverflowGuard = true;
            if (extension.App.Clock != TimeProvider.System)
            {
                options.TimeSystem = new ScriptTime(extension.App.Clock);
            }
        });
        _engine.Advanced.PromiseRejectionTracker += OnRejected;
    }

    private ChatApp App => _extension.App;

    public void Start()
    {
        using var run = _limit.Begin(LongestStart);
        var api = _engine.Call(_engine.Evaluate(Prelude.Value), Host()).AsObject();
        foreach (var name in new[] { "applecat", "store", "files", "secrets", "fetch", "URL", "console", "programs", "setTimeout", "setInterval", "clearTimeout", "clearInterval" })
        {
            _engine.SetValue(name, api.Get(name));
        }

        _show = api.Get("show");
        _engine.Execute(_source, _extension.Name + ".js");
        FinishCall();
    }

    /// <summary>Runs something else in it, and gives the result as text.</summary>
    public string Evaluate(string text)
    {
        using var run = _limit.Begin();
        var shown = Call(_show, _engine.Evaluate(text, "eval")).ToString();
        FinishCall();
        return shown;
    }

    /// <summary>
    /// Reads a library for this script alone. What it provides goes to the script and nowhere else, so
    /// two of them can't get in each other's way, and neither can two scripts with the same one.
    /// </summary>
    private void ReadLibrary(string name)
    {
        var all = App.Extensions;
        var needs = ExtensionInfo.OfScript(_extension.Name, _source).Libraries;

        // What the user types with /eval has no first lines.
        if (_source.Length > 0 && !needs.Any(l => l.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException($"Write // @uses {name} and its version at the start of the script, so that it is installed together with it");
        }

        if (all.WhyNoLibrary(needs.FirstOrDefault(l => l.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? new(name, ""), out var known) is { } problem)
        {
            throw new ArgumentException(problem);
        }

        _library = name;
        try
        {
            // On the first line of its own, so that the lines of mistakes are right.
            var read = _engine.Evaluate($"(function () {{ \"use strict\"; {File.ReadAllText(all.ScriptPath(known)).TrimStart('\uFEFF')}\n}})", LibraryMark + known);
            _engine.Call(read);
        }
        finally
        {
            _library = null;
        }
    }

    private const string LibraryMark = "library ";

    /// <summary>What only works something out, which a library may need while it is read.</summary>
    private static bool Harmless(string name) => name.StartsWith("phrase", StringComparison.Ordinal) || name is "hash" or "uuid" or "letters" or "convert" or "unit" or "sayUnit" or "plain" or "matches" or "can" or "seconds";

    private static string? LibraryOf(JavaScriptException mistake) => mistake.Location.SourceFile is { } file && file.StartsWith(LibraryMark, StringComparison.Ordinal) ? file[LibraryMark.Length..] : null;

    public void Dispose()
    {
        _isUnloaded = true;
        _ending.Cancel();
        _ending.Dispose();
    }

    /// <summary>What went wrong in a script, with the line, or null when it was something else.</summary>
    public static string? Words(Exception e) => e switch
    {
        JavaScriptException script when LibraryOf(script) is { } library => $"{script.Error} in the library {library}, line {script.Location.Start.Line}",
        JavaScriptException script => $"{script.Error}{(script.Location.Start.Line > 0 ? $" in line {script.Location.Start.Line}" : "")}",
        Acornima.ParseErrorException wrong => $"{wrong.Description} in line {wrong.LineNumber}",
        InsufficientExecutionStackException => ScriptFacts.TooDeep,
        _ when IsRunaway(e) => "It took too long or too much memory, so it was stopped",
        _ => null,
    };

    /// <summary>The line of a script where it went wrong, or 0.</summary>
    public static int LineOf(Exception e) => e switch
    {
        JavaScriptException script => LibraryOf(script) is null ? script.Location.Start.Line : 0,
        Acornima.ParseErrorException wrong => wrong.LineNumber,
        _ => 0,
    };

    /// <summary>It would do the same again, and the interface would wait for it every time.</summary>
    public static bool IsRunaway(Exception e) => e is TimeoutException or MemoryLimitExceededException or RecursionDepthOverflowException or StatementsCountOverflowException;

    /// <summary>
    /// Stops a script that runs for too long at once. What it runs of its own through AppleCat, such
    /// as its commands, is part of the same time, or it could go on forever by running those.
    /// </summary>
    private sealed class RunLimit : Constraint
    {
        private int _depth;
        private long _startedAt;
        private TimeSpan _longest;

        public override bool IsAmortizable => true;

        public bool IsOutermost => _depth == 1;

        public Run Begin(TimeSpan? longest = null)
        {
            if (_depth++ == 0)
            {
                (_startedAt, _longest) = (Stopwatch.GetTimestamp(), longest ?? LongestRun);
            }

            return new Run(this);
        }

        public override void Check()
        {
            if (_depth > 0 && Stopwatch.GetElapsedTime(_startedAt) > _longest)
            {
                throw new TimeoutException();
            }
        }

        /// <summary>Jint calls this for each call into the script, also for those within another.</summary>
        public override void Reset()
        {
        }

        public readonly struct Run(RunLimit limit) : IDisposable
        {
            public void Dispose() => limit._depth--;
        }
    }

    // ---- What a script can do.

    /// <summary>What a text comes to, as others work it out from its UTF-8. The older kinds are only for comparing, as with the sum that a site gives.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5350", Justification = "It protects nothing here.")]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5351", Justification = "It protects nothing here.")]
    internal static string HashOf(string kind, string text)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(text);
        return Convert.ToHexStringLower(kind.Replace("-", "", StringComparison.Ordinal).ToUpperInvariant() switch
        {
            "MD5" => System.Security.Cryptography.MD5.HashData(bytes),
            "SHA1" => System.Security.Cryptography.SHA1.HashData(bytes),
            "SHA256" => System.Security.Cryptography.SHA256.HashData(bytes),
            "SHA384" => System.Security.Cryptography.SHA384.HashData(bytes),
            "SHA512" => System.Security.Cryptography.SHA512.HashData(bytes),
            _ => throw new ArgumentException($"{kind} isn't one of md5, sha1, sha256, sha384, sha512"),
        });
    }

    private JsObject Host()
    {
        var host = new JsObject(_engine);

        // The engine uses the list of what is given again, and much here is needed later.
        void Give(string name, Func<JsValue[], JsValue> run) => host.Set(name, new ClrFunction(_engine, name, (_, given) => _library is { } library && !Harmless(name)
            ? throw new InvalidOperationException($"{library} is a library, so it does nothing by itself. It can do that in a function that the script calls") : run([.. given])));
        void Do(string name, Action<JsValue[]> run) => Give(name, given =>
        {
            run(given);
            return JsValue.Undefined;
        });

        host.Set("version", ChatApp.Version);
        host.Set("name", _extension.Name);
        host.Set("folder", _extension.DataFolder);

        Do("on", a => Listen(Text(a, 0), a[1], (int)TypeConverter.ToNumber(a[2])));
        Do("addCommand", a => _extension.AddCommand(Text(a, 0).TrimStart('/'), Text(a, 1), Text(a, 2), call => Command(a[3], call), a[4].IsNull() ? null : (where, words) =>
            _extension.Guard(() => Call(a[4], List(words.Select(w => (JsValue)w)), Number(where)), JsValue.Null) is JsArray found ? [.. found.Select(f => f.ToString())] : null,
            [.. a[5].AsArray().Select(f => (f.AsArray()[0].ToString(), f.AsArray()[1].ToString()))]));
        Do("addAction", a => _extension.AddAction(new ExtensionAction(Text(a, 0), Text(a, 1), on => CallOn(a[3], on))
        {
            Keys = Text(a, 2),
            Place = PlaceOf(Text(a, 4)),
            Group = Text(a, 5),
            IsOn = a[6].IsNull() ? null : on => CallOn(a[6], on).AsBoolean(),
            IsFor = a[7].IsNull() ? null : on => CallOn(a[7], on).AsBoolean(),
        }));
        Do("help", a => _extension.Help = Text(a, 0));
        Do("wantCapability", a => _extension.WantCapability(Text(a, 0)));
        Do("onConnecting", a => _extension.OnConnecting((network, _) =>
        {
            var answer = new TaskCompletionSource<FreshSecrets?>();
            Call(a[0], Number(network),
                new ClrFunction(_engine, "done", (_, of) =>
                {
                    if (of[2].IsString())
                    {
                        answer.TrySetException(new Irc.Net.SignInNeededException(of[2].AsString()));
                    }
                    else
                    {
                        string? Given(int at) => of[at].IsString() ? of[at].AsString() : null;
                        answer.TrySetResult(Given(0) is null && Given(1) is null ? null : new FreshSecrets { ServerPassword = Given(0), AccountPassword = Given(1) });
                    }

                    return JsValue.Undefined;
                }),
                new ClrFunction(_engine, "fail", (_, of) =>
                {
                    answer.TrySetException(new InvalidOperationException(of[0].ToString()));
                    return JsValue.Undefined;
                }));
            return answer.Task;
        }));
        Do("removeAction", a => _extension.RemoveAction(Text(a, 0)));
        Give("makeList", MakeList);
        Give("makeScreen", MakeScreen);
        Give("ask", a => Later(_extension.AskAsync(new Question(Text(a, 0), Text(a, 1), [.. a[3].AsArray().Select(f => SettingOf([.. f.AsArray()]))]) { Yes = Text(a, 2) }),
            answers => answers is null ? JsValue.Null : List(answers.Select(t => (JsValue)t))));
        Give("can", a => App.Can(Enum.TryParse<ClientAbility>(Text(a, 0), ignoreCase: true, out var ability) && Enum.IsDefined(ability) ? ability
            : throw new ArgumentException("can takes windows, menus, pictures or updates")));
        Do("page", a => _extension.ShowPage(Text(a, 0), Text(a, 1)));
        Give("picture", a => Later(_extension.ShowPictureAsync(Text(a, 0), Picture(Text(a, 1)), Text(a, 2)), isShown => isShown));
        Do("printPicture", a =>
        {
            Watch(_extension.PrintPictureAsync(Thing<Conversation>(a[0]), Text(a, 1), Picture(Text(a, 2)), Text(a, 3)));
            if (a[4].AsBoolean())
            {
                App.Announcer.Say($"{FormattedText.Strip(Text(a, 1))}, picture: {Text(a, 3)}");
            }
        });
        Do("status", a => _extension.SetStatus(Text(a, 0), a[1].IsNull() ? null : Text(a, 1)));
        Do("copy", a => _extension.Copy(Text(a, 0)));
        Do("browse", a => Browse(Uri.TryCreate(Text(a, 0), UriKind.Absolute, out var page) && page.Scheme is "https" or "http" ? page
            : throw new ArgumentException($"{Text(a, 0)} isn't a web address")));
        Do("library", a => ReadLibrary(Text(a, 0)));
        Do("openSettings", _ => _extension.OpenSettings());
        Do("openLink", a => Browse(Uri.TryCreate(Text(a, 0), UriKind.Absolute, out var address) && address.Scheme is "http" or "https"
            ? address : throw new ArgumentException($"{Text(a, 0)} isn't the address of a website")));
        Give("transfers", _ => List(App.Files.All.Select(Transfer)));
        Do("transferDo", a =>
        {
            var transfer = Thing<FileTransfer>(a[0]);
            _extension.Uses.Add(ScriptFacts.Files);
            switch (Text(a, 1))
            {
                case "accept":
                    _ = transfer.Network.WatchAsync(App.Files.AcceptAsync(transfer));
                    break;
                case "decline":
                    App.Files.Decline(transfer);
                    break;
                default:
                    App.Files.Stop(transfer);
                    break;
            }
        });
        Give("addSetting", a =>
        {
            var setting = SettingOf(a);
            var read = _extension.AddSetting(setting);
            return List([
                new ClrFunction(_engine, "read", (_, _) => read()),
                new ClrFunction(_engine, "change", (_, of) => _extension.Change(setting, of[0].ToString()) is { } problem ? problem : JsValue.Null),
            ]);
        });
        Give("addKey", a =>
        {
            _extension.Uses.Add(ScriptFacts.Secrets);
            var ask = a[7];
            var key = _extension.AddKey(new ExtensionKey(Text(a, 0))
            {
                Name = Text(a, 1),
                What = Text(a, 2),
                Page = Text(a, 3).Length == 0 ? null : new Uri(Text(a, 3)),
                About = Text(a, 4),
                Command = Text(a, 5),
                IsOptional = a[6].AsBoolean(),
                Check = ask.IsNull() ? null : typed => CheckKeyAsync(ask, typed),
            });
            return new ClrFunction(_engine, "key", (_, b) => Text(b, 0) switch
            {
                "value" => key.Value,
                "missing" => key.Missing,
                "refused" => key.Refused,
                _ => Later(key.SignInAsync(), isDone => isDone),
            });
        });
        Give("addConversationSetting", a =>
        {
            var setting = SettingOf(a);
            var read = _extension.AddConversationSetting(setting);
            return List([
                new ClrFunction(_engine, "read", (_, of) => read(Thing<Conversation>(of[0]))),
                new ClrFunction(_engine, "change", (_, of) => _extension.Change(setting, Thing<Conversation>(of[0]), of[1].ToString()) is { } problem ? problem : JsValue.Null),
            ]);
        });
        Give("getSpace", a => _extension.VariableSpace);
        Do("setSpace", a => _extension.VariableSpace = Text(a, 0));
        Do("setVariable", a => _extension.SetVariable(Text(a, 0), a[1].IsNull() ? null : Text(a, 1), Text(a, 2)));
        Give("fill", a => Thing<Conversation>(a[1]) is var where && IsHidden(where) ? throw new ArgumentException("That buffer is hidden from scripts")
            : FillFor(where, Text(a, 0)));
        Give("elapsed", _ => App.Clock.GetElapsedTime(App.StartedAt).TotalMilliseconds);
        Give("addTimer", a =>
        {
            var delay = TypeConverter.ToNumber(a[0]);
            var repeats = a[2].AsBoolean();
            if (!double.IsFinite(delay) || delay >= TimeSpan.MaxValue.TotalMilliseconds)
            {
                throw new ArgumentException($"{(repeats ? "every" : "after")} needs a number of seconds that fits");
            }

            return _extension.AddTimer(TimeSpan.FromMilliseconds(Math.Max(0, delay)), () => Call(a[1]), repeats);
        });
        Do("stopTimer", a => _extension.StopTimer(TypeConverter.ToInt32(a[0])));

        Give("networks", _ => List(App.Networks.Select(Number)));
        Give("conversations", _ => List(App.AllConversations.Select(Number)));
        Give("current", _ => Number(App.Current));
        Give("networkCalled", a => Number(App.Networks.FirstOrDefault(n => n.Config.Id == Text(a, 0)) ?? App.Networks.FirstOrDefault(n => n.Title.Equals(Text(a, 0), StringComparison.OrdinalIgnoreCase))));
        Give("conversationCalled", a => Number(App.AllConversations.FirstOrDefault(n => n.Title.Equals(Text(a, 0), StringComparison.OrdinalIgnoreCase))));

        Give("networkGet", a => Get(Thing<ChatNetwork>(a[0]), Text(a, 1)));
        Give("networkFind", a => Number(Thing<ChatNetwork>(a[0]).Find(Text(a, 1))));
        Do("networkRaw", a => Watch(IrcMessage.TryParse(Text(a, 1), out var message)
            ? Thing<ChatNetwork>(a[0]).SendAsync(message) : throw new ArgumentException("That isn't a line of IRC")));
        Do("networkSend", a => Watch(Thing<ChatNetwork>(a[0]).SendAsync(Text(a, 1), [.. a[2].AsArray().Select(p => p.ToString())])));
        Give("networkSay", a => Say(Thing<ChatNetwork>(a[0]), Text(a, 1), Text(a, 2), Text(a, 3), a[4].IsNull() ? null : Text(a, 4)));
        Give("networkWhisper", a =>
        {
            var network = Thing<ChatNetwork>(a[0]);
            return Later(App.HushAsync(() => network.SayToAsync(Text(a, 1), Text(a, 2), MessageKind.Notice, null)), isSent => isSent);
        });
        Do("networkConnect", a => Watch(Thing<ChatNetwork>(a[0]).ConnectAsync()));
        Do("networkDisconnect", a => Watch(Thing<ChatNetwork>(a[0]).DisconnectAsync(a[1].IsNull() ? null : Text(a, 1))));
        Give("networkSame", a => Thing<ChatNetwork>(a[0]).Names.Equals(Text(a, 1), Text(a, 2)));
        Give("networkFold", a => Thing<ChatNetwork>(a[0]).Rules.CaseMapping.Fold(Text(a, 1)));
        Give("networkIsChannel", a => Thing<ChatNetwork>(a[0]).Rules.IsChannel(Text(a, 1)));

        Give("conversationGet", a => Kept(a[0]) is { } where ? Get(where, Text(a, 1)) : Get(_known[TypeConverter.ToInt32(a[0])], Text(a, 1)));
        Give("conversationLines", a => List(Kept(a[0]) is not { } where || IsHidden(where) ? [] : where.Lines.Where(l => !l.IsSecret || !App.HidesFromScripts).TakeLast(Count(a[1])).Select(Line)));
        Give("conversationLine", a => Kept(a[0]) is { } where && !IsHidden(where) && where.Find(Text(a, 1)) is { } line && (!line.IsSecret || !App.HidesFromScripts) ? Line(line) : JsValue.Null);
        Give("networkKeepsHistory", a => Thing<ChatNetwork>(a[0]).KeepsHistory(Text(a, 1)));
        Give("gone", _ =>
        {
            var gone = List(_gone.Select(g => _known.Remove(g, out var was)
                ? List([g, new ClrFunction(_engine, "closed", (_, a) => Get(was, Text(a, 0)))]) : List([g])));
            _gone.Clear();
            return gone;
        });
        Give("conversationLoadOlder", a => Later(Thing<Conversation>(a[0]) is var where && IsHidden(where) ? Task.FromResult(0) : where.Network.LoadOlderAsync(where), count => (double)count));
        Do("conversationOpen", a => App.Current = Thing<Conversation>(a[0]));
        Do("conversationClose", a => Watch(Thing<Conversation>(a[0]).Network.CloseAsync(Thing<Conversation>(a[0]))));
        Do("setDraft", a => SetDraft(Thing<Conversation>(a[0]), Text(a, 1)));
        Do("print", a =>
        {
            if (Kept(a[0]) is { } where)
            {
                Print(where, Text(a, 1), Text(a, 2), a[3].AsBoolean(), a[4].AsBoolean(), a[5].AsBoolean());
            }
        });
        Do("run", a =>
        {
            _extension.Uses.UnionWith(ScriptFacts.UsesOf(Text(a, 1)));

            // One that was stopped for running on and on may not have noticed yet.
            if (!_extension.IsUnloaded)
            {
                var where = Thing<Conversation>(a[0]);
                var text = Text(a, 1);
                if (a[2].AsBoolean())
                {
                    text = text.TrimEnd();
                    var (name, rest) = CommandCall.Split(text.StartsWith('/') ? text[1..] : text);
                    Watch(App.AsScriptAsync(() => _extension.RunOwnAsync(where, name, rest)));
                }
                else
                {
                    Watch(App.AsScriptAsync(() => Commands.DoAsync(App, where, text)));
                }
            }
        });

        Give("leadsTo", a => _extension.LeadsTo(Text(a, 0)) is { } names ? List(names.Select(n => (JsValue)n)) : JsValue.Null);
        Do("answer", a => App.Announcer.Answer(Text(a, 0)));
        Give("pickFile", a =>
        {
            _extension.Uses.Add(ScriptFacts.Files);
            return Later(App.Client?.PickFileAsync(Text(a, 0), [.. a[1].AsArray().Select(t => t.ToString())]) ?? Task.FromResult<string?>(null), path => path ?? JsValue.Null);
        });
        Give("pickFolder", a =>
        {
            _extension.Uses.Add(ScriptFacts.Files);
            return Later(App.Client?.PickFolderAsync(Text(a, 0)) ?? Task.FromResult<string?>(null), path => path ?? JsValue.Null);
        });
        Do("speak", a => App.Announcer.FromScript(Text(a, 0)));
        Give("play", a =>
        {
            if (Enum.TryParse<SoundEvent>(Text(a, 0), ignoreCase: true, out var sound))
            {
                App.Sound(sound, null);
                return true;
            }

            if (!Path.HasExtension(Text(a, 0)))
            {
                throw new ArgumentException($"There is no sound {Text(a, 0)}");
            }

            _extension.Uses.Add(ScriptFacts.Files);
            return _extension.Play(Text(a, 0), Text(a, 1));
        });
        Do("log", a => Log(Text(a, 0), a[1].AsBoolean()));
        T Named<T>(string name) where T : struct, Enum => Enum.TryParse<T>(name, ignoreCase: true, out var found) && Enum.IsDefined(found) && !char.IsAsciiDigit(name[0]) ? found
            : throw new ArgumentException($"{name} isn't one of {string.Join(", ", Enum.GetNames<T>()).ToLowerInvariant()}");
        double Value(JsValue[] a, int at) => TypeConverter.ToNumber(a[at]);
        Give("hash", a => HashOf(Text(a, 0), Text(a, 1)));
        Give("uuid", _ => Guid.NewGuid().ToString());
        Give("seconds", a => Phrases.ReadDuration(Text(a, 0), Text(a, 1)) is { } time ? time.TotalSeconds : JsValue.Null);
        Give("phraseCount", a => Phrases.Count((long)Value(a, 0), Text(a, 1), a[2].IsUndefined() ? null : Text(a, 2)));
        Give("phraseNumber", a => Phrases.Number(Value(a, 0), (int)Value(a, 1)));
        Give("phraseBrief", a => Phrases.Brief(Value(a, 0)));
        Give("phraseSize", a => Phrases.Size(Value(a, 0), Named<SizeStyle>(Text(a, 1)), (int)Value(a, 2)));
        Give("phraseDuration", a => Phrases.Duration(TimeSpan.FromSeconds(Value(a, 0)), Named<DurationStyle>(Text(a, 1))));
        Give("phraseAgo", a => Phrases.Ago(TimeSpan.FromMilliseconds(Value(a, 0))));
        Give("phraseTemperature", a => Phrases.Temperature(Value(a, 0), Text(a, 1), (int)Value(a, 2)));
        Give("convert", a => Units.Convert(Value(a, 0), Text(a, 1), Text(a, 2)) is { } value ? value : JsValue.Null);
        Give("unit", a => Units.Find(Text(a, 0)) is { } unit ? JsValue.FromObject(_engine, new[] { unit.Name, unit.One, unit.Kind, unit.Usual }) : JsValue.Null);
        Give("sayUnit", a => Units.Say(Value(a, 0), Units.Find(Text(a, 1))!));
        Give("address", a =>
        {
            Uri? whole = null;
            var isOne = a[1].IsNull() ? Uri.TryCreate(Text(a, 0).Trim(), UriKind.Absolute, out whole)
                : Uri.TryCreate(Text(a, 1).Trim(), UriKind.Absolute, out var from) && Uri.TryCreate(from, Text(a, 0).Trim(), out whole);
            if (!isOne || whole is not { IsAbsoluteUri: true } || whole.IsUnc)
            {
                return JsValue.Null;
            }

            var who = whole.UserInfo.Split(':', 2);
            return JsValue.FromObject(_engine, new[]
            {
                whole.AbsoluteUri, whole.Scheme + ":", who[0], who.Length > 1 ? who[1] : "", whole.HostNameType == UriHostNameType.IPv6 ? whole.Host : whole.IdnHost,
                whole.IsDefaultPort || whole.Port < 0 ? "" : whole.Port.ToString(CultureInfo.InvariantCulture), whole.AbsolutePath, whole.Query, whole.Fragment,
            });
        });
        Give("letters", a =>
        {
            var text = Text(a, 0);
            return List(StringInfo.ParseCombiningCharacters(text) is var starts ? starts.Select((s, i) => (JsValue)text[s..(i + 1 < starts.Length ? starts[i + 1] : text.Length)]) : []);
        });
        Give("plain", a => Phrases.Plain(Text(a, 0)));
        Give("matches", a => IrcMask.IsMatch(Text(a, 0), Text(a, 1), App.Current?.Network.Rules.CaseMapping ?? CaseMapping.Rfc1459));
        Give("getOption", a => Option(Text(a, 0)).Read(App.Preferences));
        Do("setOption", a =>
        {
            var option = Option(Text(a, 0));
            var text = Text(a, 1);
            if (Commands.OnlyUser(option, "/set", text is "false" ? "off" : text) is { } refused)
            {
                throw new ArgumentException(refused);
            }

            if (option.Name is "history_days" or "event_days" or "history_size" or "log_days"
                && int.TryParse(text, out var value) && option.Write(new Preferences(), text) is null)
            {
                var before = HistoryLimits.Of(App.Preferences);
                var after = before.With(option.Name, value);
                if (after.KeepAtLeast(before) != after)
                {
                    throw new ArgumentException($"Only you can choose to keep less. /set {option.Name} {text} -yes does it");
                }
            }

            if (option.Write(App.Preferences, text) is { } problem)
            {
                throw new ArgumentException(problem);
            }

            App.ApplyPreferences();
        });
        Give("search", a =>
        {
            var where = a[1].IsNull() ? null : Thing<Conversation>(a[1]);
            var network = where?.Network ?? (a[2].IsNull() ? null : Thing<ChatNetwork>(a[2]));
            return Later(App.History.SearchAsync(Text(a, 0), network?.Config.Id, where is null ? null : where.Network.HistoryKey(where.Name), null, Count(a[3])),
                found => List((IEnumerable<JsValue>)found.Where(f => !IsHidden(f)).Select(Found)));
        });

        Give("storeGet", a => Store.TryGetValue(Text(a, 0), out var text) ? text : JsValue.Null);
        Give("storeKeys", _ => List(Store.Keys.Select(k => (JsValue)k)));
        Give("secretGet", a => App.Secrets.Find(SecretName(Text(a, 0))) ?? JsValue.Null);
        Do("secretSet", a => App.Secrets.Keep(SecretName(Text(a, 0)), a[1].IsNull() ? null : Text(a, 1)));
        Do("storeSet", a => Keep(Text(a, 0), a[1].IsNull() ? null : Text(a, 1)));

        Give("fileRead", a => WithFile(_extension.FileOf(Text(a, 0)), path => ReadAsync(path, _ending.Token), text => text));
        Give("fileWrite", a => WithFile(Text(a, 0), async path =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await (a[2].AsBoolean() ? File.AppendAllTextAsync(path, Text(a, 1), _ending.Token) : File.WriteAllTextAsync(path, Text(a, 1), _ending.Token));
            return true;
        }, _ => JsValue.Undefined));
        Give("fileList", a => WithFile(Text(a, 0), path => Task.Run(() => Directory.Exists(path)
            ? Directory.EnumerateFileSystemEntries(path).Select(e => Directory.Exists(e) ? Path.GetFileName(e) + "/" : Path.GetFileName(e)).ToList() : [], _ending.Token),
            names => List(names.Select(n => (JsValue)n))));
        Give("fileRemove", a => WithFile(Text(a, 0), path => Task.Run(() =>
        {
            File.Delete(path);
            return true;
        }, _ending.Token), _ => JsValue.Undefined));
        Give("fileExists", a => WithFile(_extension.FileOf(Text(a, 0)), path => Task.Run(() => File.Exists(path), _ending.Token), isThere => isThere));
        Give("fetch", a => Later(FetchAsync(Text(a, 0), Text(a, 1), [.. a[2].AsArray().Select(h => (h.Get("0").ToString(), h.Get("1").ToString()))], a[3].IsNull() ? null : Text(a, 3),
            a[4].IsNull() ? null : [.. a[4].AsArray().Select(f => (f.Get("0").ToString(), f.Get("1") is JsString value ? value.ToString() : null, f.Get("2") is JsString path ? path.ToString() : null))], a[5].AsBoolean()), answer =>
        {
            var made = new JsObject(_engine);
            made.Set("status", answer.Status);
            made.Set("url", answer.Address);
            made.Set("text", answer.Text);
            made.Set("headers", List(answer.Headers.Select(h => (JsValue)List(new JsValue[] { h.Name, h.Value }))));
            return made;
        }));
        Give("runProgram", a => Later(RunProgramAsync(Text(a, 0), [.. a[1].AsArray().Select(p => p.ToString())]), done =>
        {
            var made = new JsObject(_engine);
            made.Set("code", done.Code);
            made.Set("output", done.Output);
            made.Set("errors", done.Errors);
            return made;
        }));
        return host;
    }

    // ---- Events.

    private void Listen(string name, JsValue handler, int priority)
    {
        _extension.CheckLoaded();
        _extension.ListensTo.Add(name);

        // Each handler has an object that it can change, and says whether to go on.
        JsObject? Ask(Conversation? where, Action<JsObject> fill)
        {
            var given = new JsObject(_engine);
            given.Set("type", name);
            given.Set("where", Number(where));
            given.Set("network", Number(where?.Network));
            fill(given);
            return Call(handler, given).AsBoolean() ? given : null;
        }

        string? Changed(Conversation? where, string text) => Ask(where, g => g.Set("text", text))?.Get("text").ToString();

        switch (name)
        {
            case "typed":
                _extension.OnTyped(Changed, priority);
                break;
            case "sending":
                _extension.OnSending(Changed, priority);
                break;
            case "spoken":
                _extension.OnSpoken(text => Changed(null, text), priority);
                break;
            case "sound":
                _extension.OnSound(sound => Ask(null, g => g.Set("sound", ScriptValues.Lower(sound.ToString()))) is not null, priority);
                break;
            case "line":
                _extension.OnLine((where, line) => Ask(where, g => g.Set("line", Line(line))), priority);
                break;
            case "switched":
                _extension.OnSwitched(where => Ask(where, _ => { }), priority);
                break;
            case "complete":
                _extension.OnComplete((where, before, word, choices) =>
                    Ask(where, g =>
                    {
                        g.Set("before", before);
                        g.Set("word", word);
                        g.Set("choices", List(choices.Select(c => (JsValue)c)));
                    })?.Get("choices") is JsArray changed ? [.. changed.Select(c => c.ToString())] : [], priority);
                break;
            case "showing":
                _extension.OnShowing((where, line) =>
                {
                    if (IsHidden(where) || (line.IsSecret && App.HidesFromScripts))
                    {
                        return Treatment.Usual;
                    }

                    if (Ask(where, g => g.Set("line", Line(line))) is not { } given)
                    {
                        return Treatment.Hidden;
                    }

                    return (Says(given, "hide") ? Treatment.Hidden : 0) | (Says(given, "dontSpeak") ? Treatment.NotSpoken : 0)
                        | (Says(given, "dontSound") ? Treatment.NoSound : 0) | (Says(given, "dontCount") ? Treatment.NotCounted : 0);
                }, priority);
                break;
            case "file":
                _extension.OnFile(transfer => Ask(transfer.Network.Server, g => g.Set("transfer", Transfer(transfer))), priority);
                break;
            case "settingChanged":
                _extension.OnSettingChanged((setting, where) => Ask(where, g => g.Set("name", setting)), priority);
                break;
            case "unload":
                _extension.OnUnload(() => Ask(null, _ => { }));
                break;
            default:
                var kind = EventKinds.Find(name) ?? throw new ArgumentException($"There is no event {name}");
                _extension.OnEvent<IrcEvent>((network, happened) =>
                {
                    if (name != EventKinds.Any && !kind.IsInstanceOfType(happened))
                    {
                        return happened;
                    }

                    // Whom the user ignores, a script shouldn't answer.
                    if (happened is MessageEvent { IsOwn: false } said && network.IsIgnored(said))
                    {
                        return happened;
                    }

                    var given = (JsObject)ScriptValues.ToScript(_engine, happened);
                    given.Set("type", EventKinds.NameOf(happened));
                    given.Set("network", Number(network));
                    if (happened is BouncerNetworkEvent listed)
                    {
                        given.Set("bouncerNetwork", ScriptValues.ToScript(_engine, listed.Network));
                    }

                    return Call(handler, given).AsBoolean() ? ScriptValues.Changed(happened, given) : null;
                }, priority);
                _extension.WantsRawLines |= kind.IsAssignableFrom(typeof(Irc.Net.RawLineEvent)) && name != EventKinds.Any;
                App.UpdateRawLines();
                break;
        }
    }

    private static bool Says(JsObject given, string name) => given.Get(name) is { } said && said.IsBoolean() && said.AsBoolean();

    private static ActionPlace PlaceOf(string menu) => menu.Equals("applecat", StringComparison.OrdinalIgnoreCase) ? ActionPlace.Program
        : Enum.TryParse<ActionPlace>(menu, ignoreCase: true, out var place) && Enum.IsDefined(place) ? place
        : throw new ArgumentException("menu is tools, message, nick, conversation, applecat, edit, view, go, speech, help or extras");

    private JsValue CallOn(JsValue run, ActionTarget on) =>
        Call(run, on.Conversation is { } where && !IsHidden(where) ? Number(where) : JsValue.Null, on.Conversation is { } hidden && IsHidden(hidden) ? "" : on.Nick,
            on.Message is { } message && !(message.IsSecret && App.HidesFromScripts) ? Line(message) : JsValue.Null);

    /// <summary>A list window: what fills it, shows it, closes it, and says whether it is open.</summary>
    private JsArray MakeList(JsValue[] a)
    {
        var list = new ListContent(Text(a, 0))
        {
            About = Text(a, 1),
            Empty = Text(a, 2),
            HasFilter = a[3].AsBoolean(),
            TakesSeveral = a[4].AsBoolean(),
            Buttons = [.. a[5].AsArray().Select(b => b.AsArray()).Select(b => new ListCommand(b[0].ToString(), rows => Call(b[1], List(rows.Select(r => (JsValue)r.Key))))
            {
                NeedsRow = b[2].AsBoolean(),
                Closes = b[3].AsBoolean(),
                IsFor = b[4].IsNull() ? null : row => _extension.Guard(() => Call(b[4], row.Key).AsBoolean(), false),
            })],
        };
        list.Closed += () => _extension.Guard(() => Call(a[6]), JsValue.Undefined);
        return List([
            new ClrFunction(_engine, "set", (_, of) =>
            {
                list.Set(of[0].AsArray().Select(r => r.AsArray()).Select(r => new ListEntry(r[0].ToString(), r[1].ToString().ReplaceLineEndings(" "))));
                return JsValue.Undefined;
            }),
            new ClrFunction(_engine, "show", (_, _) =>
            {
                _extension.Show(list);
                return JsValue.Undefined;
            }),
            new ClrFunction(_engine, "close", (_, _) =>
            {
                list.Close();
                return JsValue.Undefined;
            }),
            new ClrFunction(_engine, "isOpen", (_, _) => list.IsOpen),
        ]);
    }

    /// <summary>A window with texts and buttons, with the same four functions.</summary>
    private JsArray MakeScreen(JsValue[] a)
    {
        var screen = new ScreenContent(Text(a, 0));
        screen.Closed += () => _extension.Guard(() => Call(a[1]), JsValue.Undefined);
        return List([
            new ClrFunction(_engine, "set", (_, of) =>
            {
                screen.Set(of[0].AsArray().Select(p => p.AsArray()).Select(p => new ScreenPart(p[0].ToString(), p[1].ToString(), p[2].ToString())
                {
                    IsLive = p[3].AsBoolean(),
                    Buttons = [.. p[4].AsArray().Select(b => b.AsArray()).Select(b => new ScreenButton(b[0].ToString(), () => Call(b[1])) { IsEnabled = b[2].AsBoolean() })],
                }));
                return JsValue.Undefined;
            }),
            new ClrFunction(_engine, "show", (_, _) =>
            {
                _extension.Show(screen);
                return JsValue.Undefined;
            }),
            new ClrFunction(_engine, "close", (_, _) =>
            {
                screen.Close();
                return JsValue.Undefined;
            }),
            new ClrFunction(_engine, "isOpen", (_, _) => screen.IsOpen),
        ]);
    }

    private JsValue Transfer(FileTransfer transfer)
    {
        var made = new JsObject(_engine);
        made.Set("id", Number(transfer));
        made.Set("network", transfer.Network.Title);
        made.Set("nick", transfer.Nick);
        made.Set("name", transfer.Name);
        made.Set("size", ScriptValues.ToScript(_engine, transfer.Size));
        made.Set("moved", (double)transfer.Moved);
        made.Set("percent", ScriptValues.ToScript(_engine, transfer.Percent));
        made.Set("state", ScriptValues.Lower(transfer.State.ToString()));
        made.Set("isSending", transfer.IsSending);
        made.Set("path", transfer.Path);
        made.Set("problem", transfer.Problem);
        return made;
    }

    /// <summary>Calls something of the script's, and what waits for that.</summary>
    private JsValue Call(JsValue run, params JsValue[] given)
    {
        using var limit = _limit.Begin();
        var result = _engine.Call(run, given);
        FinishCall();
        return result;
    }

    // Settling a promise can itself run other waiting functions in Jint.
    private readonly Queue<Action> _replies = [];

    // A print can call the script again. What waits for an answer must see the whole change.
    private void FinishCall()
    {
        if (_limit.IsOutermost)
        {
            do
            {
                while (_replies.TryDequeue(out var reply))
                {
                    reply();
                }

                _engine.Advanced.ProcessTasks();
            }
            while (_replies.Count > 0);
        }
    }

    private async Task<bool> Command(JsValue run, CommandCall call)
    {
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        // Unloading takes away the timers and listeners that could finish the command.
        using var ending = _ending.Token.Register(() => done.TrySetResult(false));
        Call(run, call.Rest, Number(call.Conversation),
            new ClrFunction(_engine, "done", (_, given) =>
            {
                done.TrySetResult(given[0].AsBoolean());
                return JsValue.Undefined;
            }),
            new ClrFunction(_engine, "fail", (_, given) =>
            {
                _extension.Report(new InvalidOperationException(Mistake(given[0])));
                done.TrySetResult(false);
                return JsValue.Undefined;
            }));
        return await done.Task;
    }

    private void OnRejected(object? sender, PromiseRejectionTrackerEventArgs e)
    {
        if (_isUnloaded || _extension.IsUnloaded)
        {
            return;
        }

        if (e.Operation == PromiseRejectionOperation.Handle)
        {
            _refused.Remove(e.Promise);
            return;
        }

        // It may be taken care of in a moment.
        _refused[e.Promise] = e.Value ?? JsValue.Undefined;
        _extension.AddTimer(TimeSpan.Zero, () =>
        {
            foreach (var reason in _refused.Values.ToList())
            {
                _extension.Report(new InvalidOperationException(Mistake(reason)));
            }

            _refused.Clear();
        }, isRepeated: false);
    }

    private static string Mistake(JsValue reason) => reason.IsObject() && reason.Get("stack") is JsString stack && stack.ToString() is { Length: > 0 } where
        ? $"{reason}, {where.Trim().Split('\n')[0].Trim()}" : reason.ToString();

    // ---- Networks and conversations, which scripts know by numbers.

    private JsValue Number(object? thing)
    {
        if (thing is null)
        {
            return JsValue.Null;
        }

        if (!_numbers.TryGetValue(thing, out var number))
        {
            if (++_last % 100 == 0)
            {
                // The prelude has an object for each of them too.
                foreach (var gone in _things.Where(t => !t.Value.TryGetTarget(out _)).Select(t => t.Key).ToList())
                {
                    _things.Remove(gone);
                    _gone.Add(gone);
                }
            }

            number = new StrongBox<int>(_last);
            _numbers.Add(thing, number);
            _things[number.Value] = new WeakReference<object>(thing);
        }

        if (thing is Conversation where && !(_known.TryGetValue(number.Value, out var known) && known.Name == where.Name && known.Title == where.Title))
        {
            _known[number.Value] = new(where.Name, KeyOf(where), where.Title, ScriptValues.Lower(where.Kind.ToString()), Number(where.Network));
        }

        return number.Value;
    }

    private static string KeyOf(Conversation where) => $"{where.Network.Config.Id}/{where.Network.Rules.CaseMapping.Fold(where.Name)}";

    /// <summary>
    /// A conversation, or null for one that was closed and is gone. When that is depends on the
    /// cleaning of memory, so what a script does with one must never go wrong because of it.
    /// </summary>
    private Conversation? Kept(JsValue number) =>
        _things.GetValueOrDefault(TypeConverter.ToInt32(number))?.TryGetTarget(out var thing) == true ? thing as Conversation
            : _known.ContainsKey(TypeConverter.ToInt32(number)) ? null : throw new InvalidOperationException("It is closed");

    /// <summary>What is left of a closed one: what it was called, and nothing in it.</summary>
    private JsValue Get(Known was, string what) => what switch
    {
        "name" => was.Name,
        "key" => was.Key,
        "title" => was.Title,
        "kind" => was.Kind,
        "network" => was.Network,
        "topic" or "draft" => "",
        "unread" or "mentions" => 0,
        "isCurrent" or "isEncrypted" or "keepsHistory" => false,
        "people" => List([]),
        _ => JsValue.Undefined,
    };

    /// <summary>Puts a script's text in the message box, in place of what the script saw there.</summary>
    private void SetDraft(Conversation where, string text)
    {
        _ = where.TakeWaiting();
        if (where == App.Current && App.Client is { } client)
        {
            client.Input = text;
        }
        else if (where != App.Current && App.Splits.All.Any(s => s.Shown?.Buffer == where.Buffer))
        {
            // Its box is on the screen and keeps what is written in it, so this can only go after that.
            where.Give(text);
        }
        else
        {
            where.Draft = text;
            App.SaveSoon();
        }
    }

    /// <summary>A setting as the prelude hands it over.</summary>
    private static ExtensionSetting SettingOf(JsValue[] a) => new(Text(a, 0), Text(a, 1), Text(a, 2))
    {
        Kind = Enum.Parse<ExtensionSettingKind>(Text(a, 3)),
        Choices = [.. a[4].AsArray().Select(c => c.ToString())],
        ChoiceLabels = [.. a[5].AsArray().Select(c => c.ToString())],
        Least = TypeConverter.ToInt32(a[6]),
        Most = TypeConverter.ToInt32(a[7]),
        Tab = Text(a, 8),
        HasVariables = a[9].AsBoolean(),
        Presets = [.. a[10].AsArray().Zip(a[11].AsArray(), (name, value) => (name.ToString(), value.ToString()))],
    };

    private T Thing<T>(JsValue number) where T : class =>
        _things.GetValueOrDefault(TypeConverter.ToInt32(number))?.TryGetTarget(out var thing) == true && thing is T one
            ? one : throw new InvalidOperationException("It is closed");

    private JsValue Get(ChatNetwork network, string what) => what switch
    {
        "name" => network.Title,
        "key" => network.Config.Id,
        "host" => network.Config.Host.Trim(),
        "nick" => network.Nick,
        "account" => network.Account ?? JsValue.Null,
        "state" => ScriptValues.Lower(network.State.ToString()),
        "isAway" => network.IsAway,
        "capabilities" => List(network.Capabilities.Select(c => (JsValue)c)),
        "server" => Number(network.Server),
        "conversations" => List(network.Conversations.Select(Number)),
        "traffic" => ScriptValues.ToScript(_engine, new Dictionary<string, long>
        {
            ["linesReceived"] = network.Moved.LinesReceived,
            ["bytesReceived"] = network.Moved.BytesReceived,
            ["linesSent"] = network.Moved.LinesSent,
            ["bytesSent"] = network.Moved.BytesSent,
        }),
        _ => JsValue.Undefined,
    };

    private JsValue Get(Conversation where, string what) => what switch
    {
        "name" => where.Name,
        "key" => KeyOf(where),
        "title" => where.Title,
        "kind" => ScriptValues.Lower(where.Kind.ToString()),
        "topic" => IsHidden(where) ? "" : where.Topic,
        "unread" => where.Unread,
        "mentions" => where.Mentions,
        "isCurrent" => where == App.Current,
        "isEncrypted" => where.IsEncrypted,
        "network" => Number(where.Network),
        "draft" => IsHidden(where) ? "" : where.WithWaiting(where == App.Current && App.Client is { } client ? client.Input : where.Draft) is var draft && Commands.HasSecret(App, where, draft) ? "" : draft,
        "keepsHistory" => where.IsKept,
        "people" => List(where.People.Select(p =>
        {
            var person = (JsObject)ScriptValues.ToScript(_engine, p.Member.User);
            person.Set("status", p.Status);
            return (JsValue)person;
        })),
        _ => JsValue.Undefined,
    };

    private JsValue Line(ChatLine line)
    {
        var made = new JsObject(_engine);
        made.Set("time", ScriptValues.ToScript(_engine, line.Time));
        made.Set("kind", ScriptValues.Lower(line.Kind.ToString()));
        made.Set("levels", LevelText.Write(line.Level));
        made.Set("sender", line.Sender);
        made.Set("relayedBy", line.RelayedBy.Length > 0 ? line.RelayedBy : JsValue.Null);
        made.Set("text", line.PlainText);
        made.Set("id", line.MessageId ?? JsValue.Null);
        made.Set("replyTo", line.ReplyTo ?? JsValue.Null);
        made.Set("isOwn", line.IsOwn);
        made.Set("isMention", line.IsMention);
        made.Set("isHistory", line.IsHistory);
        made.Set("isEncrypted", line.IsSecret);
        made.Set("isPrivateInChannel", line.IsPrivateInChannel);
        made.Set("onlyFor", line.OnlyFor);
        return made;
    }

    private bool IsHidden(Conversation where) => App.HidesFromScripts && (where.IsEncrypted || where.Network.IsHiddenFromScripts(where.Name));

    private bool IsHidden(FoundLine found) => App.HidesFromScripts && (found.Line.Secrecy != Secrecy.None
        || App.Networks.FirstOrDefault(n => n.Config.Id == found.NetworkId)?.IsHiddenFromScripts(found.Conversation) == true);

    private JsObject Found(FoundLine found)
    {
        var made = new JsObject(_engine);
        made.Set("network", App.Networks.FirstOrDefault(n => n.Config.Id == found.NetworkId)?.Title ?? "");
        made.Set("conversation", found.Conversation);
        made.Set("time", ScriptValues.ToScript(_engine, found.Line.Time));
        made.Set("sender", found.Line.Sender);
        made.Set("text", FormattedText.Strip(found.Line.Text));
        made.Set("isOwn", found.Line.IsOwn);
        return made;
    }

    private JsValue Say(ChatNetwork network, string target, string text, string kind, string? replyTo)
    {
        if (!Enum.TryParse<MessageKind>(kind, ignoreCase: true, out var known))
        {
            throw new ArgumentException($"A message can't be a {kind}");
        }

        return Later(network.SayToAsync(target, text, known, replyTo), isSent => isSent);
    }

    private void Print(Conversation where, string text, string levels, bool isSpoken, bool isError, bool notifies = false)
    {
        var level = Levels.ClientCrap;
        if (levels.Length > 0 && LevelText.Change(levels, ref level, replaces: true) is { } wrong)
        {
            throw new ArgumentException($"{wrong} isn't a level");
        }

        where.Network.Print(where, isError ? LineKind.Error : LineKind.Info, level, text);
        if (isSpoken)
        {
            App.Announcer.Say(FormattedText.Strip(text));
        }

        if (notifies)
        {
            App.Alert(AlertKind.Script, where, text);
        }
    }

    private void Log(string text, bool isError)
    {
        if ((App.Current ?? App.Networks.FirstOrDefault()?.Server) is { } where)
        {
            Print(where, $"{_extension.Name}: {text}", "", isSpoken: false, isError);
        }
    }

    private NamedSetting<Preferences> Option(string name) =>
        Options.All(App).FirstOrDefault(o => o.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? throw new ArgumentException($"There is no setting {name}");

    // ---- What takes time.

    /// <summary>
    /// Reads a file that can be removed meanwhile, as when the script is updated or taken out. It is closed again without
    /// AppleCat's thread, which may be waiting for just that.
    /// </summary>
    internal static async Task<string> ReadAsync(string path, CancellationToken stop)
    {
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, useAsync: true);
        await using (file.ConfigureAwait(false))
        {
            using var reader = new StreamReader(file);
            return await reader.ReadToEndAsync(stop).ConfigureAwait(false);
        }
    }

    /// <summary>A promise for the script. Everything after waiting is on AppleCat's thread again.</summary>
    private JsValue Later<T>(Task<T> work, Func<T, JsValue> with)
    {
        var promise = _engine.Advanced.RegisterPromise();
        _ = FinishAsync();
        return promise.Promise;

        async Task FinishAsync()
        {
            T result;
            string? wrong = null;
            try
            {
                result = await work;
            }
#pragma warning disable CA1031 // The script hears what went wrong.
            catch (Exception e)
#pragma warning restore CA1031
            {
                wrong = e.Message;
                result = default!;
            }

            if (_isUnloaded)
            {
                return;
            }

            _extension.Guard(() =>
            {
                // The time that the script waited isn't time that it took.
                using var limit = _limit.Begin();
                if (_limit.IsOutermost)
                {
                    _engine.Constraints.Reset();
                }

                _replies.Enqueue(() =>
                {
                    if (wrong is null)
                    {
                        promise.Resolve(with(result));
                    }
                    else
                    {
                        promise.Reject(_engine.Intrinsics.Error.Construct(wrong));
                    }
                });

                FinishCall();
                return true;
            }, false);
        }
    }

    private void Watch(Task task) => _ = Later(Finish(task), _ => JsValue.Undefined);

    private static async Task<bool> Finish(Task task)
    {
        await task;
        return true;
    }

    /// <summary>Lets a script try a key. It says whether the key works, with null for not knowing, and more in words.</summary>
    private Task<KeyCheck> CheckKeyAsync(JsValue ask, string key)
    {
        var answer = new TaskCompletionSource<KeyCheck>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Done(JsValue works, string text) => answer.TrySetResult(new(works.IsBoolean() ? works.AsBoolean() : null, text));
        var isAsked = _extension.Guard(() =>
        {
            Call(ask, key, new ClrFunction(_engine, "done", (_, a) =>
            {
                Done(a[0], Text(a, 1));
                return JsValue.Undefined;
            }));
            return true;
        }, false);
        if (!isAsked)
        {
            Done(JsValue.Null, "The script had a mistake");
        }

        return answer.Task;
    }

    /// <summary>A path of a script's. Without a folder, it is in the script's own.</summary>
    private static bool IsWithin(string path, string folder) =>
        path.StartsWith(Path.GetFullPath(folder) + Path.DirectorySeparatorChar, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    private string PathOf(string path) => Path.GetFullPath(path, Path.GetFullPath(_extension.DataFolder));

    private void Browse(Uri page)
    {
        _extension.Uses.Add(ScriptFacts.Web);
        _extension.Browse(page);
    }

    /// <summary>Notes what a script needs for a picture: the web, a file or neither.</summary>
    private string Picture(string source)
    {
        if (!source.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            _extension.Uses.Add(source.StartsWith("http", StringComparison.OrdinalIgnoreCase) && source.Contains("://", StringComparison.Ordinal) ? ScriptFacts.Web : ScriptFacts.Files);
        }

        return source;
    }

    private JsValue WithFile<T>(string path, Func<string, Task<T>> run, Func<T, JsValue> with)
    {
        _extension.Uses.Add(ScriptFacts.Files);
        return Later(!App.IsTrial || IsWithin(PathOf(path), App.Extensions.ScriptFolder) ? run(PathOf(path))
            : Task.FromException<T>(new IOException("A trial has only the script's own files")), with);
    }

    private async Task<(int Status, string Address, string Text, List<(string Name, string Value)> Headers)> FetchAsync(
        string address, string method, List<(string Name, string Value)> headers, string? body, List<(string Name, string? Value, string? Path)>? form, bool isFollowed)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http"))
        {
            throw new ArgumentException($"{address} isn't a web address");
        }

        _extension.Uses.Add(ScriptFacts.Web);
        if (App.IsTrial)
        {
            throw new HttpRequestException("There are no websites in a trial");
        }

        var way = HttpMethod.Parse(method);
        for (var steps = 0; ; steps++)
        {
            using var request = new HttpRequestMessage(way, uri);
            request.Content = form is not null ? FormOf(form) : body is null ? null : new StringContent(body);
            foreach (var (name, value) in headers)
            {
                if (request.Content is { } content && name.StartsWith("content-", StringComparison.OrdinalIgnoreCase))
                {
                    content.Headers.Remove(name);
                    content.Headers.TryAddWithoutValidation(name, value);
                }
                else
                {
                    request.Headers.Remove(name);
                    request.Headers.TryAddWithoutValidation(name, value);
                }
            }

            // This computer itself is out of a proxy's reach.
            var proxy = uri.IsLoopback ? null : _extension.Proxy;
            using var own = App.WebHandler is { } pretended ? Extension.ClientOf(pretended, isOurs: false)
                : proxy is not null ? Extension.ClientOf(new SocketsHttpHandler { Proxy = LinkPreviews.Through(proxy), AllowAutoRedirect = false, UseCookies = false })
                : !uri.IsLoopback && _extension.LocalAddress is { } from ? Extension.ClientOf(Extension.LeavingFrom(from)) : null;
            using var answer = await (own ?? Web.Value).SendAsync(request, _ending.Token);
            if (!isFollowed || steps == MostSteps || NextOf(answer, uri) is not { } next)
            {
                return ((int)answer.StatusCode, uri.ToString(), await WebText.ReadAsync(answer.Content, _ending.Token),
                    [.. answer.Headers.Concat(answer.Content.Headers).Select(h => (h.Key, string.Join(", ", h.Value)))]);
            }

            // What the script says to one site, such as a key, isn't for another. Only what kind of text it sends is.
            if (!next.Host.Equals(uri.Host, StringComparison.OrdinalIgnoreCase) || next.Port != uri.Port && !(next.IsDefaultPort && uri.IsDefaultPort))
            {
                headers = [.. headers.Where(h => h.Name.Equals("content-type", StringComparison.OrdinalIgnoreCase))];
            }

            if (answer.StatusCode == HttpStatusCode.SeeOther && way != HttpMethod.Head || (int)answer.StatusCode is 300 or 301 or 302 && way == HttpMethod.Post)
            {
                (way, form, body) = (HttpMethod.Get, null, null);
                headers = [.. headers.Where(h => !h.Name.StartsWith("content-", StringComparison.OrdinalIgnoreCase))];
            }

            uri = next;
        }
    }

    /// <summary>So often an answer can lead elsewhere before it is taken as it is.</summary>
    private const int MostSteps = 20;

    /// <summary>Where an answer leads, or null when it is the last one. Nothing leads from https to http.</summary>
    private static Uri? NextOf(HttpResponseMessage answer, Uri from) =>
        (int)answer.StatusCode is 300 or 301 or 302 or 303 or 307 or 308 && answer.Headers.Location is { } location
            && Uri.TryCreate(from, location, out var next) && (next.Scheme == "https" || next.Scheme == "http" && from.Scheme == "http") ? next : null;

    /// <summary>What a web page's form would send, files included.</summary>
    private MultipartFormDataContent FormOf(List<(string Name, string? Value, string? Path)> form)
    {
        var content = new MultipartFormDataContent();
        try
        {
            foreach (var (name, value, path) in form)
            {
                if (path is null)
                {
                    content.Add(new StringContent(value ?? ""), name);
                    continue;
                }

                _extension.Uses.Add(ScriptFacts.Files);
                var file = new StreamContent(new FileStream(PathOf(path), FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true));
                file.Headers.ContentType = new(MimeMapping.MimeUtility.GetMimeMapping(path));
                content.Add(file, name, Path.GetFileName(path));
            }

            return content;
        }
        catch
        {
            content.Dispose();
            throw;
        }
    }

    private async Task<(int Code, string Output, string Errors)> RunProgramAsync(string program, string[] parameters)
    {
        _extension.Uses.Add(ScriptFacts.Programs);
        if (App.IsTrial)
        {
            throw new InvalidOperationException("There are no programs in a trial");
        }

        // One with a folder is counted from the script's own, as its files are.
        var found = Programs.Find(program, Path.GetFullPath(_extension.DataFolder)) ?? throw new InvalidOperationException($"{program} isn't installed");
        using var running = Process.Start(new ProcessStartInfo(found, parameters)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        }) ?? throw new InvalidOperationException($"{program} couldn't be started");
        try
        {
            // In a terminal it would take the keys that are meant for AppleCat, or wait for ever.
            running.StandardInput.Close();
            var output = running.StandardOutput.ReadToEndAsync(_ending.Token);
            var errors = running.StandardError.ReadToEndAsync(_ending.Token);
            await running.WaitForExitAsync(_ending.Token);
            return (running.ExitCode, await output, await errors);
        }
        catch (OperationCanceledException)
        {
            // The script is gone, and nobody else would end it.
            try
            {
                running.Kill(entireProcessTree: true);
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException)
            {
                // It ended just now, or doesn't let us.
            }

            throw;
        }
    }

    /// <summary>Fills in variables, without what is being typed in a conversation that is hidden from scripts.</summary>
    private string FillFor(Conversation where, string text)
    {
        App.HidesInput = App.Current is { } open && (IsHidden(open) || Commands.HasSecret(App, open, App.Client?.Input ?? ""));
        try
        {
            return _extension.Fill(text, where);
        }
        finally
        {
            App.HidesInput = false;
        }
    }

    // ---- What it keeps.

    /// <summary>A script's secrets are kept as passwords are, and it gets no others.</summary>
    private string SecretName(string name)
    {
        _extension.Uses.Add(ScriptFacts.Secrets);
        return _extension.SecretName(name);
    }

    private string StorePath => Path.Combine(_extension.DataFolder, "store.json");

    private Dictionary<string, string> Store => _store ??= ReadStore();

    private Dictionary<string, string> ReadStore()
    {
        var path = StorePath;
        var old = path + ".old";
        try
        {
            return Read(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            var missing = e is FileNotFoundException or DirectoryNotFoundException;
            Dictionary<string, string> saved;
            try
            {
                saved = Read(old);
            }
            catch (Exception other) when (other is IOException or UnauthorizedAccessException or JsonException)
            {
                if (missing && other is FileNotFoundException or DirectoryNotFoundException)
                {
                    return [];
                }

                throw new IOException($"{_extension.Name}: Neither store.json nor store.json.old could be read. {e.Message}", e);
            }

            if (!missing)
            {
                var broken = path + ".broken";
                for (var next = 2; File.Exists(broken); next++)
                {
                    broken = $"{path}.broken-{next}";
                }

                File.Move(path, broken);
            }

            File.Copy(old, path);
            App.Announcer.Answer($"{_extension.Name}: Couldn't read store.json. Used the earlier copy, store.json.old");
            return saved;
        }

        static Dictionary<string, string> Read(string path) =>
            JsonSerializer.Deserialize(File.ReadAllText(path), StoreJson.Default.DictionaryStringString) ?? throw new JsonException("Expected a set of names and values");
    }

    private void Keep(string key, string? text)
    {
        if (text is null)
        {
            Store.Remove(key);
        }
        else
        {
            Store[key] = text;
        }

        Directory.CreateDirectory(_extension.DataFolder);
        SafeFile.Write(StorePath, JsonSerializer.Serialize(Store, StoreJson.Default.DictionaryStringString));
    }

    // ---- Small things.

    private static string Text(JsValue[] given, int index) => given[index].ToString();

    private static int Count(JsValue number) => (int)Math.Clamp(TypeConverter.ToNumber(number), 0, 10_000);

    private JsArray List(IEnumerable<JsValue> values) => ScriptValues.List(_engine, values);
}

[JsonSerializable(typeof(Dictionary<string, string>))]
internal sealed partial class StoreJson : JsonSerializerContext;

/// <summary>The names that scripts have for what happens on a network: "message", "nickChanged", "joined".</summary>
public static class EventKinds
{
    /// <summary>All of them.</summary>
    public const string Any = "any";

    private static readonly Dictionary<string, Type> ByName = typeof(IrcEvent).Assembly.GetTypes()
        .Where(t => t.IsPublic && !t.IsAbstract && t.IsAssignableTo(typeof(IrcEvent)))
        .ToDictionary(Name, StringComparer.Ordinal);

    public static IReadOnlyCollection<string> All => ByName.Keys;

    internal static Type? Find(string name) => name == Any ? typeof(IrcEvent) : ByName.GetValueOrDefault(name);

    internal static string NameOf(IrcEvent happened) => Name(happened.GetType());

    private static string Name(Type type) => ScriptValues.Lower(type.Name.EndsWith("Event", StringComparison.Ordinal) ? type.Name[..^5] : type.Name);
}
