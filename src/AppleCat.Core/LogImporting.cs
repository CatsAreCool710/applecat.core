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
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AppleCat.Irc.Text;

namespace AppleCat.Core;

/// <summary>Where a text log belongs, as far as someone said so. The rest shows from its name and what is in it.</summary>
/// <param name="Network">The network it is from, or null.</param>
/// <param name="Buffer">The channel or the nick of a private chat, or null.</param>
/// <param name="Year">The year of its first line, for a log that has days without one.</param>
public sealed record LogChoice(ChatNetwork? Network = null, string? Buffer = null, int? Year = null);

/// <summary>What has to be said before a log can be imported.</summary>
[Flags]
public enum LogNeeds
{
    None = 0,
    Network = 1,
    Buffer = 2,

    /// <summary>The lines have a month and a day, and nothing says which year it was.</summary>
    Year = 4,
}

/// <summary>What is in a text log. Nothing was changed to find that out.</summary>
public sealed record LogFound(string Path)
{
    public ChatNetwork? Network { get; init; }

    /// <summary>The channel or nick that it is of, or nothing when that isn't clear.</summary>
    public string Buffer { get; init; } = "";

    /// <summary>The buffers that it has lines of, when it is of several and none was chosen.</summary>
    public ImmutableArray<string> Buffers { get; init; } = [];

    /// <summary>How many lines can be imported.</summary>
    public int Lines { get; init; }

    /// <summary>How many of those are joins, parts, topics and the like.</summary>
    public int Events { get; init; }

    /// <summary>The lines that can't be imported: those that make no sense, are of other buffers, or are events while those aren't kept.</summary>
    public int LeftOut { get; init; }

    /// <summary>How many are so old that the settings for how long history is kept would soon delete them again.</summary>
    public int TooOld { get; init; }

    public DateTimeOffset First { get; init; }

    public DateTimeOffset Last { get; init; }

    public LogNeeds Needs { get; init; }

    /// <summary>Why nothing of it can be imported, or null.</summary>
    public string? Problem { get; init; }

    public bool CanBeImported => Problem is null && Needs == LogNeeds.None && Network is not null;

    internal DateTime? Day { get; init; }

    internal int? Year { get; init; }
}

/// <summary>What became of importing a log. What was added stays when it is stopped, and doing it again goes on from there.</summary>
/// <param name="Added">How many lines the history has more.</param>
/// <param name="Known">How many it had already.</param>
/// <param name="IsStopped">It was stopped before the end.</param>
/// <param name="Problem">What went wrong, or null.</param>
public sealed record LogImported(int Added, int Known, bool IsStopped = false, string? Problem = null);

/// <summary>Taking over old text logs into the history.</summary>
public sealed partial class ChatApp
{
    /// <summary>More than any line of a log has. What is longer isn't one.</summary>
    private const int LongestLogLine = 256 * 1024;

    /// <summary>After so many lines without one that can be read, it isn't a log.</summary>
    private const int MostStrange = 5000;

    /// <summary>So many go to the history at once, so that others get their turn between.</summary>
    private const int LogPiece = 1000;

    private CancellationTokenSource? _logImport;

    /// <summary>A log is being read or imported.</summary>
    public bool IsImportingLog => _logImport is not null;

    /// <summary>Stops reading or importing a log. False when there is none.</summary>
    public bool StopImportingLog()
    {
        _logImport?.Cancel();
        return _logImport is not null;
    }

