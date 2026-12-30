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
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using AppleCat.Irc.Text;

namespace AppleCat.Core;

/// <summary>A line of a text log that could be read.</summary>
/// <param name="Line">What it says, as the history keeps it.</param>
/// <param name="HasSeconds">Its time is known to the second, or only to the minute.</param>
/// <param name="Place">The network and buffer that it names itself, in a log that several share, or nothing.</param>
internal sealed record LogLine(StoredLine Line, bool HasSeconds, string Place)
{
    public bool IsEvent => Line.Kind > LineKind.Notice;
}

/// <summary>
/// Reads text logs line by line. What kind a log is shows from what is in it: a date and a time
/// before each line, or only a time where other lines say which day it is, and then who said what in
/// one of the usual shapes. Times are those of this computer, unless they say otherwise.
/// </summary>
/// <param name="day">The day it begins with, where something else than its lines says so, such as its name.</param>
/// <param name="year">The year it begins in, for days without one.</param>
/// <param name="networks">The networks that lines of a log that several share can name.</param>
internal sealed partial class LogReader(TimeZoneInfo zone, DateTime? day = null, int? year = null, IReadOnlyCollection<string>? networks = null)
{
    /// <summary>Where its times are from.</summary>
    private TimeZoneInfo _zone = zone;

    /// <summary>The newest time so far, on a clock on the wall.</summary>
    private DateTime? _last;
    private DateTimeOffset? _lastMoment;

    /// <summary>The clocks went back, and this is the hour after it.</summary>
    private bool _isSecondHour;

    /// <summary>The day of the lines that have only a time.</summary>
    private DateTime? _day = day;
    private int? _year = day?.Year ?? year;

    /// <summary>It says itself when a new day starts, so nothing has to be concluded from its times.</summary>
    private bool _tellsDays;

    /// <summary>Whose words continue when the next line has an empty first column.</summary>
    private SaidLine? _previous;

    /// <summary>Lines that make no sense here.</summary>
    public int LeftOut { get; private set; }

    /// <summary>Lines from before anything said which day it is.</summary>
    public int WithoutDay { get; private set; }

    /// <summary>Lines with a month and a day, while nothing said which year it is.</summary>
    public int WithoutYear { get; private set; }

    /// <summary>What a line says, or null when it says nothing for the history. Those have to come in order.</summary>
    public LogLine? Read(string text)
    {
        var previous = _previous;
        _previous = null;
        text = text.TrimEnd('\r', '\n').TrimStart('\uFEFF');
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var time = _dates.Time.Match(text);
        if (!time.Success && FormattedText.Strip(text) is var plain && plain != text)
        {
            // The time has a color of its own.
            (text, time) = (plain, _dates.Time.Match(plain));
        }

        var rest = time.Success ? time.Groups["rest"].Value : text;
        var gap = time.Groups["gap"].Value;
        var continues = gap.IndexOf('\t') != gap.LastIndexOf('\t');
        if (!continues && TakeDay(rest, time.Success))
        {
            return null;
        }

        if (!time.Success || Say(rest, continues, previous) is not { } said)
        {
            LeftOut++;
            return null;
        }

        if (MomentOf(time) is not { } moment)
        {
            return null;
        }

        _previous = said.Line.Sender.Length > 0 ? said : null;
        return new LogLine(said.Line with { Time = moment }, time.Groups["second"].Success || time.Groups["unix"].Success, said.Place);
    }

    // ---- When it was.

