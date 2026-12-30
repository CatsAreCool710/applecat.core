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
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using AppleCat.Irc.Protocol;
using AppleCat.Irc.Text;

namespace AppleCat.Core;

/// <summary>
/// Writes histories to files. A file gets its name once it is whole, so what was stopped or went
/// wrong halfway is never taken for all there is.
/// </summary>
internal sealed partial class Exporter(HistoryStore history, ExportChoice choice, DateTimeOffset now, IProgress<int>? progress, CancellationToken stop) : IDisposable
{
    /// <summary>One of the histories, with the names that go with it. Read before, as only the program's own thread knows them.</summary>
    public sealed record Source(SavedConversation Saved, string Network, string Name, bool IsChannel, ServerRules Rules);

    /// <summary>What was read, including lines left out by the choice of kinds.</summary>
    internal sealed record ReadBuffer(SavedConversation Saved, HistoryEnd End, int Read);

    private const int Page = 2000;
    internal const string NothingKept = "No history for this buffer";

    private readonly HashSet<string> _used = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _nicks = new(StringComparer.OrdinalIgnoreCase);
    private ZipArchive? _zip;
    private int _files;
    private int _lines;
    private string? _problem;
    private readonly List<ReadBuffer> _read = [];
    private string? _reading;
    private readonly HashSet<long> _seen = [];

    internal IReadOnlyList<ReadBuffer> Read => _read;

    /// <summary>To one file, or into a folder when there are several, or into one zip file.</summary>
    public async Task<ExportResult> RunAsync(IReadOnlyList<Source> sources, string path, bool isFolder)
    {
        var buffers = 0;
        string? part = null;
        try
        {
            path = Path.GetFullPath(path);
            if (choice.MakesZip)
            {
                _zip = new ZipArchive(Create(path, out part), ZipArchiveMode.Create);
            }

            var ends = new Dictionary<Source, HistoryEnd>();
            foreach (var source in sources)
            {
                stop.ThrowIfCancellationRequested();
                _reading = source.Name;
                ends[source] = source.Saved.End ?? await history.EndAsync(
                    source.Saved.NetworkId, source.Saved.Name, choice.Since, choice.Until).ConfigureAwait(false);
            }

            foreach (var source in sources.Where(_ => choice.HidesNicks))
            {
                _reading = source.Name;
                _seen.Clear();
                await LearnNicksAsync(source, ends[source]).ConfigureAwait(false);
            }

            var isOne = sources.Count == 1 && !isFolder && choice.Files == ExportFiles.One;
            foreach (var source in sources)
            {
                var before = _lines;
                _reading = source.Name;
                _seen.Clear();
                await WriteAsync(source, ends[source], isOne && _zip is null ? path : null, _zip is null ? path : "", sources.Count == 1 && !isFolder).ConfigureAwait(false);
                buffers += _lines > before ? 1 : 0;
            }

            if (_zip is { } zip)
            {
                await zip.DisposeAsync().ConfigureAwait(false);
                _zip = null;
                if (_files > 0)
                {
                    File.Move(part!, path, overwrite: true);
                    part = null;
                }
            }
        }
        catch (HistoryException e)
        {
            _problem = $"The history of {_reading} can't be read after {Wording.Count(_seen.Count, "line", "lines")}."
                + (_zip is not null || _files == 0 ? " Nothing was exported. " : " Only complete files were kept. ") + e.Message;
        }
        catch (OperationCanceledException)
        {
            _problem = _zip is null && _files > 0 ? "Stopped. What was written whole stays" : "Stopped. Nothing was written";
        }
        catch (Exception e) when (IsOfDisk(e))
        {
            _problem = e.Message;
            if (choice.MakesZip)
            {
                (_files, _lines, buffers) = (0, 0, 0);
            }
        }
        finally
        {
            if (_zip is { } broken)
            {
                // Without its end, nothing can read it.
                (_files, _lines, buffers) = (0, 0, 0);
                try
                {
                    await broken.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception e) when (IsOfDisk(e))
                {
                    // Told already.
                }
            }

            if (part is not null)
            {
                Delete(part);
            }
        }

        return new ExportResult(_files, buffers, _lines, _problem ?? (_files == 0 ? NothingKept : null));
    }

    public void Dispose() => _zip?.Dispose();

    private static bool IsOfDisk(Exception e) => e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

