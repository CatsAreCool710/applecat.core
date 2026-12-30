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

namespace AppleCat.Core;

/// <summary>Which differences in how the words look are read out.</summary>
public enum SpeechFormatting
{
    None,
    StruckOut,
    All,
}

/// <summary>What is done with emoji in what is read.</summary>
public enum SpokenEmoji
{
    /// <summary>Every one, by the screen reader.</summary>
    All,

    /// <summary>One of each run, with how many there are.</summary>
    CountRepeats,
    None,
}

/// <summary>How links in messages are read.</summary>
public enum SpokenLinks
{
    Whole,

    /// <summary>Only which site they go to.</summary>
    Site,

    /// <summary>Only that there is one.</summary>
    Word,
}

/// <summary>One of the formats: its name in commands, its label, and what it is unless it was changed.</summary>
public sealed record SpeechFormat(string Name, string Label, string Default, Func<SpeechFormats, string> Read, Action<SpeechFormats, string> Write);

/// <summary>A part of a line that was made by a format: what it is the value of, or nothing for the format's own words.</summary>
public readonly record struct FormatPiece(string Name, string Text);

/// <summary>The formats for one purpose, and whole sets to start from.</summary>
public sealed record FormatSet(ImmutableArray<SpeechFormat> All, ImmutableArray<(string Name, SpeechFormats Formats)> Presets)
{
    internal SpeechFormat Find(string name) => All.First(f => f.Name == name);
}

/// <summary>
/// How messages are put into words, with {nick}, {role}, {sign}, {channel}, {network}, {time}, {mention} and {message}. What is
/// in square brackets is left out when the names in it are empty; two of a bracket stand for one that is
/// shown. An empty format is the one of the settings, or in the settings the default.
/// </summary>
public sealed class SpeechFormats
{
    private static readonly string[] Names = ["nick", "role", "sign", "channel", "network", "time", "mention", "message"];

    public string Message { get; set; } = "";

    public string Channel { get; set; } = "";

    public string Private { get; set; } = "";

    public string Action { get; set; } = "";

    public string Notice { get; set; } = "";

    public string Event { get; set; } = "";

    /// <summary>For what is spoken.</summary>
    public static FormatSet Speech { get; } = new(
    [
        new("message", "Current buffer", "{nick}: {message}", f => f.Message, (f, v) => f.Message = v),
        new("channel", "Other channels and in the background", "{nick} on {channel}[, {network}]: {message}", f => f.Channel, (f, v) => f.Channel = v),
        new("private", "Private messages from elsewhere", "Private message from {nick}[, {network}]: {message}", f => f.Private, (f, v) => f.Private = v),
        new("action", "Actions", "{nick}[ on {channel}][, {network}] {message}", f => f.Action, (f, v) => f.Action = v),
        new("notice", "Notices", "Notice from {nick}[ on {channel}][, {network}]: {message}", f => f.Notice, (f, v) => f.Notice = v),
        new("event", "Joins, parts and other events", "[{channel}, ][{network}, ]{message}", f => f.Event, (f, v) => f.Event = v),
    ],
    [
        ("Default, ann: hello", new()),
        ("With says, ann says hello", new()
        {
            Message = "{nick} says {message}",
            Channel = "{nick} on {channel}[, {network}] says {message}",
            Private = "{nick} says privately[, {network}]: {message}",
        }),
        ("Channel first in other channels, #cats, ann: hello", new()
        {
            Channel = "{channel}[, {network}], {nick}: {message}",
            Private = "Private message[, {network}], {nick}: {message}",
            Action = "[{channel}, ][{network}, ]{nick} {message}",
            Notice = "[{channel}, ][{network}, ]notice from {nick}: {message}",
        }),
        ("Message first, hello, ann", new()
        {
            Message = "{message}, {nick}",
            Channel = "{message}, {nick} on {channel}[, {network}]",
            Private = "{message}, private message from {nick}[, {network}]",
            Notice = "{message}, notice from {nick}[ on {channel}][, {network}]",
            Event = "{message}[, {channel}][, {network}]",
        }),
        ("Says mention at the end, ann: hello, mention", new()
        {
            Message = "{nick}: {message}[, {mention}]",
            Channel = "{nick} on {channel}[, {network}]: {message}[, {mention}]",
            Action = "{nick}[ on {channel}][, {network}] {message}[, {mention}]",
            Notice = "Notice from {nick}[ on {channel}][, {network}]: {message}[, {mention}]",
        }),
        ("Says mention first, mention, ann: hello", new()
        {
            Message = "[{mention}, ]{nick}: {message}",
            Channel = "[{mention}, ]{nick} on {channel}[, {network}]: {message}",
            Action = "[{mention}, ]{nick}[ on {channel}][, {network}] {message}",
            Notice = "[{mention}, ]Notice from {nick}[ on {channel}][, {network}]: {message}",
        }),
        ("Short, ann, #cats: hello", new()
        {
            Channel = "{nick}, {channel}[, {network}]: {message}",
            Private = "{nick}, private[, {network}]: {message}",
            Action = "{nick}[, {channel}][, {network}] {message}",
            Notice = "{nick}, notice[, {channel}][, {network}]: {message}",
        }),
        ("Only the message in the current buffer, hello", new() { Message = "{message}" }),
        ("Time last, ann: hello, 14:05", new()
        {
            Message = "{nick}: {message}[, {time}]",
            Channel = "{nick} on {channel}[, {network}]: {message}[, {time}]",
            Private = "Private message from {nick}[, {network}]: {message}[, {time}]",
            Action = "{nick}[ on {channel}][, {network}] {message}[, {time}]",
            Notice = "Notice from {nick}[ on {channel}][, {network}]: {message}[, {time}]",
            Event = "[{channel}, ][{network}, ]{message}[, {time}]",
        }),
    ]);