    /// <summary>
    /// Reads a text log to say what is in it and where it belongs. Nothing is changed.
    /// <paramref name="progress"/> gets how much of it was read, in percent.
    /// </summary>
    public async Task<LogFound> LookAtLogAsync(string path, LogChoice? choice = null, IProgress<int>? progress = null, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        choice ??= new LogChoice();
        if (choice.Buffer is { } wanted && (wanted.Length == 0 || wanted.Any(b => b is ',' or '\a' || char.IsWhiteSpace(b))))
        {
            return new LogFound(path) { Problem = $"{wanted} can't be the name of a channel or a nick" };
        }

        var place = PlaceOfLog(path, choice);
        var found = new LogFound(path) { Network = place.Network, Buffer = place.Buffer, Day = place.Day, Year = choice.Year ?? place.Day?.Year ?? place.Year };
        var titles = Networks.Select(n => n.Title).ToList();
        var (now, keepsEvents) = (Clock.GetUtcNow(), Preferences.KeepsEvents);
        DateTimeOffset? Oldest(int days) => days > 0 ? now.AddDays(-days) : null;
        var (oldest, oldestEvent) = (Oldest(Preferences.HistoryDays), Oldest(Preferences.EventDays));
        var reader = ReaderOf(found, titles);
        var all = new Dictionary<string, (int Lines, int Events, int TooOld, DateTimeOffset First, DateTimeOffset Last)>(StringComparer.OrdinalIgnoreCase);
        var without = 0;
        var problem = await WithLogAsync(
            stop =>
            {
                foreach (var line in ReadLog(path, reader, FallbackOf(found.Network), progress, stop))
                {
                    if (line.IsEvent && !keepsEvents)
                    {
                        without++;
                        continue;
                    }

                    var time = line.Line.Time;
                    var its = all.GetValueOrDefault(line.Place, (Lines: 0, Events: 0, TooOld: 0, First: time, Last: time));
                    all[line.Place] = (its.Lines + 1, its.Events + (line.IsEvent ? 1 : 0), its.TooOld + (time < oldest || (line.IsEvent && time < oldestEvent) ? 1 : 0),
                        time < its.First ? time : its.First, time > its.Last ? time : its.Last);
                }

                return Task.CompletedTask;
            }, cancellation);

        // The lines of a log that several share can say what its name doesn't.
        var named = all.Keys.Where(p => p.Length > 0).Select(p => SplitPlace(p, titles)).ToList();
        if (found.Network is null && named.Select(n => n.Network).Distinct(StringComparer.OrdinalIgnoreCase).ToList() is [{ Length: > 0 } title])
        {
            found = found with { Network = Networks.FirstOrDefault(n => n.Title.Equals(title, StringComparison.OrdinalIgnoreCase)) };
        }

        ImmutableArray<string> buffers = [.. named.Select(n => n.Buffer).Where(b => b.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];
        if (choice.Buffer is null && buffers.Length > 0)
        {
            found = buffers is [var only] ? found with { Buffer = only } : found with { Buffer = "", Buffers = buffers };
        }

        var fitting = found.Buffer.Length == 0 ? [.. all.Values] : all.Where(p => IsOf(p.Key, found, titles)).Select(p => p.Value).ToList();
        found = found with
        {
            Lines = fitting.Sum(f => f.Lines),
            Events = fitting.Sum(f => f.Events),
            TooOld = fitting.Sum(f => f.TooOld),
            First = fitting.Select(f => f.First).DefaultIfEmpty().Min(),
            Last = fitting.Select(f => f.Last).DefaultIfEmpty().Max(),
            LeftOut = reader.LeftOut + reader.WithoutDay + without + all.Values.Sum(f => f.Lines) - fitting.Sum(f => f.Lines),
            Needs = (found.Network is null ? LogNeeds.Network : LogNeeds.None) | (found.Buffer.Length == 0 ? LogNeeds.Buffer : LogNeeds.None)
                | (reader.WithoutYear > 0 ? LogNeeds.Year : LogNeeds.None),
        };
        var name = System.IO.Path.GetFileName(path);
        return found with
        {
            Problem = problem ?? (found.Lines > 0 || reader.WithoutYear > 0 ? null
                : reader.WithoutDay > 0 ? $"The lines of {name} have only a time, and nothing says which day they are from. A day in its name would, as in 2026-12-28.log"
                : all.Count > 0 ? $"There is nothing from {found.Buffer} in {name}"
                : reader.LeftOut + without == 0 ? $"{name} is empty" : $"{name} has no lines of a chat with their times"),
        };
    }

    /// <summary>
    /// Puts what a log has into the history, some at a time. What is there already isn't added again,
    /// so a log can be imported twice, and so can two that have some of the same lines. Nothing of it
    /// counts as new: it isn't unread, makes no sound and goes to no text log.
    /// <paramref name="progress"/> gets how much of it is done, in percent.
    /// </summary>
    public async Task<LogImported> ImportLogAsync(LogFound found, IProgress<int>? progress = null, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(found);
        if (!found.CanBeImported || found.Network is not { } network)
        {
            return new(0, 0, Problem: found.Problem ?? "It isn't known yet where this log belongs");
        }

        var titles = Networks.Select(n => n.Title).ToList();
        var (id, key, isPrivate, keepsEvents) = (network.Config.Id, network.HistoryKey(found.Buffer), !network.Rules.IsChannel(found.Buffer), Preferences.KeepsEvents);
        var hasMention = network.MentionsNow();
        var own = new[] { network.Nick, network.Config.Nick }.Concat(network.Config.OtherNicks).Where(n => n.Length > 0).ToHashSet(network.Names);
        LogLine Kept(LogLine line)
        {
            var isOwn = !line.IsEvent && own.Contains(line.Line.Sender);
            var isMention = !line.IsEvent && !isOwn && hasMention(line.Line.Text);
            var level = line.IsEvent ? line.Line.Level : ChatNetwork.LevelOf(line.Line.Kind, isPrivate, isMention);
            return line with { Line = line.Line with { IsOwn = isOwn, IsMention = isMention, Level = level | HistoryStore.Imported } };
        }

        var file = new HistoryStore.LogImport();
        var (added, isLost) = (0, false);
        var isStopped = false;
        var problem = await WithLogAsync(
            async stop =>
            {
                var piece = new List<LogLine>();
                async Task PutAsync()
                {
                    if (await History.ImportAsync(id, key, piece, LogKey, file) is not { } count)
                    {
                        isLost = true;
                        return;
                    }

                    added += count;
                    piece.Clear();
                }

                foreach (var line in ReadLog(found.Path, ReaderOf(found, titles), FallbackOf(network), progress, stop))
                {
                    if ((line.IsEvent && !keepsEvents) || !IsOf(line.Place, found, titles))
                    {
                        continue;
                    }

                    // Lines of the same moment stay together, as they are compared with what is there from then.
                    if (piece.Count >= LogPiece && (piece.Count >= LogPiece * 20 || !HistoryStore.IsSameMoment(piece[^1], line)))
                    {
                        await PutAsync();
                        if (isLost)
                        {
                            return;
                        }
                    }

                    piece.Add(Kept(line));
                }

                await PutAsync();
            }, cancellation, () => isStopped = true);
        if (added > 0)
        {
            await network.ShowImportedAsync(found.Buffer);
        }

        if (file.Missed > 0)
        {
            problem ??= $"{Wording.Count(file.Missed, "line", "lines")} couldn't be added because too many are alike at the same time";
        }

        return new(added, file.Known, isStopped, isStopped ? null : isLost ? "It can't be put into the history" + (History.Problem is { } why ? ": " + why : "") : problem);
    }

    /// <summary>Does something with a log on another thread, one at a time. Gives what went wrong, or null.</summary>
    private async Task<string?> WithLogAsync(Func<CancellationToken, Task> work, CancellationToken cancellation, Action? stopped = null)
    {
        if (_logImport is not null)
        {
            return "Another log is being imported";
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        _logImport = stop;
        try
        {
            await Task.Run(() => work(stop.Token), stop.Token);
            return null;
        }
        catch (OperationCanceledException)
        {
            stopped?.Invoke();
            return "Stopped";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return e.Message;
        }
        finally
        {
            _logImport = null;
        }
    }

    private static LogReader ReaderOf(LogFound found, IReadOnlyCollection<string> networks) => new(TimeZoneInfo.Local, found.Day, found.Year, networks);

    private static Encoding FallbackOf(ChatNetwork? network) => ChatNetwork.EncodingOf(network?.Config.OldEncoding ?? "");

    /// <summary>What is read from a log, line by line, so that it is never in memory whole.</summary>
    private static IEnumerable<LogLine> ReadLog(string path, LogReader reader, Encoding fallback, IProgress<int>? progress, CancellationToken stop)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);
        var (hasAny, said, size) = (false, 0, file.Length);
        foreach (var line in LinesOf(file, fallback))
        {
            stop.ThrowIfCancellationRequested();
            if (reader.Read(line) is { } read)
            {
                hasAny = true;
                yield return read;
            }
            else if (!hasAny && reader.LeftOut >= MostStrange)
            {
                yield break;
            }

            if (progress is not null && size > 0 && (int)Math.Min(file.Position * 100 / size, 100) is var percent && percent > said)
            {
                progress.Report(said = percent);
            }
        }
    }

