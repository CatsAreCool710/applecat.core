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
using AppleCat.Irc.Net;
using AppleCat.Irc.Session;

namespace AppleCat.Core;

/// <summary>One program that was started, until it has ended and all it wrote is shown or sent. All of it on AppleCat's own thread.</summary>
internal sealed class ExecProcess(int number, ExecRequest request, Conversation where, Process process, ExecLimits limits)
{
    /// <summary>More than this at once is only counted aloud, as with the answers of commands.</summary>
    private const int MostRead = 20;

    /// <summary>So many lines go at once, and the rest one by one.</summary>
    private const int FreeLines = 4;

    private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly List<string> _shown = [];
    private readonly Queue<string> _unsent = new();
    private Task? _sending;
    private bool _isFlushing;
    private int _lines;
    private int _sent;
    private int _read;
    private readonly long _started = where.Network.App.Clock.GetTimestamp();
    private long? _last;
    private bool _isAnswer;
    private bool _isOver;

    /// <summary>Where it was typed, and so where it sends with -out. What it shows can go elsewhere.</summary>
    private readonly Conversation _from = where;

    public int Number { get; } = number;

    public string Name { get; } = request.Name;

    public string Command { get; } = ExecValues.Settle(request.Command);

    public DateTimeOffset StartedAt { get; } = where.Network.App.Clock.GetUtcNow();

    /// <summary>Where its output is shown.</summary>
    public Conversation Where { get; set; } = where;

    public bool IsClosed { get; private set; }

    /// <summary>What it is called in lines about it.</summary>
    public string Title => $"%{Number.ToString(CultureInfo.InvariantCulture)} ({(Name.Length > 0 ? Name + ": " : "")}{Command})";

