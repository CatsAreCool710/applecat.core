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
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using AppleCat.Core;

namespace AppleCat.Core.Tests;

/// <summary>Remembers what was said.</summary>
internal sealed class Listener : ISpeaker
{
    public List<string> Said { get; } = [];

    public void Say(string text, bool interrupts) => Said.Add((interrupts ? "! " : "") + text);

    public string[] Take()
    {
        var said = Said.ToArray();
        Said.Clear();
        return said;
    }
}

/// <summary>Runs a test on one thread, as the window does.</summary>
internal static class OneThread
{
    /// <summary>
    /// Each test holds a thread while it waits, and new ones come slowly. With enough from the start, the
    /// servers of other tests answer in time on a busy computer too.
    /// </summary>
    static OneThread()
    {
        ThreadPool.GetMinThreads(out var workers, out var ports);
        _ = ThreadPool.SetMinThreads(Math.Max(workers, 100), ports);
    }

    public static bool IsOn => SynchronizationContext.Current is Context
        || SynchronizationContext.Current?.GetType().Name == "DispatcherSynchronizationContext";

    public static void Run(Func<Task> test)
    {
        var before = SynchronizationContext.Current;
        using var context = new Context();
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            var task = test();
            task.ContinueWith(_ => context.Finish(), TaskScheduler.Default);
            context.Work();
            task.GetAwaiter().GetResult();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(before);
        }
    }

    private sealed class Context : SynchronizationContext, IDisposable
    {
        private readonly BlockingCollection<(SendOrPostCallback, object?)> _work = [];

        public override void Post(SendOrPostCallback d, object? state)
        {
            try
            {
                _work.Add((d, state));
            }
            catch (InvalidOperationException)
            {
                // The test is over.
            }
        }

        public void Finish() => _work.CompleteAdding();

        public void Work()
        {
            foreach (var (action, state) in _work.GetConsumingEnumerable())
            {
                action(state);
            }
        }

        public void Dispose() => _work.Dispose();
    }
}

/// <summary>The time of another clock, while whatever waits does so in real time, as the servers in tests are real.</summary>
internal sealed class SameTime(TimeProvider clock) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => clock.GetUtcNow();
}

/// <summary>An app with one network, and nobody at the other end unless a server is given.</summary>
internal sealed class TestApp : IAsyncDisposable
{
    /// <summary>For logs that a test writes without saying where.</summary>
    private readonly string _logs = Path.Combine(Path.GetTempPath(), $"applecat-tests-logs-{Guid.NewGuid():N}");

    private readonly string? _ownFolder;

    public TestApp(NetworkConfig? config = null, HistoryStore? history = null, TimeProvider? clock = null, Settings? settings = null, string? folder = null,
        HttpMessageHandler? web = null, bool checksForUpdates = false, Irc.Net.SendPace? pace = null, ISecretStore? secrets = null, bool hasOwnStatus = false)
    {
        if (!OneThread.IsOn)
        {
            // Otherwise what is loaded comes back on another thread, while the test goes on.
            throw new InvalidOperationException("Tests with an app run in OneThread.Run");
        }

        _ownFolder = folder is null ? Path.Combine(Path.GetTempPath(), $"applecat-tests-data-{Guid.NewGuid():N}") : null;
        settings ??= new Settings { Networks = [config ?? new NetworkConfig { Name = "Net", Host = "irc.test", Nick = "me" }] };
        App = new ChatApp(settings, null, secrets ?? Secrets, new Irc.Net.MemorySecurePromiseStore(), history ?? new HistoryStore(null), Listener, clock, hasOwnStatus)
        {
            IsActive = true,
            Pace = pace ?? Irc.Net.SendPace.None,
            WebHandler = web,
            ConnectionClock = clock is null ? null : new SameTime(clock),
            MayCheckForUpdates = checksForUpdates,
            DataFolder = folder ?? _ownFolder!,
            UsualLogFolder = _logs,
        };
        // The time is another one each time that a test runs.
        App.Preferences.SkipsAnswerTimes = true;
        App.Preferences.SpokenTime = TimePlace.None;

        // Servers in tests expect what the test is about.
        App.Preferences.UserModes = "";
        App.Alerted += Alerts.Add;
        App.Failed += Failures.Add;
        App.Sounded += Sounds.Add;
    }

