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
using AppleCat.Irc.Net;
using AppleCat.Irc.Protocol;
using AppleCat.Irc.Session;
using AppleCat.Irc.Text;

namespace AppleCat.Core;

/// <summary>Puts things into words. Everything said about messages and events is written here.</summary>
public sealed class Wording(Func<Preferences> preferences)
{
    private static CultureInfo Culture => CultureInfo.CurrentCulture;

    /// <summary>For dates sent to others, the same year as $date, but names in the user's language.</summary>
    internal static CultureInfo PlainDates
    {
        get
        {
            var culture = Culture;
            if (culture.DateTimeFormat.Calendar is GregorianCalendar)
            {
                return culture;
            }

            if (culture.OptionalCalendars.OfType<GregorianCalendar>().FirstOrDefault() is not { } calendar)
            {
                return CultureInfo.InvariantCulture;
            }

            var plain = (CultureInfo)culture.Clone();
            plain.DateTimeFormat.Calendar = calendar;
            return plain;
        }
    }

    /// <summary>A line as one sentence, as it is spoken when it arrives.</summary>
    public string Line(ChatLine line) => Line(line, preferences().SpokenTime);

    /// <summary>A line as one sentence, as it reads in the list. That doesn't depend on what it looks like.</summary>
    public string Listed(ChatLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var choice = preferences();
        var format = SpeechFormats.InUse(SpeechFormats.Reading.Find(NameOf(line)), choice.ReadFormats);
        var time = Time(line);
        return AddTime(Body(line, format, time, line.From, "", isPrivate: false, choice, addsRole: false, isInList: true), format, time, choice.ListTime);
    }

    /// <summary>A number for what the user wants of <see cref="Emphasis"/> now, to know when it changes.</summary>
    internal int EmphasisNow => preferences() is var p && !p.ShowsEmphasis ? 0 : 1 + (p.HasEmphasisItalics ? 2 : 0) + (p.HasEmphasisOfWords ? 4 : 0) + (p.ReplacesEmphasis ? 8 : 0);

    internal string Emphasized(string text, ImmutableArray<string> nicks) => Emphasis.Apply(text, preferences(), w => nicks.Contains(w));

    internal int FoldsAt => preferences().FoldsMessagesAt;

    /// <summary>The start of a text, up to a word's end near the limit.</summary>
    internal static string StartOf(string text, int most)
    {
        if (text.Length <= most)
        {
            return text;
        }

        var end = text.LastIndexOf(' ', most);
        end = end > most / 2 ? end : char.IsHighSurrogate(text[most - 1]) ? most - 1 : most;
        return text[..end].TrimEnd() + "…";
    }

    /// <summary>
    /// The parts of a line in the order that the user's formats put them in, for the custom layout. The
    /// message is a piece of its own, to be drawn with its colors and links.
    /// </summary>
    public ImmutableArray<FormatPiece> Pieces(ChatLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return
        [
            .. SpeechFormats.Pieces(ListFormat(line, preferences()), name => name switch
            {
                "nick" => line.Sender,
                "role" => line.Role,
                "sign" => HasEmptyMode(line, preferences()) ? " " : Sign(line),
                "message" => line.IsDeleted ? "deleted message" : line.ShownPlainText.Length == 0 ? " " : line.IsFolded ? StartOf(line.ShownPlainText, FoldsAt) : line.ShownPlainText,
                "channel" => line.From,
                "time" => Time(line),
                "mention" => Mention(line),
                _ => "",
            }),
        ];
    }

    /// <summary>A line as it goes to the clipboard.</summary>
    public string Copied(ChatLine line) => Copied(line, preferences().CopyFormat is { Length: > 0 } own ? own : CopyFormats[0].Format);

    /// <summary>A line as the other way of copying takes it.</summary>
    public string CopiedOtherwise(ChatLine line) => Copied(line, preferences().OtherCopyFormat is { Length: > 0 } own ? own : CopyFormats[1].Format);

    /// <summary>The same in another format.</summary>
    public string Copied(ChatLine line, string format)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(format);
        if (!line.IsChat)
        {
            // Nobody said it, so there is no nick for the format.
            return SpeechFormats.Has(format, "time") && Time(line) is { Length: > 0 } time ? $"[{time}] {line.PlainText}" : line.PlainText;
        }

        if (line.Kind == LineKind.Action)
        {
            format = format.Replace("{nick}: ", "* {nick} ", StringComparison.OrdinalIgnoreCase);
        }

        if (format.Contains("[[{time}]]", StringComparison.OrdinalIgnoreCase) && Time(line).Length == 0)
        {
            format = format.Replace("[[{time}]]", "", StringComparison.OrdinalIgnoreCase);
        }

