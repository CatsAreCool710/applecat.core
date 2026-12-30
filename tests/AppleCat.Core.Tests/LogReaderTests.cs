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
using System.Text;

namespace AppleCat.Core.Tests;

/// <summary>Reading text logs of many shapes. All of them are made up here.</summary>
public sealed class LogReaderTests
{
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    private static List<LogLine> Read(LogReader reader, string log) => [.. log.ReplaceLineEndings("\n").Split('\n').Select(reader.Read).OfType<LogLine>()];

    private static List<LogLine> Read(string log, DateTime? day = null, int? year = null) => Read(new LogReader(Berlin, day, year, ["Example", "Other net"]), log);

    private static string Time(LogLine line, string format = "yyyy-MM-dd HH:mm:ss") => TimeZoneInfo.ConvertTime(line.Line.Time, Berlin).ToString(format, CultureInfo.InvariantCulture);

    [Theory]
    [InlineData("[2026-12-28 14:05:09] <ann> hi", "2026-12-28 14:05:09", true)]
    [InlineData("2026-12-28 14:05:09 <ann> hi", "2026-12-28 14:05:09", true)]
    [InlineData("2026-12-28 14:05 <ann> hi", "2026-12-28 14:05:00", false)]
    [InlineData("2026/12/28 14:05:09 <ann> hi", "2026-12-28 14:05:09", true)]
    [InlineData("2026-12-28T14:05:09 <ann> hi", "2026-12-28 14:05:09", true)]
    [InlineData("2026-12-28T13:05:09Z <ann> hi", "2026-12-28 14:05:09", true)]
    [InlineData("[2026-12-28T13:05:09.250Z] <ann> hi", "2026-12-28 14:05:09", true)]
    [InlineData("2026-12-28T08:05:09-05:00 <ann> hi", "2026-12-28 14:05:09", true)]
    [InlineData("2026-12-28 15:05:09 +0200 <ann> hi", "2026-12-28 14:05:09", true)]
    [InlineData("Dec 28 14:05:09 <ann> hi", "2026-12-28 14:05:09", true)]
    [InlineData("[Dec 28 14:05] <ann> hi", "2026-12-28 14:05:00", false)]
    [InlineData("[14:05] <ann> hi", "2026-12-24 14:05:00", false)]
    [InlineData("14:05 <ann> hi", "2026-12-24 14:05:00", false)]
    [InlineData("14:05:09 <ann> hi", "2026-12-24 14:05:09", true)]
    [InlineData("2:05 PM <ann> hi", "2026-12-24 14:05:00", false)]
    [InlineData("12:05 am <ann> hi", "2026-12-24 00:05:00", false)]
    [InlineData("[14:05:09]\t<ann> hi", "2026-12-24 14:05:09", true)]
    [InlineData("1798463109 <ann> hi", "2026-12-28 14:05:09", true)]
    [InlineData("[1798463109] <ann> hi", "2026-12-28 14:05:09", true)]
    [InlineData("\u000314[14:05:09]\u000F <ann> hi", "2026-12-24 14:05:09", true)]
    [InlineData("2026-12-28 14:05:09\tann\thi", "2026-12-28 14:05:09", true)]
    public void Times_are_read_in_many_shapes(string text, string wanted, bool hasSeconds)
    {
        var line = Assert.Single(Read(text, new DateTime(2026, 12, 24)));
        Assert.Equal((wanted, hasSeconds), (Time(line), line.HasSeconds));
        Assert.Equal((LineKind.Message, "ann", "hi"), (line.Line.Kind, line.Line.Sender, line.Line.Text));
    }

