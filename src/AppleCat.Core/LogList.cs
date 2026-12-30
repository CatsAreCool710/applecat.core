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

using System.IO.Enumeration;

namespace AppleCat.Core;

/// <summary>One of the logs in a <see cref="LogList"/>.</summary>
public sealed class LogToImport
{
    internal LogToImport(string path, LogChoice choice) => (Path, Choice) = (path, choice);

    public string Path { get; }

    /// <summary>What the user said about it.</summary>
    public LogChoice Choice { get; internal set; }

    /// <summary>What is in it, or null while nobody has looked.</summary>
    public LogFound? Found { get; internal set; }

    /// <summary>What became of importing it, or null.</summary>
    public LogImported? Done { get; internal set; }

    /// <summary>It is being read or imported now.</summary>
    public bool IsBusy { get; internal set; }

    /// <summary>It can be imported, and wasn't yet, or not to its end.</summary>
    public bool IsReady => Found is { CanBeImported: true } && Done is null or { IsStopped: true };
}

/// <summary>
/// Old text logs that are to be imported, one after another, for a window that shows them. Each is
/// read first, to tell what is in it and where it belongs. Used on the thread of the interface.
/// </summary>
public sealed class LogList(ChatApp app)
{
    /// <summary>A log of more buffers than this isn't split up by itself.</summary>
    private const int MostBuffers = 100;

    private readonly List<LogToImport> _logs = [];
    private Task _looking = Task.CompletedTask;
    private long _said;

    /// <summary>The logs, or something about one of them, are other than before.</summary>
    public event Action? Changed;

    public IReadOnlyList<LogToImport> Logs => _logs;

    /// <summary>Logs are being imported.</summary>
    public bool IsImporting { get; private set; }

    /// <summary>What is being done now, such as "cats.log: 40%", or nothing.</summary>
    public string Progress { get; private set; } = "";

    /// <summary>What the settings do to lines that are old, or nothing when everything is kept.</summary>
    public string Limits
    {
        get
        {
            var p = app.Preferences;
            var parts = new[]
            {
                p.HistoryDays > 0 ? $"history is kept for {Wording.Count(p.HistoryDays, "day", "days")}" : "",
                p.EventDays > 0 ? $"joins and the like for {Wording.Count(p.EventDays, "day", "days")}" : "",
                p.HistoryMegabytes > 0 ? $"it can take {p.HistoryMegabytes} MB, and the oldest lines go first" : "",
            }.Where(s => s.Length > 0).ToList();
            return parts.Count == 0 ? "" : $"What you import is deleted like other history: {string.Join(", ", parts)}. History and logs in Settings changes that.";
        }
    }