    private async Task WriteAsync(Source source, HistoryEnd through, string? only, string folder, bool isAlone)
    {
        var name = $"{TextLog.FileName(source.Network)} {TextLog.FileName(NameOf(source))}";
        var end = _lines;
        StreamWriter? file = null;
        string? part = null, whole = null, period = null, day = null;
        async Task CloseAsync()
        {
            if (file is null)
            {
                return;
            }

            if (choice.Format == ExportFormat.Html)
            {
                await file.WriteLineAsync("</body>\n</html>").ConfigureAwait(false);
            }

            await file.DisposeAsync().ConfigureAwait(false);
            file = null;
            if (part is not null)
            {
                File.Move(part, whole!, overwrite: only is not null);
                part = null;
            }

            _files++;
            end = _lines;
        }

        try
        {
            StoredLine? last = null;
            while (await NextAsync(source, through, last).ConfigureAwait(false) is { IsEmpty: false } page)
            {
                stop.ThrowIfCancellationRequested();
                Count(page);
                foreach (var line in page.Where(choice.Has))
                {
                    var here = choice.Here(line.Time);
                    var its = choice.Files switch { ExportFiles.Year => here.ToString("yyyy", CultureInfo.InvariantCulture), ExportFiles.Month => here.ToString("yyyy-MM", CultureInfo.InvariantCulture), ExportFiles.Day => here.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), _ => "" };
                    if (its != period)
                    {
                        await CloseAsync().ConfigureAwait(false);
                        (period, day) = (its, null);
                        whole = only ?? Unused(its.Length == 0 ? Path.Combine(folder, name) : isAlone ? Path.Combine(folder, its) : Path.Combine(folder, name, its));

                        // One that is there from before stays, and the others go on.
                        if (_zip is null && only is null && File.Exists(whole))
                        {
                            _problem ??= $"There is a file {whole} already";
                            continue;
                        }

                        (part, file) = Open(whole);
                        await BeginAsync(file, source).ConfigureAwait(false);
                    }

                    if (file is null)
                    {
                        continue;
                    }

                    var today = here.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    if (today != day)
                    {
                        await MarkDayAsync(file, here, isFirst: day is null).ConfigureAwait(false);
                        day = today;
                    }

                    await file.WriteLineAsync(Write(line, source)).ConfigureAwait(false);
                    _lines++;
                }

                progress?.Report(_lines);
                last = page[^1];
            }

            stop.ThrowIfCancellationRequested();
            CheckCount(through);
            await CloseAsync().ConfigureAwait(false);
            _read.Add(new ReadBuffer(source.Saved, through, _seen.Count));
        }
        catch (Exception e) when (e is OperationCanceledException or HistoryException || IsOfDisk(e))
        {
            // The lines of a file that isn't there were not written.
            _lines = end;
            throw;
        }
        finally
        {
            if (file is not null)
            {
                await CloseQuietly(file).ConfigureAwait(false);
            }

            if (part is not null)
            {
                Delete(part);
            }
        }
    }

    /// <summary>On a full disk, closing fails like writing did, and that was told.</summary>
    private static async Task CloseQuietly(StreamWriter file)
    {
        try
        {
            await file.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception e) when (IsOfDisk(e))
        {
            // Told already.
        }
    }

    /// <summary>Two channels can have the same name once it has only what file names can have in them.</summary>
    private string Unused(string stem)
    {
        var path = stem + choice.Ending;
        for (var number = 2; !_used.Add(path); number++)
        {
            path = $"{stem} ({number}){choice.Ending}";
        }

        return path;
    }

    private (string? Part, StreamWriter File) Open(string whole)
    {
        // A spreadsheet takes a table for something else than UTF-8 without the mark in front.
        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: choice.Format == ExportFormat.Csv);
        if (_zip is { } zip)
        {
            var name = whole.Replace('\\', '/');
            var entry = choice.Password.Length > 0 ? zip.CreateEntry(name, choice.Password, ZipEncryptionMethod.Aes256) : zip.CreateEntry(name);
            entry.LastWriteTime = now.ToLocalTime();
            return (null, new StreamWriter(entry.Open(), encoding));
        }

        var stream = Create(whole, out var part);
        return (part, new StreamWriter(stream, encoding));
    }

    private static FileStream Create(string path, out string part)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var name = $"{path}.{Guid.NewGuid():N}.new";
        FileStream file;
        try
        {
            file = PrivateFile.Create(name, replaces: false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException && !OperatingSystem.IsWindows())
        {
            // Some USB sticks know nothing about whose file it is. What really fails, fails again.
            file = new FileStream(name, FileMode.CreateNew, FileAccess.Write);
        }

        part = name;
        return file;
    }

    private static void Delete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (IsOfDisk(e))
        {
            // It says in its name that it is only a part.
        }
    }

    private string NameOf(Source source) => choice.HidesNicks && !source.IsChannel ? NickFor(source.Name) : source.Name;

    private async Task BeginAsync(StreamWriter file, Source source)
    {
        var title = $"{NameOf(source)} on {source.Network}";
        var about = $"{title}, exported {choice.Here(now).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}{(choice.IsUtc ? ", times in UTC" : "")}";
        switch (choice.Format)
        {
            case ExportFormat.Html:
                await file.WriteLineAsync($$"""
                    <!DOCTYPE html>
                    <html lang="en">
                    <head>
                    <meta charset="utf-8">
                    <meta name="viewport" content="width=device-width">
                    <title>{{WebUtility.HtmlEncode(title)}}</title>
                    <style>:root { color-scheme: light } a { color: inherit; text-decoration: underline } body { color:#000000; background:#FFFFFF; font-family: system-ui, sans-serif; max-width: 60em; margin: 1em auto; padding: 0 1em; overflow-wrap: anywhere } p { margin: .2em 0 } .event { font-style: italic }</style>
                    </head>
                    <body>
                    <h1>{{WebUtility.HtmlEncode(title)}}</h1>
                    """).ConfigureAwait(false);
                if (choice.HasHeader)
                {
                    await file.WriteLineAsync($"<p>{WebUtility.HtmlEncode(about)}</p>").ConfigureAwait(false);
                }

                break;
            case ExportFormat.Csv:
                await file.WriteLineAsync("time,kind,nick,text").ConfigureAwait(false);
                break;
            case ExportFormat.Text when choice.HasHeader:
                await file.WriteLineAsync($"--- {FormattedText.Strip(about).ReplaceLineEndings(" ")}").ConfigureAwait(false);
                break;
        }
    }

    private Task MarkDayAsync(StreamWriter file, DateTimeOffset day, bool isFirst) => choice.Format switch
    {
        ExportFormat.Html => file.WriteLineAsync($"<h2>{day.ToString("dddd, yyyy-MM-dd", CultureInfo.InvariantCulture)}</h2>"),
        ExportFormat.Text when choice.NeedsDays || (choice.MarksDays && !isFirst) => file.WriteLineAsync($"--- Day changed {day.ToString("ddd MMM dd yyyy", CultureInfo.InvariantCulture)}"),
        _ => Task.CompletedTask,
    };

    private string Write(StoredLine line, Source source)
    {
        if (choice.HidesNicks || choice.HidesAddresses)
        {
            line = Hide(line);
        }

        return choice.Format switch
        {
            ExportFormat.Html => Html(line, source.Rules),
            ExportFormat.Csv => string.Join(',', new[] { choice.Sample(line.Time), KindOf(line), line.Sender, Plain(line) }.Select(Cell)),
            ExportFormat.Json => JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["time"] = choice.Here(line.Time).ToString("yyyy-MM-ddTHH:mm:ss.fffzzz", CultureInfo.InvariantCulture),
                ["kind"] = KindOf(line),
                ["nick"] = line.Sender,
                ["text"] = Plain(line),
                ["own"] = line.IsOwn,
            }, Json),
            _ => choice.Sample(line.Time) is { Length: > 0 } time ? $"{time} {TextLog.Say(line, choice.KeepsFormatting)}" : TextLog.Say(line, choice.KeepsFormatting),
        };
    }

    /// <summary>Letters stay letters, so that one can also read it.</summary>
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private string Plain(StoredLine line) => choice.KeepsFormatting ? line.Text : FormattedText.Strip(line.Text);

    private static string KindOf(StoredLine line) => line.Kind switch
    {
        LineKind.Message => "message",
        LineKind.Action => "action",
        LineKind.Notice => "notice",
        _ => (line.Level & Levels.All & ~Levels.Hilight) is var level && level != Levels.None && (level & (level - 1)) == Levels.None ? level.ToString().ToLowerInvariant() : "event",
    };

    private static string Cell(string text)
    {
        // A spreadsheet would run what begins like this, and strangers wrote it.
        text = text.Length > 0 && text[0] is '=' or '+' or '-' or '@' or '\t' or '\r' ? "'" + text : text;
        return text.AsSpan().ContainsAny(",\"\r\n") ? $"\"{text.Replace("\"", "\"\"", StringComparison.Ordinal)}\"" : text;
    }

    private string Html(StoredLine line, ServerRules rules)
    {
        var html = new StringBuilder(line.Kind is LineKind.Message or LineKind.Action or LineKind.Notice ? "<p>" : "<p class=\"event\">");
        if (choice.Sample(line.Time) is { Length: > 0 } time)
        {
            html.Append(CultureInfo.InvariantCulture, $"<time datetime=\"{choice.Here(line.Time):yyyy-MM-ddTHH:mm:sszzz}\">{WebUtility.HtmlEncode(time)}</time> ");
        }

        var sender = WebUtility.HtmlEncode(line.RelayedBy.Length > 0 ? $"{line.OnlyFor}{line.Sender} via {line.RelayedBy}" : line.OnlyFor + line.Sender);
        html.Append(line.Kind switch
        {
            LineKind.Message => $"<b>{sender}:</b> ",
            LineKind.Action => $"* <b>{sender}</b> ",
            LineKind.Notice => $"<b>{sender}</b>, notice: ",
            _ => "",
        });
        foreach (var span in FormattedText.Parse(line.Text))
        {
            var (style, hidden) = choice.KeepsFormatting ? StyleOf(span.Style) : ("", false);
            if (style.Length > 0)
            {
                html.Append(hidden ? "<span title=\"Hidden text\"" : "<span").Append(" style=\"").Append(style).Append("\">");
            }

            var at = 0;
            foreach (var link in Links.Find(span.Text, rules).Where(l => IsWeb(l.Target)).OrderBy(l => l.Start))
            {
                html.Append(WebUtility.HtmlEncode(span.Text[at..link.Start]))
                    .Append(CultureInfo.InvariantCulture, $"<a href=\"{WebUtility.HtmlEncode(link.Target)}\" rel=\"noreferrer\">{WebUtility.HtmlEncode(span.Text.Substring(link.Start, link.Length))}</a>");
                at = link.Start + link.Length;
            }

            html.Append(WebUtility.HtmlEncode(span.Text[at..])).Append(style.Length > 0 ? "</span>" : "");
        }

        return html.Append("</p>").ToString();
    }

    private static bool IsWeb(string target) => Uri.TryCreate(target, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";

    private static (string Style, bool Hidden) StyleOf(TextStyle style)
    {
        var front = style.Foreground is { } text ? ReadableColors.From(text) : Rgb.Black;
        var back = style.Background is { } behind ? ReadableColors.From(behind) : Rgb.White;
        if (style.Reversed)
        {
            (front, back) = (back, front);
        }

        var hidden = style.Foreground is not null && style.Background is not null && front == back;
        var readable = ReadableColors.On(back, front);
        var css = string.Join(';', new[]
        {
            style.Bold ? "font-weight:bold" : "",
            style.Italic ? "font-style:italic" : "",
            style.Underline || style.Strikethrough ? $"text-decoration:{(style.Underline ? "underline" : "")} {(style.Strikethrough ? "line-through" : "")}" : "",
            style.Monospace ? "font-family:monospace" : "",
            style.Reversed || style.Foreground is not null || readable != Rgb.Black ? "color:" + ChatColors.Write(readable) : "",
            style.Reversed || style.Background is not null ? "background:" + ChatColors.Write(back) : "",
        }.Where(s => s.Length > 0));
        return (css, hidden);
    }

    private Task<ImmutableArray<StoredLine>> NextAsync(Source source, HistoryEnd through, StoredLine? after) =>
        history.PageAsync(source.Saved.NetworkId, source.Saved.Name, choice.Since, choice.Until, through.LastId, after, Page);

    // A late confirmation can move a line past the cursor. Seeing it twice would hide a missing one.
    private void Count(ImmutableArray<StoredLine> page)
    {
        foreach (var line in page)
        {
            if (!_seen.Add(line.Id))
            {
                throw new HistoryException("The history changed while it was being exported");
            }
        }
    }

    private void CheckCount(HistoryEnd through)
    {
        if (_seen.Count != through.Count)
        {
            throw new HistoryException("The history changed while it was being exported");
        }
    }

    /// <summary>All who are in it get their number first, so that they are also found in what was said before they spoke.</summary>
    private async Task LearnNicksAsync(Source source, HistoryEnd through)
    {
        if (!source.IsChannel)
        {
            NickFor(source.Name);
        }

        StoredLine? last = null;
        while (await NextAsync(source, through, last).ConfigureAwait(false) is { IsEmpty: false } page)
        {
            stop.ThrowIfCancellationRequested();
            Count(page);
            foreach (var line in page)
            {
                foreach (var nick in line.Kind is LineKind.Message or LineKind.Action or LineKind.Notice ? [line.Sender, line.RelayedBy] : NamedIn(line.Text))
                {
                    NickFor(nick);
                }
            }

            last = page[^1];
        }

        CheckCount(through);
    }

    private string NickFor(string nick) => nick.Length == 0 ? "" : _nicks.TryGetValue(nick, out var its) ? its : _nicks[nick] = $"nick{_nicks.Count + 1}";

    /// <summary>Whom an event is about: "ann joined", "ann is now bob", "ann was kicked by bob".</summary>
    private static IEnumerable<string> NamedIn(string text)
    {
        // What comes after that is a reason or a topic.
        var end = text.IndexOf(": ", StringComparison.Ordinal);
        if (end > 0 && text.StartsWith("Netsplit", StringComparison.Ordinal))
        {
            return text[(end + 2)..].Replace(" quit", "", StringComparison.Ordinal).Replace(" joined again", "", StringComparison.Ordinal)
                .Split([", ", " and "], StringSplitOptions.RemoveEmptyEntries).Where(n => !n.Contains(' ', StringComparison.Ordinal));
        }

        return InEvent().Matches(end < 0 ? text : text[..end]).SelectMany(m => m.Groups["nick"].Captures).Select(c => c.Value)
            .Where(n => n is not ("You" or "Topic" or "Someone" or "Server"));
    }

    private StoredLine Hide(StoredLine line)
    {
        var isEvent = line.Kind is not (LineKind.Message or LineKind.Action or LineKind.Notice);
        var text = isEvent ? WithoutAddresses(line.Text) : line.Text;
        if (!choice.HidesNicks)
        {
            return line with { Text = text };
        }

        // Someone's account and real name come after a comma when they join.
        text = isEvent ? Joined().Replace(text, "$1") : text;
        return line with
        {
            Text = Word().Replace(text, m => _nicks.TryGetValue(m.Value, out var its) || _nicks.TryGetValue(m.Value.Trim('-'), out its) ? its : m.Value),
            Sender = isEvent ? line.Sender : NickFor(line.Sender),
            RelayedBy = NickFor(line.RelayedBy),
        };
    }

    /// <summary>The text of an event as it is written when addresses are left out.</summary>
    internal static string WithoutAddresses(string text) => AnyAddress().Replace(Address().Replace(text, ""), "[address]");

    /// <summary>Where someone connects from, behind their nick.</summary>
    [GeneratedRegex(@" ?\([^()\s@]+@[^()\s]+\)")]
    private static partial Regex Address();

    /// <summary>The same in a ban, or anywhere else.</summary>
    [GeneratedRegex(@"[^\s@]+@[^\s@]+")]
    private static partial Regex AnyAddress();

    [GeneratedRegex(@"^(\S+ joined), .*$", RegexOptions.Singleline)]
    private static partial Regex Joined();

    [GeneratedRegex(@"^(?<nick>\S+)(?: \(\S+\))? (?:joined|left|quit|was|is|gave|made|took|banned|unbanned|added|removed|let|stopped|opened|set|limited|allowed|changed)\b|\bnow (?<nick>\S+)|\bkicked by (?<nick>\S+)|\bvoice to (?<nick>[^\s,]+)|\bmade (?!the )(?<nick>\S+)|\btook \S+ from (?<nick>[^\s,]+)")]
    private static partial Regex InEvent();

    /// <summary>What can be a nick.</summary>
    [GeneratedRegex(@"[\w\[\]\\`^{}|-]+")]
    private static partial Regex Word();
}
