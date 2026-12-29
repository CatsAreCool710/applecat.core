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
using AppleCat.Irc.Text;

namespace AppleCat.Core;

/// <summary>
/// What was typed to search for, read the same way by everything that searches: words, "exact words"
/// in quotes, and what narrows it down, such as from:ann, in:#cats, on:Example, before:2026-12-28,
/// after:, during:, has:link and mentions:me. A word with any other colon is a word like the rest,
/// and so is all that is in quotes. None of it is ever given to the history as a command.
/// </summary>
public sealed record SearchWords
{
    private static readonly ImmutableArray<string> Kinds = ["from", "in", "on", "before", "after", "during", "has", "mentions"];

    /// <summary>The ordinary words, with the spaces between them as they were typed.</summary>
    public string Text { get; private init; } = "";

    /// <summary>What was in quotes, each to be found as it stands.</summary>
    public ImmutableArray<string> Exact { get; private init; } = [];

    /// <summary>Whose messages count. Empty for those of everyone.</summary>
    public ImmutableArray<string> Senders { get; private init; } = [];

    /// <summary>The channels and private chats that count, by name. Empty for all.</summary>
    public ImmutableArray<string> Buffers { get; private init; } = [];

    /// <summary>The networks that count, by name. Empty for all.</summary>
    public ImmutableArray<string> Networks { get; private init; } = [];

    /// <summary>Only what was said from then on.</summary>
    public DateTimeOffset? Since { get; private init; }

    /// <summary>Only what was said earlier than that.</summary>
    public DateTimeOffset? Until { get; private init; }

    public bool HasLink { get; init; }

    public bool IsMention { get; init; }

    /// <summary>What to tell the user when it can't be read. Then nothing is searched.</summary>
    public string? Problem { get; init; }

    /// <summary>Whether a network's ID and a name that is kept are among those that count. Null when all are.</summary>
    internal Func<string, string, bool>? Takes { get; init; }

    /// <summary>There is nothing in it to look for.</summary>
    public bool IsEmpty => Text.Length == 0 && Exact.IsEmpty && Senders.IsEmpty && Buffers.IsEmpty && Networks.IsEmpty && Since is null && Until is null && !HasLink && !IsMention;

    /// <summary>All the words, for a server that knows nothing of quotes.</summary>
    internal string AllWords => string.Join(' ', Exact.Append(Text).Where(t => t.Length > 0));

    /// <summary>The conditions, for what was found by the ordinary words already.</summary>
    internal SearchWords WithoutText => this with { Text = "" };

    public static SearchWords Read(string text, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        var read = new SearchWords();
        var words = new StringBuilder();
        var isAfterWord = false;
        for (var at = 0; at < text.Length;)
        {
            var space = at;
            while (at < text.Length && char.IsWhiteSpace(text[at]))
            {
                at++;
            }

            if (at == text.Length)
            {
                break;
            }

            var start = at;
            var kind = Kinds.FirstOrDefault(k => text.AsSpan(start).StartsWith(k + ":", StringComparison.OrdinalIgnoreCase));
            var (value, isQuoted) = Value(text, start + (kind is null ? 0 : kind.Length + 1), out at);
            var next = kind is null ? isQuoted ? read with { Exact = value.Length > 0 ? read.Exact.Add(value) : read.Exact } : null
                : value.Length == 0 ? null : read.With(kind, value, now, zone ?? TimeZoneInfo.Local);
            if (next is not null)
            {
                (read, isAfterWord) = (next, false);
                continue;
            }

            words.Append(isAfterWord ? text[space..start] : words.Length > 0 ? " " : "").Append(text[start..at]);
            isAfterWord = true;
        }

        return read with { Text = words.ToString() };
    }

    /// <summary>What is up to the next space, or in quotes. The quote that ends it has a space or nothing after it, so that others can be within.</summary>
    private static (string Value, bool IsQuoted) Value(string text, int start, out int end)
    {
        if (start < text.Length && text[start] == '"')
        {
            for (end = text.IndexOf('"', start + 1); end > 0; end = text.IndexOf('"', end + 1))
            {
                if (end + 1 == text.Length || char.IsWhiteSpace(text[end + 1]))
                {
                    return (text[(start + 1)..end++].Trim(), true);
                }
            }
        }

        for (end = start; end < text.Length && !char.IsWhiteSpace(text[end]); end++)
        {
        }

        return (text[start..end], false);
    }