    /// <summary>A server to hang up on at the end, so that leaving takes no time.</summary>
    public ScriptedServer? Server { get; init; }

    public Listener Listener { get; } = new();

    public MemorySecretStore Secrets { get; } = new();

    public ChatApp App { get; }

    public List<Alert> Alerts { get; } = [];

    public List<SoundEvent> Sounds { get; } = [];

    public List<Exception> Failures { get; } = [];

    public ChatNetwork Network => App.Networks[0];

    public Conversation Conversation(string name) => Network.Find(name) ?? throw new InvalidOperationException("No " + name);

    /// <summary>Waits for something to become true, which takes real time where there is a real connection.</summary>
    public async Task Until(Func<bool> isSo, string what, int seconds = 40)
    {
        for (var i = 0; !isSo(); i++)
        {
            if (i > seconds * 60)
            {
                Assert.Fail($"Never: {what}. Failures: {string.Join("\n", Failures)}\nIn: {App.Current?.Name}, a dialog: {App.HasDialog}\n"
                    + string.Join("\n", App.Conversations.SelectMany(c => c.Lines.TakeLast(6).Select(l => $"{c.Name}: {l}"))));
            }

            await Task.Delay(10);
        }
    }

    public async ValueTask DisposeAsync()
    {
        Server?.Hang();
        try
        {
            await App.DisposeAsync();
        }
        finally
        {
            if (Directory.Exists(_logs))
            {
                Directory.Delete(_logs, recursive: true);
            }

            if (Directory.Exists(_ownFolder))
            {
                Directory.Delete(_ownFolder, recursive: true);
            }
        }

        Assert.Empty(Failures);
    }
}

/// <summary>A server that does what the test says, on this computer only.</summary>
internal sealed class ScriptedServer : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private StreamReader? _reader;
    private StreamWriter? _writer;
    private TcpClient? _client;

    public ScriptedServer() => _listener.Start();

    public NetworkConfig Config(params string[] channels) => new()
    {
        Name = "Net",
        Host = "127.0.0.1",
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port,
        UseTls = false,
        Nick = "me",
        Channels = [.. channels.Select(c => new ChannelConfig { Name = c })],
    };

    private X509Certificate2? _certificate;

    /// <summary>The same, with encryption, which passwords need.</summary>
    public NetworkConfig SecureConfig()
    {
        using var key = RSA.Create(2048);
        using var made = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));

        // Windows can only use the key for a connection after this.
        _certificate = X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null);
        var config = Config();
        (config.UseTls, config.AcceptedCertificates) = (true, [OwnCertificate.FingerprintsOf(_certificate).Sha256]);
        return config;
    }

    /// <summary>Only what Expect has read so far. To check that nothing followed it, wait for Rest.</summary>
    public List<string> Received { get; } = [];

    /// <summary>What the client sent from the given position through the last line queued before this call.</summary>
    public async Task<IReadOnlyList<string>> Rest(TestApp t, int since = 0)
    {
        // A reply to a ping jumps the queue. Tags, including read receipts, wait even for user commands.
        const string Tag = "example.org/end";
        if (t.Network.Can("message-tags") && t.Network.Rules.AllowsTag(Tag))
        {
            Assert.True(await t.Network.SendAsync(irc => irc.SendTagAsync(t.Network.Nick, Tag, "1")));
            await Expect("@+" + Tag + "=1 TAGMSG ");
        }
        else
        {
            Assert.True(await Commands.TypedAsync(t.App, t.Network.Server, "/raw END"));
            await Expect("END");
        }

        return Received.GetRange(since, Received.Count - since - 1);
    }

    /// <summary>The name and password that the client logged in with.</summary>
    public string Login { get; private set; } = "";

    public async Task Accept(string capabilities = "", string tokens = "", string nick = "me", bool? persistence = null)
    {
        _client?.Dispose();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        _client = await _listener.AcceptTcpClientAsync(limit.Token);
        Stream stream = _client.GetStream();
        if (_certificate is not null)
        {
            var tls = new SslStream(stream);
            await tls.AuthenticateAsServerAsync(_certificate);
            stream = tls;
        }

        _reader = new StreamReader(stream, Encoding.UTF8);
        _writer = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\r\n", AutoFlush = true };
        await Expect("USER");
        await Send($":s CAP * LS :{(capabilities.StartsWith("sasl ", StringComparison.Ordinal) ? "sasl=PLAIN" + capabilities[4..] : capabilities)}");
        if (capabilities.Length > 0)
        {
            await Expect("CAP REQ");
            await Send($":s CAP * ACK :{capabilities}");
        }

        if (capabilities.Split(' ').Contains("sasl"))
        {
            await Expect("AUTHENTICATE PLAIN");
            await Send("AUTHENTICATE +");
            Login = Encoding.UTF8.GetString(Convert.FromBase64String((await Expect("AUTHENTICATE ")).Split(' ')[1])).Replace('\0', ' ').Trim();
            await Send(":s 900 me me!u@h me :You are logged in", ":s 903 me :Done");
        }

        await Send($":s 001 {nick} :Welcome {nick}!u@h", $":s 005 {nick} {tokens}CHANTYPES=# PREFIX=(ov)@+ MODES=4 :ok");
        if (persistence is bool on)
        {
            await Send($":s PERSISTENCE STATUS DEFAULT {(on ? "ON" : "OFF")}");
        }

        await Send($":s 376 {nick} :End");
    }

    public async Task Send(params string[] lines)
    {
        foreach (var line in lines)
        {
            await _writer!.WriteLineAsync(line);
        }
    }

    public async Task<string> Expect(string start)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        while (await Read(limit.Token) is { } line)
        {
            Received.Add(line);
            if (line.StartsWith("PING ", StringComparison.Ordinal) && !start.StartsWith("PING", StringComparison.Ordinal))
            {
                await Send("PONG s " + line[5..]);
            }

            if (line.StartsWith(start, StringComparison.Ordinal))
            {
                return line;
            }
        }

        throw new IOException("Closed before " + start);
    }

    private async Task<string?> Read(CancellationToken cancellation)
    {
        try
        {
            return await _reader!.ReadLineAsync(cancellation);
        }
        catch (OperationCanceledException e)
        {
            throw new TimeoutException("Nothing more came after: " + string.Join(" | ", Received.TakeLast(8)), e);
        }
    }

    public void Hang() => _client?.Dispose();

    public void Dispose()
    {
        _client?.Dispose();
        _listener.Dispose();
        _certificate?.Dispose();
    }
}

