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

using System.Globalization;
using AppleCat.Irc.Session;

namespace AppleCat.Core;

/// <summary>What would go for good with shorter limits. Use the same answer to carry it out.</summary>
public sealed class HistoryChange
{
    internal HistoryChange(HistoryLimits previous, HistoryLimits limits, HistoryStore.Plan? history = null, TextLog.Plan? logs = null, string? problem = null)
    {
        Previous = previous;
        Limits = limits;
        History = history;
        Logs = logs;
        Problem = problem;
    }

    internal HistoryLimits Previous { get; }
    internal HistoryStore.Plan? History { get; }
    internal TextLog.Plan? Logs { get; }
    public HistoryLimits Limits { get; }
    public int Lines => History?.Count ?? 0;
    public int Files => Logs?.Paths.Length ?? 0;
    public string? Problem { get; }

    /// <summary>What to ask about, or nothing when everything stays.</summary>
    public string? Question
    {
        get
        {
            var lines = Wording.Count(Lines, "line", "lines") + " of history";
            var files = Wording.Count(Files, "log file", "log files");
            return (Lines, Files) switch
            {
                (0, 0) => null,
                (_, 0) => $"That deletes {lines} for good.",
                (0, _) => $"That deletes {files} for good.",
                _ => $"That deletes {lines} and {files} for good.",
            };
        }
    }
}

public sealed partial class ChatApp
{
    private long _forgotAt;
    private HistoryLimits _forgot;
    private HistoryLimits Agreed => Settings.AgreedLimits!;
    private readonly Dictionary<string, HistoryChange> _questions = [];
    private readonly Dictionary<string, int> _asked = [];

    /// <summary>Kept for callers that ask only about lines.</summary>
    public async Task<int> WouldForgetAsync(int days, int eventDays, int megabytes)
    {
        var change = await WouldForgetAsync(new HistoryLimits(days, eventDays, megabytes, Agreed.LogDays));
        return change.Problem is null ? change.Lines : throw new HistoryException(change.Problem);
    }

    public Task<HistoryChange> WouldForgetAsync(HistoryLimits limits)
    {
        ArgumentNullException.ThrowIfNull(limits);
        var before = Agreed;
        var keep = limits.KeepAtLeast(before);
        return CountAsync(before, limits, new HistoryLimits(
            keep.Days != limits.Days ? limits.Days : 0,
            keep.EventDays != limits.EventDays ? limits.EventDays : 0,
            keep.Megabytes != limits.Megabytes ? limits.Megabytes : 0,
            keep.LogDays != limits.LogDays ? limits.LogDays : 0));
    }

    private async Task<HistoryChange> CountAsync(HistoryLimits before, HistoryLimits limits, HistoryLimits shorter, bool regular = false)
    {
        if (_waitingForTime && (shorter.Days > 0 || shorter.EventDays > 0 || shorter.LogDays > 0))
        {
            return new(before, limits, problem: "The date looks too far ahead of your history. Check the date and try again after connecting");
        }

        var now = Clock.GetUtcNow();
        DateTimeOffset? Since(int days) => days > 0 ? now.AddDays(-days) : null;

        HistoryStore.Plan? history = null;
        if (shorter.Days > 0 || shorter.EventDays > 0 || shorter.Megabytes > 0)
        {
            try
            {
                history = await History.PlanAsync(Since(shorter.Days), Since(shorter.EventDays), shorter.Megabytes * 1024L * 1024, regular);
            }
            catch (HistoryException e)
            {
                return new(before, limits, problem: "The history can't be read: " + e.Message);
            }
        }

        try
        {
            var logs = Since(shorter.LogDays) is { } until ? await _log.CountAsync(until) : null;
            return new(before, limits, history, logs);
        }
        catch (HistoryException e)
        {
            return new(before, limits, problem: "The list of log files can't be read: " + e.Message);
        }
    }

    private async Task<string?> DeleteOldAsync(HistoryChange change)
    {
        if (change.Problem is { } problem)
        {
            return problem;
        }

        if (change.Previous != Agreed)
        {
            return "What is kept has changed. Choose again";
        }

        if (change.History is { Count: > 0 } plan && await History.ForgetAsync(plan) is null)
        {
            return "The history couldn't be deleted. Check how much would go and try again";
        }

        if (change.Previous != Agreed)
        {
            return "What is kept has changed. Choose again";
        }

        if (change.Logs is { Paths.Length: > 0 } logs)
        {
            _log.Forget(logs);
        }

        return null;
    }

    /// <summary>Accepts the limits that were counted, or gives the reason why they couldn't be used.</summary>
    public async Task<string?> KeepLessAsync(HistoryChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        return await AcceptAsync(change, null);
    }

    private bool _acceptingLimits;