    [Theory]
    [InlineData("<ann> hi  there ", LineKind.Message, "ann", "hi  there ")]
    [InlineData("<@ann> hi", LineKind.Message, "ann", "hi")]
    [InlineData("< ann> hi", LineKind.Message, "ann", "hi")]
    [InlineData("<+ann> <bob> hi", LineKind.Message, "ann", "<bob> hi")]
    [InlineData("<ann> 14:06 <bob> hi", LineKind.Message, "ann", "14:06 <bob> hi")]
    [InlineData("<ann>", LineKind.Message, "ann", "")]
    [InlineData("<\u000304ann\u0003> \u0002hi\u0002", LineKind.Message, "ann", "hi")]
    [InlineData("<ann> \u0002hi\u0002", LineKind.Message, "ann", "\u0002hi\u0002")]
    [InlineData("<[x]^_`{|}-> hi", LineKind.Message, "[x]^_`{|}-", "hi")]
    [InlineData("* ann waves", LineKind.Action, "ann", "waves")]
    [InlineData("* @ann waves", LineKind.Action, "ann", "waves")]
    [InlineData("* ann has joined in the fun", LineKind.Action, "ann", "has joined in the fun")]
    [InlineData("* ann left the cat outside", LineKind.Action, "ann", "left the cat outside")]
    [InlineData("-ann- a notice", LineKind.Notice, "ann", "a notice")]
    [InlineData("-ann(a@example.org)- a notice", LineKind.Notice, "ann", "a notice")]
    [InlineData("-ann:#cats- a notice", LineKind.Notice, "ann", "a notice")]
    [InlineData("-irc.example.org- a notice", LineKind.Notice, "irc.example.org", "a notice")]
    public void What_was_said_is_read(string text, object kind, string sender, string said)
    {
        var line = Assert.Single(Read("2026-12-28 14:05:09 " + text)).Line;
        Assert.Equal(((LineKind)kind, sender, said), (line.Kind, line.Sender, line.Text));
    }

