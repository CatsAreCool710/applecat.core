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

using System.Net;
using System.Net.Sockets;
using System.Text;

namespace AppleCat.Core.Extensions;

/// <summary>
/// A pretend network for trying out a script: a channel on this computer with a few people and a bot in it, who
/// only say what the trial has them say. Nobody else can reach it.
/// </summary>
internal sealed class TrialServer : IDisposable
{
    public const string Channel = "#test";
    public const string Bot = "helper";

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _ending = new();
    private readonly Lock _lock = new();
    private readonly List<(string Where, string Text)> _said = [];
    private TcpClient? _client;
    private StreamWriter? _writer;
    private TaskCompletionSource? _answered;
    private int _asked;

    public TrialServer()
    {
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = ServeAsync();
    }

    public int Port { get; }

    /// <summary>The nicks that are in the channel besides the user.</summary>
    private readonly List<string> _people = ["ann", "bob", "carol", Bot];

    public Task RenameAsync(string old, string nick)
    {
        lock (_lock)
        {
            _people[_people.IndexOf(old)] = nick;
            return SendAsync($":{old}!{old}@example.org NICK :{nick}");
        }
    }

    public Task QuitAsync(string nick)
    {
        lock (_lock)
        {
            _people.Remove(nick);
            return SendAsync($":{nick}!{nick}@example.org QUIT :Bye");
        }
    }

    public Task JoinAsync(string nick)
    {
        lock (_lock)
        {
            _people.Add(nick);
            return SendAsync($":{nick}!{nick}@example.org JOIN {Channel}");
        }
    }

    /// <summary>What went to people and channels since the last time, and where.</summary>
    public IReadOnlyList<(string Where, string Text)> Take()
    {
        lock (_lock)
        {
            var said = _said.ToList();
            _said.Clear();
            return said;
        }
    }

    public Task SayAsync(string nick, string text, string where = Channel) =>
        SendAsync($"{(nick == Bot ? "@bot " : "")}:{nick}!{nick}@example.org PRIVMSG {where} :{text}");

    public Task SendAsync(string line)
    {
        try
        {
            lock (_lock)
            {
                _writer?.Write(line + "\r\n");
                _writer?.Flush();
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException)
        {
            // It hung up just now.
        }

        return Task.CompletedTask;
    }

    /// <summary>Waits for messages queued by the script. The answer to a ping can go ahead of them.</summary>
    public async Task<bool> SentAsync(ChatNetwork network)
    {
        var answered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int number;
        lock (_lock)
        {
            number = ++_asked;
            _answered = answered;
        }

        return await network.SendAsync("END", $"trial{number}")
            && await Task.WhenAny(answered.Task, Task.Delay(10_000, _ending.Token)) == answered.Task;
    }

    /// <summary>Waits for the answer to a ping after the server's lines.</summary>
    public async Task ReachAsync()
    {
        var answered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock)
        {
            if (_writer is null)
            {
                return;
            }

            _answered = answered;
        }

        await SendAsync($"PING :trial{++_asked}");
        await Task.WhenAny(answered.Task, Task.Delay(1_000, _ending.Token));
    }

    /// <summary>The connection is lost, as when the wireless goes away.</summary>
    public void Hang()
    {
        lock (_lock)
        {
            _client?.Dispose();
            _writer = null;
        }
    }

    public void Dispose()
    {
        _ending.Cancel();
        Hang();
        _listener.Dispose();
        _ending.Dispose();
    }

    private async Task ServeAsync()
    {
        try
        {
            while (true)
            {
                var client = await _listener.AcceptTcpClientAsync(_ending.Token).ConfigureAwait(false);
                var stream = client.GetStream();
                lock (_lock)
                {
                    (_client, _writer) = (client, new StreamWriter(stream, new UTF8Encoding(false)));
                }

                _ = ReadAsync(new StreamReader(stream, Encoding.UTF8));
            }
        }
        catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException)
        {
            // The trial is over.
        }
    }

    private async Task ReadAsync(StreamReader reader)
    {
        using var _ = reader;
        var nick = "me";
        try
        {
            while (await reader.ReadLineAsync(_ending.Token).ConfigureAwait(false) is { } line)
            {
                await HandleAsync(line, nick).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException)
        {
            // It hung up.
        }
    }

    private async Task HandleAsync(string line, string nick)
    {
        // A tag for typing or the like comes before the command.
        line = line.StartsWith('@') ? line[(line.IndexOf(' ', StringComparison.Ordinal) + 1)..] : line;
        var at = line.IndexOf(" :", StringComparison.Ordinal);
        var words = (at < 0 ? line : line[..at]).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (at >= 0)
        {
            words.Add(line[(at + 2)..]);
        }

        var (command, first, last) = (words[0].ToUpperInvariant(), words.ElementAtOrDefault(1) ?? "", words[^1]);
        Task Reply(string text) => SendAsync($":trial.test {text}");
        switch (command)
        {
            case "CAP" when first == "LS":
                await Reply("CAP * LS :message-tags server-time multi-prefix");
                break;
            case "CAP" when first == "REQ":
                await Reply($"CAP * ACK :{last}");
                break;
            case "USER":
                await Reply($"001 {nick} :Welcome {nick}!{nick}@example.org");
                await Reply($"005 {nick} CHANTYPES=# PREFIX=(ov)@+ CHANMODES=b,k,l,imnt MODES=4 BOT=B NETWORK=Trial CASEMAPPING=rfc1459 :are supported by this server");
                await Reply($"376 {nick} :End of the message of the day");
                break;
            case "PING":
                await Reply($"PONG trial.test :{last}");
                break;
            case "PONG" or "END":
                lock (_lock)
                {
                    if (last == $"trial{_asked}")
                    {
                        _answered?.TrySetResult();
                    }
                }

                break;
            case "JOIN" or "NAMES":
                foreach (var channel in first.Split(','))
                {
                    if (command == "JOIN")
                    {
                        await SendAsync($":{nick}!{nick}@example.org JOIN {channel}");
                    }

                    string names;
                    lock (_lock)
                    {
                        names = channel.Equals(Channel, StringComparison.OrdinalIgnoreCase) ? string.Join(' ', _people) : "";
                    }

                    await Reply($"353 {nick} = {channel} :@{nick} {names}");
                    await Reply($"366 {nick} {channel} :End of the list");
                }

                break;
            case "PART":
                await SendAsync($":{nick}!{nick}@example.org PART {first}");
                break;
            case "WHO":
                await Reply($"315 {nick} {first} :End of the list");
                break;
            case "WHOIS":
                bool here;
                lock (_lock)
                {
                    here = _people.Contains(last, StringComparer.OrdinalIgnoreCase);
                }

                await Reply(here ? $"311 {nick} {last} {last} example.org * :{last}" : $"401 {nick} {last} :No such nick");
                await Reply($"318 {nick} {last} :End of the answer");
                break;
            case "MODE" when words.Count == 2 && first.StartsWith('#'):
                await Reply($"324 {nick} {first} +nt");
                break;
            case "PRIVMSG" or "NOTICE" when words.Count > 2:
                lock (_lock)
                {
                    _said.Add((first, last));
                }

                break;
            case "QUIT":
                Hang();
                break;
        }
    }
}