    /// <summary>
    /// For the lines of the message list as they read with a screen reader or in braille, whatever they
    /// look like. The time is added where the user wants it, unless a format has it.
    /// </summary>
    public static FormatSet Reading { get; } = new(
    [
        new("message", "Messages", "[{role} ]{nick}: {message}[, {mention}]", f => f.Message, (f, v) => f.Message = v),
        new("channel", "Messages from other buffers", "[{role} ]{nick} on {channel}: {message}[, {mention}]", f => f.Channel, (f, v) => f.Channel = v),
        new("action", "Actions", "[{role} ]{nick}[ on {channel}] {message}[, {mention}]", f => f.Action, (f, v) => f.Action = v),
        new("notice", "Notices", "Notice from [{role} ]{nick}[ on {channel}]: {message}[, {mention}]", f => f.Notice, (f, v) => f.Notice = v),
        new("event", "Joins, parts and other events", "[{channel}, ]{message}", f => f.Event, (f, v) => f.Event = v),
    ],
    [
        ("Default, op ann: hello", new()),
        ("Nick, then role, ann, op: hello", new()
        {
            Message = "{nick}[, {role}]: {message}[, {mention}]",
            Channel = "{nick}[, {role}] on {channel}: {message}[, {mention}]",
            Action = "{nick}[, {role},][ on {channel}] {message}[, {mention}]",
            Notice = "Notice from {nick}[, {role}][ on {channel}]: {message}[, {mention}]",
        }),
        ("Message first, hello, op ann", new()
        {
            Message = "{message}, [{role} ]{nick}[, {mention}]",
            Channel = "{message}, [{role} ]{nick} on {channel}[, {mention}]",
            Notice = "{message}, notice from [{role} ]{nick}[ on {channel}][, {mention}]",
            Event = "{message}[, {channel}]",
        }),
        ("Mention first, mention, op ann: hello", new()
        {
            Message = "[{mention}, ][{role} ]{nick}: {message}",
            Channel = "[{mention}, ][{role} ]{nick} on {channel}: {message}",
            Action = "[{mention}, ][{role} ]{nick}[ on {channel}] {message}",
            Notice = "[{mention}, ]Notice from [{role} ]{nick}[ on {channel}]: {message}",
        }),
        ("Without roles, ann: hello", new()
        {
            Message = "{nick}: {message}[, {mention}]",
            Channel = "{nick} on {channel}: {message}[, {mention}]",
            Action = "{nick}[ on {channel}] {message}[, {mention}]",
            Notice = "Notice from {nick}[ on {channel}]: {message}[, {mention}]",
        }),
        ("Mention after the nick, ann, mention: hello", new()
        {
            Message = "[{role} ]{nick}[, {mention}]: {message}",
            Channel = "[{role} ]{nick} on {channel}[, {mention}]: {message}",
            Action = "[{role} ]{nick}[, {mention},][ on {channel}] {message}",
            Notice = "Notice from [{role} ]{nick}[ on {channel}][, {mention}]: {message}",
        }),
        ("Without the word mention, op ann: hello", new()
        {
            Message = "[{role} ]{nick}: {message}",
            Channel = "[{role} ]{nick} on {channel}: {message}",
            Action = "[{role} ]{nick}[ on {channel}] {message}",
            Notice = "Notice from [{role} ]{nick}[ on {channel}]: {message}",
        }),
        ("Mention first, then the message, mention, hello, op ann", new()
        {
            Message = "[{mention}, ]{message}, [{role} ]{nick}",
            Channel = "[{mention}, ]{message}, [{role} ]{nick} on {channel}",
            Action = "[{mention}, ][{role} ]{nick}[ on {channel}] {message}",
            Notice = "[{mention}, ]{message}, notice from [{role} ]{nick}[ on {channel}]",
            Event = "{message}[, {channel}]",
        }),
        ("Time last, op ann: hello, 14:05", new()
        {
            Message = "[{role} ]{nick}: {message}[, {mention}][, {time}]",
            Channel = "[{role} ]{nick} on {channel}: {message}[, {mention}][, {time}]",
            Action = "[{role} ]{nick}[ on {channel}] {message}[, {mention}][, {time}]",
            Notice = "Notice from [{role} ]{nick}[ on {channel}]: {message}[, {mention}][, {time}]",
            Event = "[{channel}, ]{message}[, {time}]",
        }),
    ]);