    [Theory]
    [InlineData("*** Joins: ann (a@example.org)", Levels.Joins)]
    [InlineData("* Joins: ann (a@example.org)", Levels.Joins)]
    [InlineData("* ann (a@example.org) has joined #cats", Levels.Joins)]
    [InlineData("-!- ann [a@example.org] has joined #cats", Levels.Joins)]
    [InlineData("-->\tann (a@example.org) has joined #cats", Levels.Joins)]
    [InlineData("--> ann has joined #cats", Levels.Joins)]
    [InlineData("-!- ann (a@example.org) joined", Levels.Joins)]
    [InlineData("*** Parts: ann (a@example.org) (I quit)", Levels.Parts)]
    [InlineData("* ann has left #cats (joined another)", Levels.Parts)]
    [InlineData("<-- ann has quit (nick collision)", Levels.Quits)]
    [InlineData("* Quits: ann (a@example.org) (left)", Levels.Quits)]
    [InlineData("*** bob was kicked by ann (left the topic)", Levels.Kicks)]
    [InlineData("-!- bob was kicked from #cats by ann [no]", Levels.Kicks)]
    [InlineData("* ann is now known as topic", Levels.Nicks)]
    [InlineData("-!- ann is now bob", Levels.Nicks)]
    [InlineData("*** ann changes topic to 'who quit?'", Levels.Topics)]
    [InlineData("-!- Topic for #cats: who joined", Levels.Topics)]
    [InlineData("*** ann sets mode: +o bob", Levels.Modes)]
    [InlineData("-!- mode/#cats [+o bob] by ann", Levels.Modes)]
    [InlineData("-- something else happened", Levels.Crap)]
    public void Events_are_told_apart(string text, Levels wanted)
    {
        var line = Assert.Single(Read("2026-12-28 14:05:09 " + text));
        Assert.True(line.IsEvent);
        Assert.Equal((wanted, ""), (line.Line.Level, line.Line.Sender));
        Assert.DoesNotContain("***", line.Line.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Dec 01 20:00:", " ")]
    [InlineData("2026-12-01 20:00:", "\t")]
    public void A_tab_can_come_after_a_sign_or_a_nick(string stamp, string gap)
    {
        var reader = new LogReader(Berlin);
        var lines = Read(reader, "--- Day changed Tue Dec 01 2026\n"
            + $"{stamp}01{gap}-->\tann (a@example.org) has joined #cats\n"
            + $"{stamp}02{gap} ann\thello\n"
            + $"{stamp}03\t\tand one more line\n"
            + $"{stamp}04{gap}-ann-\ta notice\n"
            + $"{stamp}05{gap} *\tann waves\n"
            + $"{stamp}06{gap}<--\tann has left #cats\n"
            + $"{stamp}07{gap}*\tbob has quit (gone)\n");
        Assert.Equal(0, reader.LeftOut);
        Assert.Equal([Levels.Joins, Levels.Parts, Levels.Quits], lines.Where(l => l.IsEvent).Select(l => l.Line.Level));
        Assert.Equal(
            [(LineKind.Message, "hello"), (LineKind.Message, "and one more line"), (LineKind.Notice, "a notice"), (LineKind.Action, "waves")],
            lines.Where(l => !l.IsEvent).Select(l => (l.Line.Kind, l.Line.Text)));
        Assert.All(lines.Where(l => !l.IsEvent), l => Assert.Equal("ann", l.Line.Sender));
        Assert.Equal("2026-12-01 20:00:03", Time(lines[2]));
    }

    [Fact]
    public void A_continuation_belongs_only_to_the_previous_speaker()
    {
        var reader = new LogReader(Berlin, new DateTime(2026, 12, 1));
        var lines = Read(reader, "20:00\t\tno one\n20:01 #cats *\tann waves\n20:02\t\tand smiles\n20:03\t\t--- Day changed 2028-02-03\n"
            + "20:04 <--\tann has left #cats\n20:05\t\tno one now\n20:06 <bob> a tab\tin a message");
        Assert.Equal(2, reader.LeftOut);
        Assert.Equal(["waves", "and smiles", "--- Day changed 2028-02-03", "ann has left #cats", "a tab\tin a message"], lines.Select(l => l.Line.Text));
        Assert.All(lines.Take(3), l => Assert.Equal(("#cats", LineKind.Action, "ann"), (l.Place, l.Line.Kind, l.Line.Sender)));
    }

    [Theory]
    [InlineData("bob (b@example.org) Quit (Ping timeout)", Levels.Quits)]
    [InlineData("Now talking in #cats", Levels.Crap)]
    [InlineData("Topic is 'Cats and dogs'", Levels.Crap)]
    [InlineData("Set by ann on Tue Dec 01 20:00:00 2026", Levels.Crap)]
    [InlineData("Disconnected", Levels.Crap)]
    [InlineData("Rejoined channel #cats", Levels.Crap)]
    [InlineData("Attempting to rejoin channel #cats", Levels.Crap)]
    public void A_program_can_also_write_a_star_before_its_own_lines(string text, Levels level)
    {
        var line = Assert.Single(Read("2026-12-01 20:00:00 * " + text)).Line;
        Assert.Equal((level == Levels.Quits ? LineKind.Traffic : LineKind.Info, level, "", text), (line.Kind, line.Level, line.Sender, line.Text));
    }

    [Theory]
    [InlineData("Now is happy")]
    [InlineData("bob quit smoking")]
    [InlineData("bob Quit (smoking)")]
    [InlineData("Topic is asking")]
    [InlineData("Set by ann on a shelf")]
    [InlineData("Set by ann on a shelf on Dec 01 2026")]
    [InlineData("Disconnected for a minute")]
    [InlineData("Rejoined channel one")]
    [InlineData("Attempting to rejoin channel one")]
    public void Similar_actions_still_belong_to_the_speaker(string text)
    {
        var line = Assert.Single(Read("2026-12-01 20:00:00 * " + text)).Line;
        Assert.Equal((LineKind.Action, text), (line.Kind, line.Sender + " " + line.Text));
    }

    [Fact]
    public void What_our_own_logs_have_reads_back()
    {
        var time = new DateTimeOffset(2026, 12, 28, 13, 5, 9, TimeSpan.Zero);
        StoredLine[] all =
        [
            new(time, LineKind.Message, "ann", "hi <bob> - * x"), new(time, LineKind.Action, "ann", "waves"), new(time, LineKind.Notice, "ann", "hm"),
            new(time, LineKind.Message, "ann", "for ops", OnlyFor: "@"), new(time, LineKind.Message, "ann k", "from elsewhere", RelayedBy: "bridge"),
            new(time, LineKind.Traffic, "", "ann (a@example.org) joined"), new(time, LineKind.Channel, "", "ann set the topic to: x"),
        ];
        foreach (var line in all)
        {
            var text = TextLog.Write(line).Replace(line.Time.ToLocalTime().ToString(LogStyle.UsualTime, CultureInfo.InvariantCulture), "2026-12-28 14:05:09", StringComparison.Ordinal);
            var read = Assert.Single(Read(text));
            Assert.Equal((line.Kind, line.Sender, line.Text, line.RelayedBy, time), (read.Line.Kind, read.Line.Sender, read.Line.Text, read.Line.RelayedBy, read.Line.Time));
            Assert.Equal(ChatApp.LogKey(line), ChatApp.LogKey(read.Line));
        }
    }

    [Fact]
    public void A_log_of_several_buffers_says_where_each_line_is_from()
    {
        var lines = Read("""
            2026-12-28 14:05:09 Example/#cats <ann> one
            2026-12-28 14:05:10 #dogs * bob waves
            2026-12-28 14:05:11 Other net/ann <ann> three
            2026-12-28 14:05:12 a sentence with <ann> in it
            """);
        Assert.Equal(["Example/#cats", "#dogs", "Other net/ann"], lines.Select(l => l.Place));
    }

    [Theory]
    [InlineData("Session Start: Thu Dec 24 23:58:00 2026")]
    [InlineData("**** BEGIN LOGGING AT Thu Dec 24 23:58:00 2026")]
    [InlineData("--- Log opened Thu Dec 24 23:58:00 2026")]
    [InlineData("--- Day changed Thu Dec 24 2026")]
    [InlineData("-!- Day changed Thu Dec 24 2026")]
    [InlineData("--- 2026-12-24 ---")]
    [InlineData("[23:58] --- Log opened 24 December 2026")]
    [InlineData("Logging started on December 24, 2026")]
    public void Midnight_goes_by_where_lines_have_only_a_time(string opening)
    {
        var reader = new LogReader(Berlin);
        var lines = Read(reader, opening + "\n[23:58] <ann> one\n[23:59] <ann> two\n[23:58] <bob> written late\n");
        Assert.All(lines, l => Assert.Equal("2026-12-24", Time(l, "yyyy-MM-dd")));
        Assert.Equal(3, lines.Count);
        Assert.Equal(0, reader.LeftOut);
    }

    [Fact]
    public void A_new_day_is_concluded_only_when_the_log_does_not_say_it()
    {
        var open = Read("--- Log opened Thu Dec 31 23:50:00 2026\n23:59 <ann> old\n00:01 <ann> new\n12:00 <ann> noon\n11:00 <ann> next\n");
        Assert.Equal(["2026-12-31 23:59", "2027-01-01 00:01", "2027-01-01 12:00", "2027-01-02 11:00"], open.Select(l => Time(l, "yyyy-MM-dd HH:mm")));
        var told = Read("--- Day changed Thu Dec 31 2026\n23:59 <ann> old\n--- Day changed Fri Jan 01 2027\n00:01 <ann> new\n00:00 <ann> late\n");
        Assert.Equal(["2026-12-31 23:59", "2027-01-01 00:01", "2027-01-01 00:00"], told.Select(l => Time(l, "yyyy-MM-dd HH:mm")));
        var both = Read("--- Log opened Thu Dec 31 23:50:00 2026\n23:59 <ann> old\n--- Day changed Fri Jan 01 2027\n00:01 <ann> new\n");
        Assert.Equal(["2026-12-31", "2027-01-01"], both.Select(l => Time(l, "yyyy-MM-dd")));

        // Someone's words can have a date, and don't change the day.
        var said = Read("--- Log opened Thu Dec 31 23:50:00 2026\n23:59 <ann> the log of Jan 02 2020\n23:59 * ann opened the log of 2020-01-02\n23:59 <ann> x\n");
        Assert.All(said, l => Assert.Equal("2026-12-31", Time(l, "yyyy-MM-dd")));
        Assert.Equal(3, said.Count);
    }

    [Theory]
    [InlineData("--- #log on Example, exported 2026-12-28 14:00", "2019-05-01 12:00")]
    [InlineData("--- #log on Example, exported 2026-12-28 14:00, times in UTC", "2019-05-01 14:00")]
    public void The_beginning_of_an_export_says_nothing_about_its_day(string opening, string wanted)
    {
        Assert.Empty(Read(opening + "\n12:00 <ann> a\n"));
        Assert.Equal([wanted], Read(opening + "\n--- Day changed Wed May 01 2019\n12:00 <ann> a\n").Select(l => Time(l, "yyyy-MM-dd HH:mm")));
    }

    [Fact]
    public void A_missing_day_or_year_is_counted()
    {
        var reader = new LogReader(Berlin);
        Assert.Empty(Read(reader, "[12:00] <ann> a\nDec 24 12:00:00 <ann> b\n"));
        Assert.Equal((1, 1, 0), (reader.WithoutDay, reader.WithoutYear, reader.LeftOut));
    }

    [Theory]
    [InlineData("-!- day has joined #cats", Levels.Joins)]
    [InlineData("-!- log has quit (away)", Levels.Quits)]
    [InlineData("-!- Day [d@example.org] has left #cats", Levels.Parts)]
    [InlineData("*** session has quit (back on 2027-01-01)", Levels.Quits)]
    public void A_nick_that_sounds_like_a_date_does_not_change_the_day(string text, Levels level)
    {
        var lines = Read($"--- Day changed 2026-12-01\n20:00 {text}\n20:01 <ann> hello");
        Assert.Equal(2, lines.Count);
        Assert.Equal(level, lines[0].Line.Level);
        Assert.Equal("2026-12-01 20:01:00", Time(lines[1]));
    }

    [Fact]
    public void German_months_in_dates_and_in_day_lines_agree()
    {
        var reader = new LogReader(Berlin);
        var lines = Read(reader, """
            --- Day changed Sa Nov 28 2026
            20:00 <ann> one
            --- Day changed Di Dez 01 2026
            20:01 <ann> two
            Dez 31 20:02 <ann> three
            Jan 01 20:03 <ann> four
            Mär 02 20:04 <ann> five
            Mai 03 20:05 <ann> six
            Okt 04 20:06 <ann> seven
            --- Day changed 1 Dezember 2027
            20:07 <ann> eight
            """);
        Assert.Equal(["2026-11-28", "2026-12-01", "2026-12-31", "2027-01-01", "2027-03-02", "2027-05-03", "2027-10-04", "2027-12-01"],
            lines.Select(l => Time(l, "yyyy-MM-dd")));
        Assert.Equal((0, 0, 0), (reader.LeftOut, reader.WithoutDay, reader.WithoutYear));
    }

    [Theory]
    [InlineData("févr.", 2)]
    [InlineData("agosto", 8)]
    [InlineData("gennaio", 1)]
    [InlineData("outubro", 10)]
    [InlineData("maart", 3)]
    [InlineData("januari", 1)]
    [InlineData("październik", 10)]
    [InlineData("июля", 7)]
    [InlineData("Şubat", 2)]
    [InlineData("joulukuu", 12)]
    [InlineData("Sept", 9)]
    public void Month_names_can_be_short_or_long(string month, int number)
    {
        var lines = Read($"--- Day changed 1 {month} 2026\n20:00 <ann> one\n{month} 02 20:00 <ann> two");
        Assert.Equal([number, number], lines.Select(l => l.Line.Time.Month));
    }

    [Fact]
    public void A_month_with_two_meanings_is_read_in_this_computers_language()
    {
        // In Polish "lip" means July and in Croatian it means June.
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("hr-HR");
            Assert.Equal(6, Assert.Single(Read("lip 01 20:00 <ann> hi", year: 2026)).Line.Time.Month);
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("pl-PL");
            Assert.Equal(7, Assert.Single(Read("lip 01 20:00 <ann> hi", year: 2026)).Line.Time.Month);
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Theory]
    [InlineData("--- Day changed Xx Xyz 01 2026")]
    [InlineData("-!- Day changed Xx Xyz 01 2026")]
    [InlineData("--- Day changed Xx XyzJan 01 2026")]
    [InlineData("[00:00] --- Day changed Xx Xyz 01 2026")]
    [InlineData("Session Start: Xx Xyz 01 2026")]
    [InlineData("--- Day changed 2026-11-31")]
    public void An_unknown_day_does_not_put_lines_on_the_last_known_day(string heading)
    {
        var reader = new LogReader(Berlin);
        var lines = Read(reader, $"--- Day changed 2026-11-28\n20:00 <ann> one\n{heading}\n20:01 <ann> two\n20:02 <ann> three\n--- Day changed 2026-12-02\n20:03 <ann> four");
        Assert.Equal(["2026-11-28", "2026-12-02"], lines.Select(l => Time(l, "yyyy-MM-dd")));
        Assert.Equal((3, 0), (reader.WithoutDay, reader.LeftOut));
    }

    [Theory]
    [InlineData("2026-10-25 02:30:00 <ann> one\n2026-10-25 02:01:00 <ann> two")]
    [InlineData("--- Day changed 2026-10-24\n23:00 <ann> earlier\n--- Day changed 2026-10-25\n02:30 <ann> one\n02:01 <ann> two")]
    public void The_first_line_can_come_in_the_hour_that_comes_twice(string text)
    {
        var lines = Read(text);
        Assert.Equal(TimeSpan.FromMinutes(31), lines[^1].Line.Time - lines[^2].Line.Time);
        Assert.Equal(["2026-10-25 02:30:00", "2026-10-25 02:01:00"], lines.TakeLast(2).Select(l => Time(l)));
    }

    [Fact]
    public void A_year_goes_on_after_December()
    {
        var lines = Read("Dec 30 12:00:00 <ann> a\nDec 31 23:59:59 <ann> b\nDec 31 23:59:58 <ann> late\nJan 01 00:00:01 <ann> c\nFeb 29 12:00:00 <ann> d\n", year: 2027);
        Assert.Equal(["2027-12-30", "2027-12-31", "2027-12-31", "2028-01-01", "2028-02-29"], lines.Select(l => Time(l, "yyyy-MM-dd")));
        var opened = Read("**** BEGIN LOGGING AT Thu Dec 31 12:00:00 2026\nDec 31 12:00:01 <ann> a\nJan 01 12:00:00 <ann> b\n");
        Assert.Equal(["2026-12-31", "2027-01-01"], opened.Select(l => Time(l, "yyyy-MM-dd")));
    }

    [Fact]
    public void Clocks_that_go_back_or_forward_keep_the_order()
    {
        // On 2026-10-25, 02:00 to 03:00 comes twice there.
        var lines = Read("[01:59] <ann> a\n[02:30] <ann> b\n[02:59] <ann> c\n[02:00] <ann> d\n[02:59] <ann> e\n[03:00] <ann> f\n", new DateTime(2026, 10, 25));
        Assert.All(lines, l => Assert.Equal("2026-10-25", Time(l, "yyyy-MM-dd")));
        Assert.Equal(lines.OrderBy(l => l.Line.Time), lines);
        Assert.Equal(TimeSpan.FromHours(2), lines[^1].Line.Time - lines[0].Line.Time - TimeSpan.FromMinutes(1));

        // On 2026-03-29, 02:00 to 03:00 doesn't come at all.
        var gone = Read("2026-03-29 01:59:00 <ann> a\n2026-03-29 02:30:00 <ann> b\n2026-03-29 03:31:00 <ann> c\n");
        Assert.Equal(gone.OrderBy(l => l.Line.Time), gone);
    }

    [Theory]
    [InlineData("a letter that isn't a log")]
    [InlineData("<ann> hi without a time")]
    [InlineData("2026-13-40 12:00:00 <ann> hi")]
    [InlineData("2026-12-28 12:00:00 only words")]
    [InlineData("\0\u0001\u0002")]
    public void What_makes_no_sense_is_left_out(string text)
    {
        var reader = new LogReader(Berlin);
        Assert.Null(reader.Read(text));
        Assert.Equal(1, reader.LeftOut);
        Assert.Null(reader.Read("  "));
        Assert.Equal(1, reader.LeftOut);
    }

    [Fact]
    public void Each_line_of_a_file_is_read_in_its_encoding()
    {
        var western = Irc.Text.TextEncodings.Western;
        byte[] mixed = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("grüße\r\n"), .. western.GetBytes("grüße “so”\n"), .. Encoding.UTF8.GetBytes("\nlast 猫")];
        static List<string> Lines(byte[] bytes, Encoding fallback)
        {
            using var file = new MemoryStream(bytes);
            return [.. ChatApp.LinesOf(file, fallback)];
        }

        Assert.Equal(["\uFEFFgrüße", "grüße “so”", "", "last 猫"], Lines(mixed, western));
        foreach (var wide in new[] { Encoding.Unicode, Encoding.BigEndianUnicode })
        {
            Assert.Equal(["grüße", "猫"], Lines([.. wide.GetPreamble(), .. wide.GetBytes("grüße\r\n猫\r\n")], western));
        }

        Assert.Empty(Lines([], western));
        Assert.Equal(["a"], Lines([(byte)'a'], western));
        Assert.Equal(["", "a"], Lines([(byte)'\n', (byte)'a'], western));
    }

    [Fact]
    public void A_huge_line_is_passed_over()
    {
        foreach (var length in new[] { 1000, 200_000, 256 * 1024 - 1, 256 * 1024, 256 * 1024 + 1, 1_000_000 })
        {
            using var file = new MemoryStream(Encoding.UTF8.GetBytes("first\n" + new string('x', length) + "\nlast"));
            var lines = ChatApp.LinesOf(file, Irc.Text.TextEncodings.Western).ToList();
            Assert.Equal(3, lines.Count);
            Assert.Equal(("first", "last"), (lines[0], lines[2]));
            Assert.Equal(length < 256 * 1024 ? length : 1, lines[1].Length);
        }
    }
}
