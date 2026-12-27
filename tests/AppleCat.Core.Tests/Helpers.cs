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
using System.Net.Sockets;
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

/// <summary>An app with one network, and nobody at the other end unless a server is given.</summary>
internal sealed class TestApp : IAsyncDisposable
{
    public TestApp(NetworkConfig? config = null, HistoryStore? history = null, TimeProvider? clock = null, Settings? settings = null, string? folder = null,
        HttpMessageHandler? web = null, bool checksForUpdates = false)
    {
        if (!OneThread.IsOn)
        {
            // Otherwise what is loaded comes back on another thread, while the test goes on.
            throw new InvalidOperationException("Tests with an app run in OneThread.Run");
        }

        settings ??= new Settings { Networks = [config ?? new NetworkConfig { Name = "Net", Host = "irc.test", Nick = "me" }] };
        App = new ChatApp(settings, null, Secrets, new Irc.Net.MemorySecurePromiseStore(), history ?? new HistoryStore(null), Listener, clock)
        {
            IsActive = true,
            Pace = Irc.Net.SendPace.None,
            WebHandler = web,
            MayCheckForUpdates = checksForUpdates,
            DataFolder = folder ?? Path.Combine(Path.GetTempPath(), "applecat-tests-none"),
        };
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
    public async Task Until(Func<bool> isSo, string what, int seconds = 15)
    {
        for (var i = 0; !isSo(); i++)
        {
            if (i > seconds * 100)
            {
                Assert.Fail($"Never: {what}. Failures: {string.Join("\n", Failures)}\n"
                    + string.Join("\n", App.Conversations.SelectMany(c => c.Lines.TakeLast(6).Select(l => $"{c.Name}: {l}"))));
            }

            await Task.Delay(10);
        }
    }

    public async ValueTask DisposeAsync()
    {
        Server?.Hang();
        await App.DisposeAsync();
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

    public List<string> Received { get; } = [];

    public async Task Accept(string capabilities = "")
    {
        _client?.Dispose();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        _client = await _listener.AcceptTcpClientAsync(limit.Token);
        _reader = new StreamReader(_client.GetStream(), Encoding.UTF8);
        _writer = new StreamWriter(_client.GetStream(), new UTF8Encoding(false)) { NewLine = "\r\n", AutoFlush = true };
        await Expect("USER");
        await Send($":s CAP * LS :{capabilities}");
        if (capabilities.Length > 0)
        {
            await Expect("CAP REQ");
            await Send($":s CAP * ACK :{capabilities}");
        }

        await Send(":s 001 me :Welcome me!u@h", ":s 005 me CHANTYPES=# PREFIX=(ov)@+ MODES=4 :ok", ":s 376 me :End");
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
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (await _reader!.ReadLineAsync(limit.Token) is { } line)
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

    public void Hang() => _client?.Dispose();

    public void Dispose()
    {
        _client?.Dispose();
        _listener.Dispose();
    }
}