    /// <summary>
    /// The lines of a file, each read as UTF-8 when it is that, and otherwise as programs wrote before
    /// that was usual. A file can have both. One that is too long to be a line comes as a single sign.
    /// </summary>
    internal static IEnumerable<string> LinesOf(Stream file, Encoding fallback)
    {
        var buffer = new byte[LongestLogLine];
        var start = file.ReadAtLeast(buffer.AsSpan(0, 2), 2, throwOnEndOfStream: false);
        var wide = start < 2 ? null : (buffer[0], buffer[1]) switch { (0xFF, 0xFE) => Encoding.Unicode, (0xFE, 0xFF) => Encoding.BigEndianUnicode, _ => null };
        using var bytes = wide is null ? null : Encoding.CreateTranscodingStream(file, wide, Encoding.UTF8, leaveOpen: true);
        var (from, isTooLong) = (bytes ?? file, false);
        var length = wide is null ? start : 0;
        while (true)
        {
            var read = from.Read(buffer, length, buffer.Length - length);
            length += read;
            var at = 0;
            for (int end; (end = buffer.AsSpan(at, length - at).IndexOf((byte)'\n')) >= 0; at += end + 1)
            {
                yield return isTooLong ? "?" : TextEncodings.Decode(buffer.AsSpan(at, end).TrimEnd((byte)'\r'), fallback);
                isTooLong = false;
            }

            if (read == 0)
            {
                if (length > at || isTooLong)
                {
                    yield return isTooLong ? "?" : TextEncodings.Decode(buffer.AsSpan(at, length - at), fallback);
                }

                yield break;
            }

            // What was begun goes on with the next part. When it fills everything, nobody said that.
            isTooLong |= at == 0 && length == buffer.Length;
            (at, length) = isTooLong && at == 0 ? (0, 0) : (at, length - at);
            buffer.AsSpan(at, length).CopyTo(buffer);
        }
    }