    /// <summary>Adds files, and the logs in folders and in what is under those. Gives how it went, once all were read.</summary>
    public async Task<string> AddAsync(IEnumerable<string> paths)
    {
        var chosen = paths.ToList();
        var files = await Task.Run(() => chosen.SelectMany(FilesOf).ToList());
        var added = files.Where(f => !_logs.Exists(l => l.Path.Equals(f, StringComparison.OrdinalIgnoreCase))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        _logs.AddRange(added.Select(f => new LogToImport(f, new LogChoice())));
        if (added.Count == 0)
        {
            return files.Count == 0 ? "There are no logs in it" : "In the list already";
        }

        await LookAsync();
        return State();
    }

    /// <summary>Says where some of them belong, and reads those again. What is null in the choice stays as it was.</summary>
    public async Task<string> ChangeAsync(IReadOnlyList<LogToImport> logs, LogChoice choice)
    {
        ArgumentNullException.ThrowIfNull(logs);
        ArgumentNullException.ThrowIfNull(choice);
        foreach (var log in logs.Where(l => !l.IsBusy))
        {
            log.Choice = new LogChoice(choice.Network ?? log.Choice.Network, choice.Buffer ?? log.Choice.Buffer, choice.Year ?? log.Choice.Year);
            (log.Found, log.Done) = (null, null);
        }

        await LookAsync();
        return logs is [var one] && _logs.Contains(one) ? Describe(one) : State();
    }

    public void Remove(IReadOnlyList<LogToImport> logs)
    {
        ArgumentNullException.ThrowIfNull(logs);
        _logs.RemoveAll(l => logs.Contains(l) && !l.IsBusy);
        Changed?.Invoke();
    }

    /// <summary>Imports all that are ready, and gives how it went.</summary>
    public async Task<string> ImportAsync()
    {
        await _looking;
        if (IsImporting)
        {
            return "Importing already";
        }

        var ready = _logs.Where(l => l.IsReady).ToList();
        if (ready.Count == 0)
        {
            return _logs.Count == 0 ? "There are no logs in the list" : "None of the logs can be imported yet";
        }

        IsImporting = true;
        try
        {
            foreach (var log in ready.TakeWhile(_ => IsImporting))
            {
                log.Done = null;
                log.Done = await BusyAsync(log, progress => app.ImportLogAsync(log.Found!, progress));
                IsImporting &= log.Done is not { IsStopped: true };
            }

            var done = ready.Select(l => l.Done).OfType<LogImported>().ToList();
            var (known, failed) = (done.Sum(d => d.Known), done.Count(d => d.Problem is not null));
            return $"{(IsImporting ? "" : "Stopped. ")}{Wording.Count(done.Sum(d => d.Added), "line", "lines")} added to the history"
                + (known > 0 ? $", {Wording.Count(known, "line was", "lines were")} there already" : "")
                + (failed > 0 ? $". {Wording.Count(failed, "log", "logs")} couldn't be imported to the end" : "");
        }
        finally
        {
            IsImporting = false;
            if (_logs.Exists(l => l.Found is null))
            {
                await LookAsync();
            }
            else
            {
                Changed?.Invoke();
            }
        }
    }

    /// <summary>Stops importing. What was added stays, and importing again goes on from there.</summary>
    public void Stop()
    {
        if (_logs.Exists(l => l.IsBusy))
        {
            IsImporting = false;
            app.StopImportingLog();
        }
    }

    /// <summary>For a window that closes: nothing more is read or imported.</summary>
    public void Clear()
    {
        Stop();
        _logs.Clear();
    }

    /// <summary>A log with all there is to say about it, the way a list shows it.</summary>
    public string Describe(LogToImport log)
    {
        ArgumentNullException.ThrowIfNull(log);
        var name = NameOf(log);
        if (log.IsBusy || log.Found is not { } found)
        {
            return $"{name}: {(!log.IsBusy ? "waiting" : log.Found is null ? "reading" : "importing")}";
        }

        if (found.Problem is { } problem)
        {
            return $"{name}: {problem}";
        }

        var where = found.Buffer.Length == 0 || found.Network is null ? found.Buffer : $"{found.Buffer} on {found.Network.Title}";
        if (log.Done is { } done)
        {
            var result = $"{Wording.Count(done.Added, "line", "lines")} added to {where}{(done.Known > 0 ? $", {done.Known} there already" : "")}";
            return $"{name}: {(done.IsStopped ? "stopped, " : done.Problem is { } failed ? failed + ". " : "")}{result}";
        }

        var needs = new[]
        {
            found.Needs.HasFlag(LogNeeds.Network) ? "the network" : "",
            found.Needs.HasFlag(LogNeeds.Buffer) ? "the channel or nick" : "",
            found.Needs.HasFlag(LogNeeds.Year) ? "the year" : "",
        }.Where(s => s.Length > 0).ToList();
        var what = found.Lines == 0 ? "" : $"{Wording.Count(found.Lines, "line", "lines")}, "
            + (found.First == found.Last ? Wording.Moment(found.First) : $"{Wording.Moment(found.First)} to {Wording.Moment(found.Last)}");
        return $"{name}: " + string.Join(". ", new[]
        {
            needs.Count > 0 ? $"choose {string.Join(" and ", needs)}" : "",
            where.Length == 0 ? what : what.Length == 0 ? where : $"{where}, {what}",
            found.LeftOut > 0 ? $"{Wording.Count(found.LeftOut, "other line", "other lines")} can't be imported" : "",
            found.TooOld > 0 ? $"{Wording.Count(found.TooOld, "line is", "lines are")} older than what is kept" : "",
        }.Where(s => s.Length > 0));
    }

    /// <summary>The name of the file, with its folder when others are called the same, as with a folder for each channel.</summary>
    private string NameOf(LogToImport log)
    {
        var name = Path.GetFileName(log.Path);
        return _logs.Exists(l => l.Path != log.Path && Path.GetFileName(l.Path).Equals(name, StringComparison.OrdinalIgnoreCase))
            ? Path.Combine(Path.GetFileName(Path.GetDirectoryName(log.Path)) ?? "", name) : name;
    }

    /// <summary>How many there are, and what is left to do.</summary>
    private string State()
    {
        var needs = _logs.Count(l => l.Found is { Problem: null, Needs: not LogNeeds.None });
        var wrong = _logs.Count(l => l.Found?.Problem is not null);
        return $"{Wording.Count(_logs.Count, "log", "logs")}, {_logs.Count(l => l.IsReady)} ready to import"
            + (needs > 0 ? $", {needs} to say more about" : "") + (wrong > 0 ? $", {wrong} that can't be imported" : "");
    }

    private Task LookAsync()
    {
        Changed?.Invoke();
        return _looking = _looking.IsCompleted ? LookAtAllAsync() : _looking;
    }

    private async Task LookAtAllAsync()
    {
        while (!IsImporting && _logs.Find(l => l.Found is null) is { } log)
        {
            var choice = log.Choice;
            var found = await BusyAsync(log, progress => app.LookAtLogAsync(log.Path, choice, progress));
            if (_logs.IndexOf(log) is var at && at < 0)
            {
                continue;
            }

            if (choice.Buffer is null && found.Buffers is { Length: > 0 and <= MostBuffers } buffers)
            {
                // Each buffer goes to a place of its own.
                _logs.RemoveAt(at);
                _logs.InsertRange(at, buffers.Select(b => new LogToImport(log.Path, choice with { Buffer = b })));
                continue;
            }

            log.Found = found;
            Changed?.Invoke();
        }
    }

    private async Task<T> BusyAsync<T>(LogToImport log, Func<IProgress<int>, Task<T>> work)
    {
        (log.IsBusy, _said) = (true, app.Clock.GetTimestamp());
        Changed?.Invoke();
        var progress = new Progress<int>(percent =>
        {
            if (!log.IsBusy)
            {
                return;
            }

            Progress = $"{NameOf(log)}: {percent}%";
            Changed?.Invoke();

            // A long one is heard from now and then.
            if (percent < 100 && app.Clock.GetElapsedTime(_said) >= TimeSpan.FromSeconds(10))
            {
                _said = app.Clock.GetTimestamp();
                app.Announcer.Answer(Progress);
            }
        });
        try
        {
            return await work(progress);
        }
        finally
        {
            (log.IsBusy, Progress) = (false, "");
            Changed?.Invoke();
        }
    }

    private static IEnumerable<string> FilesOf(string path)
    {
        if (!Directory.Exists(path))
        {
            return [path];
        }

        // A link leads out of the folder that was chosen, or back into it. Files that are only kept online aren't links.
        static bool IsLink(ref FileSystemEntry entry) => (entry.Attributes & FileAttributes.ReparsePoint) != 0 && entry.ToFileSystemInfo().LinkTarget is not null;
        var all = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        var files = new FileSystemEnumerable<string>(path, (ref entry) => entry.ToSpecifiedFullPath(), all)
        {
            ShouldIncludePredicate = (ref entry) => !entry.IsDirectory && !IsLink(ref entry),
            ShouldRecursePredicate = (ref entry) => !IsLink(ref entry),
        };
        return
        [
            .. files
                .Where(f => Path.GetExtension(f) is { } ending && (ending.EndsWith("log", StringComparison.OrdinalIgnoreCase)
                    || ending.Equals(".txt", StringComparison.OrdinalIgnoreCase) || ending.Equals(".text", StringComparison.OrdinalIgnoreCase)))
                .Order(StringComparer.OrdinalIgnoreCase),
        ];
    }
}