        return SpeechFormats.Fill(format, name => name switch
        {
            "nick" => line.Sender,
            "role" => line.Role,
            "sign" => Sign(line),
            "message" => line.ShownPlainText,
            "channel" => line.From.Length > 0 ? line.From : line.Source?.Conversation ?? "",
            "time" => Time(line),
            "mention" => Mention(line),
            _ => "",
        });
    }

    /// <summary>Usual ways to copy a message, the first of them the default.</summary>
    public static ImmutableArray<(string Name, string Format, string Example)> CopyFormats { get; } =
    [
        ("Nick and message", "{nick}: {message}", "ann: hello"),
        ("Only the message", "{message}", "hello"),
        ("Time, nick and message", "[[{time}]] {nick}: {message}", "[14:05] ann: hello"),
    ];

    /// <summary>What can be copied of a line, with a name for each. The same text comes only once.</summary>
    public ImmutableArray<(string Name, string Text)> CopiesOf(ChatLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (!line.IsChat)
        {
            // Nobody said it, so there is no nick to have or to leave out.
            return [.. new[] { ("Only the text", Copied(line, CopyFormats[1].Format)), ("Time and text", Copied(line, CopyFormats[2].Format)) }.DistinctBy(c => c.Item2)];
        }

        return [.. CopyFormats.Select(f => (f.Name, Copied(line, f.Format))).DistinctBy(c => c.Item2), .. line.Sender.Length > 0 ? [("Only the nick", line.Sender)] : Array.Empty<(string, string)>()];
    }

    private static string Mention(ChatLine line) => line.IsMention ? "mention" : "";

    private static string ListFormat(ChatLine line, Preferences choice) => SpeechFormats.InUse(SpeechFormats.List.Find(NameOf(line)), choice.ListFormats);

    private static string NameOf(ChatLine line) => line.Kind switch
    {
        LineKind.Action => "action",
        LineKind.Notice => "notice",
        LineKind.Message => line.From.Length > 0 ? "channel" : "message",
        _ => "event",
    };

    private static string Sign(ChatLine line) => line.SenderStatus.Length > 0 ? line.SenderStatus[..1] : "";

    /// <summary>A space goes before the nick of someone without a status, where others in a channel have a sign.</summary>
    public static bool HasEmptyMode(ChatLine line, Preferences preferences)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(preferences);
        return preferences.ShowsEmptyMode && line.SenderStatus.Length == 0 && line.Kind is LineKind.Message or LineKind.Notice && (line.Level & Levels.Public) != Levels.None;
    }

    /// <summary>A line to read as text. The message keeps its own formatting, apart from the words around it.</summary>
    public ImmutableArray<TextSpan> MarkedLine(ChatLine line, TimePlace place)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (!line.IsChat || line.IsDeleted)
        {
            return [new(Line(line, place), default)];
        }

        // A format can put the words anywhere, even more than once, and the nick or a reply can
        // have the very same words. Keep their place while the rest of the line is put together.
        var marker = Guid.NewGuid().ToString("N");
        var skip = 0;
        var text = Whole(line, place, null, "", "", isPrivate: false, mark: start =>
        {
            skip = start;
            return marker;
        });

        var words = ImmutableArray.CreateBuilder<TextSpan>();
        foreach (var part in FormattedText.Parse(line.ShownText))
        {
            if (skip < part.Text.Length)
            {
                words.Add(skip == 0 ? part : part with { Text = part.Text[skip..] });
            }

            skip = Math.Max(0, skip - part.Text.Length);
        }

        var result = ImmutableArray.CreateBuilder<TextSpan>();
        var pieces = text.Split(marker, StringSplitOptions.None);
        for (var i = 0; i < pieces.Length; i++)
        {
            if (i > 0)
            {
                result.AddRange(words);
            }

            if (pieces[i].Length > 0)
            {
                result.Add(new(pieces[i], default));
            }
        }

        return result.ToImmutable();
    }

    /// <summary>A line as one sentence, with its time wherever it is wanted.</summary>
    public string Line(ChatLine line, TimePlace place) => Whole(line, place, null, "", "", isPrivate: false);

    /// <summary>
    /// A line as it is spoken when it is from somewhere else, or when it isn't clear where the user is.
    /// Private messages have no channel.
    /// </summary>
    internal string Spoken(ChatLine line, TimePlace place, SpeechFormats? formats, string channel, string network, bool isPrivate, bool isContinued = false) =>
        Whole(line, place, formats, channel, network, isPrivate, isContinued);

    /// <summary>A message of the user's own to somewhere else, with who it went to.</summary>
    internal string Sent(ChatLine line, TimePlace place, string to) =>
        AddTime($"To {to}, {Line(line, TimePlace.None)}", "", place == TimePlace.None ? "" : Time(line), place);

    /// <summary>The same for what a command asked for, which has its time as in the list unless the user leaves that out.</summary>
    internal string Answered(ChatLine line, SpeechFormats? formats, string channel, string network, bool isPrivate)
    {
        var choice = preferences();
        return Whole(line, choice.SkipsAnswerTimes ? TimePlace.None : choice.SpokenTime == TimePlace.None ? choice.ListTime : choice.SpokenTime,
            formats, channel, network, isPrivate);
    }

    /// <summary>A line that a command of AppleCat's own listed.</summary>
    internal string Answered(ChatLine line) => preferences() is { SkipsAnswerTimes: false } choice ? AddTime(line.Text, "", Time(line), choice.ListTime) : line.Text;

    private string Whole(ChatLine line, TimePlace place, SpeechFormats? formats, string channel, string network, bool isPrivate, bool isContinued = false, Func<int, string>? mark = null)
    {
        var choice = preferences();
        var format = isContinued ? "{message}" : SpeechFormats.InUse(Pick(line, isPrivate, channel.Length > 0), formats, choice.SpeechFormats);
        var time = place == TimePlace.None ? "" : Time(line);
        if (channel.Length == 0)
        {
            channel = line.From;
            if (network.Length > 0 && line.Source is { } source && channel.EndsWith($" on {source.Network.Title}", StringComparison.Ordinal)
                && SpeechFormats.Has(format, "channel"))
            {
                network = "";
            }
        }

        return AddTime(Body(line, format, time, channel, network, isPrivate, choice, mark: mark), format, time, place);
    }

    private static string AddTime(string text, string format, string time, TimePlace place) =>
        time.Length == 0 || place == TimePlace.None || SpeechFormats.Has(format, "time") ? text
            : place == TimePlace.Before ? $"{time} {text}" : SpeechFormats.With(text, time);

    private static SpeechFormat Pick(ChatLine line, bool isPrivate, bool isElsewhere) => SpeechFormats.Speech.Find(line.Kind switch
    {
        _ when !line.IsChat => "event",
        LineKind.Notice => "notice",
        _ when isPrivate => "private",
        LineKind.Action => "action",
        _ => isElsewhere || line.From.Length > 0 ? "channel" : "message",
    });

    /// <summary>The time of a line, or empty when lines like it have none.</summary>
    public string Time(ChatLine line)
    {
        var choice = preferences();
        return line.IsSeparator || (line.Level & choice.TimeLevels) == Levels.None
            ? "" : Time(choice.UsesOwnClock && line.ArrivedAt is { } arrived ? arrived : line.Time);
    }

    public string Time(DateTimeOffset time)
    {
        var choice = preferences();
        return Time(time, choice.TimeFormat, choice.TimeHasSeconds, choice.TimePattern);
    }

    /// <summary>One letter alone would mean something else in a standard date or time format.</summary>
    private static string TimePattern(string pattern)
    {
        var own = pattern.Trim();
        return own.Length == 1 ? "%" + own : own;
    }

    /// <summary>Why a pattern for the time of a message can't be used.</summary>
    public static string? WhyNotTimePattern(string pattern)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        try
        {
            _ = DateTime.UnixEpoch.ToString(TimePattern(pattern), Culture);
            return null;
        }
        catch (FormatException)
        {
            return $"{pattern} isn't a pattern for a time";
        }
    }

    /// <summary>A time in some format. A pattern that means nothing gives the time as Windows is set.</summary>
    public static string Time(DateTimeOffset time, TimeFormat format, bool hasSeconds, string pattern)
    {
        var usual = hasSeconds ? "T" : "t";
        var wanted = format switch
        {
            TimeFormat.Hours24 => hasSeconds ? "HH:mm:ss" : "HH:mm",
            TimeFormat.Hours12 => hasSeconds ? "h:mm:ss tt" : "h:mm tt",
            TimeFormat.Custom => TimePattern(pattern) is { Length: > 0 } own ? own : usual,
            _ => usual,
        };
        try
        {
            return LocalTime(time, wanted).Trim();
        }
        catch (FormatException)
        {
            return LocalTime(time, usual);
        }
    }

    private static string LocalTime(DateTimeOffset time, string format)
    {
        var local = time.ToLocalTime();
        var culture = Culture;
        var calendar = culture.DateTimeFormat.Calendar;
        return local.ToString(format, local.DateTime < calendar.MinSupportedDateTime || local.DateTime > calendar.MaxSupportedDateTime
            ? CultureInfo.InvariantCulture : culture);
    }

    public static string Day(DateTimeOffset time) => LocalTime(time, "D");

    private static string Body(ChatLine line, string format, string time, string channel, string network, bool isPrivate, Preferences choice, bool addsRole = true, bool isInList = false, Func<int, string>? mark = null)
    {
        string Fill(string nick, string message) => SpeechFormats.FillSpoken(format, name => name switch
        {
            "nick" => addsRole && choice.SpeaksRoles && nick.Length > 0 && line.Role.Length > 0 && !SpeechFormats.Has(format, "role") ? $"{line.Role} {nick}" : nick,
            "role" => line.Role,
            "sign" => Sign(line),
            "message" => message,
            "channel" => channel,
            "network" => network,
            "mention" => Mention(line),
            _ => time,
        });
        if (!line.IsChat)
        {
            return Fill("", line.PlainText);
        }

        // Always said, so that nobody in another chat passes for someone here.
        var about = line.RelayedBy.Length > 0 ? $" via {line.RelayedBy}" : "";
        if (line.OnlyFor.Length > 0)
        {
            about += $" to {line.OnlyFor} only";
        }
        else if (line.IsPrivateInChannel)
        {
            about += " to you only";
        }

        var hasNick = SpeechFormats.Has(format, "nick");
        var nickIsRightBefore = channel.Length == 0 && hasNick
            && format.IndexOf("{nick}", StringComparison.OrdinalIgnoreCase) < format.IndexOf("{message}", StringComparison.OrdinalIgnoreCase);
        if (line.IsNotEncrypted)
        {
            about += ", not encrypted" + (line.ReplyTo is null ? "" : ",");
        }
        else if (line.IsEncrypted && choice.SpeaksEncrypted)
        {
            about += ", encrypted" + (line.ReplyTo is null ? "" : ",");
        }

        if (line.Note.Length > 0)
        {
            about += $", {line.Note}" + (line.ReplyTo is null ? "" : ",");
        }

        if (line.RepliesTo is { } original)
        {
            about += original.ShownPlainText.Length > 0 && nickIsRightBefore && choice.SpeaksReplies
                ? $" replying to {original.Sender}, {Shorten(SpokenText.Clean(original.ShownPlainText, choice)).TrimEnd('.', ' ')}"
                : $" replying to {original.Sender}";
        }
        else if (line.ReplyTo is not null)
        {
            about += " replying";
        }

        // Who it answers was just said, and is only in the text for programs that don't show that.
        var said = line.ShownPlainText;
        if (line.RepliesTo is { } answered && said.StartsWith(answered.Sender + ": ", StringComparison.OrdinalIgnoreCase))
        {
            said = said[(answered.Sender.Length + 2)..];
        }

        var skip = line.ShownPlainText.Length - said.Length;
        var more = "";
        if (isInList && line.IsFolded && said.Length > choice.FoldsMessagesAt)
        {
            var start = StartOf(said, choice.FoldsMessagesAt);
            more = $"… {Count(Math.Max(1, said.Length - start.Length + 1), "more character", "more characters")}";
            said = start[..^1];
        }

        var how = line.SpokenFormatting ?? choice.SpokenFormatting;
        if (mark is null && !line.IsDeleted && how != SpeechFormatting.None && !ReferenceEquals(line.ShownPlainText, line.ShownText))
        {
            said = DescribeFormatting(FormattedText.Parse(line.ShownText), how, skip, said.Length);
        }

        said += more;

        var text = line.IsDeleted ? "deleted message" : mark?.Invoke(skip) ?? SpokenText.Clean(said, choice);
        var isAction = line.Kind == LineKind.Action;

        // The format for private messages has no words of its own for an action.
        var spoken = isAction && isPrivate ? Fill(line.Sender + about, $"{line.Sender} {text}")
            : isAction ? Fill(line.Sender, text) + about
            : Fill(line.Sender + about, text) + (hasNick ? "" : about);
        if (line is { Preview: { } preview, IsDeleted: false })
        {
            spoken = SpeechFormats.With(spoken, preview.Spoken);
        }

        if (!line.MorePictures.IsEmpty && !line.IsDeleted)
        {
            spoken = SpeechFormats.With(spoken, Count(line.MorePictures.Length, "more picture", "more pictures"));
        }

        if (!line.Reactions.IsEmpty && choice.SpeaksReactions)
        {
            spoken = SpeechFormats.With(spoken, Reactions(line.Reactions));
        }

        return line.SendState switch
        {
            SendState.Failed => $"Not sent: {(line.Trouble.Length > 0 ? SpeechFormats.With(spoken, line.Trouble) : spoken)}",
            SendState.Unknown => $"May not have been sent: {spoken}",
            SendState.Sending => SpeechFormats.With(spoken, "sending"),
            _ when line.IsRead => SpeechFormats.With(spoken, "read"),
            _ => spoken,
        };
    }

    internal static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    public static string Reactions(ImmutableArray<Reaction> reactions) =>
        string.Join(", ", reactions.Select(r => $"{r.Text} from {Names(r.Nicks)}"));

    /// <summary>A word one character at a time, with names for the signs that nicks have and speech leaves out.</summary>
    public static string Spell(string word) => string.Join(", ", word.EnumerateRunes().Select(r => r.ToString() switch
    {
        "_" => "underscore",
        "-" => "dash",
        "[" => "left bracket",
        "]" => "right bracket",
        "{" => "left brace",
        "}" => "right brace",
        "|" => "bar",
        "\\" => "backslash",
        "^" => "caret",
        "`" => "backtick",
        "." => "dot",
        "/" => "slash",
        " " => "space",
        var other => System.Text.Rune.IsUpper(r) ? "cap " + other : other,
    }));

    public static string Shorten(string text, int length = 60)
    {
        text = text.ReplaceLineEndings(" ");
        if (text.Length <= length)
        {
            return text;
        }

        // Not in the middle of an emoji or an accented letter.
        var end = 0;
        while (end + StringInfo.GetNextTextElementLength(text, end) is var next && next <= length)
        {
            end = next;
        }

        return text[..end] + "…";
    }

    internal static string Protected(Conversation conversation) =>
        $"{conversation.Title} is protected from being closed. /buffer protect off changes that";

    public static string Names(IReadOnlyList<string> names) => names.Count switch
    {
        0 => "",
        1 => names[0],
        <= 4 => string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1],
        _ => $"{string.Join(", ", names.Take(3))} and {names.Count - 3} others",
    };

    /// <summary>"a", "a and b" or "a, b and c".</summary>
    internal static string And(IEnumerable<string> things)
    {
        var all = things.ToList();
        return all.Count < 2 ? string.Concat(all) : $"{string.Join(", ", all[..^1])} and {all[^1]}";
    }

    /// <summary>Things to choose from, with an or before the last.</summary>
    internal static string Or(IEnumerable<string> things)
    {
        var all = things.ToList();
        return all.Count < 2 ? string.Concat(all) : $"{string.Join(", ", all[..^1])} or {all[^1]}";
    }

    /// <summary>Lines as one text to hear, with a stop after each that has none.</summary>
    internal static string Sentences(IEnumerable<string> lines) =>
        string.Join(' ', lines.Where(l => l.Length > 0).Select(l => l[^1] is '.' or '!' or '?' or ':' ? l : l + "."));

    /// <summary>"2 mentions, 5 unread", or nothing.</summary>
    public static string New(int mentions, int unread) => string.Join(", ",
        [.. mentions > 0 ? (string[])[Count(mentions, "mention", "mentions")] : [], .. unread > 0 ? (string[])[$"{unread} unread"] : []]);

    public static string Count(int count, string one, string many) => count == 1 ? $"1 {one}" : $"{count.ToString("N0", Culture)} {many}";

    internal static string Because(string reason) =>
        reason.Trim() is { Length: > 0 } text ? ": " + Irc.Text.FormattedText.Strip(text) : "";

    // ---- Events.

    /// <summary>Someone's nick, and where they connect from if that is wanted and known.</summary>
    private static string Who(UserInfo user, bool hasHost) => hasHost && user.Host is { Length: > 0 } host ? $"{user.Nick} ({user.User}@{host})" : user.Nick;

    /// <summary>
    /// A suggestion as it is spoken. After a pause that is the first one, which isn't chosen yet. With
    /// <paramref name="keys"/>, also how to choose.
    /// </summary>
    public static string Suggestion(string spoken, int index, int count, string keys)
    {
        var text = count == 1 ? $"{spoken}, 1 suggestion" : $"{spoken}, {index + 1} of {count}";
        return keys.Length > 0 ? $"{text}. {keys}" : text;
    }

    /// <summary>Which keys choose a suggestion, now that one is chosen or not.</summary>
    public static string SuggestionKeys(int count, bool isChosen, bool enterTakesFirst)
    {
        var use = Needs.IsMac() ? "Return to use it" : "Enter to use it";
        return isChosen ? use : (enterTakesFirst ? use : "Tab to use it") + (count > 1 ? ", Down arrow to choose" : "");
    }

    /// <summary>"3 joined, 1 left": several of them in one line.</summary>
    internal static string Grouped(IEnumerable<Levels> levels)
    {
        var all = levels.ToList();
        return string.Join(", ", new[] { (Levels.Joins, "joined"), (Levels.Parts, "left"), (Levels.Quits, "quit") }
            .Select(k => (Count: all.Count(l => l == k.Item1), Verb: k.Item2)).Where(k => k.Count > 0).Select(k => $"{k.Count} {k.Verb}"));
    }

    public static string Joined(JoinedEvent e, bool hasHost = false, bool hasDetails = false) => e.IsSelf ? $"You joined {e.Channel}"
        : $"{Who(e.User, hasHost)} joined" + (hasDetails && e.User.Account is { Length: > 0 } account ? $", account {account}" : "")
            + (hasDetails && Irc.Text.FormattedText.Strip(e.User.RealName ?? "").Trim() is { Length: > 0 } name ? $", {name}" : "");

    public static string Parted(PartedEvent e, bool hasHost = false) => (e.IsSelf ? $"You left {e.Channel}" : $"{Who(e.User, hasHost)} left") + Because(e.Reason);

    public static string Kicked(KickedEvent e) =>
        $"{(e.IsSelf ? "You were" : e.Nick + " was")} kicked{(e.By is { } by ? " by " + by.Name : "")}{Because(e.Reason)}";

    public static string Quit(QuitEvent e, bool hasHost = false) => $"{Who(e.User, hasHost)} quit{(e.IsNetsplit ? " (netsplit)" : Because(e.Reason))}";

    /// <summary>Those who are gone or back because servers lost each other, in one line.</summary>
    internal static string Netsplit(string servers, IReadOnlyList<string> nicks, bool areBack, int most = 10)
    {
        // "and 1 other" would be no shorter than the nick.
        var who = most == 0 || nicks.Count <= most + 1 ? And(nicks) : $"{string.Join(", ", nicks.Take(most))} and {nicks.Count - most} others";

        // Some servers hide their names.
        var names = servers.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var between = names.Length == 2 && !servers.Contains('*', StringComparison.Ordinal) ? $" between {names[0]} and {names[1]}" : "";
        return areBack ? $"Netsplit{between} over: {who} joined again" : $"Netsplit{between}: {who} quit";
    }

    public static string NickChanged(NickChangedEvent e) => e.IsSelf ? $"You are now {e.NewNick}" : $"{e.OldNick} is now {e.NewNick}";

    public static string Topic(TopicEvent e) => (e.Topic, e.IsNew) switch
    {
        (null, false) => "No topic",
        (null, true) => $"{e.By ?? "Someone"} removed the topic",
        ({ } topic, false) => $"Topic: {Irc.Text.FormattedText.Strip(topic)}",
        ({ } topic, true) => $"{e.By ?? "Someone"} changed the topic: {Irc.Text.FormattedText.Strip(topic)}",
    };

    /// <summary>A change of modes: with their letters, such as +nt, or in words.</summary>
    public static string Modes(ChannelModeChangedEvent e, ServerRules rules, bool isInWords)
    {
        if (!isInWords)
        {
            // Everyone in the channel could see a key, but it doesn't have to be in the history too.
            return $"Modes: {ModeLetters(e.Changes, hasKeys: false)}{(e.By is { } by ? " by " + by.Name : "")}";
        }

        var parts = e.Changes.Select(c => Mode(c, rules));
        return $"{e.By?.Name ?? "Server"} {string.Join(", ", parts)}";
    }

    /// <summary>Modes as they are typed, such as +nt-s or +o ann.</summary>
    internal static string ModeLetters(IEnumerable<ModeChange> changes, bool hasKeys)
    {
        var (letters, values) = (new StringBuilder(), new StringBuilder());
        bool? wasAdded = null;
        foreach (var change in changes)
        {
            if (wasAdded != change.IsAdded)
            {
                letters.Append(change.IsAdded ? '+' : '-');
                wasAdded = change.IsAdded;
            }

            letters.Append(change.Mode);
            if (change.Value is { Length: > 0 } value && (hasKeys || change.Mode != 'k'))
            {
                values.Append(' ').Append(value);
            }
        }

        return letters.Append(values).ToString();
    }

    private static string Mode(ModeChange change, ServerRules rules)
    {
        var value = change.Value ?? "";
        if (rules.StatusModes.Contains(change.Mode, StringComparison.Ordinal))
        {
            var status = StatusName(rules.StatusSymbols[rules.StatusModes.IndexOf(change.Mode, StringComparison.Ordinal)]);
            return (change.IsAdded, status) switch
            {
                (true, "voice") => $"gave voice to {value}",
                (true, _) => $"made {value} {status}",
                _ => $"took {status} from {value}",
            };
        }

        return (change.Mode, change.IsAdded) switch
        {
            ('b', true) => $"banned {value}",
            ('b', false) => $"unbanned {value}",
            ('e', true) => $"added a ban exception for {value}",
            ('e', false) => $"removed the ban exception for {value}",
            ('I', true) => $"let {value} in without an invitation",
            ('I', false) => $"stopped letting {value} in without an invitation",
            ('m', true) => "made the channel moderated",
            ('m', false) => "made the channel unmoderated",
            ('i', true) => "made the channel invite only",
            ('i', false) => "opened the channel to everyone",
            ('t', true) => "let only operators change the topic",
            ('t', false) => "let everyone change the topic",
            ('k', true) => "set a channel key",
            ('k', false) => "removed the channel key",
            ('l', true) => $"limited the channel to {value} users",
            ('l', false) => "removed the user limit",
            ('s', true) => "made the channel secret",
            ('s', false) => "made the channel no longer secret",
            ('n', true) => "stopped messages from outside",
            ('n', false) => "allowed messages from outside",
            _ => $"set {(change.IsAdded ? '+' : '-')}{change.Mode}{(value.Length > 0 ? " " + value : "")}",
        };
    }

    public static string StatusName(char symbol) => symbol switch
    {
        '~' => "owner",
        '&' => "admin",
        '@' => "op",
        '%' => "halfop",
        '+' => "voice",
        _ => symbol.ToString(),
    };

    /// <summary>What those of a status are called together, above them in the nick list.</summary>
    internal static string RoleHeading(string status) => status.Length == 0 ? "Others" : status[0] switch
    {
        '~' => "Owners",
        '&' => "Admins",
        '@' => "Ops",
        '%' => "Halfops",
        '+' => "Voiced",
        var other => other.ToString(),
    };

    /// <summary>What someone is in a channel and on the network, as words.</summary>
    public static string Role(string status, bool isBot, bool isServerOperator) =>
        string.Join(", ", RoleMark.Of(status, isServerOperator, isBot).Select(r => r.Name));

    /// <summary>"away for 2 hours", or only "away" while nobody told since when.</summary>
    public static string Away(AwayInfo? away, DateTimeOffset now, bool hasReason = false)
    {
        // Those who were away as we came have been so for longer than we know.
        var time = away is null ? TimeSpan.Zero : now - away.Since;
        var text = away is null || time < TimeSpan.FromMinutes(1) ? "away" : "away for " + Lasting(away, time);
        return hasReason ? text + Because(away?.Reason ?? "") : text;
    }

    /// <summary>"ann is away: lunch", or "ann has been away for 2 hours: lunch".</summary>
    public static string IsAway(string nick, AwayInfo? away, DateTimeOffset now, bool hasReason = true)
    {
        var text = Away(away, now, hasReason);
        return $"{nick} {(Away(away, now) == "away" ? "is" : "has been")} {text}";
    }

    /// <summary>"ann is back, after 2 hours".</summary>
    public static string IsBack(string who, AwayInfo? away, DateTimeOffset now) =>
        away is null || now - away.Since < TimeSpan.FromMinutes(1) ? who + " back" : $"{who} back, after {Lasting(away, now - away.Since)}";

    // "At least 10 minutes" mustn't be nine and a half, so that isn't rounded up.
    private static string Lasting(AwayInfo away, TimeSpan time) => away.IsExact ? Duration(time)
        : "at least " + (time.TotalHours < 2 ? Count((int)time.TotalMinutes, "minute", "minutes")
            : Duration(time.TotalHours < 48 ? TimeSpan.FromHours((int)time.TotalHours) : TimeSpan.FromDays((int)time.TotalDays)));

    public static string Person(ChannelMember member, DateTimeOffset now, bool hasRoleFirst = false)
    {
        ArgumentNullException.ThrowIfNull(member);
        var user = member.User;
        var role = Role(member.Status, user.IsBot, user.IsServerOperator);
        var text = role.Length == 0 ? user.Nick : hasRoleFirst ? $"{role}, {user.Nick}" : $"{user.Nick}, {role}";
        return user.IsAway ? $"{text}, {Away(user.Away, now)}" : text;
    }

    /// <summary>How a network is doing: the nick and account there, and whether the user is away.</summary>
    public static string StateOf(ChatNetwork network)
    {
        ArgumentNullException.ThrowIfNull(network);
        var text = $"{network.Title}: {State(network.State).ToLowerInvariant()}";
        if (network.State != ConnectionState.Connected)
        {
            return text;
        }

        text += $" as {network.Nick}";
        if (network.Account is { Length: > 0 } account)
        {
            text += $", logged in to {account}";
        }

        return text + (network.IsAway ? ", " + Away(network.OwnAway, network.App.Clock.GetUtcNow()) : "") + (network.Lag is { } lag && lag.TotalMilliseconds > network.App.Preferences.LeastLag * 10 ? ", lag " + Lag(lag) : "");
    }

    public static string Lag(TimeSpan lag) => lag < TimeSpan.FromSeconds(1)
        ? string.Create(Culture, $"{lag.TotalMilliseconds:0} ms") : string.Create(Culture, $"{lag.TotalSeconds:0.0} seconds");

    public static string State(ConnectionState state) => state switch
    {
        ConnectionState.Connecting => "Connecting",
        ConnectionState.LoggingIn => "Logging in",
        ConnectionState.Connected => "Connected",
        ConnectionState.WaitingToReconnect => "Waiting to reconnect",
        ConnectionState.Disconnecting => "Disconnecting",
        _ => "Not connected",
    };

    public static string Disconnected(DisconnectedEvent e) => Disconnected(e, early: true, plain: false);

    internal static string Disconnected(DisconnectedEvent e, bool early, bool plain)
    {
        var what = e.Reason switch
        {
            DisconnectReason.Requested => "Disconnected",
            DisconnectReason.Unreachable when NoSuchHost(e.Detail) => "There is no server by that name, or no internet",
            DisconnectReason.Unreachable => "Couldn't reach the server",
            DisconnectReason.ProxyFailed => "Proxy connection failed",
            DisconnectReason.CertificateRefused => "The server's certificate can't be trusted",
            DisconnectReason.EncryptionFailed when early => "The port may be the wrong one. Encrypted connections are usually on port 6697",
            DisconnectReason.EncryptionFailed => "Encryption couldn't be set up",
            DisconnectReason.Lost when plain => "Connection lost. This port may be for encrypted connections",
            DisconnectReason.Lost => "Connection lost",
            DisconnectReason.TimedOut => "The server stopped answering",
            DisconnectReason.LoginFailed => "Login failed",
            DisconnectReason.LoginUnavailable => "SASL login isn't available",
            DisconnectReason.ServerPasswordRefused => "The server's password is wrong or missing",
            DisconnectReason.Banned => "You are banned from this server",
            DisconnectReason.NoNickAccepted => "Every nick was refused",
            _ => "AppleCat error",
        };
        what += Because(e.Detail);
        return e.RetryIn is { } wait ? $"{what.TrimEnd().TrimEnd('.')}. Trying again in {Duration(wait)}{(e.LeavesIPv6 ? ", over IPv4 if possible" : "")}" : what;
    }

    /// <summary>The server took the password without seeing it before, and wants to see it now.</summary>
    internal const string WantsPassword = "Not logged in: this server used to take your password without seeing it, and now wants the password itself. "
        + "Either the password is wrong, or something changed on the server, or it isn't the real one. If you trust it, type /network set sasl_method plain";

    /// <summary>The user chose never to send the password, and there is only NickServ, which would see it.</summary>
    internal const string OnlyTakesPassword = "Not logged in: this server only has logins that show it your password, and you chose not to send it. "
        + "To allow it, type /network set sasl_method automatic";

    /// <summary>The server refused the login that keeps the password from it.</summary>
    internal static string PasswordSent(LoginFellBackEvent e, bool canChoose) =>
        "The server refused the safer login, which doesn't show it your password, so AppleCat sent the password itself. Some older accounts need that"
        + (canChoose ? $". To never send it, type /network set sasl_method {(e.Refused == "SCRAM-SHA-512" ? "scram_sha512" : "scram_sha256")}" : "");

    private static bool NoSuchHost(string detail) =>
        detail.StartsWith("No such host", StringComparison.OrdinalIgnoreCase)
        || detail.StartsWith("Resource temporarily unavailable", StringComparison.OrdinalIgnoreCase)
        || detail.StartsWith("Name or service not known", StringComparison.OrdinalIgnoreCase)
        || detail.StartsWith("Temporary failure in name resolution", StringComparison.OrdinalIgnoreCase)
        || detail.StartsWith("nodename nor servname provided", StringComparison.OrdinalIgnoreCase);

    public static string LoginFailed(LoginFailedEvent e) => e.KnownMethod is not null ? WantsPassword : e.Failure switch
    {
        LoginFailure.NotOffered => "SASL login isn't available",
        LoginFailure.NoUsableMethod => "The server has no login of the kind that was chosen. If it has NickServ, choose that in the network's settings",
        LoginFailure.Unavailable => "The login service isn't answering",
        LoginFailure.NotSafe => "Not logged in: the password would be sent without encryption",
        LoginFailure.ServerNotProven => "Not logged in: the server couldn't prove that it knows the password, so it may not be the real one",
        _ => "The account or password was refused",
    }
    + Because(e.Detail);

    public static string Duration(TimeSpan time)
    {
        if (time.TotalSeconds < 90)
        {
            return Count(Math.Max(1, (int)Math.Round(time.TotalSeconds)), "second", "seconds");
        }

        if (time.TotalMinutes < 90)
        {
            return Count((int)Math.Round(time.TotalMinutes), "minute", "minutes");
        }

        return time.TotalHours < 48
            ? Count((int)Math.Round(time.TotalHours), "hour", "hours")
            : Count((int)Math.Round(time.TotalDays), "day", "days");
    }

    /// <summary>When something ends: the time, with the day when that isn't today.</summary>
    public static string Until(DateTimeOffset time, DateTimeOffset now) =>
        LocalTime(time, time.ToLocalTime().Date == now.ToLocalTime().Date ? "t" : "f");

    /// <summary>"on", "off" or "off until 14:30".</summary>
    public static string Muted(DateTimeOffset? until, DateTimeOffset now) =>
        until is not { } time ? "on" : time == DoNotDisturb.Always ? "off" : $"off until {Until(time, now)}";

    /// <summary>The words of a message, with the formatting of each part in words too.</summary>
    public static string DescribeFormatting(string text, SpeechFormatting how = SpeechFormatting.All)
    {
        ArgumentNullException.ThrowIfNull(text);
        return how == SpeechFormatting.None ? FormattedText.Strip(text) : DescribeFormatting(FormattedText.Parse(text), how, 0, text.Length);
    }

    private static string DescribeFormatting(ImmutableArray<TextSpan> parts, SpeechFormatting how, int skip, int left)
    {
        var words = new StringBuilder();
        var needsSpace = false;
        for (var i = 0; i < parts.Length && left > 0; i++)
        {
            var (text, style) = parts[i];
            // At the usual setting a change of color or weight needn't break up what is struck out.
            if (how == SpeechFormatting.StruckOut && style.Strikethrough && i + 1 < parts.Length && parts[i + 1].Style.Strikethrough)
            {
                var together = new StringBuilder(text);
                while (i + 1 < parts.Length && parts[i + 1].Style.Strikethrough)
                {
                    together.Append(parts[++i].Text);
                }

                text = together.ToString();
            }

            if (text.Length <= skip)
            {
                skip -= text.Length;
                continue;
            }

            var part = text.AsSpan(skip, Math.Min(text.Length - skip, left));
            skip = 0;
            left -= part.Length;
            if (needsSpace && char.IsLetterOrDigit(part[0]))
            {
                words.Append(' ');
            }

            var end = part.TrimEnd();
            words.Append(end);
            var before = words.Length;
            if (!end.IsEmpty)
            {
                if (how == SpeechFormatting.All)
                {
                    Describe(style);
                }
                else if (style.Strikethrough)
                {
                    words.Append(" struck out");
                }
            }

            needsSpace = before < words.Length && end.Length == part.Length;
            words.Append(part[end.Length..]);
        }

        return words.ToString();

        void Describe(TextStyle style)
        {
            if (style.Strikethrough) words.Append(" struck out");
            if (style.Bold) words.Append(" bold");
            if (style.Italic) words.Append(" italic");
            if (style.Underline) words.Append(" underlined");
            if (style.Monospace) words.Append(" monospace");
            if (style.Reversed) words.Append(" reversed");
            if (style.Foreground is { } color && color == style.Background)
            {
                words.Append(" hidden");
            }
            else
            {
                if (style.Foreground is { } ink) words.Append(" in ").Append(Name(ink));
                if (style.Background is { } paper) words.Append(" on ").Append(Name(paper));
            }
        }

        static string Name(TextColor color) => color.IsExact ? $"#{color.Value:X6}" : ColorNames.All[color.Value].ToLowerInvariant();
    }

    /// <summary>A line by itself: who wrote it for the title of a window, and what it says, what it answers, its reactions and when it came.</summary>
    public static (string Title, string Text) Viewed(ChatLine line) => Viewed(line, out _);

    /// <summary>The same, with each piece of the text and its style, in order.</summary>
    public static (string Title, string Text) Viewed(ChatLine line, out ImmutableArray<TextSpan> parts)
    {
        ArgumentNullException.ThrowIfNull(line);
        var spans = ImmutableArray.CreateBuilder<TextSpan>();
        void Plain(string text) => spans.Add(new(text, default));
        if (!line.Group.IsEmpty)
        {
            Plain(string.Join('\n', line.Group.Select(l => $"{LocalTime(l.Time, "t")} {FormattedText.Strip(l.OwnText)}")));
        }
        else if (!line.IsChat || line.IsDeleted)
        {
            Plain(line.IsSeparator || line.IsDeleted ? line.Listed : $"{line.PlainText}\n\n{Moment(line.Time)}");
        }
        else
        {
            spans.AddRange(FormattedText.Parse(line.ShownText));
            if (line.RepliesTo is { } first)
            {
                Plain($"\n\nReply to {first.Sender}: ");
                if (!first.IsDeleted)
                {
                    spans.AddRange(FormattedText.Parse(first.ShownText));
                }
            }

            if (line.Preview is { } preview)
            {
                Plain("\n\n" + Capital(preview.Spoken));
            }

            if (!line.Reactions.IsEmpty)
            {
                Plain("\n\nReactions: " + string.Join(", ", line.Reactions.Select(r => $"{r.Text} {And(r.Nicks)}")));
            }

            Plain("\n\n" + Moment(line.Time));
        }

        parts = spans.ToImmutable();
        var kind = line.Kind switch { LineKind.Notice => "Notice", LineKind.Action => "Action", _ => "Message" };
        var title = line.IsChat && !line.IsDeleted ? $"{kind} from {(line.IsOwn ? "you" : line.Sender)}" : "Message";
        return (title, string.Concat(parts.Select(p => p.Text)));
    }

    /// <summary>"at 18:30" for today, "tomorrow at 09:00", or the whole day and time.</summary>
    public static string Coming(DateTimeOffset time, DateTimeOffset now)
    {
        var days = (time.ToLocalTime().Date - now.ToLocalTime().Date).Days;
        return days is 0 or 1 ? $"{(days == 0 ? "" : "tomorrow ")}at {LocalTime(time, "t")}" : Moment(time);
    }

    public static string Moment(DateTimeOffset time) => LocalTime(time, "f");

    /// <summary>What the server knows about someone, a line for each thing.</summary>
    /// <summary>!12345cats is one of several channels !cats, on networks with such channels. The first five signs only tell them apart.</summary>
    private static string WithoutId(string channel)
    {
        var at = channel.IndexOf('!', StringComparison.Ordinal);
        return at >= 0 && channel.Length > at + 6 && channel[..at].All(c => !char.IsLetterOrDigit(c)) && channel[(at + 1)..(at + 6)].All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c))
            ? channel[..(at + 1)] + channel[(at + 6)..] : channel;
    }

    public static ImmutableArray<string> Whois(WhoisEvent e, DateTimeOffset now, bool hidesIds = false)
    {
        var lines = ImmutableArray.CreateBuilder<string>();
        var user = e.User;
        lines.Add($"Nick: {user.Nick}");
        if (!string.IsNullOrEmpty(user.RealName))
        {
            lines.Add($"Name: {Irc.Text.FormattedText.Strip(user.RealName)}");
        }

        lines.Add(string.IsNullOrEmpty(user.Account) ? "Not logged in to an account" : $"Account: {user.Account}");
        if (user.Host is not null)
        {
            lines.Add($"Address: {user.User}@{user.Host}");
        }

        if (!e.Channels.IsEmpty)
        {
            lines.Add($"Channels: {string.Join(", ", hidesIds ? e.Channels.Select(WithoutId) : e.Channels)}");
        }

        if (e.AwayReason is not null || user.IsAway)
        {
            var away = Away(user.Away, now);
            lines.Add($"{char.ToUpperInvariant(away[0])}{away[1..]}{Because(e.AwayReason ?? user.Away?.Reason ?? "")}");
        }

        if (e.Idle is { } idle)
        {
            lines.Add($"Idle for {Duration(idle)}");
        }

        if (e.SignedOn is { } since)
        {
            lines.Add($"Signed on {Moment(since)}");
        }

        if (e.Server is { } server)
        {
            lines.Add($"Server: {server}");
        }

        if (e.IsOperator)
        {
            lines.Add("IRC operator");
        }

        if (e.IsSecure)
        {
            lines.Add("Connection is encrypted");
        }

        lines.AddRange(e.Other);
        return lines.ToImmutable();
    }
}