    private async Task<string?> AcceptAsync(HistoryChange change, string? only)
    {
        if (_acceptingLimits)
        {
            return "Wait for the earlier change to finish";
        }

        _acceptingLimits = true;
        try
        {
            if (await DeleteOldAsync(change) is { } problem)
            {
                return problem;
            }
        }
        finally
        {
            _acceptingLimits = false;
        }

        var next = change.Limits;
        Settings.AgreedLimits = next;
        var p = Preferences;
        if (only is null or "history_days")
        {
            p.HistoryDays = next.Days;
        }

        if (only is null or "event_days")
        {
            p.EventDays = next.EventDays;
        }

        if (only is null or "history_size")
        {
            p.HistoryMegabytes = next.Megabytes;
        }

        if (only is null or "log_days")
        {
            p.LogDays = next.LogDays;
        }

        _forgot = HistoryLimits.Of(p);
        // One answer mustn't replace the line or file count for an unrelated question.
        var before = change.Previous;
        Answered("history_days", before.Days, next.Days);
        Answered("event_days", before.EventDays, next.EventDays);
        Answered("history_size", before.Megabytes, next.Megabytes);
        Answered("log_days", before.LogDays, next.LogDays);

        void Answered(string name, int oldLimit, int newLimit)
        {
            if (oldLimit != newLimit || only == name)
            {
                _questions.Remove(name);
                _asked.Remove(name);
            }
        }

        SaveSoon();
        return null;
    }

    internal async Task<string?> ChooseLimitAsync(string name, int value, bool isSure)
    {
        var next = Agreed.With(name, value);
        var change = isSure && _questions.TryGetValue(name, out var question) && question.Previous.With(name, value) == question.Limits
            ? new HistoryChange(Agreed, next, question.History, question.Logs) : await WouldForgetAsync(next);
        if (!isSure && change.Question is { } text)
        {
            _questions[name] = change;
            return $"{text} /set {name} {value} -yes does it";
        }

        return await AcceptAsync(change, name);
    }

    private async Task CheckLimitsAsync()
    {
        var wanted = HistoryLimits.Of(Preferences);
        _forgot = wanted;
        var keep = wanted.KeepAtLeast(Agreed);
        Settings.AgreedLimits = keep;
        await AskAsync("history_days", wanted.Days, keep.Days);
        await AskAsync("event_days", wanted.EventDays, keep.EventDays);
        await AskAsync("history_size", wanted.Megabytes, keep.Megabytes);
        await AskAsync("log_days", wanted.LogDays, keep.LogDays);

        async Task AskAsync(string name, int value, int agreed)
        {
            if (value == agreed)
            {
                _asked.Remove(name);
                return;
            }

            if (_asked.GetValueOrDefault(name) == value || _forgot != wanted)
            {
                return;
            }

            var change = await WouldForgetAsync(keep.With(name, value));
            if (_forgot != wanted || keep != Agreed || _asked.GetValueOrDefault(name) == value)
            {
                return;
            }

            if (change.Problem is { } problem)
            {
                TellProblem(problem);
                return;
            }

            _asked[name] = value;
            _questions[name] = change;
            var amount = change.Question is { } text ? " " + text : "";
            Inform($"{name} is {value} now, but nothing is deleted before you agree.{amount} /set {name} {value} -yes does it");
        }
    }

    private bool _waitingForTime;

    private async Task CheckDateAsync()
    {
        try
        {
            var last = await History.LastTimeAsync();
            _waitingForTime = last < Clock.GetUtcNow().AddDays(-7);
        }
        catch (HistoryException)
        {
            // The worker reports the read failure. Don't go by this clock alone.
            _waitingForTime = true;
        }
    }

    internal void CheckTime(IrcEvent happened)
    {
        if (!_waitingForTime || happened.IsHistory)
        {
            return;
        }

        // An event with no time of its own gets the computer's time.
        var text = happened.Tags.GetValueOrDefault("time") ?? (happened is ServerReplyEvent { Code: "391" } reply ? reply.Text : null);
        if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time)
            && text.Contains(time.Year.ToString("D4", CultureInfo.InvariantCulture), StringComparison.Ordinal)
            && (time - Clock.GetUtcNow()).Duration() <= TimeSpan.FromDays(1))
        {
            _waitingForTime = false;
            _ = ForgetOldAsync();
        }
    }

    private async Task ForgetOldAsync()
    {
        _forgotAt = Clock.GetTimestamp();
        if (_waitingForTime && Clock.GetElapsedTime(StartedAt) >= TimeSpan.FromDays(1))
        {
            _waitingForTime = false;
        }

        await CheckLimitsAsync();
        var keep = Agreed;
        var limits = _waitingForTime ? new HistoryLimits(0, 0, keep.Megabytes, 0) : keep;
        var change = await CountAsync(keep, keep, limits, regular: true);
        if (await DeleteOldAsync(change) is { } problem)
        {
            TellProblem(problem);
        }
    }
}