/// <summary>
/// The names that are in what people have saved: their settings, formats, aliases and keys. One that
/// goes away takes their choice with it, so each is in a list, and a test fails when one is gone.
/// </summary>
internal static class SavedNames
{
    private static readonly Lock Writing = new();

    /// <param name="file">The list, with one name on each line.</param>
    /// <param name="of">What the names begin with that this is about, or empty for all of them.</param>
    /// <param name="now">The names that there are, as they are in the list.</param>
    public static void Check(string file, string of, IEnumerable<string> now)
    {
        var names = now.ToHashSet(StringComparer.Ordinal);
        lock (Writing)
        {
            var kept = File.ReadAllLines(file).Where(l => l.Length > 0 && l[0] != '#').ToList();
            var gone = kept.Where(n => n.StartsWith(of, StringComparison.Ordinal) && !names.Contains(n)).ToList();
            Assert.True(gone.Count == 0, $"People can have these saved, and they would stop working: {string.Join(", ", gone)}. Keep the old name, or have what was saved changed to the new one. "
                + $"Only then take it out of {Path.GetFileName(file)}");

            var added = names.Except(kept).Order(StringComparer.Ordinal).ToList();
            if (added.Count > 0 && Environment.GetEnvironmentVariable("APPLECAT_WRITE_NAMES") == "1")
            {
                var top = File.ReadLines(file).TakeWhile(l => l.StartsWith('#'));
                File.WriteAllText(file, string.Join('\n', [.. top, .. kept.Concat(added).Order(StringComparer.Ordinal), ""]));
                return;
            }

            Assert.True(added.Count == 0, $"New names: {string.Join(", ", added.Take(20))}. They can't be changed later without care. Run the tests once with APPLECAT_WRITE_NAMES=1 to put them in {Path.GetFileName(file)}");
        }
    }
}