    /// <summary>
    /// What makes a line of a log the same as one that is kept: what a log would have of it, without its
    /// time. Colors and where someone connects from can be missing there.
    /// </summary>
    internal static string LogKey(StoredLine line) =>
        line.Kind > LineKind.Notice || line.Sender.Length == 0 ? "-!- " + Exporter.WithoutAddresses(FormattedText.Strip(line.Text)).ReplaceLineEndings(" ").Trim()
            : TextLog.Write(line with { OnlyFor = "", Text = line.Text.Trim() }, time: "").TrimEnd();

    // ---- Where a log belongs.

    /// <summary>"Example/#cats", "#cats" or "Example", as a log that several buffers share has it before each line.</summary>
    private static (string Network, string Buffer) SplitPlace(string place, List<string> networks) =>
        networks.Find(n => place.Equals(n, StringComparison.OrdinalIgnoreCase) || place.StartsWith(n + "/", StringComparison.OrdinalIgnoreCase)) is { } network
            ? (network, place.Length > network.Length ? place[(network.Length + 1)..] : "") : ("", place);

    private static bool IsOf(string place, LogFound found, List<string> networks) => place.Length == 0
        || (SplitPlace(place, networks) is var (network, buffer) && (network.Length == 0 || network.Equals(found.Network?.Title, StringComparison.OrdinalIgnoreCase))
            && (buffer.Length == 0 || buffer.Equals(found.Buffer, StringComparison.OrdinalIgnoreCase)));