    /// <summary>Whether a line only says which day it is from here on, as when a log was opened.</summary>
    private bool TakeDay(string text, bool hasTime)
    {
        // An export of our own begins with when it was written, which says nothing about its lines.
        if (!hasTime && Exported().Match(text) is { Success: true } exported)
        {
            _zone = exported.Groups["utc"].Success ? TimeZoneInfo.Utc : _zone;
            return true;
        }

        // With a time before it, only a line that can't be someone's words.
        var ruled = Ruled().IsMatch(text);
        if (!ruled && (hasTime || Said().IsMatch(text)))
        {
            return false;
        }

        var plain = FormattedText.Strip(text);
        // A nick like day or log can follow the same sign as a day heading.
        if (ruled && EventSign().Match(plain) is { Success: true } sign && What().IsMatch(plain[sign.Length..]))
        {
            return false;
        }

        var word = DateWord().Match(plain);
        var found = _dates.Day.Match(plain);
        if (!found.Success || (!ruled && !word.Success && plain.Remove(found.Index, found.Length).Any(char.IsLetter))
            || DayOf(found.Groups["year"].Value, found.Groups["month"].Value, found.Groups["day"].Value) is not { } date)
        {
            if (!ruled && word is not { Success: true, Index: 0 })
            {
                return false;
            }

            // A day we can't read mustn't put the following lines on yesterday.
            (_day, _last, _lastMoment, _isSecondHour) = (null, null, null, false);
            WithoutDay++;
            return true;
        }

        var hour = TimeSpan.TryParse(found.Groups["hour"].Value, CultureInfo.InvariantCulture, out var at) ? at : TimeSpan.Zero;
        _tellsDays |= hour == TimeSpan.Zero && !OpenWord().IsMatch(text);
        (_day, _year, _last, _lastMoment, _isSecondHour) = (date, date.Year, date + hour, null, false);
        return true;
    }