    /// <summary>The same with one more condition, or null when it is an ordinary word after all.</summary>
    private SearchWords? With(string kind, string value, DateTimeOffset now, TimeZoneInfo zone)
    {
        switch (kind)
        {
            case "from":
                return this with { Senders = Senders.Add(value) };
            case "in":
                return this with { Buffers = Buffers.Add(value) };
            case "on":
                return this with { Networks = Networks.Add(value) };
            case "has":
                return value.Equals("link", StringComparison.OrdinalIgnoreCase) ? this with { HasLink = true } : null;
            case "mentions":
                return value.Equals("me", StringComparison.OrdinalIgnoreCase) ? this with { IsMention = true } : null;
        }

        if (DaysOf(value, now, zone) is not { } days)
        {
            return this with
            {
                Problem = Problem ?? $"{Wording.Shorten(value, 40)} isn't a date. Type it as in {kind}:2026-12-28, {kind}:2026-12, {kind}:2026, {kind}:today or {kind}:yesterday. To search for {kind}: itself, put it in quotes",
            };
        }

        // The days themselves count for neither before nor after. Of several, all have to be so.
        DateTimeOffset? since = kind switch { "after" => days.End, "during" => days.Start, _ => null };
        DateTimeOffset? until = kind switch { "before" => days.Start, "during" => days.End, _ => null };
        return this with { Since = since > Since || Since is null ? since ?? Since : Since, Until = until < Until || Until is null ? until ?? Until : Until };
    }

    /// <summary>From when to when a day, month or year goes where the user is. The end is the start of the next.</summary>
    private static (DateTimeOffset Start, DateTimeOffset End)? DaysOf(string text, DateTimeOffset now, TimeZoneInfo zone)
    {
        var today = TimeZoneInfo.ConvertTime(now, zone).Date;
        DateTime day = default;
        bool Is(string format) => DateTime.TryParseExact(text, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out day) && day.Year is >= 1900 and < 9000;
        var (start, end) = text.ToUpperInvariant() switch
        {
            "TODAY" => (today, today.AddDays(1)),
            "YESTERDAY" => (today.AddDays(-1), today),
            _ when Is("yyyy-M-d") => (day, day.AddDays(1)),
            _ when Is("yyyy-M") => (day, day.AddMonths(1)),
            _ when Is("yyyy") => (day, day.AddYears(1)),
            _ => default,
        };
        return start == default ? null : (TypedTime.First(start, zone), TypedTime.First(end, zone));
    }

    /// <summary>Whether something that was said is one of those looked for, where it is known to be from a place that counts.</summary>
    internal bool Fits(string sender, string text, DateTimeOffset time, bool isMention, IEqualityComparer<string> names, StringComparison comparison = StringComparison.CurrentCultureIgnoreCase) =>
        (Senders.IsEmpty || Senders.Contains(sender, names)) && (Since is null || time >= Since) && (Until is null || time < Until)
        && (!IsMention || isMention) && (!HasLink || CanHaveLink(text))
        && text.Contains(Text, comparison) && Exact.All(e => HasExact(text, e, comparison));

    internal static bool CanHaveLink(string text) => text.Contains("://", StringComparison.Ordinal) || text.Contains("www.", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether some words are in a text as they stand, and not as part of longer ones.</summary>
    internal static bool HasExact(string text, string words, StringComparison comparison = StringComparison.CurrentCultureIgnoreCase)
    {
        for (var at = text.IndexOf(words, comparison); at >= 0; at = at + 1 < text.Length ? text.IndexOf(words, at + 1, comparison) : -1)
        {
            if (IsApart(text, at, words.Length))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>No letter goes on before or after it. Where a language has no spaces, that says nothing.</summary>
    internal static bool IsApart(string text, int start, int length)
    {
        static bool IsJoined(char left, char right) => char.IsLetterOrDigit(left) && char.IsLetterOrDigit(right) && !IsUnspaced(left) && !IsUnspaced(right);
        var end = start + length;
        return length > 0 && end <= text.Length && !(start > 0 && IsJoined(text[start - 1], text[start])) && !(end < text.Length && IsJoined(text[end - 1], text[end]));
    }

    /// <summary>Whether it is of a language that is written without spaces, such as Chinese, Japanese or Thai.</summary>
    internal static bool IsUnspaced(char c) => c is >= '\u0E00' and <= '\u0EFF' or >= '\u1000' and <= '\u109F'
        or >= '\u1780' and <= '\u17FF' or >= '\u3005' and <= '\u30FF' or >= '\u3400' and <= '\u9FFF' or >= '\uF900' and <= '\uFAFF';
}