    /// <summary>For what the lines of the message list look like.</summary>
    public static FormatSet List { get; } = new(
    [
        new("message", "Messages", "{time} [{role} ]{nick}: {message}", f => f.Message, (f, v) => f.Message = v),
        new("channel", "Messages from other buffers", "{time} {channel}, [{role} ]{nick}: {message}", f => f.Channel, (f, v) => f.Channel = v),
        new("action", "Actions", "{time} [{channel}, ]* {nick} {message}", f => f.Action, (f, v) => f.Action = v),
        new("notice", "Notices", "{time} [{channel}, ]Notice from {nick}: {message}", f => f.Notice, (f, v) => f.Notice = v),
        new("event", "Joins, parts and other events", "{time} [{channel}, ]{message}", f => f.Event, (f, v) => f.Event = v),
    ],
    [
        ("Default, 14:05 ann: hello", new()),
        ("Classic, 14:05 <@ann> hello", new()
        {
            Message = "{time} <{sign}{nick}> {message}",
            Channel = "{time} <{sign}{nick}:{channel}> {message}",
            Notice = "{time} -{nick}[:{channel}]- {message}",
            Event = "{time} -!- [{channel}, ]{message}",
        }),
        ("Time in brackets, [14:05] ann: hello", new()
        {
            Message = "[[{time}]] [{role} ]{nick}: {message}",
            Channel = "[[{time}]] {channel}, [{role} ]{nick}: {message}",
            Action = "[[{time}]] [{channel}, ]* {nick} {message}",
            Notice = "[[{time}]] [{channel}, ]Notice from {nick}: {message}",
            Event = "[[{time}]] [{channel}, ]{message}",
        }),
        ("Time last, ann: hello, 14:05", new()
        {
            Message = "[{role} ]{nick}: {message}[, {time}]",
            Channel = "{channel}, [{role} ]{nick}: {message}[, {time}]",
            Action = "[{channel}, ]* {nick} {message}[, {time}]",
            Notice = "[{channel}, ]Notice from {nick}: {message}[, {time}]",
            Event = "[{channel}, ]{message}[, {time}]",
        }),
        ("Message first, hello, ann, 14:05", new()
        {
            Message = "{message}, [{role} ]{nick}[, {time}]",
            Channel = "{message}, [{role} ]{nick}, {channel}[, {time}]",
            Action = "* {nick} {message}[, {channel}][, {time}]",
            Notice = "{message}, notice from {nick}[, {channel}][, {time}]",
            Event = "{message}[, {channel}][, {time}]",
        }),
    ]);

    public SpeechFormats Copy()
    {
        var copy = new SpeechFormats();
        foreach (var format in Speech.All)
        {
            format.Write(copy, format.Read(this));
        }

        return copy;
    }