    /// <summary>
    /// The network, buffer and day that the name of a log and its folders tell, as in
    /// Example/#cats/2026-12-28.log or "Example #cats.txt". Nothing where it isn't clear.
    /// </summary>
    internal (ChatNetwork? Network, string Buffer, DateTime? Day, int? Year) PlaceOfLog(string path, LogChoice choice)
    {
        var parts = path.Split('/', '\\');
        var name = LogEnding().Replace(parts[^1], "");
        var folders = parts[..^1].Reverse().Take(3).ToList();

        // A channel can have a year in its name too, so one that is known comes first.
        ConversationNames(choice.Network, name, out var known);
        DateTime? day = null;
        int? year = null;
        if (known is null && DayInName().Match(name) is { Success: true } date)
        {
            var (y, m, d) = (Part("year"), Part("month"), Part("day"));
            int? Part(string part) => int.TryParse(date.Groups[part].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;
            (name, year) = (name[..date.Index], y);
            day = d is null || d > DateTime.DaysInMonth(y!.Value, m!.Value) ? null : new DateTime(y!.Value, m!.Value, d.Value);
        }

        bool IsCalled(string text, string title) => text.Equals(title, StringComparison.OrdinalIgnoreCase) || text.Equals(TextLog.FileName(title), StringComparison.OrdinalIgnoreCase);

        // The name of the network at one end of the name, with a sign between.
        string? Without(string title)
        {
            foreach (var its in new[] { title, TextLog.FileName(title) })
            {
                if (name.Length > its.Length && name.StartsWith(its, StringComparison.OrdinalIgnoreCase) && " ._-#&".Contains(name[its.Length], StringComparison.Ordinal))
                {
                    return name[its.Length..].TrimStart(' ', '.', '_', '-');
                }

                if (name.Length > its.Length && name.EndsWith(its, StringComparison.OrdinalIgnoreCase) && " ._-".Contains(name[^(its.Length + 1)], StringComparison.Ordinal))
                {
                    return name[..^(its.Length + 1)].TrimEnd(' ', '.', '_', '-');
                }
            }

            return null;
        }

        var candidates = choice.Network is { } chosen ? [chosen] : Networks.ToList();
        var inFolder = candidates.Where(n => folders.Exists(f => IsCalled(f, n.Title))).ToList();
        var inName = candidates.Where(n => IsCalled(name, n.Title) || Without(n.Title) is not null).ToList();
        var network = choice.Network ?? (inFolder is [var one] ? one : inName is [var other] ? other : Networks is [var only] ? only : null);
        var isClear = network is not null && (inFolder.Contains(network) || inName.Contains(network));
        if (network is not null && known is null)
        {
            name = IsCalled(name, network.Title) ? "" : Without(network.Title) ?? name;
        }

        if (choice.Buffer is not null)
        {
            return (network, choice.Buffer, day, year);
        }

        // With a file for each day, the folder has the name.
        name = name.Length == 0 && folders.Count > 0 && !(network is not null && IsCalled(folders[0], network.Title)) ? folders[0] : name;
        var buffer = known ?? (ConversationNames(network, name, out var its) ? its!
            : ChannelInName().Match(name) is { Success: true } channel ? channel.Value
            : isClear && NickInName().IsMatch(name) ? name : "");
        return (network, buffer, day, year);
    }

    /// <summary>Whether a file is named like a buffer that there is.</summary>
    private bool ConversationNames(ChatNetwork? network, string name, out string? known)
    {
        known = (network is null ? Networks : [network]).SelectMany(n => n.Conversations.Where(c => c.IsTalk).Select(c => c.Name).Concat(n.Config.Conversations.Select(c => c.Name)).Concat(n.Config.Channels.Select(c => c.Name)))
            .FirstOrDefault(c => c.Equals(name, StringComparison.OrdinalIgnoreCase) || TextLog.FileName(c).Equals(name, StringComparison.OrdinalIgnoreCase));
        return known is not null;
    }

    /// <summary>What ends the name of a log, with the number of its part.</summary>
    [GeneratedRegex(@"(?: \([0-9]+\)| [0-9]{1,2})?(?:\.(?:\w*log|txt|text))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LogEnding();

    [GeneratedRegex(@"(?:^|[ ._-]+)(?<year>(?:19[89]|20[0-9])[0-9])(?:-W[0-9]{2}|[-_.]?(?<month>0[1-9]|1[0-2])(?:[-_.]?(?<day>0[1-9]|[12][0-9]|3[01])(?:[ _-][0-9]{2})?)?)?$", RegexOptions.CultureInvariant)]
    private static partial Regex DayInName();

    [GeneratedRegex(@"[#&][^\s,]+$", RegexOptions.CultureInvariant)]
    private static partial Regex ChannelInName();

    [GeneratedRegex(@"^[\p{L}_\[\]\\^{}|`][\w\[\]\\^{}|`-]{0,40}$", RegexOptions.CultureInvariant)]
    private static partial Regex NickInName();
}