    /// <summary>Shows and sends what it writes until it ends.</summary>
    public async Task FollowAsync()
    {
        var reading = Task.WhenAll(ReadAsync(process.StandardOutput.BaseStream, isError: false), ReadAsync(process.StandardError.BaseStream, isError: true));
        await process.WaitForExitAsync();

        // A program that it started and left behind can keep these open for as long as it runs.
        try
        {
            await reading.WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch (TimeoutException)
        {
            // What comes later isn't of this command.
        }

        _isOver = true;

        // It is still running for the user, who can end it, until the last line went out.
        if (_unsent.Count > FreeLines && !IsClosed && !request.IsHushed && _from.Network.PaceNow != SendPace.None)
        {
            Write([$"{Phrases.Count(_unsent.Count, "line")} still to send, {_from.Network.PaceNow.PerLine.TotalSeconds:0.#} seconds or more for each. /exec -close stops it"]);
        }

        while (_sending is { IsCompleted: false } sending)
        {
            await sending;
        }

        Flush();
        var code = process.ExitCode;
        List<string> end = [];
        var hidden = request.IsQuiet ? _lines : limits.Shown > 0 ? Math.Max(0, _lines - limits.Shown) : 0;
        if (hidden > 0 || _lines > MostRead)
        {
            var count = Phrases.Count(_lines, "line");
            end.Add(hidden == _lines ? $"{count} not shown"
                : hidden > 0 ? $"{count}, the last {hidden.ToString("#,0", CultureInfo.InvariantCulture)} not shown" : count);
        }

        if (_sent > limits.Sent && limits.Sent > 0 && !IsClosed)
        {
            end.Add(Phrases.Count(_sent - limits.Sent, "more line wasn't sent", "more lines weren't sent"));
        }

        if (!request.IsSilent && limits.Tells(code))
        {
            end.Add(IsClosed ? $"Process {Title} was closed" : $"Process {Title} ended with code {code.ToString(CultureInfo.InvariantCulture)}");
        }

        if (end.Count > 0)
        {
            Write(end);
        }

        process.Dispose();
    }

    internal async Task ReadAsync(Stream stream, bool isError)
    {
        var (reader, buffer) = (new ProgramLines(), new byte[16 * 1024]);
        try
        {
            int count;
            while ((count = await stream.ReadAsync(buffer)) > 0)
            {
                foreach (var line in reader.Add(buffer.AsMemory(0, count)))
                {
                    Got(line, isError);
                }
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // It ended in the middle.
        }

        if (reader.End() is { } last)
        {
            Got(last, isError);
        }
    }

    private void Got(string line, bool isError)
    {
        if (line.Length == 0 || IsClosed || _isOver)
        {
            return;
        }

        // What went wrong is for the user, wherever the rest goes.
        if (request.To != ExecTarget.User && !isError)
        {
            if (++_sent <= limits.Sent || limits.Sent == 0)
            {
                _unsent.Enqueue(line);
                _sending = _sending is { IsCompleted: false } ? _sending : SendAsync();
            }

            return;
        }

        _lines++;
        if (request.IsQuiet || (limits.Shown > 0 && _lines > limits.Shown))
        {
            return;
        }

        var clock = Where.Network.App.Clock;
        var now = clock.GetTimestamp();
        var answer = clock.GetElapsedTime(_started, now) < TimeSpan.FromSeconds(2);
        if (_last is { } last && clock.GetElapsedTime(last, now) >= TimeSpan.FromSeconds(3))
        {
            BeginAgain();
        }
        else if (answer != _isAnswer)
        {
            // Don't mix an answer and later news while waiting to read several lines together.
            Flush();
        }

        _last = now;
        _isAnswer = answer;
        _shown.Add(line);
        if (!_isFlushing)
        {
            _isFlushing = true;
            _ = FlushSoonAsync();
        }
    }

    /// <summary>A program writes its lines one by one, and they are read together.</summary>
    private async Task FlushSoonAsync()
    {
        await Task.Delay(TimeSpan.FromMilliseconds(400));
        _isFlushing = false;
        Flush();
    }

    private void Flush()
    {
        if (_shown.Count == 0)
        {
            return;
        }

        var lines = _shown.ToList();
        _shown.Clear();
        var howMany = Math.Clamp(MostRead - _read, 0, lines.Count);
        if (howMany > 0)
        {
            Write(lines.Take(howMany), interrupts: _read == 0, asAnswer: _isAnswer);
        }

        if (howMany < lines.Count)
        {
            if (_read <= MostRead)
            {
                Write(["The rest is only shown"], asAnswer: _isAnswer);
            }

            Write(lines.Skip(howMany), isSpoken: false, asAnswer: _isAnswer);
        }

        _read += lines.Count;
    }

    private void Write(IEnumerable<string> lines, bool isSpoken = true, bool interrupts = false, bool? asAnswer = null)
    {
        if (request.IsHushed)
        {
            return;
        }

        var app = Where.Network.App;
        var answer = asAnswer ?? (app.Clock.GetElapsedTime(_started) < TimeSpan.FromSeconds(2));
        if (Where != Where.Network.Server && !app.AllConversations.Contains(Where))
        {
            var closed = Where.Title;
            Where = Where.Network.Server;
            app.Write(Where, [$"{closed} is closed. Process {Title} is shown here now"], answer || app.Announcer.Hears(Where), interrupts: false);
            interrupts = false;
        }

        app.Write(Where, lines, isSpoken && (answer || app.Announcer.Hears(Where)), answer && interrupts);
    }

    private void BeginAgain()
    {
        Flush();
        _read = 0;
        _last = null;
    }

    /// <summary>How long the lines so far take to go out. It outlives one run of <see cref="SendAsync"/>, as a slow program has many.</summary>
    private TimeSpan _ahead;
    private long _aheadAt;

    private TimeSpan Ahead() => _ahead - Stopwatch.GetElapsedTime(_aheadAt) is { Ticks: > 0 } left ? left : TimeSpan.Zero;

    private async Task SendAsync()
    {
        // What AppleCat and a bouncer have taken can't be taken back. So it goes to them as slowly
        // as they send it on, and stops when the user says so.
        while (!IsClosed && _unsent.TryDequeue(out var line))
        {
            var pace = _from.Network.PaceNow;
            var cost = pace.PerLine + TimeSpan.FromSeconds((double)line.Length / pace.BytesPerSecond);
            var ahead = Ahead();
            (_ahead, _aheadAt) = (ahead + cost, Stopwatch.GetTimestamp());
            if (ahead + cost > cost * FreeLines)
            {
                try
                {
                    await _stopped.Task.WaitAsync(ahead + cost - (cost * FreeLines));
                    return;
                }
                catch (TimeoutException)
                {
                    // Nobody stopped it, so it is the turn of the next line.
                }
            }

            Task<bool> Say() => request.To == ExecTarget.Here
                ? _from.Network.SayAsync(_from, line)
                : _from.Network.SayAsync(request.Target, line, request.To == ExecTarget.Notice ? MessageKind.Notice : MessageKind.Message);
            var isSent = await (request.IsHushed ? _from.Network.App.HushAsync(Say) : Say());
            if (!isSent)
            {
                // It was told why. The rest wouldn't go out either.
                _unsent.Clear();
                Close();
            }
        }
    }

    /// <summary>Writes a line to it, as if it was typed there. False when it takes none.</summary>
    public async Task<bool> WriteAsync(string line)
    {
        try
        {
            BeginAgain();
            await process.StandardInput.WriteLineAsync(line);
            await process.StandardInput.FlushAsync();
            return true;
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Ends it with all that it started, and shows and sends no more of it.</summary>
    public void Close()
    {
        IsClosed = true;
        _stopped.TrySetResult();
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException or AggregateException)
        {
            // It has ended already.
        }
    }

    /// <summary>Sends it a signal, which only Linux and the Mac have. Gives what went wrong, or null.</summary>
    public string? Signal(string name)
    {
        if (Programs.Find("kill") is not { } kill)
        {
            return "It couldn't be sent, because kill isn't installed";
        }

        using var sender = Process.Start(new ProcessStartInfo(kill, [$"-{name.ToUpperInvariant()}", process.Id.ToString(CultureInfo.InvariantCulture)]) { UseShellExecute = false, RedirectStandardInput = true });
        sender?.StandardInput.Close();
        sender?.WaitForExit(1000);
        return null;
    }
}

/// <summary>What the settings said when the program was started. 0 is no limit.</summary>
internal sealed record ExecLimits(int Shown, int Sent, ExecEnding Ending)
{
    public bool Tells(int code) => Ending switch { ExecEnding.Never => false, ExecEnding.Failed => code != 0, _ => true };
}