    /// <summary>What each would come to, one on a line, with what it is for.</summary>
    public static string Examples(FormatSet set, SpeechFormats formats, SpeechFormats? inherited)
    {
        ArgumentNullException.ThrowIfNull(set);
        return string.Join(Environment.NewLine, set.All.Select(f => $"{f.Label}: " + Fill(InUse(f, formats, inherited), name => name switch
        {
            "nick" => "ann",
            "role" when set != Speech => "op",
            "sign" => "@",
            "channel" => f.Name == "channel" || (f.Name == "event" && set == Speech) ? "#cats" : "",
            "time" => DateTime.Now.ToString("t", CultureInfo.CurrentCulture),
            "mention" => f.Name is "event" or "private" ? "" : "mention",
            "message" => f.Name switch { "event" => "bob joined", "action" => "waves", _ => "hello" },
            _ => "",
        })));
    }

    /// <summary>The format in use for one of them: the first that isn't empty, of the network's, the settings' and the default.</summary>
    public static string InUse(SpeechFormat format, params ReadOnlySpan<SpeechFormats?> from)
    {
        ArgumentNullException.ThrowIfNull(format);
        foreach (var formats in from)
        {
            if (formats is not null && format.Read(formats) is { Length: > 0 } own)
            {
                return own;
            }
        }

        return format.Default;
    }

    /// <summary>Whether formats come to the same as those of a preset, all of them.</summary>
    /// <param name="inherited">Those of the settings, for the formats of a network.</param>
    public static bool Is(FormatSet set, SpeechFormats formats, SpeechFormats? inherited, SpeechFormats preset)
    {
        ArgumentNullException.ThrowIfNull(set);
        return set.All.All(f => InUse(f, formats, inherited) == InUse(f, preset));
    }

    /// <summary>The preset that formats are the same as, or null for the user's own.</summary>
    public static (string Name, SpeechFormats Formats)? PresetOf(FormatSet set, SpeechFormats formats)
    {
        ArgumentNullException.ThrowIfNull(set);
        return set.Presets.Where(p => Is(set, formats, null, p.Formats)).Select(p => ((string, SpeechFormats)?)p).FirstOrDefault();
    }

    /// <summary>What is wrong with a format, or null when it can be used.</summary>
    public static string? WhyNot(string format)
    {
        ArgumentNullException.ThrowIfNull(format);
        if (format.Length == 0)
        {
            return null;
        }

        var hasMessage = false;
        for (var at = 0; (at = format.IndexOf('{', at)) >= 0;)
        {
            var end = format.IndexOf('}', at);
            var name = end < 0 ? format[at..] : format[(at + 1)..end];
            if (end < 0 || !Names.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                return $"There is no {{{name.Trim('{', '}')}}}. Use {{nick}}, {{role}}, {{sign}}, {{channel}}, {{network}}, {{time}}, {{mention}} and {{message}}";
            }

            hasMessage |= name.Equals("message", StringComparison.OrdinalIgnoreCase);
            at = end;
        }

        return hasMessage ? null : "A format needs {message}";
    }