    private DateTime? DayOf(string year, string month, string day)
    {
        var y = int.Parse(year, CultureInfo.InvariantCulture);
        var d = int.Parse(day, CultureInfo.InvariantCulture);
        var m = int.TryParse(month, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number
            : _dates.Month(month);
        return y is >= 1980 and < 9000 && m is >= 1 and <= 12 && d >= 1 && d <= DateTime.DaysInMonth(y, m) ? new DateTime(y, m, d) : null;
    }

    private DateTimeOffset? MomentOf(Match time)
    {
        string Of(string name) => time.Groups[name].Value;
        if (Of("unix") is { Length: > 0 } unix)
        {
            return DateTimeOffset.UnixEpoch.AddSeconds(double.Parse(unix, CultureInfo.InvariantCulture));
        }

        var hours = int.Parse(Of("hour"), CultureInfo.InvariantCulture);
        if (Of("half") is { Length: > 0 } half)
        {
            hours = (hours % 12) + (half[0] is 'P' or 'p' ? 12 : 0);
        }

        var hour = new TimeSpan(0, hours, int.Parse(Of("minute"), CultureInfo.InvariantCulture),
            Of("second") is { Length: > 0 } second ? int.Parse(second, CultureInfo.InvariantCulture) : 0,
            Of("part") is { Length: > 0 } part ? int.Parse(part.PadRight(3, '0')[..3], CultureInfo.InvariantCulture) : 0);
        DateTime at;
        if (Of("year").Length > 0)
        {
            if (DayOf(Of("year"), Of("month"), Of("day")) is not { } date)
            {
                LeftOut++;
                return null;
            }

            at = date + hour;
            if (Of("zone") is { Length: > 0 } offset)
            {
                var from = offset is "Z" or "z" ? TimeSpan.Zero : TimeSpan.ParseExact(offset[1..].Replace(":", "", StringComparison.Ordinal), "hhmm", CultureInfo.InvariantCulture) * (offset[0] == '-' ? -1 : 1);
                return new DateTimeOffset(DateTime.SpecifyKind(at - from, DateTimeKind.Utc));
            }
        }
        else if (Of("month").Length > 0)
        {
            if (_year is not { } its)
            {
                WithoutYear++;
                return null;
            }

            // After December comes January, of the next year. A line that is only out of place isn't so far back.
            var years = DayOf(Number(its), Of("month"), Of("day")) is { } same && !(same + hour < _last?.AddDays(-7)) ? its : _last is null ? its : its + 1;
            if (DayOf(Number(years), Of("month"), Of("day")) is not { } date)
            {
                LeftOut++;
                return null;
            }

            (at, _year) = (date + hour, years);
        }
        else
        {
            if (_day is not { } its)
            {
                WithoutDay++;
                return null;
            }

            at = its + hour;
            if (!_tellsDays && at < _last && !IsLate(at, _last.Value))
            {
                // It got earlier, so midnight went by.
                at = at.AddDays(1);
                _day = its.AddDays(1);
            }
        }

        var moment = TypedTime.First(at, _zone);
        _isSecondHour = _zone.IsAmbiguousTime(at) && (_isSecondHour || moment < _lastMoment?.AddMinutes(-2));
        if (_isSecondHour)
        {
            // The clocks went back, and the same hour comes a second time.
            moment = new DateTimeOffset(at, _zone.GetAmbiguousTimeOffsets(at).Min());
        }

        (_last, _lastMoment) = (at > _last || _last is null ? at : _last, moment);
        return moment;
    }

    /// <summary>It is earlier because the clocks went back, or because lines that came together were written out of order.</summary>
    private bool IsLate(DateTime at, DateTime last) => last - at <= (_zone.IsAmbiguousTime(at) ? TimeSpan.FromHours(1) : TimeSpan.FromMinutes(5));

    private static string Number(int year) => year.ToString(CultureInfo.InvariantCulture);

    // ---- What was said.

    private readonly record struct SaidLine(StoredLine Line, string Place = "");

    private SaidLine? Say(string text, bool continues, SaidLine? previous)
    {
        if (continues)
        {
            return previous is { } before ? new(before.Line with { Text = text }, before.Place) : null;
        }

        if (Speech(text) is { } said)
        {
            return new(said);
        }

        if (text.IndexOf('\t') is > 0 and var tab && Column(FormattedText.Strip(text[..tab]).Trim(), text[(tab + 1)..]) is { } column)
        {
            return new(column);
        }

        // Several buffers in one log. Each line then says where it is from.
        return Shared().Match(text) is { Success: true } shared && IsPlace(shared.Groups["place"].Value) && Speech(shared.Groups["rest"].Value) is { } there
            ? new(there, shared.Groups["place"].Value) : null;
    }

    private bool IsPlace(string text) => text[0] is '#' or '&'
        || networks?.Any(n => text.StartsWith(n, StringComparison.OrdinalIgnoreCase) && (text.Length == n.Length || text[n.Length] == '/')) == true;

    /// <summary>A nick and the text after a tab, where the nick can stand by itself.</summary>
    private static StoredLine? Column(string who, string text)
    {
        who = who is ['<', .., '>'] ? who[1..^1] : who;
        return Nick().Match(who) is { Success: true } nick ? new(default, LineKind.Message, nick.Groups["nick"].Value, text) : null;
    }

    private StoredLine? Speech(string text)
    {
        var said = SpeechAsItIs(text);

        // A nick in color, or the signs around it.
        return (said is null || said.Sender != FormattedText.Strip(said.Sender)) && FormattedText.Strip(text) is var plain && plain != text ? SpeechAsItIs(plain) : said;
    }

    private StoredLine? SpeechAsItIs(string text)
    {
        if (Message().Match(text) is { Success: true } message)
        {
            return new(default, LineKind.Message, message.Groups["nick"].Value, message.Groups["text"].Value, RelayedBy: message.Groups["via"].Value);
        }

        if (text is ['*', ' ' or '\t', ..])
        {
            var rest = text[2..];
            if (Information().Match(rest) is { Success: true } info && (!info.Groups["date"].Success || _dates.Day.Match(info.Groups["date"].Value).Length == info.Groups["date"].Length))
            {
                return new(default, LineKind.Info, "", rest, Level: Levels.Crap);
            }

            return Happened().IsMatch(rest) ? Event(rest)
                : Action().Match(text) is { Success: true } action ? new(default, LineKind.Action, action.Groups["nick"].Value, action.Groups["text"].Value) : null;
        }

        if (Notice().Match(text) is { Success: true } notice)
        {
            return new(default, LineKind.Notice, notice.Groups["nick"].Value, notice.Groups["text"].Value);
        }

        return EventSign().Match(text) is { Success: true } sign ? Event(text[sign.Length..]) : Happened().IsMatch(text) ? Event(text) : null;
    }

    /// <summary>Someone came or went, or something changed. What it is about shows from the first word for one of these.</summary>
    private static StoredLine? Event(string text)
    {
        var plain = FormattedText.Strip(text).Trim();
        var (kind, level) = What().Match(plain) is not { Success: true } what ? (LineKind.Info, Levels.Crap) : what.Groups.Values.First(g => g.Success && g.Name != "0").Name switch
        {
            "join" => (LineKind.Traffic, Levels.Joins),
            "part" => (LineKind.Traffic, Levels.Parts),
            "quit" => (LineKind.Traffic, Levels.Quits),
            "kick" => (LineKind.Traffic, Levels.Kicks),
            "nick" => (LineKind.Traffic, Levels.Nicks),
            "topic" => (LineKind.Channel, Levels.Topics),
            _ => (LineKind.Channel, Levels.Modes),
        };
        return plain.Length == 0 ? null : new(default, kind, "", text.Trim(), Level: level);
    }

    // Keep the patterns with the names they recognize. A log can have been written on another computer.
    private static readonly ConditionalWeakTable<CultureInfo, Dates> Calendars = [];

    private readonly Dates _dates = Calendars.GetValue(CultureInfo.CurrentCulture, static culture => new Dates(culture));

    private sealed class Dates
    {
        private readonly Dictionary<string, int> _months = new(StringComparer.OrdinalIgnoreCase) { ["Sept"] = 9, ["Mär"] = 3 };

        public Dates(CultureInfo here)
        {
            foreach (var language in new[] { "en", "de", "fr", "es", "it", "pt", "nl", "sv", "pl", "ru", "tr", "fi" })
            {
                Add(CultureInfo.GetCultureInfo(language).DateTimeFormat, false);
            }

            Add(here.DateTimeFormat, true);
            var names = @"(?:" + string.Join('|', _months.Where(p => p.Value > 0).Select(p => Regex.Escape(p.Key))) + @")\.?";
            Time = TimeWith(names);
            Day = DayWith(names);
        }

        public Regex Time { get; }

        public Regex Day { get; }

        public int Month(string name) => _months.GetValueOrDefault(name.TrimEnd('.'));

        private void Add(DateTimeFormatInfo format, bool local)
        {
            foreach (var forms in new[] { format.MonthNames, format.AbbreviatedMonthNames, format.MonthGenitiveNames, format.AbbreviatedMonthGenitiveNames })
            {
                for (var i = 0; i < 12; i++)
                {
                    var name = forms[i].TrimEnd('.');
                    if (name.Length > 0)
                    {
                        // A name for two months only counts in the language of this computer.
                        _months[name] = local || !_months.TryGetValue(name, out var other) || other == i + 1 ? i + 1 : 0;
                    }
                }
            }
        }
    }

    /// <summary>The time before a line, alone or in brackets.</summary>
    private static Regex TimeWith(string months) => new(@"^(?<open>\[)?(?:"
        + @"(?:(?<year>[0-9]{4})[-/.](?<month>[0-9][0-9])[-/.](?<day>[0-9][0-9])[T _]+|(?<month>" + months + @")\s+(?<day>[0-9]{1,2})\s+)?"
        + @"(?<hour>[01]?[0-9]|2[0-3]):(?<minute>[0-5][0-9])(?::(?<second>[0-5][0-9])(?:[.,](?<part>[0-9]{1,7}))?)?(?:\s?(?<half>[AP]M)\b)?(?:\s?(?<zone>[Zz]|[+-][01][0-9]:?[0-5][0-9]))?"
        + @"|(?<unix>[0-9]{9,10}(?:\.[0-9]{1,6})?))(?(open)\])(?<gap>\s+)(?<rest>\S.*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);

    /// <summary>A whole date somewhere in a line, with an hour or without.</summary>
    private static Regex DayWith(string months) => new(@"(?<!\w)(?:(?:Mon|Tue|Wed|Thu|Fri|Sat|Sun)[a-z]*,?\s+)?(?:"
        + @"(?<month>" + months + @")\s+(?<day>[0-9]{1,2}),?\s+(?:(?<hour>[0-9][0-9]:[0-9][0-9](?::[0-9][0-9])?)\s+)?(?:[A-Z]{3,5}\s+)?(?<year>[0-9]{4})"
        + @"|(?<day>[0-9]{1,2})\s+(?<month>" + months + @")\s+(?<year>[0-9]{4})(?:\s+(?<hour>[0-9][0-9]:[0-9][0-9](?::[0-9][0-9])?))?"
        + @"|(?<year>[0-9]{4})-(?<month>[0-9][0-9])-(?<day>[0-9][0-9])(?:[T ](?<hour>[0-9][0-9]:[0-9][0-9](?::[0-9][0-9])?))?)(?![0-9])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    [GeneratedRegex(@"^--- .+, exported [0-9-]{10} [0-9:]{5}(?<utc>, times in UTC)?$", RegexOptions.CultureInvariant)]
    private static partial Regex Exported();

    [GeneratedRegex(@"\b(?:log|logs|logging|logfile|session|day|date)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DateWord();

    [GeneratedRegex(@"\b(?:open|start|begin|clos|end|stop)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OpenWord();

    /// <summary>A line of the log itself, with signs that nobody's words begin with.</summary>
    [GeneratedRegex(@"^(?:-{3,}|\*{3,}|={3,}|-!-)\s*(?:day|date|new day|log|logging|session|begin|end)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Ruled();

    [GeneratedRegex(@"^(?:<[^\s>]|\*\s|-[^\s-]\S*-\s)", RegexOptions.CultureInvariant)]
    private static partial Regex Said();

    /// <summary>A sign for the status can be before the nick.</summary>
    [GeneratedRegex(@"^<\s*[~&@%+]*(?:(?<nick>[^<>]+?) via (?<via>[^\s<>]+)|(?<nick>[^\s<>]+))\s*>(?:\s(?<text>.*))?$", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex Message();

    [GeneratedRegex(@"^\*\s+[~&@%+]*(?<nick>[^\s*]\S*)(?:\s(?<text>.*))?$", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex Action();

    /// <summary>The address of whoever sent it can be behind the nick, or the channel that it was for.</summary>
    [GeneratedRegex(@"^-[~&@%+]*(?<nick>[^\s(:!-][^\s(:!]*)(?:[(:!]\S*)?-\s(?<text>.*)$", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex Notice();

    [GeneratedRegex(@"^[~&@%+]*(?<nick>[^\s<>~&@%+]\S*)$", RegexOptions.CultureInvariant)]
    private static partial Regex Nick();

    [GeneratedRegex(@"^(?:-!-|\*{2,}|-->|<--|--|->|<-|=!=)\s+", RegexOptions.CultureInvariant)]
    private static partial Regex EventSign();

    [GeneratedRegex(@"^(?<place>[^\t<>]{1,120}?) (?<rest>(?:<[^<>]{1,100}>|\*\s\S|-[^\s-]\S*-\s|-!-\s).*)$", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex Shared();

    [GeneratedRegex(@"^(?:Now talking in [#&]\S+|Topic is '.*'|Set by \S+ on (?<date>.+)|Disconnected|(?:Rejoined|Attempting to rejoin) channel [#&]\S+)$", RegexOptions.CultureInvariant)]
    private static partial Regex Information();

    /// <summary>What programs write about someone who comes or goes, where the line begins as an action does, or with nothing.</summary>
    [GeneratedRegex(@"^(?:(?:Joins|Parts|Quits): \S|\S+ \(\S+@\S+\) Quit \(|(?:\S+ \(\S+@\S+\) |\S+ )(?:has )?(?:joined|left|quit)(?:$|:? \(|\s[#&]\S*(?:$| \())|\S+ (?:is now known as \S+$|sets mode: |changes topic to |was kicked (?:by|from) ))", RegexOptions.CultureInvariant)]
    private static partial Regex Happened();

    /// <summary>The first word that says what happened. One after it can be in a reason, and one before it is a nick.</summary>
    [GeneratedRegex(@"^(?:(?<join>joins?: )|(?<part>parts?: )|(?<quit>quits?: )|(?<topic>topic (?:for|is|set) )|(?<mode>\w*mode[/ ][#&+]))"
        + @"|(?<= )(?:(?<join>joined)|(?<part>parted|left)|(?<quit>quit|signoff)|(?<kick>kicked)|(?<nick>(?:is|are) now)|(?<topic>topic)|(?<mode>modes?|voice|op|halfop|operator|ban|banned))(?=[ :]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex What();
}
