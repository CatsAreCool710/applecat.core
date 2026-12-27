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

/// <summary>
/// How messages are put into words, with {nick}, {role}, {channel}, {network}, {time} and {message}. What is
/// in square brackets is left out when the names in it are empty. An empty format is the one of the
/// settings, or in the settings the default.
/// </summary>
public sealed class SpeechFormats
{
    private static readonly string[] Names = ["nick", "role", "channel", "network", "time", "message"];

    public string Message { get; set; } = "";

    public string Channel { get; set; } = "";

    public string Private { get; set; } = "";

    public string Action { get; set; } = "";

    public string Notice { get; set; } = "";

    public string Event { get; set; } = "";

    public static ImmutableArray<SpeechFormat> All { get; } =
    [
        new("message", "Current conversation", "{nick}: {message}", f => f.Message, (f, v) => f.Message = v),
        new("channel", "Other channels and in the background", "{nick} on {channel}[, {network}]: {message}", f => f.Channel, (f, v) => f.Channel = v),
        new("private", "Private messages from elsewhere", "Private message from {nick}[, {network}]: {message}", f => f.Private, (f, v) => f.Private = v),
        new("action", "Actions", "{nick}[ on {channel}][, {network}] {message}", f => f.Action, (f, v) => f.Action = v),
        new("notice", "Notices", "Notice from {nick}[ on {channel}][, {network}]: {message}", f => f.Notice, (f, v) => f.Notice = v),
        new("event", "Joins, parts and other events", "[{channel}, ][{network}, ]{message}", f => f.Event, (f, v) => f.Event = v),
    ];

    /// <summary>Whole sets to start from, by name.</summary>
    public static ImmutableArray<(string Name, SpeechFormats Formats)> Presets { get; } =
    [
        ("Default, ann: hello", new()),
        ("With says, ann says hello", new()
        {
            Message = "{nick} says {message}",
            Channel = "{nick} on {channel}[, {network}] says {message}",
            Private = "{nick} says privately[, {network}]: {message}",
        }),
        ("Channel first, #cats, ann: hello", new()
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
    ];

    public SpeechFormats Copy()
    {
        var copy = new SpeechFormats();
        foreach (var format in All)
        {
            format.Write(copy, format.Read(this));
        }

        return copy;
    }

    /// <summary>What each would sound like, one on a line.</summary>
    public static string Examples(SpeechFormats formats, SpeechFormats? inherited) => string.Join(Environment.NewLine, All.Select(f =>
    {
        var isEvent = f.Name == "event";
        return Fill(Pick(f.Read, formats, inherited), name => name switch
        {
            "nick" => "ann",
            "channel" => f.Name is "channel" or "event" ? "#cats" : "",
            "time" => DateTime.Now.ToString("t", CultureInfo.CurrentCulture),
            "message" => isEvent ? "bob joined" : f.Name == "action" ? "waves" : "hello",
            _ => "",
        });
    }));

    /// <summary>The format in use for one of them.</summary>
    public static string InUse(SpeechFormat format, SpeechFormats formats, SpeechFormats? inherited)
    {
        ArgumentNullException.ThrowIfNull(format);
        return Pick(format.Read, formats, inherited);
    }

    /// <summary>The first that isn't empty: the network's, the settings', or the default.</summary>
    internal static string Pick(Func<SpeechFormats, string> read, params ReadOnlySpan<SpeechFormats?> from)
    {
        foreach (var formats in from)
        {
            if (formats is not null && read(formats) is { Length: > 0 } format)
            {
                return format;
            }
        }

        return All.First(f => f.Read == read).Default;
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
                return $"There is no {{{name.Trim('{', '}')}}}. Use {{nick}}, {{role}}, {{channel}}, {{network}}, {{time}} and {{message}}";
            }

            hasMessage |= name.Equals("message", StringComparison.OrdinalIgnoreCase);
            at = end;
        }

        return hasMessage ? null : "A format needs {message}";
    }

    /// <summary>Whether a format has a name in it, so that nothing is added for it elsewhere.</summary>
    internal static bool Has(string format, string name) => format.Contains($"{{{name}}}", StringComparison.OrdinalIgnoreCase);

    /// <summary>Fills a format in. What others wrote is only ever put in, never looked at for names.</summary>
    internal static string Fill(string format, Func<string, string> valueOf)
    {
        var all = new StringBuilder();
        for (var at = 0; at < format.Length;)
        {
            if (format[at] == '[' && format.IndexOf(']', at) is > 0 and var close)
            {
                var part = Names(format[(at + 1)..close], valueOf, out var hasNames, out var hasValue);
                all.Append(!hasNames ? $"[{part}]" : hasValue ? part : "");
                at = close + 1;
                continue;
            }

            var next = format.IndexOf('[', at + 1);
            var end = next < 0 ? format.Length : next;
            all.Append(Names(format[at..end], valueOf, out _, out _));
            at = end;
        }

        return all.ToString().Trim();

        static string Names(string part, Func<string, string> valueOf, out bool hasNames, out bool hasValue)
        {
            (hasNames, hasValue) = (false, false);
            var text = new StringBuilder();
            for (var at = 0; at < part.Length;)
            {
                var open = part.IndexOf('{', at);
                var close = open < 0 ? -1 : part.IndexOf('}', open);
                if (close < 0)
                {
                    text.Append(part.AsSpan(at));
                    break;
                }

                var value = valueOf(part[(open + 1)..close].ToLowerInvariant());
                (hasNames, hasValue) = (true, hasValue || value.Length > 0);
                text.Append(part.AsSpan(at, open - at)).Append(value);
                at = close + 1;
            }

            return text.ToString();
        }
    }
}

/// <summary>Makes what others wrote easier to listen to.</summary>
internal static class SpokenText
{
    public static string Clean(string text, Preferences preferences)
    {
        if (preferences.SpokenLinks != SpokenLinks.Whole)
        {
            text = Links.Shorten(text, preferences.SpokenLinks == SpokenLinks.Site);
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
        return first.Value is (>= 0x1F000 and <= 0x1FAFF) or (>= 0x2600 and <= 0x27BF) or (>= 0x2B00 and <= 0x2BFF)
            || part.AsSpan().ContainsAny('\uFE0F', '\u20E3');
    }
}