    /// <summary>Whether a format has a name in it, so that nothing is added for it elsewhere.</summary>
    internal static bool Has(string format, string name) => format.Contains($"{{{name}}}", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The same as <see cref="Fill"/> for the ear. A comma right after the end of a sentence goes, since
    /// screen readers say the name of a period that has one after it.
    /// </summary>
    internal static string FillSpoken(string format, Func<string, string> valueOf)
    {
        var all = new StringBuilder();
        foreach (var piece in Pieces(format, valueOf))
        {
            all.Append(all.Length > 0 && EndsSentence(all[^1]) && piece.Text.StartsWith(',') ? piece.Text[1..] : piece.Text);
        }

        return all.ToString().Trim();
    }

    /// <summary>Puts more words behind a text, with a comma where it has no end of its own.</summary>
    internal static string With(string text, string more) =>
        text.Length == 0 ? more : EndsSentence(text[^1]) ? $"{text} {more}" : $"{text}, {more}";

    private static bool EndsSentence(char last) => last is '.' or '!' or '?' or '\u2026' or ',' or ';' or ':';

    /// <summary>Fills a format in. What others wrote is only ever put in, never looked at for names.</summary>
    internal static string Fill(string format, Func<string, string> valueOf) =>
        string.Concat(Pieces(format, valueOf).Select(p => p.Text)).Trim();

    /// <summary>The same, in pieces that can be told apart.</summary>
    internal static List<FormatPiece> Pieces(string format, Func<string, string> valueOf)
    {
        List<FormatPiece> all = [];
        var words = new StringBuilder();

        // Where the open square bracket put its pieces, and whether anything in it had something to say.
        var (start, hasNames, hasValue) = (-1, false, false);
        void EndWords()
        {
            if (words.Length > 0)
            {
                all.Add(new("", words.ToString()));
                words.Clear();
            }
        }

        for (var at = 0; at < format.Length; at++)
        {
            var c = format[at];
            if (c is '[' or ']' && at + 1 < format.Length && format[at + 1] == c)
            {
                words.Append(c);
                at++;
            }
            else if (c == '[' && start < 0 && format.IndexOf(']', at) > 0)
            {
                EndWords();
                (start, hasNames, hasValue) = (all.Count, false, false);
            }
            else if (c == ']' && start >= 0)
            {
                EndWords();
                if (!hasNames)
                {
                    all.Insert(start, new("", "["));
                    words.Append(']');
                }
                else if (!hasValue)
                {
                    all.RemoveRange(start, all.Count - start);
                }

                start = -1;
            }
            else if (c == '{' && format.IndexOf('}', at) is > 0 and var end)
            {
                EndWords();
                var name = format[(at + 1)..end].ToLowerInvariant();
                var value = valueOf(name);
                (hasNames, hasValue) = (true, hasValue || value.Length > 0);
                if (value.Length > 0)
                {
                    all.Add(new(name, value));
                }

                at = end;
            }
            else
            {
                words.Append(c);
            }
        }

        EndWords();
        return all;
    }
}

/// <summary>Makes what others wrote easier to listen to.</summary>
internal static class SpokenText
{
    public static string Clean(string text, Preferences preferences)
    {
        if (preferences.SpokenLinks != SpokenLinks.Whole)
        {
            text = Links.Shorten(text, preferences.SpokenLinks == SpokenLinks.Site,
                preferences.GuardsLinks ? target => LinkGuard.Check(target, preferences.TrustedSites, preferences.UnwantedSites) : null);
        }

        return preferences.SpokenEmoji == SpokenEmoji.All ? text : Emoji(text, preferences.SpokenEmoji == SpokenEmoji.CountRepeats);
    }

    private static string Emoji(string text, bool countsRepeats)
    {
        if (!text.Any(c => c >= 0x2000))
        {
            return text;
        }

        var all = new StringBuilder();
        var (last, count) = ("", 0);
        void End()
        {
            if (count > 0 && countsRepeats)
            {
                // "5" and three of a kind would be heard as 53.
                if (count > 1 && all.ToString().TrimEnd() is { Length: > 0 } before && char.IsDigit(before[^1]))
                {
                    all.Length = before.Length;
                    all.Append(", ");
                }

                all.Append(count > 1 ? $"{count} {last}" : last);
            }

            (last, count) = ("", 0);
        }

        var parts = StringInfo.GetTextElementEnumerator(text);
        while (parts.MoveNext())
        {
            var part = parts.GetTextElement();
            if (!IsEmoji(part))
            {
                End();
                all.Append(part);
                continue;
            }

            if (part != last)
            {
                End();
                last = part;
            }

            count++;
        }

        End();
        return all.ToString().Trim() is { Length: > 0 } left ? left : "emoji";
    }

    private static bool IsEmoji(string part)
    {
        Rune.DecodeFromUtf16(part, out var first, out _);
        if (part.AsSpan().ContainsAny('\uFE0F', '\u20E3'))
        {
            return true;
        }

        // Among the common signs only those with emoji presentation by default count on their own.
        return !part.Contains('\uFE0E', StringComparison.Ordinal) && first.Value is
            0x231A or 0x231B or (>= 0x23E9 and <= 0x23EC) or 0x23F0 or 0x23F3 or 0x25FD or 0x25FE
            or 0x2614 or 0x2615 or (>= 0x2648 and <= 0x2653) or 0x267F or 0x2693 or 0x26A1
            or 0x26AA or 0x26AB or 0x26BD or 0x26BE or 0x26C4 or 0x26C5 or 0x26CE or 0x26D4
            or 0x26EA or 0x26F2 or 0x26F3 or 0x26F5 or 0x26FA or 0x26FD or 0x2705 or 0x270A
            or 0x270B or 0x2728 or 0x274C or 0x274E or (>= 0x2753 and <= 0x2755) or 0x2757
            or (>= 0x2795 and <= 0x2797) or 0x27B0 or 0x27BF or 0x2B1B or 0x2B1C or 0x2B50 or 0x2B55
            or (>= 0x1F000 and <= 0x1FAFF);
    }
}
