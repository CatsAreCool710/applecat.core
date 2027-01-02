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
using System.Text.Json;
using AppleCat.Irc.Net;
using AppleCat.Irc.Protocol;
using AppleCat.Irc.Session;

namespace AppleCat.Core;

/// <summary>
/// Something that can be set by name and in words, for /set and any other place without a
/// window. <paramref name="Write"/> gives what is wrong with a value, or null.
/// </summary>
/// <param name="Choices">The values it can have, or some that are likely. Empty when it can be anything.</param>
public sealed record NamedSetting<T>(
    string Name, string About, ImmutableArray<string> Choices, Func<T, string> Read, Func<T, string, string?> Write)
{
    /// <summary>It is on or off.</summary>
    public bool IsSwitch { get; init; }

    /// <summary>It is a password or key. What is typed for it is no business of scripts, and isn't kept for the Up key.</summary>
    public bool IsSecret { get; init; }

    /// <summary>It is about who gets to see what is encrypted, so only the user changes it, and no script does.</summary>
    public bool IsForUser { get; init; }

    /// <summary>It is a number, between two others.</summary>
    internal bool IsNumber { get; init; }

    /// <summary>The least and the most that a number can be.</summary>
    internal (int Least, int Most)? Range { get; init; }

    /// <summary>It takes nothing but its choices, which otherwise are only some that are likely.</summary>
    internal bool IsFixed { get; init; }

    /// <summary>The script or plugin that has it, and what it is there.</summary>
    internal (Extensions.Extension Extension, Extensions.ExtensionSetting Setting)? Owner { get; init; }

    internal bool TakesLevels { get; init; }

    /// <summary>What it is until someone changes it, where that is known without looking at other settings.</summary>
    internal string? Usual { get; init; }

    /// <summary>What is in it when it is a list, for adding and removing one of them. Null for anything else.</summary>
    internal Func<T, IReadOnlyList<string>>? Entries { get; init; }

    /// <summary>Puts other entries in it, and gives what is wrong with them, or null.</summary>
    internal Func<T, List<string>, string?>? Keep { get; init; }

    /// <summary>Its entries are typed with spaces between them, and not with ;.</summary>
    internal bool IsOfWords { get; init; }

    internal bool IsList => TakesLevels || Entries is not null;

    /// <summary>Other names that it is still known by when they are typed. They aren't listed.</summary>
    public ImmutableArray<string> OldNames { get; init; } = [];

    /// <summary>What there is to say about how it is set now, beside the value, or null for nothing.</summary>
    internal Func<T, string?>? Note { get; init; }

    /// <summary>What it is among, such as sounds.</summary>
    public string Section { get; init; } = "";
}

/// <summary>Everything that can be set by name: for the whole program, a network and a conversation.</summary>
public static class Options
{
    private static readonly ImmutableArray<string> OnOff = ["on", "off"];

    private static IEnumerable<NamedSetting<Preferences>> In(string section, NamedSetting<Preferences>[] settings) => settings.Select(s => s with { Section = SettingSections.Of(s.Name) ?? section });

    /// <summary>Those of the program, those that it has only on this system, and those of the scripts and plugins that are loaded.</summary>
    public static ImmutableArray<NamedSetting<Preferences>> All(ChatApp app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return [.. Program, ProxyPassword(app), PasteKey(app), UploadKey(app), .. app.PasswordChoice is { } secrets ? [ChatApp.PasswordStorageOf(secrets)] : Array.Empty<NamedSetting<Preferences>>(), .. app.SystemSettings, .. app.Extensions.Settings];
    }

    /// <summary>Those of <see cref="All"/> that make sense in this program.</summary>
    public static ImmutableArray<NamedSetting<Preferences>> Offered(ChatApp app) => Needs.In(app, All(app));

    private static NamedSetting<Preferences> Mark(string name, string about, Func<Preferences, string> read, Action<Preferences, string> write) =>
        new(name, about, [], read, (p, v) => WhyNotMark(v) ?? Done(() => write(p, v)));

    /// <summary>What is wrong with a mark for messages that go on, or null.</summary>
    public static string? WhyNotMark(string mark)
    {
        ArgumentNullException.ThrowIfNull(mark);
        return mark.Length > 10 || mark.Any(char.IsControl) ? "Type up to 10 characters" : null;
    }

    /// <summary>The program's own, with its secrets but not what is in them: for finding out what a command would set.</summary>
    internal static ImmutableArray<NamedSetting<Preferences>> WithSecrets => field.IsDefault
        ? field = [.. Program, .. new[] { "proxy_password", "paste_key", "upload_key" }.Select(n => new NamedSetting<Preferences>(n, "", [], _ => "", (_, _) => null) { IsSecret = true })] : field;

    /// <summary>All that a version comes with, to write about it without a program that runs.</summary>
    internal static ImmutableArray<NamedSetting<Preferences>> ToWriteAbout(bool isWindows) =>
        [.. Program, ProxyPassword(null), PasteKey(null), UploadKey(null), .. isWindows ? [ChatApp.PasswordStorageOf(["windows", "folder", "password"], "windows", static () => "")] : Array.Empty<NamedSetting<Preferences>>()];

    /// <summary>It is kept with the passwords and not in the settings, and isn't shown.</summary>
    private static NamedSetting<Preferences> ProxyPassword(ChatApp? app) => new("proxy_password", "Your password on the proxy, or nothing for none", [],
        p => app is not null && ReferenceEquals(p, app.Preferences) && app.Secrets.Find(Secrets.UsualProxy) is not null ? "(hidden)" : "",
        (_, v) => Done(() => app?.KeepProxyPassword(v)))
    { IsSecret = true, Section = "proxy" };

    private static NamedSetting<Preferences> PasteKey(ChatApp? app) => new("paste_key", $"Your API key from {PasteSite.WithKey}, or nothing for none", [],
        p => app is not null && ReferenceEquals(p, app.Preferences) && app.Secrets.Find(Secrets.PasteKey) is not null ? "(hidden)" : "",
        (_, v) => v.Any(char.IsWhiteSpace) ? "A key has no spaces" : Done(() => app?.Secrets.Keep(Secrets.PasteKey, v)))
    { IsSecret = true, Section = "pastes" };

    private static NamedSetting<Preferences> UploadKey(ChatApp? app) => new("upload_key", "Your key for the upload site, or nothing for none. It goes to that site and no other", [],
        p => app is not null && ReferenceEquals(p, app.Preferences) && UploadSite.KeyFor(p.UploadSite, app.Secrets.Find(Secrets.UploadKey)) is not null ? "(hidden)" : "",
        (p, v) => UploadSite.WhyNotKey(v) ?? (v.Trim().Length > 0 && UploadSite.Of(p) is null ? "Choose the site first, with /set upload_site"
            : Done(() => app?.Secrets.Keep(Secrets.UploadKey, UploadSite.ToKeep(p.UploadSite, v)))))
    { IsSecret = true, Section = "uploads" };

    /// <summary>
    /// A setting that only one system has. The first of the choices is the usual one, and without
    /// any it is a text. With on and off as the choices it is a switch.
    /// </summary>
    public static NamedSetting<Preferences> OfSystem(string section, string name, string about, params ImmutableArray<string> choices)
    {
        var usual = choices.IsEmpty ? "" : choices[0];
        var isSwitch = choices.Length == 2 && choices.Contains("on") && choices.Contains("off");

        // One that was saved can be from a version with other choices.
        string? Known(string value) => choices.IsEmpty ? value : choices.FirstOrDefault(c => c.Equals(value, StringComparison.OrdinalIgnoreCase));
        string Read(Preferences p) => p.OfSystem.TryGetValue(name, out var saved) && Known(saved) is { } known ? known : usual;
        return new(name, about, choices, Read, (p, value) =>
        {
            if (isSwitch && Turned(value, Read(p) == "on") is { } isOn)
            {
                value = isOn ? "on" : "off";
            }

            var chosen = value.Length == 0 ? usual : Known(value);
            if (chosen is null)
            {
                return choices.Length == 1 ? $"{name} is {choices[0]}" : $"{name} is {string.Join(", ", choices[..^1])} or {choices[^1]}";
            }

            return Done(() =>
            {
                p.OfSystem.Remove(name);
                if (chosen != usual)
                {
                    p.OfSystem[name] = chosen;
                }
            });
        })
        {
            Section = SettingSections.OfSystem(section),
            IsSwitch = isSwitch,
            IsFixed = !choices.IsEmpty,
        };
    }

    public static ImmutableArray<NamedSetting<Preferences>> Program { get; } =
    [
        .. In("speech",
        [
            Switch<Preferences>("speech", "Speaks what happens", p => p.Speaks, (p, v) => p.Speaks = v),
            Of("speech_levels", "Lines that are spoken in the open buffer", p => p.SpokenLevels, (p, v) => p.SpokenLevels = v, Preferences.UsualSpokenLevels),
            Switch<Preferences>("speech_open", "Speaks messages in the open buffer", p => p.SpeaksOpenConversation, (p, v) => p.SpeaksOpenConversation = v),
            Switch<Preferences>("speech_channels", "Speaks messages in other channels", p => p.SpeaksOtherChannels, (p, v) => p.SpeaksOtherChannels = v),
            Switch<Preferences>("speech_servers", "Speaks what servers say while another buffer is open", p => p.SpeaksServerWindows, (p, v) => p.SpeaksServerWindows = v),
            Switch<Preferences>("speech_mentions", "Speaks mentions", p => p.SpeaksMentions, (p, v) => p.SpeaksMentions = v),
            Switch<Preferences>("speech_private", "Speaks private messages", p => p.SpeaksPrivateMessages, (p, v) => p.SpeaksPrivateMessages = v),
            Switch<Preferences>("speech_background", "Speaks incoming messages while AppleCat is in the background", p => p.SpeaksInBackground, (p, v) => p.SpeaksInBackground = v),
            Switch<Preferences>("speech_background_personal", "In the background, speaks only mentions, private messages and notices to you", p => p.SpeaksOnlyPersonalInBackground, (p, v) => p.SpeaksOnlyPersonalInBackground = v),
            Switch<Preferences>("speech_locked", "Speaks while the computer is locked", p => p.SpeaksWhenLocked, (p, v) => p.SpeaksWhenLocked = v),
            Switch<Preferences>("speech_encrypted", "Says of each encrypted message that it is encrypted", p => p.SpeaksEncrypted, (p, v) => p.SpeaksEncrypted = v),
            Switch<Preferences>("speech_scripts", "Lets scripts and plugins speak", p => p.SpeaksScripts, (p, v) => p.SpeaksScripts = v),
            Number<Preferences>("speech_scripts_limit", "How many things they can say within ten seconds, or 0 for any number", p => p.ScriptSpeechLimit, (p, v) => p.ScriptSpeechLimit = v, 0, 1000),
            Switch<Preferences>("speech_own", "Speaks your own messages", p => p.SpeaksOwnMessages, (p, v) => p.SpeaksOwnMessages = v),
            Switch<Preferences>("speech_connection", "Speaks connecting and losing the connection", p => p.SpeaksConnection, (p, v) => p.SpeaksConnection = v),
            Switch<Preferences>("speech_friends", "Speaks friends coming and going", p => p.SpeaksFriends, (p, v) => p.SpeaksFriends = v),
            Choice<Preferences, SpokenNetwork>("speech_network", "Says the network, where the speech formats have {network}: always, never, or only while several are connected", p => p.SpokenNetwork, (p, v) => p.SpokenNetwork = v),
            Switch<Preferences>("speech_topic_on_join", "Speaks the topic when you join a channel, and who set it", p => p.SpeaksTopicOnJoin, (p, v) => p.SpeaksTopicOnJoin = v),
            Typed("speech_typing", "Speaks who is typing", p => p.TypingSpeech, (p, v) => p.TypingSpeech = v),
            Switch<Preferences>("speech_typing_background", "Speaks who is typing while AppleCat is in the background, from where speech_typing says", p => p.SpeaksTypingInBackground, (p, v) => p.SpeaksTypingInBackground = v),
            Switch<Preferences>("speech_away", "Speaks who goes away and comes back, where that is shown, while AppleCat is in front", p => p.SpeaksAway, (p, v) => p.SpeaksAway = v),
            Switch<Preferences>("speech_away_background", "Speaks who goes away and comes back, where that is shown, while AppleCat is in the background", p => p.SpeaksAwayInBackground, (p, v) => p.SpeaksAwayInBackground = v),
            Switch<Preferences>("speech_summary", "Counts messages instead of reading them when many come at once", p => p.SumsUpBusyChannels, (p, v) => p.SumsUpBusyChannels = v),
            Number<Preferences>("speech_busy_count", "How many messages of a busy channel are read before the rest are summarized", p => p.BusyCount, (p, v) => p.BusyCount = v, 1, 100),
            Number<Preferences>("speech_busy_seconds", "The seconds they are counted in", p => p.BusySeconds, (p, v) => p.BusySeconds = v, 1, 120),
            .. SpeechFormats.Speech.All.Select(f => new NamedSetting<Preferences>($"speech_format.{f.Name}", $"Speech format, {f.Label.ToLowerInvariant()}. Nothing for the default, {f.Default}", [],
                p => f.Read(p.SpeechFormats), (p, v) => SpeechFormats.WhyNot(v) ?? Done(() => f.Write(p.SpeechFormats, v)))),
            Choice<Preferences, SpeechFormatting>("speech_formatting", "Which formatting of messages is spoken", p => p.SpokenFormatting, (p, v) => p.SpokenFormatting = v),
            Choice<Preferences, SpokenEmoji>("speech_emoji", "Emoji in messages: all, count_repeats or none", p => p.SpokenEmoji, (p, v) => p.SpokenEmoji = v),
            Choice<Preferences, SpokenLinks>("speech_links", "Links in messages: whole, only the site, or only the word link", p => p.SpokenLinks, (p, v) => p.SpokenLinks = v),
            Choice<Preferences, SpokenList>("speech_list", "What is spoken when a command lists lines, such as /lastlog and /names: both for how many there are and then the lines, only the lines, only the count, or off", p => p.SpokenList, (p, v) => p.SpokenList = v),
            Number<Preferences>("speech_list_lines", "How many lines of such a list are read out at most. Of a longer one, only how many there are is said", p => p.SpokenListLines, (p, v) => p.SpokenListLines = v, 1, 1000),
            Switch<Preferences>("speech_nick_once", "Says a nick only once when the same person writes several messages in a row", p => p.SpeaksNickOnce, (p, v) => p.SpeaksNickOnce = v),
            Number<Preferences>("speech_missed", "After how many minutes in other programs it says what you missed when you come back, or 0 for never", p => p.CatchUpMinutes, (p, v) => p.CatchUpMinutes = v, 0, 1440),
            Switch<Preferences>("missed_people", "Says who wrote what you missed", p => p.MissedPeople, (p, v) => p.MissedPeople = v),
            Switch<Preferences>("missed_most", "Says who wrote most of what you missed", p => p.MissedMost, (p, v) => p.MissedMost = v),
            Switch<Preferences>("missed_mentions", "Says how many mentions of you are in what you missed", p => p.MissedMentions, (p, v) => p.MissedMentions = v),
            Switch<Preferences>("missed_links", "Says how many links are in what you missed", p => p.MissedLinks, (p, v) => p.MissedLinks = v),
            Switch<Preferences>("missed_times", "Says from when until when you missed something", p => p.MissedTimes, (p, v) => p.MissedTimes = v),
            Switch<Preferences>("speech_replies", "Reads the message that a reply is to", p => p.SpeaksReplies, (p, v) => p.SpeaksReplies = v),
            Switch<Preferences>("speech_reactions", "Reads reactions with their message", p => p.SpeaksReactions, (p, v) => p.SpeaksReactions = v),
            Switch<Preferences>("speech_plain_names", "Speaks channel names as words", p => p.SpeaksPlainNames, (p, v) => p.SpeaksPlainNames = v),

            Switch<Preferences>("speech_fallback_voice", "Speaks with the fallback voice, one of Windows' own (SAPI), when no screen reader is running", p => p.UsesWindowsVoice, (p, v) => p.UsesWindowsVoice = v) with { OldNames = ["speech_windows_voice"] },
            Text<Preferences>("voice", "Which of Windows' voices the fallback voice is, or nothing for the usual one", p => p.Voice, (p, v) => p.Voice = v),
            Number<Preferences>("voice_speed", "How fast the fallback voice speaks, from 0 to 100", p => p.VoiceSpeed, (p, v) => p.VoiceSpeed = v, 0, 100),
            Number<Preferences>("voice_pitch", "How high the fallback voice is, from 0 to 100", p => p.VoicePitch, (p, v) => p.VoicePitch = v, 0, 100),
            Number<Preferences>("voice_volume", "How loud the fallback voice is, from 0 to 100", p => p.VoiceVolume, (p, v) => p.VoiceVolume = v, 0, 100),
        ]),

        .. In("timestamps",
        [
            Switch<Preferences>("timestamps", "The time in the list", p => p.ListTime != TimePlace.None, (p, v) => p.ListTime = v ? TimePlace.Before : TimePlace.None),
            Switch<Preferences>("list_newest", "Coming back to the message list goes to the newest line if you left it on the last one, not to the one selected then", p => p.ListStartsAtNewest, (p, v) => p.ListStartsAtNewest = v),
            Choice<Preferences, TimePlace>("timestamp_list", "Where the time is in a line that is read in the list", p => p.ListTime, (p, v) => p.ListTime = v),
            Choice<Preferences, TimePlace>("timestamp_speech", "Where the time is in a line that is spoken as it comes", p => p.SpokenTime, (p, v) => p.SpokenTime = v),
            Choice<Preferences, TimeWhen>("timestamp_speech_when", "When that time is spoken: always, only while AppleCat is in the foreground, or only while it is in the background", p => p.SpokenTimeWhen, (p, v) => p.SpokenTimeWhen = v),
            Switch<Preferences>("timestamp_skip_answers", "Reads what commands list, such as /help and /names, without the time that it has in the list", p => p.SkipsAnswerTimes, (p, v) => p.SkipsAnswerTimes = v),
            Switch<Preferences>("answer_indent", "Moves what commands answer, such as /help and /names, in by two letters where it has no time on screen", p => p.IndentsAnswers, (p, v) => p.IndentsAnswers = v),
            Choice<Preferences, TimePlace>("timestamp_screen", "Where the time is on screen", p => p.ShownTime, (p, v) => p.ShownTime = v),
            new("timestamp_format", "How the time is written: system, 24, 12 or a pattern such as HH:mm:ss", ["system", "24", "12", "HH:mm:ss"], p => p.TimeFormat switch
            {
                TimeFormat.Hours24 => "24",
                TimeFormat.Hours12 => "12",
                TimeFormat.Custom => p.TimePattern,
                _ => "system",
            }, (p, v) =>
            {
                var format = v.ToUpperInvariant() switch
                {
                    "" or "SYSTEM" => TimeFormat.System,
                    "24" => TimeFormat.Hours24,
                    "12" => TimeFormat.Hours12,
                    _ => TimeFormat.Custom,
                };
                if (format == TimeFormat.Custom)
                {
                    if (Wording.WhyNotTimePattern(v) is { } problem)
                    {
                        return problem;
                    }

                    p.TimePattern = v;
                }

                p.TimeFormat = format;
                return null;
            }),
            Choice<Preferences, Brackets>("timestamp_brackets", "What is around the time on screen", p => p.TimeBrackets, (p, v) => p.TimeBrackets = v),
            Switch<Preferences>("timestamp_once", "Shows the time on screen only when it changes", p => p.ShowsTimeOnce, (p, v) => p.ShowsTimeOnce = v),
            Switch<Preferences>("timestamp_seconds", "Seconds in the time", p => p.TimeHasSeconds, (p, v) => p.TimeHasSeconds = v),
            Switch<Preferences>("timestamp_own_clock", "Shows when new messages reached this computer, instead of the server's time. For servers whose clock is wrong", p => p.UsesOwnClock, (p, v) => p.UsesOwnClock = v),
            Of("timestamp_level", "Lines that have a time", p => p.TimeLevels, (p, v) => p.TimeLevels = v, Levels.All),
            Switch<Preferences>("show_days", "A line for each new day", p => p.ShowsDays, (p, v) => p.ShowsDays = v),
        ]),

        .. In("connection",
        [
            Switch<Preferences>("connect_on_start", "Connects the networks that are set to when AppleCat starts", p => p.ConnectsAtStart, (p, v) => p.ConnectsAtStart = v),
            Choice<Preferences, AddressKind>("ip_version", "Which kind of internet address to use: any for whichever answers first, one of them before the other, or only one", p => p.AddressKind, (p, v) => p.AddressKind = v),
            Switch<Preferences>("ipv4_fallback", "Prefers IPv4 after a connection over IPv6 broke because this computer lost its address or got no answer, until AppleCat is closed", p => p.FallsBackToIPv4, (p, v) => p.FallsBackToIPv4 = v),
            new("local_address", "Which of this computer's addresses to connect from, or nothing for any", [], p => p.LocalAddress,
                (p, v) => v.Length > 0 && !System.Net.IPAddress.TryParse(v, out _) ? "local_address is an IP address" : Done(() => p.LocalAddress = v)),
            Number<Preferences>("connect_timeout", "Seconds that a server has to take the connection", p => p.ConnectTimeout, (p, v) => p.ConnectTimeout = v, 5, 300),
            Number<Preferences>("reconnect_seconds", "Seconds until the first try to connect again. Each after that waits twice as long", p => p.ReconnectSeconds, (p, v) => p.ReconnectSeconds = v, 5, 600),
            Number<Preferences>("reconnect_longest", "The most seconds between two tries", p => p.LongestReconnectSeconds, (p, v) => p.LongestReconnectSeconds = v, 5, 3600),
            Number<Preferences>("reconnect_tries", "How many tries may fail before AppleCat gives up, or 0 to go on for ever", p => p.ReconnectTries, (p, v) => p.ReconnectTries = v, 0, 1000),
            Choice<Preferences, RejoinKind>("rejoin_channels", "Which channels are joined after a lost connection: all that you were in, those of them that are joined on connecting, or none", p => p.Rejoins, (p, v) => p.Rejoins = v),
            Number<Preferences>("ping_seconds", "Seconds between two checks that the server is still there", p => p.PingSeconds, (p, v) => p.PingSeconds = v, 10, 600),
            Number<Preferences>("ping_timeout", "Seconds that the server has to answer such a check before the connection counts as lost", p => p.PingTimeout, (p, v) => p.PingTimeout = v, 5, 600),
            Number<Preferences>("send_delay", "Milliseconds from one line to the next when many are sent, such as a long text, or 0 for no wait. Servers disconnect who sends too fast. For networks with send_speed normal", p => p.SendDelay, (p, v) => p.SendDelay = v, 0, 60_000),
            Number<Preferences>("send_at_once", "How many lines go out before that wait begins", p => p.SendAtOnce, (p, v) => p.SendAtOnce = v, 1, 50),
            new("proxy", "Goes through a proxy, with all networks that have none of their own and with what AppleCat gets from the web", OnOff, p => p.UsesProxy ? "on" : "off",
                (p, v) => Turned(v, p.UsesProxy) is not { } isOn ? "proxy is on or off"
                    : isOn && p.ProxyHost.Length == 0 ? "Set proxy_address first" : Done(() => p.UsesProxy = isOn)) { IsSwitch = true },
            Choice<Preferences, ProxyKind>("proxy_kind", "What sort of proxy", p => p.ProxyKind, (p, v) => p.ProxyKind = v),
            new("proxy_address", "The proxy's address", [], p => p.ProxyHost, (p, v) => v.Any(char.IsWhiteSpace) ? "An address has no spaces"
                : v.Length == 0 && p.UsesProxy ? "Turn proxy off first" : Done(() => p.ProxyHost = v)),
            Number<Preferences>("proxy_port", "The proxy's port", p => p.ProxyPort, (p, v) => p.ProxyPort = v, 1, 65535),
            Text<Preferences>("proxy_user", "Your user name on the proxy", p => p.ProxyUser, (p, v) => p.ProxyUser = v),
        ]),

        .. In("windows",
        [
            Of("autoignore_level", "Whoever floods you with one of these is ignored for it by itself, such as MSGS NOTICES CTCPS INVITES, or PUBLIC for channels. Never people you know, or with a status in the channel", p => p.AutoIgnoreLevels, (p, v) => p.AutoIgnoreLevels = v, Levels.None),
            Number<Preferences>("autoignore_time", "For how many minutes", p => p.AutoIgnoreMinutes, (p, v) => p.AutoIgnoreMinutes = v, 1, 10080),
            Number<Preferences>("autoignore_lines", "More than this many of a kind are a flood", p => p.AutoIgnoreLines, (p, v) => p.AutoIgnoreLines = v, 1, 100),
            Number<Preferences>("autoignore_seconds", "When they come within this many seconds", p => p.AutoIgnoreSeconds, (p, v) => p.AutoIgnoreSeconds = v, 1, 600),
            Of("hide_levels", "Lines that aren't shown", p => p.HiddenLevels, (p, v) => p.HiddenLevels = v, Levels.None),
            Switch<Preferences>("show_own_nickchange_once", "Shows your own new nick once, and not in every channel", p => p.ShowsOwnNickOnce, (p, v) => p.ShowsOwnNickOnce = v),
            Switch<Preferences>("show_away_once", "Who goes away and comes back is only shown in the channel that is open, and not in all that you share", p => p.ShowsAwayOnce, (p, v) => p.ShowsAwayOnce = v),
            Switch<Preferences>("show_modes_in_words", "Changes of modes are told in words, such as ann made bob op. Off, they are Modes: +o bob by ann", p => p.ShowsModesInWords, (p, v) => p.ShowsModesInWords = v),
            Switch<Preferences>("show_extended_join", "Joins say the account and the real name too, on servers that tell them", p => p.ShowsExtendedJoins, (p, v) => p.ShowsExtendedJoins = v),
            Switch<Preferences>("show_account_notify", "Shows in channels who logs in to an account or out of it, on servers that tell", p => p.ShowsAccounts, (p, v) => p.ShowsAccounts = v),
            Switch<Preferences>("query_track_nick_changes", "A private chat goes along when someone writes from another nick, but the same account and address", p => p.FollowsChats, (p, v) => p.FollowsChats = v),
            Switch<Preferences>("auto_whowas", "Looks for who left with /whowas when a /whois finds nobody", p => p.AsksWhowas, (p, v) => p.AsksWhowas = v),
            Switch<Preferences>("whois_hide_safe_channel_id", "A /whois shows !cats for !12345cats, the channels of some old networks", p => p.HidesChannelIds, (p, v) => p.HidesChannelIds = v),
            Switch<Preferences>("kick_first_on_kickban", "With /kickban, kicks before the ban. Someone fast can be back in between", p => p.KicksBeforeBan, (p, v) => p.KicksBeforeBan = v),
            Switch<Preferences>("channel_sync", "Asks the server for the addresses, accounts and more of the people in a channel after you join it", p => p.SyncsChannels, (p, v) => p.SyncsChannels = v),
            Number<Preferences>("channel_max_who_sync", "In channels with at most this many people", p => p.MostToAskAbout, (p, v) => p.MostToAskAbout = v, 1, 100_000),
            Number<Preferences>("account_max_chase", "Looks up the account of who joins, on servers that don't say it but can be asked (WHOX), for at most this many people at once. 0 never does", p => p.MostAccountsToAsk, (p, v) => p.MostAccountsToAsk = v, 0, 1000),
            Number<Preferences>("knockout_time", "Minutes until /knockout lets someone in again, when you don't say", p => p.KnockoutMinutes, (p, v) => p.KnockoutMinutes = v, 1, 10_080),
            Number<Preferences>("max_wildcard_modes", "/kick, /op and the like take at most this many people for a wildcard such as ann*, unless you add -yes. 0 is for any number", p => p.MostByWildcard, (p, v) => p.MostByWildcard = v, 0, 1000),
            Number<Preferences>("netsplit_max_nicks", "How many of those who quit in a netsplit are named. 0 is for all", p => p.MostSplitNicks, (p, v) => p.MostSplitNicks = v, 0, 1000),
            Number<Preferences>("netjoin_max_nicks", "How many of those who are back after a netsplit are named. 0 is for all", p => p.MostNetjoinNicks, (p, v) => p.MostNetjoinNicks = v, 0, 1000),
            Text<Preferences>("usermode", "Your own modes to set after connecting, such as +i, unless a network has its own in user_modes", p => p.UserModes, (p, v) => p.UserModes = v),
            Text<Preferences>("opermode", "Your own modes to set after you became a server operator with /oper, such as +s", p => p.OperModes, (p, v) => p.OperModes = v),
            Switch<Preferences>("notice_channel_context", "Shows a notice to you that begins with a channel, such as [#cats], in that channel", p => p.PutsNoticesInChannels, (p, v) => p.PutsNoticesInChannels = v),
            Text<Preferences>("wall_format", $"How /wall writes to the ops of a channel: $0 is the channel and $1- the message, as in {Preferences.UsualWallFormat}", p => p.WallFormat, (p, v) => p.WallFormat = v),
            Switch<Preferences>("window_number_commands", "/3 goes to buffer 3, and so on", p => p.HasNumberCommands, (p, v) => p.HasNumberCommands = v),
            new("cmdchars", "What a command can begin with, such as /. for both /help and .help. The / always works", [], p => p.CommandMarks, (p, v) =>
                v.Any(c => char.IsLetterOrDigit(c) || char.IsWhiteSpace(c) || c is '#' or '&' or '$' or '^' or '@' or '"' or '\'') ? "Letters, digits, spaces and # & $ ^ @ and quotes can't be in cmdchars" : Done(() => p.CommandMarks = v.Length == 0 ? "/" : v)),
            Switch<Preferences>("show_bouncers", "Shows bouncers themselves in the list, and chats with their services. Otherwise they are there only while one is open or can't connect", p => p.ShowsBouncers, (p, v) => p.ShowsBouncers = v),
            Switch<Preferences>("bouncer_add_networks", "Adds networks that were added to your bouncer elsewhere, without asking", p => p.AddsBouncerNetworks, (p, v) => p.AddsBouncerNetworks = v),
            Switch<Preferences>("show_joins_once", "In a buffer with several channels, tells once when someone joins or leaves more than one of them together, with the names of the channels. Quits and new nicks are always told once there", p => p.ShowsJoinsOnce, (p, v) => p.ShowsJoinsOnce = v),
            Switch<Preferences>("show_own_away_once", "Tells once that you are away or back on several networks, and not for each of them", p => p.ShowsOwnAwayOnce, (p, v) => p.ShowsOwnAwayOnce = v),
            Switch<Preferences>("show_quit_once", "Shows a quit only in one of the channels that someone was in, with the names of all of them", p => p.ShowsQuitOnce, (p, v) => p.ShowsQuitOnce = v),
            Switch<Preferences>("link_titles", "Looks up the titles of links in new messages. The sites see your address, or that of your proxy", p => p.ShowsLinkTitles, (p, v) => p.ShowsLinkTitles = v),
            Switch<Preferences>("link_pictures", "Shows the pictures of links in new messages. The sites see your address, or that of your proxy", p => p.ShowsLinkPictures, (p, v) => p.ShowsLinkPictures = v),
            Number<Preferences>("link_picture_width", "How wide these pictures are at most", p => p.LinkPictureWidth, (p, v) => p.LinkPictureWidth = v, 80, 1200),
            Switch<Preferences>("link_guard", "Asks before opening a link that may be fake, and tells when one is copied. AppleCat always asks about ftp and gemini links", p => p.GuardsLinks, (p, v) => p.GuardsLinks = v),
            List<Preferences>("link_trusted", "Sites whose links are opened without a question, such as example.org", p => p.TrustedSites, (p, v) => p.TrustedSites = v),
            List<Preferences>("link_unwanted", "Sites that link_guard always asks about", p => p.UnwantedSites, (p, v) => p.UnwantedSites = v),
            Switch<Preferences>("link_mail", "Treats e-mail addresses in messages as links", p => p.LinksMail, (p, v) => p.LinksMail = v),
            Switch<Preferences>("spam_guard", "Shows messages that look like spam without speech, sounds or notifications. Never those from people you know, or with a status in the channel", p => p.GuardsSpam, (p, v) => p.GuardsSpam = v),
            Switch<Preferences>("spam_hide", "Doesn't show them at all. /spam lists them", p => p.HidesSpam, (p, v) => p.HidesSpam = v),
            Number<Preferences>("spam_repeats", "How often the same text has to come to be spam, from one person or several", p => p.SpamRepeats, (p, v) => p.SpamRepeats = v, 2, 50),
            Number<Preferences>("spam_seconds", "In how many seconds", p => p.SpamSeconds, (p, v) => p.SpamSeconds = v, 5, 3600),
            Number<Preferences>("spam_names", "How many people in the channel a message names to be spam, or 0 for no limit", p => p.SpamNames, (p, v) => p.SpamNames = v, 0, 100),
            Number<Preferences>("spam_ignore", "For how many minutes whoever sent the spam themselves is ignored, or 0 for not at all", p => p.SpamIgnoreMinutes, (p, v) => p.SpamIgnoreMinutes = v, 0, 10080),
            Switch<Preferences>("scam_warnings", "Warns when someone new passes for NickServ or a friend, or wants you to type a dangerous command", p => p.WarnsOfScams, (p, v) => p.WarnsOfScams = v),
            .. ServerNotices.Kinds.Select(k => Choice<Preferences, NoticePlace>($"notices_{k.ToString().ToLowerInvariant()}", $"Where server notices for IRCops go, {ServerNotices.NameOf(k).ToLowerInvariant()}: server, window or hidden",
                p => p.NoticePlaces.GetValueOrDefault(k), (p, v) => p.NoticePlaces[k] = v)),
            Switch<Preferences>("fold_netsplits", "Tells of a netsplit in one line for each channel, not one for each person", p => p.FoldsNetsplits, (p, v) => p.FoldsNetsplits = v),
            Switch<Preferences>("group_traffic", "Shows three or more joins, parts and quits in a row as one line, such as 3 joined, 1 left. /unfold shows each", p => p.GroupsTraffic, (p, v) => p.GroupsTraffic = v),
            Switch<Preferences>("show_server_support", "Shows what the server supports, as it says when you connect (its 005 lines)", p => p.ShowsServerSupport, (p, v) => p.ShowsServerSupport = v),
            Switch<Preferences>("list_channel_modes", "Shows modes in the channel list, after the topic, where the server tells them", p => p.ListsChannelModes, (p, v) => p.ListsChannelModes = v),
            Switch<Preferences>("smart_filter", "Hides joins, parts, quits, nick changes and going away of those who haven't said anything lately. A join shows after all when that person then says something", p => p.HidesIdleTraffic, (p, v) => p.HidesIdleTraffic = v),
            Number<Preferences>("smart_filter_minutes", "How many minutes lately is for the smart filter", p => p.IdleMinutes, (p, v) => p.IdleMinutes = v, 1, 1440),
            Of("activity_levels", "Lines that count as unread", p => p.ActivityLevels, (p, v) => p.ActivityLevels = v, Preferences.UsualActivityLevels),
            Of("autocreate_query_level", "Private lines that open a chat", p => p.ChatLevels, (p, v) => p.ChatLevels = v, Preferences.UsualChatLevels),
            Of("window_default_level", "Levels of buffers that have none of their own", p => p.DefaultLevels, (p, v) => p.DefaultLevels = v, Levels.None),
            Switch<Preferences>("window_check_level_first", "Buffers with a level go before channels and chats", p => p.ChecksLevelFirst, (p, v) => p.ChecksLevelFirst = v),
            Choice<Preferences, RoutePlace>("route_errors", "Where errors go", p => p.ErrorsGo, (p, v) => p.ErrorsGo = v),
            Choice<Preferences, RoutePlace>("route_channel_errors", "Where errors about a channel go, besides the channel", p => p.ChannelErrorsGo, (p, v) => p.ChannelErrorsGo = v),
            Choice<Preferences, RoutePlace>("route_wallops", "Where wallops go", p => p.WallopsGo, (p, v) => p.WallopsGo = v),
            Choice<Preferences, RoutePlace>("route_invites", "Where invitations go", p => p.InvitesGo, (p, v) => p.InvitesGo = v),
            Switch<Preferences>("hold_strangers", "Holds private messages from people you don't know until you accept them", p => p.HoldsStrangers, (p, v) => p.HoldsStrangers = v),
            Switch<Preferences>("hold_strangers_known_channels", "People who are in a channel with you count as people you know", p => p.KnowsChannels, (p, v) => p.KnowsChannels = v),
            Switch<Preferences>("autocreate_own_query", "Opens a private chat when you write to someone with /msg", p => p.OpensOwnChats, (p, v) => p.OpensOwnChats = v),
            Switch<Preferences>("autofocus_query", "Goes to a private chat that opens because someone writes to you, or because you use /msg. Not while something is in the message box", p => p.GoesToNewChats, (p, v) => p.GoesToNewChats = v),
            Number<Preferences>("autoclose_query", "Minutes after which a private chat that nothing happens in is closed, or 0 for never", p => p.ChatsCloseAfter, (p, v) => p.ChatsCloseAfter = v, 0, 525600),
            Switch<Preferences>("use_status_window", "One Status window has what the servers of all networks write. Otherwise each network has its own", p => p.UsesStatusWindow, (p, v) => p.UsesStatusWindow = v),
            Switch<Preferences>("autoclose_windows", "A buffer made with /buffer new closes when the last channel or chat in it is closed or taken out. Not one that has levels", p => p.ClosesEmptyWindows, (p, v) => p.ClosesEmptyWindows = v),
            Switch<Preferences>("print_active_channel", "In a buffer with several channels, new lines of the one you type to also say which channel they are from", p => p.NamesActiveChannel, (p, v) => p.NamesActiveChannel = v),
            Switch<Preferences>("focus_joined", "Goes to a channel that you join", p => p.GoesToJoined, (p, v) => p.GoesToJoined = v),
            Switch<Preferences>("file_offers", "Lets others offer you files. Off, offers are refused", p => p.TakesFileOffers, (p, v) => p.TakesFileOffers = v),
            Switch<Preferences>("show_typing", "Shows who is typing", p => p.ShowsTyping, (p, v) => p.ShowsTyping = v),
            WithAll(Number<Preferences>("typing_names", "How many people who are typing are shown by name. When there are more, only their number is. all, or 0, names everyone", p => p.MostTypingNames, (p, v) => p.MostTypingNames = v, 0, 1000)),
            Switch<Preferences>("show_conversations", "Shows the buffer list", p => p.ShowsConversations, (p, v) => p.ShowsConversations = v),
            Switch<Preferences>("send_on_enter", "Enter sends. Off, it starts a new line and Ctrl+Enter sends", p => p.SendsOnEnter, (p, v) => p.SendsOnEnter = v),
            Choice<Preferences, AfterClosing>("buffer_after_close", "Where closing the open buffer goes: last for the one you used last, or neighbor for the next one in the list", p => p.AfterClosing, (p, v) => p.AfterClosing = v),
            Choice<Preferences, JoinedClosing>("close_joined", "What closing a channel that you are in does, with a key, the menu or the mouse: leave to leave and close it, ask to be asked first, or keep_open to leave it and close it the next time. /close always closes", p => p.JoinedClosing, (p, v) => p.JoinedClosing = v),
            Choice<Preferences, CloseKey>("close_key", "What Ctrl+W closes: buffer or window", p => p.CloseKey, (p, v) => p.CloseKey = v),
            Switch<Preferences>("open_at_unread", "Opening a buffer goes to its first unread message", p => p.OpensAtUnread, (p, v) => p.OpensAtUnread = v),
            Switch<Preferences>("scroll_from_box", "Page up and Page down in the message box scroll the messages", p => p.PagesFromBox, (p, v) => p.PagesFromBox = v),
            Switch<Preferences>("scroll_half_pages", "Page up and Page down go half a page, so that some lines stay in sight", p => p.ScrollsHalfPages, (p, v) => p.ScrollsHalfPages = v),
            Number<Preferences>("scroll_jump_latest", "How many newer messages are below before Jump to latest shows, or 0 for never", p => p.JumpsToLatestAfter, (p, v) => p.JumpsToLatestAfter = v, 0, 10000),
            Switch<Preferences>("scroll_jump_unread", "Shows Jump to first unread while that message is out of sight", p => p.JumpsToUnread, (p, v) => p.JumpsToUnread = v),
            Switch<Preferences>("graphics_acceleration", "Draws with the graphics card. Turn it off when the window flickers or stays black", p => p.UsesGraphicsCard, (p, v) => p.UsesGraphicsCard = v),
            Switch<Preferences>("mouse_zoom", "Ctrl with the mouse wheel changes the zoom", p => p.ZoomsWithWheel, (p, v) => p.ZoomsWithWheel = v),
            Choice<Preferences, NickAction>("nick_click", "What a double click or Enter on a nick does", p => p.NickClick, (p, v) => p.NickClick = v),
            Choice<Preferences, MiddleClick>("mouse_middle", "What a click with the middle button on a buffer does", p => p.MiddleClick, (p, v) => p.MiddleClick = v),
            Held("keys_conversations", "What to hold with a number to go to a buffer", 0, p => p.ConversationKeys, (p, v) => p.ConversationKeys = v),
            Held("keys_more_buffers", "What to hold with a number to go to buffers 11 to 20", 3, p => p.MoreConversationKeys, (p, v) => p.MoreConversationKeys = v),
            Held("keys_messages", "What to hold with a number to read one of the newest messages", 1, p => p.MessageKeys, (p, v) => p.MessageKeys = v),
            Choice<Preferences, MessageAction>("keys_messages_once", "What those keys do with the message", p => p.MessageOnce, (p, v) => p.MessageOnce = v),
            Choice<Preferences, MessageAction>("keys_messages_twice", "What they do when pressed twice quickly", p => p.MessageTwice, (p, v) => p.MessageTwice = v),
            Choice<Preferences, MessageAction>("keys_messages_three_times", "What they do when pressed three times quickly", p => p.MessageThrice, (p, v) => p.MessageThrice = v),
            Held("keys_messages_other", "What to hold with a number for three more things", 2, p => p.OtherMessageKeys, (p, v) => p.OtherMessageKeys = v),
            Choice<Preferences, MessageAction>("keys_messages_other_once", "What those other keys do with the message", p => p.OtherMessageOnce, (p, v) => p.OtherMessageOnce = v),
            Choice<Preferences, MessageAction>("keys_messages_other_twice", "What they do when pressed twice quickly", p => p.OtherMessageTwice, (p, v) => p.OtherMessageTwice = v),
            Choice<Preferences, MessageAction>("keys_messages_other_three_times", "What they do when pressed three times quickly", p => p.OtherMessageThrice, (p, v) => p.OtherMessageThrice = v),
            Switch<Preferences>("autojoin_joined", "Every channel that you join is joined on connecting from then on, until you leave it. Off, that is only for those that you add with /channel add or in the settings of the network", p => p.KeepsJoined, (p, v) => p.KeepsJoined = v),
            Switch<Preferences>("join_on_invite", "Joins channels that you are invited to", p => p.JoinsOnInvite, (p, v) => p.JoinsOnInvite = v),
            Switch<Preferences>("join_auto_chans_on_invite", "Joins a channel that you are invited to when it is one that is joined on connecting", p => p.JoinsKnownOnInvite, (p, v) => p.JoinsKnownOnInvite = v),
            Switch<Preferences>("invite_ask", "Asks whether to join a channel that you are invited to", p => p.AsksOnInvite, (p, v) => p.AsksOnInvite = v),
            Switch<Preferences>("show_topic_on_join", "Shows the topic in a channel when you join it", p => p.ShowsTopicOnJoin, (p, v) => p.ShowsTopicOnJoin = v),
            Switch<Preferences>("away_reply_once", "Shows what someone away says once, and then only when it is another", p => p.ShowsAwayReplyOnce, (p, v) => p.ShowsAwayReplyOnce = v),
            Switch<Preferences>("names_on_join", "Lists who is in a channel after you join it", p => p.ListsNicksOnJoin, (p, v) => p.ListsNicksOnJoin = v),
            Switch<Preferences>("show_capabilities", "Shows what the server offers besides plain IRC and what of it is used (IRCv3 capabilities), as lines when you connect. /cap tells it at any time", p => p.ShowsCapabilities, (p, v) => p.ShowsCapabilities = v),
            Switch<Preferences>("show_greeting", "Shows what servers say to everyone who connects, such as their version and how many users they have", p => p.ShowsGreeting, (p, v) => p.ShowsGreeting = v),
            Switch<Preferences>("show_motd", "Shows the server's message of the day", p => p.ShowsMessageOfTheDay, (p, v) => p.ShowsMessageOfTheDay = v),
            Switch<Preferences>("nick_at_start_only", "Your nick counts as a mention only at the start of a message", p => p.IsNickAtStartOnly, (p, v) => p.IsNickAtStartOnly = v),
            Switch<Preferences>("highlight_nick", "Your nick in a message is a mention. Off, only highlight words are", p => p.HighlightsNick, (p, v) => p.HighlightsNick = v),
            List<Preferences>("highlight_words", "Words that count as a mention, with spaces or commas between them", p => p.MentionWords, (p, v) => p.MentionWords = v),
        ]),

        .. In("appearance",
        [
            Choice<Preferences, ThemeChoice>("theme", "The colors", p => p.Theme, (p, v) => p.Theme = v),
            new("accent", $"The accent color, in buttons, marks and what is selected: theme, system, {string.Join(", ", Accents.All.Select(a => a.Name))}, or a number such as #FF8800", [Accents.OfTheme, Accents.OfSystem, .. Accents.All.Select(a => a.Name)], Accents.Read, Accents.Set)
            {
                Note = p => p.FollowsSystemAccent && Accents.System is null && Accents.Read(p) == Accents.OfSystem ? "This system has no accent color, so it is that of the theme" : null,
            },
            Text<Preferences>("colortheme_day", "The color theme while the system uses light colors, default for the usual colors, or nothing to stay with the one in use", p => p.DayColorTheme, (p, v) => p.DayColorTheme = v),
            Text<Preferences>("colortheme_night", "The color theme while the system uses dark colors, default for the usual colors, or nothing to stay with the one in use", p => p.NightColorTheme, (p, v) => p.NightColorTheme = v),
            Number<Preferences>("zoom", "The size of everything in percent", p => (int)Math.Round(p.TextScale * 100), (p, v) => p.TextScale = v / 100d, 50, 400),
            Text<Preferences>("font", "The font, or nothing for the default", p => p.Font, (p, v) => p.Font = OwnFonts.Find(v) ?? v),
            Text<Preferences>("window_font", "The font of lists, menus, dialogs and the message box, or nothing for the default. Messages have the setting font", p => p.WindowFont, (p, v) => p.WindowFont = OwnFonts.Find(v) ?? v),
            Switch<Preferences>("color_title_bar", "The title bar has the colors of the theme", p => p.ColorsTitleBar, (p, v) => p.ColorsTitleBar = v),
            Switch<Preferences>("message_buttons", "Buttons to reply, react and copy on the message under the mouse", p => p.HasMessageButtons, (p, v) => p.HasMessageButtons = v),
            new("background_picture", "A picture behind the messages, by its whole path, or nothing for none. It makes them a little harder to read", [], p => p.BackgroundPicture,
                (p, v) => Backdrop.WhyNot(v) ?? Done(() => p.BackgroundPicture = Backdrop.PathOf(v))),
            Number<Preferences>("background_strength", "How much of that picture is shown in percent. It is less by itself when messages would be hard to read", p => p.BackgroundStrength, (p, v) => p.BackgroundStrength = v, 1, 100),
            Number<Preferences>("window_opacity", "How much the window covers what is behind it in percent. Less than 100 makes text harder to read", p => p.WindowOpacity, (p, v) => p.WindowOpacity = v, WindowOpacity.Least, 100),
            Choice<Preferences, Motion>("animations", "Pictures that move: never, only while you point at them or their message is selected (hover), or also by themselves for a few seconds (always)", p => p.Animations, (p, v) => p.Animations = v),
            Switch<Preferences>("bold_text", "Bold text in messages", p => p.HasBoldText, (p, v) => p.HasBoldText = v),
            Choice<Preferences, MessageLayout>("message_layout", "Messages in one line, with nicks in columns, grouped under their nick, or as the list formats say", p => p.Layout, (p, v) => p.Layout = v),
            Choice<Preferences, Density>("density", "How much room everything has: compact, normal or relaxed. It sets message_spacing, line_height and compact_window", Densities.Of, Densities.Apply),
            Switch<Preferences>("compact_window", "Lists, the topic and the status bar take less room", p => p.IsCompact, (p, v) => p.IsCompact = v),
            Switch<Preferences>("keep_awake", "Keeps the computer from going to sleep by itself while a network is connected", p => p.KeepsAwake, (p, v) => p.KeepsAwake = v),
            Text<Preferences>("sound_device", "What plays the sounds, by its name, or nothing for the one that everything else uses", p => p.SoundDevice, (p, v) => p.SoundDevice = v),
            Switch<Preferences>("paste_commands", "Asks before a command that you pasted runs", p => p.AsksAboutPastedCommands, (p, v) => p.AsksAboutPastedCommands = v),
            Number<Preferences>("fold_messages", "Messages with more characters than this show only their start, until you press Enter on them. 0 for never", p => p.FoldsMessagesAt, (p, v) => p.FoldsMessagesAt = v is > 0 and < 100 ? 100 : v, 0, 100_000),
            Switch<Preferences>("fit_art", "Keeps the lines of text art whole, and makes them smaller when they don't fit", p => p.FitsArt, (p, v) => p.FitsArt = v),
            Choice<Preferences, MessageSpacing>("message_spacing", "The space between messages", p => p.Spacing, (p, v) => p.Spacing = v),
            Number<Preferences>("line_height", "The height of each line of text in percent", p => p.LineHeight, (p, v) => p.LineHeight = v, 100, 250),
            Switch<Preferences>("show_nickmode_empty", "In channels, a space stands before the nick of someone without a status, where others have a sign such as @", p => p.ShowsEmptyMode, (p, v) => p.ShowsEmptyMode = v),
            Number<Preferences>("lag_min_show", "The status bar has the lag when it is more than this, in hundredths of a second. 0 is for always", p => p.LeastLag, (p, v) => p.LeastLag = v, 0, 6000),
            Choice<Preferences, NickMarks>("nick_brackets", "What is around a nick before its message", p => p.NickMarks, (p, v) => p.NickMarks = v),
            .. SpeechFormats.List.All.Select(f => new NamedSetting<Preferences>($"list_format.{f.Name}", $"List format, {f.Label.ToLowerInvariant()}, for the custom layout. Nothing for the default, {f.Default}", [],
                p => f.Read(p.ListFormats), (p, v) => SpeechFormats.WhyNot(v) ?? Done(() => f.Write(p.ListFormats, v)))),
            .. SpeechFormats.Reading.All.Select(f => new NamedSetting<Preferences>($"read_format.{f.Name}", $"How the message list reads, {f.Label.ToLowerInvariant()}. Nothing for the default, {f.Default}", [],
                p => f.Read(p.ReadFormats), (p, v) => SpeechFormats.WhyNot(v) ?? Done(() => f.Write(p.ReadFormats, v)))),
            .. ChatColors.Every.Select(c => new NamedSetting<Preferences>($"color.{c.Name}", $"Color, {c.Label[..1].ToLowerInvariant()}{c.Label[1..]}: a name such as orange, or a number such as #FF8800. Nothing for the default", [],
                p => p.Colors.GetValueOrDefault(c.Name, ""), (p, v) => ChatColors.Set(p, c.Name, v))),
            new("copy_format", $"What is copied of a message, such as {Wording.CopyFormats[1].Format}. Nothing for the default, {Wording.CopyFormats[0].Format}", [.. Wording.CopyFormats.Select(f => f.Format)],
                p => p.CopyFormat, (p, v) => SpeechFormats.WhyNot(v) ?? Done(() => p.CopyFormat = v)),
            new("copy_format_other", $"What the other way of copying takes. Nothing for the default, {Wording.CopyFormats[1].Format}", [.. Wording.CopyFormats.Select(f => f.Format)],
                p => p.OtherCopyFormat, (p, v) => SpeechFormats.WhyNot(v) ?? Done(() => p.OtherCopyFormat = v)),
            Choice<Preferences, RoleStyle>("message_roles", "Owner, op, bot and the like beside nicks in messages", p => p.MessageRoles, (p, v) => p.MessageRoles = v),
            Choice<Preferences, RoleStyle>("nicklist_roles", "Owner, op, bot and the like in the nick list", p => p.NickListRoles, (p, v) => p.NickListRoles = v),
            Switch<Preferences>("role_colors", "Colors for owner, op, bot and the like", p => p.ColorsRoles, (p, v) => p.ColorsRoles = v),
            Switch<Preferences>("icons", "Icons for joins, parts and other events, for encrypted messages, and in the list of buffers", p => p.ShowsIcons, (p, v) => p.ShowsIcons = v),
            Number<Preferences>("nick_column", "The width of the column of nicks", p => p.NickColumnWidth, (p, v) => p.NickColumnWidth = v, 40, 600),
            Switch<Preferences>("message_dividers", "A line between messages", p => p.HasDividers, (p, v) => p.HasDividers = v),
            Switch<Preferences>("message_shading", "A background of its own for every other message", p => p.ShadesRows, (p, v) => p.ShadesRows = v),
            Switch<Preferences>("color_emoji", "Shows emoji in color", p => p.ColorsEmoji, (p, v) => p.ColorsEmoji = v),
            Switch<Preferences>("large_emoji", "Shows the emoji larger in messages that have nothing else, up to five", p => p.EnlargesEmoji, (p, v) => p.EnlargesEmoji = v),
            Switch<Preferences>("mark_found", "Gives the words that you search for a background of their own in the messages", p => p.MarksFound, (p, v) => p.MarksFound = v),
            Switch<Preferences>("scroll_marks", "Marks beside the scroll bar for mentions, bookmarks, found messages and the first unread one", p => p.ShowsScrollMarks, (p, v) => p.ShowsScrollMarks = v),
            Switch<Preferences>("names_columns", "Shows /names in columns", p => p.ListsNicksInColumns, (p, v) => p.ListsNicksInColumns = v),
            Number<Preferences>("names_on_join_limit", "With names_on_join, only in channels with at most this many people. 0 is for any number", p => p.MostNicksOnJoin, (p, v) => p.MostNicksOnJoin = v, 0, 100_000),
            Number<Preferences>("names_max_columns", "The most columns for /names, or 0 for as many as fit", p => p.NamesColumns, (p, v) => p.NamesColumns = v, 0, 100),
            Number<Preferences>("names_max_width", "The most letters across for /names, or 0 for the width of the message list", p => p.NamesWidth, (p, v) => p.NamesWidth = v, 0, 1000),
            Switch<Preferences>("nick_colors", "A color for each nick. Those that you gave a color with /nick_color have it either way", p => p.ColorsNicks, (p, v) => p.ColorsNicks = v),
            Switch<Preferences>("activity_colors", "Colors for buffers with new messages, private messages and mentions, in the list of buffers and the tabs", p => p.ColorsActivity, (p, v) => p.ColorsActivity = v),
            Switch<Preferences>("show_formatting", "Shows bold, italics and the like in messages", p => p.ShowsFormatting, (p, v) => p.ShowsFormatting = v),
            Switch<Preferences>("show_colors", "Shows the colors that others put in their messages", p => p.ShowsColors, (p, v) => p.ShowsColors = v),
            Switch<Preferences>("emphasis", "Shows *this* in bold and _this_ underlined", p => p.ShowsEmphasis, (p, v) => p.ShowsEmphasis = v),
            Switch<Preferences>("emphasis_italics", "With emphasis on, shows /this/ in italics too", p => p.HasEmphasisItalics, (p, v) => p.HasEmphasisItalics = v),
            Switch<Preferences>("emphasis_multiword", "With emphasis on, *several words* count too", p => p.HasEmphasisOfWords, (p, v) => p.HasEmphasisOfWords = v),
            Switch<Preferences>("emphasis_replace", "With emphasis on, the signs * _ and / themselves are neither shown nor spoken", p => p.ReplacesEmphasis, (p, v) => p.ReplacesEmphasis = v),
            Switch<Preferences>("format_preview", "A line above the message box shows how a message with formatting will look", p => p.ShowsFormatPreview, (p, v) => p.ShowsFormatPreview = v),
            Switch<Preferences>("format_bar", "Buttons for text styles, colors and emoji beside the message box", p => p.ShowsFormatBar, (p, v) => p.ShowsFormatBar = v),
            Choice<Preferences, TabPlace>("conversation_tabs", "Shows the buffers in a row above or below the messages", p => p.ConversationTabs, (p, v) => p.ConversationTabs = v),
            Switch<Preferences>("dim_away", "Makes people who are away fainter in the nick list", p => p.DimsAway, (p, v) => p.DimsAway = v),
            Switch<Preferences>("nick_cards", "Shows what is known about someone when you point at their nick", p => p.ShowsNickCards, (p, v) => p.ShowsNickCards = v),
            Switch<Preferences>("avatars", "Shows the pictures that people chose. The sites they are on see your address", p => p.ShowsAvatars, (p, v) => p.ShowsAvatars = v),
            Switch<Preferences>("networks_used_only", "Lists only the networks that you use, and leaves out those that came with AppleCat", p => p.ListsOnlyUsedNetworks, (p, v) => p.ListsOnlyUsedNetworks = v),
            Switch<Preferences>("network_icons", "Shows the pictures of networks. The sites they are on see your address", p => p.ShowsNetworkIcons, (p, v) => p.ShowsNetworkIcons = v),
            Switch<Preferences>("event_colors", "Colors for joins, and for parts, quits and kicks", p => p.ColorsEvents, (p, v) => p.ColorsEvents = v),
            Switch<Preferences>("show_topicbar", "Shows the topic above the messages", p => p.ShowsTopic, (p, v) => p.ShowsTopic = v),
            Switch<Preferences>("show_statusbar", "Shows the status bar", p => p.ShowsStatusBar, (p, v) => p.ShowsStatusBar = v),
            Number<Preferences>("message_size", "The text size of messages in percent of the zoom", p => p.MessageSize, (p, v) => p.MessageSize = v, 50, 300),
            Number<Preferences>("box_size", "The text size of the message box in percent of the zoom", p => p.BoxSize, (p, v) => p.BoxSize = v, 50, 300),
            Number<Preferences>("tree_size", "The text size of the buffer list in percent of the zoom", p => p.TreeSize, (p, v) => p.TreeSize = v, 50, 300),
            Number<Preferences>("nicklist_size", "The text size of the nick list in percent of the zoom", p => p.NickListSize, (p, v) => p.NickListSize = v, 50, 300),
            Switch<Preferences>("show_nicklist", "Shows the nick list", p => p.ShowsPeople, (p, v) => p.ShowsPeople = v),
        ]),

        .. In("alerts",
        [
            Switch<Preferences>("sounds", "Plays sounds", p => p.PlaysSounds, (p, v) => p.PlaysSounds = v),
            Number<Preferences>("sound_volume", "How loud sounds are, from 0 to 100", p => p.SoundVolume, (p, v) => p.SoundVolume = v, 0, 100),
            Choice<Preferences, SoundPlace>("sound_conversations", "Plays message and event sounds for the current buffer or all", p => p.SoundPlace, (p, v) => p.SoundPlace = v),
            Switch<Preferences>("sound_background", "Plays sounds while AppleCat is in the background", p => p.PlaysSoundsInBackground, (p, v) => p.PlaysSoundsInBackground = v),
            Typed("sound_typing", "Plays a sound when someone types", p => p.TypingSound, (p, v) => p.TypingSound = v),
            Switch<Preferences>("sound_typing_background", "Plays the typing sound while AppleCat is in the background, from where sound_typing says", p => p.PlaysTypingInBackground, (p, v) => p.PlaysTypingInBackground = v),
            Switch<Preferences>("sound_limit", "Keeps sounds from piling up", p => p.LimitsSounds, (p, v) => p.LimitsSounds = v),
            Number<Preferences>("sound_flood", "Milliseconds before the same sound plays again. sound_flood_together says how many different ones may play in that time", p => p.SoundGap, (p, v) => p.SoundGap = v, 0, 5000),
            Number<Preferences>("sound_flood_together", "How many different sounds may play together, within the time of sound_flood", p => p.SoundsTogether, (p, v) => p.SoundsTogether = v, 1, 20),
            Number<Preferences>("alert_flood", "Milliseconds between sounds of mentions and private messages", p => p.AlertGap, (p, v) => p.AlertGap = v, 0, 5000),
            Switch<Preferences>("sound_hidden", "Plays the sounds of joins, parts, quits and nick changes that aren't shown", p => p.SoundsHiddenEvents, (p, v) => p.SoundsHiddenEvents = v),
            Switch<Preferences>("sound_important", "Important sounds play however soon they come", p => p.AlwaysPlaysImportant, (p, v) => p.AlwaysPlaysImportant = v),
            Switch<Preferences>("sound_quiet_floods", "Goes quiet when many mentions and private messages come at once", p => p.QuietsFloods, (p, v) => p.QuietsFloods = v),
            Number<Preferences>("sound_flood_count", "How many make a flood", p => p.FloodCount, (p, v) => p.FloodCount = v, 1, 100),
            Number<Preferences>("sound_flood_seconds", "The seconds they are counted in", p => p.FloodSeconds, (p, v) => p.FloodSeconds = v, 1, 600),
            Number<Preferences>("sound_flood_lull", "How many quiet seconds end a flood", p => p.FloodLull, (p, v) => p.FloodLull = v, 1, 600),
            Switch<Preferences>("sound_missed", "Plays one sound for mentions and private messages that were missed", p => p.PlaysMissedSound, (p, v) => p.PlaysMissedSound = v),
            Switch<Preferences>("sound_missed_all", "Plays the sound of every mention and private message that was missed", p => p.PlaysEveryMissed, (p, v) => p.PlaysEveryMissed = v),
            Switch<Preferences>("sound_reading", "Plays the sounds of mentions and private messages in the buffer that you are reading", p => p.PlaysWhenReading, (p, v) => p.PlaysWhenReading = v),
            Number<Preferences>("missed_minutes", "How many minutes old a message is when it counts as missed", p => p.MissedMinutes, (p, v) => p.MissedMinutes = v, 0, 1440),
            Switch<Preferences>("notifications", "Shows notifications", p => p.ShowsNotifications, (p, v) => p.ShowsNotifications = v),
            Switch<Preferences>("show_away", "Shows in channels when people go away and come back. Their sound plays only where it is shown. A channel can have its own choice", p => p.ShowsAway, (p, v) => p.ShowsAway = v),
            Switch<Preferences>("show_away_message", "Tells the away message too when someone goes away, and when you do", p => p.ShowsAwayMessage, (p, v) => p.ShowsAwayMessage = v),
            Switch<Preferences>("show_hosts", "Shows hosts in joins, parts and quits", p => p.ShowsHosts, (p, v) => p.ShowsHosts = v),
            Text<Preferences>("spelling_language", "Language to check spelling in, such as en-US, or empty for the system's", p => p.SpellingLanguage, (p, v) => p.SpellingLanguage = v.Trim()),
            List<Preferences>("spelling_words", "Words that are spelled right", p => p.SpellingWords, (p, v) => p.SpellingWords = v),
            Number<Preferences>("tree_width", "Width of the buffer list", p => p.TreeWidth, (p, v) => p.TreeWidth = v, 80, 1000),
            Number<Preferences>("nicklist_width", "Width of the nick list", p => p.NickListWidth, (p, v) => p.NickListWidth = v, 60, 1000),
            Choice<Preferences, Side>("tree_side", "Where the buffer list is: left or right of the messages", p => p.TreeSide, (p, v) => p.TreeSide = v),
            Choice<Preferences, Side>("nicklist_side", "Where the nick list is: left or right of the messages", p => p.NickListSide, (p, v) => p.NickListSide = v),
            Switch<Preferences>("hide_lists_when_narrow", "While the window is too narrow, the nick list goes away, and then the buffer list. They are back when there is room", p => p.HidesListsWhenNarrow, (p, v) => p.HidesListsWhenNarrow = v),
            Choice<Preferences, TreeFilter>("tree_filter", "What the buffer list has: all, or unread for what has something new, is open or is pinned", p => p.TreeFilter, (p, v) => p.TreeFilter = v),
            Choice<Preferences, PeopleOrder>("nicklist_order", "What the nick list goes by: role, name, or spoke for who said something last", p => p.PeopleOrder, (p, v) => p.PeopleOrder = v),
            Switch<Preferences>("nicklist_headings", "In the order of roles, the name of each role is above the first who has it", p => p.HasRoleHeadings, (p, v) => p.HasRoleHeadings = v),
            Switch<Preferences>("nicklist_count", "Shows how many people and ops there are above the nick list", p => p.CountsPeople, (p, v) => p.CountsPeople = v),
            Number<Preferences>("box_lines", "How many lines the message box grows to", p => p.BoxLines, (p, v) => p.BoxLines = v, 1, 30),
            Number<Preferences>("box_lines_least", "How many lines the message box has at least", p => p.BoxLinesAtLeast, (p, v) => p.BoxLinesAtLeast = v, 1, 30),
            Number<Preferences>("topic_lines", "How many lines of the topic are above the messages. All of it shows while you are in it", p => p.TopicLines, (p, v) => p.TopicLines = v, 1, 10),
            Number<Preferences>("message_width", "The widest that lines of messages get, in characters, or 0 for the width of the list", p => p.MessageWidth, (p, v) => p.MessageWidth = v is > 0 and < 20 ? 20 : v, 0, 500),
            Switch<Preferences>("show_menubar", "Shows the menu bar. Off, Alt and F10 bring it out", p => p.ShowsMenuBar, (p, v) => p.ShowsMenuBar = v),
            Switch<Preferences>("nick_button", "A button with your nick beside the message box, to change it or go away with the mouse", p => p.ShowsNickButton, (p, v) => p.ShowsNickButton = v),
            Switch<Preferences>("link_cards", "Shows the title and picture of a page while you point at its link. The site sees your address, or that of your proxy", p => p.ShowsLinkCards, (p, v) => p.ShowsLinkCards = v),
            Switch<Preferences>("keep_dialog_sizes", "Dialogs open in the size that you gave them", p => p.KeepsDialogSizes, (p, v) => p.KeepsDialogSizes = v),
            Switch<Preferences>("notify_spoken", "Notifications pop up also for what a screen reader has just read", p => p.PopsUpSpoken, (p, v) => p.PopsUpSpoken = v),
            Switch<Preferences>("notify_kicks", "Notifies you when you are kicked", p => p.NotifiesKicks, (p, v) => p.NotifiesKicks = v),
            Switch<Preferences>("notify_connection", "Notifies you when a connection is lost", p => p.NotifiesConnection, (p, v) => p.NotifiesConnection = v),
            Switch<Preferences>("notify_friends", "Notifies you when friends come online", p => p.NotifiesFriends, (p, v) => p.NotifiesFriends = v),
            Switch<Preferences>("notify_friends_offline", "Notifies you when friends go offline", p => p.NotifiesFriendsGone, (p, v) => p.NotifiesFriendsGone = v),
            Number<Preferences>("notify_check_time", "Minutes between checks of which friends are online, on servers that don't tell by themselves", p => p.FriendCheckMinutes, (p, v) => p.FriendCheckMinutes = v, 1, 60),
            Number<Preferences>("notify_whois_time", "Minutes between checks of whether a friend is away, with /whois, on servers that don't tell by themselves. 0 never checks", p => p.FriendWhoisMinutes, (p, v) => p.FriendWhoisMinutes = v, 0, 1440),
            Switch<Preferences>("notify_reactions", "Notifies you of reactions to your messages", p => p.NotifiesReactions, (p, v) => p.NotifiesReactions = v),
            Number<Preferences>("remind", "Minutes until the sound comes again for a mention or private message that waits, or 0 for never", p => p.RemindMinutes, (p, v) => p.RemindMinutes = v, 0, 1440),
            Number<Preferences>("remind_times", "How many times at most, or 0 for until you read it", p => p.RemindTimes, (p, v) => p.RemindTimes = v, 0, 100),
            Switch<Preferences>("notify_mentions", "Notifies you of mentions and highlight words", p => p.NotifiesMentions, (p, v) => p.NotifiesMentions = v),
            Switch<Preferences>("notify_private", "Notifies you of private messages", p => p.NotifiesPrivateMessages, (p, v) => p.NotifiesPrivateMessages = v),
            Switch<Preferences>("notify_login", "Notifies you when a login fails", p => p.NotifiesFailedLogins, (p, v) => p.NotifiesFailedLogins = v),
            Switch<Preferences>("notify_reconnect", "Notifies you when a network is connected again", p => p.NotifiesReconnects, (p, v) => p.NotifiesReconnects = v),
            Switch<Preferences>("notify_errors", "Notifies you of errors from the server and of trouble with a connection", p => p.NotifiesErrors, (p, v) => p.NotifiesErrors = v),
            Switch<Preferences>("notify_files", "Notifies you when a file transfer is over", p => p.NotifiesFiles, (p, v) => p.NotifiesFiles = v),
            Switch<Preferences>("notify_in_front", "Notifies you while AppleCat is in front too, for buffers that aren't open", p => p.NotifiesInFront, (p, v) => p.NotifiesInFront = v),
            Switch<Preferences>("sound_captions", "Shows what each sound is for in the status bar", p => p.ShowsSounds, (p, v) => p.ShowsSounds = v),
            Switch<Preferences>("speech_roles", "Says op, bot and the like before nicks in messages that are spoken as they come", p => p.SpeaksRoles, (p, v) => p.SpeaksRoles = v),
            Switch<Preferences>("nicklist_roles_first", "The nick list says op, bot and the like before the nick", p => p.ReadsRolesFirst, (p, v) => p.ReadsRolesFirst = v),
            Switch<Preferences>("full_contrast", "Shows times and other details in the same color as the rest", p => p.HasFullContrast, (p, v) => p.HasFullContrast = v),
            Switch<Preferences>("high_contrast", "Black and white with strong colors, whatever the system has", p => p.HasHighContrast, (p, v) => p.HasHighContrast = v),
            Switch<Preferences>("nick_shapes", "A shape before each nick, for telling people apart without colors", p => p.ShowsNickShapes, (p, v) => p.ShowsNickShapes = v),
            Switch<Preferences>("large_targets", "Taller buttons, check boxes and rows, which are easier to click", p => p.HasLargeTargets, (p, v) => p.HasLargeTargets = v),
            Switch<Preferences>("flash_window", "Shows a frame around the window for a moment when you are mentioned or written to", p => p.FlashesWindow, (p, v) => p.FlashesWindow = v),
            Switch<Preferences>("taskbar_count", "The program's button or icon shows how many mentions and private messages wait", p => p.ShowsWaitingOnTaskbar, (p, v) => p.ShowsWaitingOnTaskbar = v),
            Switch<Preferences>("always_on_top", "Keeps the windows in front of other programs", p => p.StaysOnTop, (p, v) => p.StaysOnTop = v),
            Switch<Preferences>("caps_lock_check", "Asks about Caps Lock after a message that was all in capitals", p => p.ChecksCapsLock, (p, v) => p.ChecksCapsLock = v),
            Switch<Preferences>("thick_focus", "Doubles the outline around what has the keyboard", p => p.HasThickFocus, (p, v) => p.HasThickFocus = v),
            Number<Preferences>("icon_menu_buffers", "How many recent buffers the menu of the program's icon has, or 0 for none. The system can remember their names", p => p.IconMenuBuffers, (p, v) => p.IconMenuBuffers = v, 0, 20),
            Switch<Preferences>("flash_taskbar", "Flashes the program's button on the taskbar", p => p.FlashesTaskbar, (p, v) => p.FlashesTaskbar = v),
        ]),

        .. In("dnd",
        [
            Texts<Preferences>("filters", "Texts that hide what others say, with ; between them. One with a * is what the whole message is like", p => p.Filters,
                (p, v) => Done(() => p.Filters = v)),
            Texts<Preferences>("speech_filters", "Texts that keep what others say from being spoken, with ; between them. It is still shown", p => p.SpeechFilters,
                (p, v) => Done(() => p.SpeechFilters = v)),
            new("dnd_hours", "The hours of each day when Do not disturb turns itself on, such as 22:00-07:00", [], p => p.QuietHours,
                (p, v) => DoNotDisturb.WhyNotHours(v) ?? Done(() => (p.QuietHours, p.QuietHoursBegan) = (v.Trim(), null))),
            Switch<Preferences>("dnd_away", "Marks you away during Do not disturb", p => p.QuietIsAway, (p, v) => p.QuietIsAway = v),
            Switch<Preferences>("dnd_notifications", "Do not disturb stops desktop notifications too", p => p.QuietStopsNotifications, (p, v) => p.QuietStopsNotifications = v),
            Switch<Preferences>("dnd_private", "Lets private messages through Do not disturb", p => p.QuietAllowsPrivate, (p, v) => p.QuietAllowsPrivate = v),
            List<Preferences>("dnd_allow", "The nicks that get through Do not disturb", p => p.QuietAllowed, (p, v) => p.QuietAllowed = v),
        ]),

        .. In("programs",
        [
            Choice<Preferences, ExecShell>("exec_shell", "What /exec runs commands with on Windows: cmd is the Command Prompt", p => p.ExecShell, (p, v) => p.ExecShell = v),
            new("exec_folder", "The folder that /exec runs commands in, or nothing for your own", [], p => p.ExecFolder,
                (p, v) => v.Length > 0 && !Path.IsPathFullyQualified(v) ? "Type the whole path of a folder" : Done(() => p.ExecFolder = v)),
            Choice<Preferences, ExecEnding>("exec_ending", "Says that a program ended: always, failed for only when its code isn't 0, or never", p => p.ExecEnding, (p, v) => p.ExecEnding = v),
            Number<Preferences>("exec_shown", "How many lines of one program /exec shows at most, or 0 for all", p => p.ExecShown, (p, v) => p.ExecShown = v, 0, 100_000),
            Number<Preferences>("exec_sent", "How many lines of one program /exec sends to others at most, or 0 for all", p => p.ExecSent, (p, v) => p.ExecSent = v, 0, 100_000),
        ]),

        .. In("writing",
        [
            new("usual_nick", "The nick that new networks begin with, or empty for the one of your first network", [], p => p.UsualNick,
                (p, v) => v.Any(char.IsWhiteSpace) ? "A nick has no spaces" : Done(() => p.UsualNick = v)),
            new("alternate_nick", "The nick to use when yours is taken, on networks that have none of their own. Several can have spaces between them", [], p => p.AlternateNicks,
                (p, v) => Done(() => p.AlternateNicks = string.Join(' ', v.Split((char[])[' ', ','], StringSplitOptions.RemoveEmptyEntries)))),
            Switch<Preferences>("absent_nicks", "Tells you when you write to someone who has left the channel", p => p.WarnsOfAbsent, (p, v) => p.WarnsOfAbsent = v),
            Switch<Preferences>("send_typing", "Tells others when you are typing", p => p.SendsTyping, (p, v) => p.SendsTyping = v),
            Switch<Preferences>("read_receipts", "Tells people in private chats that you read their messages, and shows when they read yours, if they use it too", p => p.SendsReadReceipts, (p, v) => p.SendsReadReceipts = v),
            Switch<Preferences>("ignore_on_server", "Has the server hold back private messages from those you ignore, on servers that can", p => p.IgnoresOnServer, (p, v) => p.IgnoresOnServer = v),
            Switch<Preferences>("offer_login", "Offers to log in when NickServ asks who you are and no login is set", p => p.OffersLogin, (p, v) => p.OffersLogin = v),
            Switch<Preferences>("spelling", "Checks spelling", p => p.ChecksSpelling, (p, v) => p.ChecksSpelling = v),
            Switch<Preferences>("reply_nick", "Starts a reply in a channel with the nick it is for", p => p.NamesInReplies, (p, v) => p.NamesInReplies = v),
            Switch<Preferences>("reply_quote", "Starts a reply with the message it answers, for people whose clients don't show that", p => p.QuotesReplies, (p, v) => p.QuotesReplies = v),
            Switch<Preferences>("suggestions", "Shows suggestions for commands, @nicks, #channels and :emoji as you type", p => p.ShowsSuggestions, (p, v) => p.ShowsSuggestions = v),
            Switch<Preferences>("speech_suggestions", "Speaks the first suggestion when you pause", p => p.SpeaksSuggestions, (p, v) => p.SpeaksSuggestions = v),
            Switch<Preferences>("suggestion_keys", "Says and shows which keys choose a suggestion", p => p.TellsSuggestionKeys, (p, v) => p.TellsSuggestionKeys = v),
            Switch<Preferences>("suggestion_enter", "Enter uses the first suggestion when you haven't chosen one, instead of sending", p => p.EnterTakesSuggestion, (p, v) => p.EnterTakesSuggestion = v),
            Switch<Preferences>("help_window", "What /help says about a name is in a window of its own, with links to more help, instead of in the message list", p => p.HelpOpensWindow, (p, v) => p.HelpOpensWindow = v),
            Switch<Preferences>("emoji_names", "Turns names such as :heart: into emoji as you type", p => p.WritesEmoji, (p, v) => p.WritesEmoji = v),
            Switch<Preferences>("sent_history_apart", "The Up key goes through what you sent in that buffer, not everywhere", p => p.KeepsSentApart, (p, v) => p.KeepsSentApart = v),
            new("nick_suffix", "What Tab puts after a nick at the start of a message, such as : or ,", [], p => p.NickSuffix,
                (p, v) => v.Length > 5 ? "nick_suffix has up to 5 characters" : Done(() => p.NickSuffix = v.Trim())),
            Number<Preferences>("paste_verify_lines", "Asks before sending a text that makes this many messages or more, or 0 for never", p => p.PasteAsksFrom, (p, v) => p.PasteAsksFrom = v, 0, 1000),
            Choice<Preferences, LongPaste>("paste_long", "What happens with such a text: ask, upload to the server or your upload site, one line, send, or paste site. Asks where that isn't possible", p => p.LongPaste, (p, v) => p.LongPaste = v),
            new("paste_site", $"The web site for long texts: {string.Join(", ", PasteSite.Known)}, the address of another, {PasteSite.PrivateBinWord} and the address of one that runs PrivateBin, or none. Anyone who has the link can read what is there", [.. PasteSite.Known, PasteSite.None], p => p.PasteSite,
                (p, v) => PasteSite.WhyNot(v) ?? Done(() => p.PasteSite = v.Trim() is { Length: > 0 } site ? site : PasteSite.None)),
            Text<Preferences>("paste_field", "What a paste site of your own calls the text in its form, or nothing when it takes the text as it is", p => p.PasteField, (p, v) => p.PasteField = v),
            Number<Preferences>("paste_days", "After how many days the paste site should delete a text. Sites that have only certain times take the next longer one, and some decide themselves", p => p.PasteDays, (p, v) => p.PasteDays = v, 1, 365),
            Mark("split_line_end", "What to put where a message too long for one line is broken, such as ..., or nothing", p => p.SplitLineEnd, (p, v) => p.SplitLineEnd = v),
            Mark("split_line_start", "What the rest of such a message starts with, or nothing", p => p.SplitLineStart, (p, v) => p.SplitLineStart = v),
            Switch<Preferences>("back_on_message", "Marks you back when you send a message. Notices, messages to services and what scripts say don't count", p => p.ReturnsOnWriting, (p, v) => p.ReturnsOnWriting = v),
            Choice<Preferences, SkinTone>("emoji_skin_tone", "The skin tone of the emoji that you write", p => p.SkinTone, (p, v) => p.SkinTone = v),
            Switch<Preferences>("tab_completion", "Tab completes names and commands", p => p.TabCompletes, (p, v) => p.TabCompletes = v),
            Text<Preferences>("quit_message", "What others see when you leave a network", p => p.QuitMessage, (p, v) => p.QuitMessage = v),
            Text<Preferences>("part_message", "What others see when you leave a channel", p => p.PartMessage, (p, v) => p.PartMessage = v),
            Text<Preferences>("kick_message", "The reason for a kick when you type none", p => p.KickMessage, (p, v) => p.KickMessage = v),
            Text<Preferences>("away_message", "What others see when you are away and typed no reason", p => p.AwayMessage, (p, v) => p.AwayMessage = v),
            new("away_nick", "The nick to have while you are away, where $N is your usual one, or empty to keep it", [], p => p.AwayNick,
                (p, v) => Variables.WhyNotAwayNick(v) ?? Done(() => p.AwayNick = v)),
            Text<Preferences>("autoaway_message", "What others see when AppleCat marks you away by itself, or nothing for the same", p => p.AutoAwayMessage, (p, v) => p.AutoAwayMessage = v),
            Number<Preferences>("auto_away", "After how many minutes without the keyboard or mouse you are marked away, or 0 for never", p => p.AutoAwayMinutes, (p, v) => p.AutoAwayMinutes = v, 0, 1440),
            Switch<Preferences>("away_on_lock", "Marks you away while the computer is locked", p => p.IsAwayWhenLocked, (p, v) => p.IsAwayWhenLocked = v),
            Switch<Preferences>("away_answer", "Answers private messages while you are away, each person once until you are back", p => p.AnswersWhenAway, (p, v) => p.AnswersWhenAway = v),
            Text<Preferences>("away_answer_text", $"What they are answered, such as {Preferences.UsualAwayAnswer}", p => p.AwayAnswer, (p, v) => p.AwayAnswer = v),
            Number<Preferences>("away_answer_again", "After how many minutes the same person is answered again, or 0 for once until you are back", p => p.AwayAnswerAgainMinutes, (p, v) => p.AwayAnswerAgainMinutes = v, 0, 1440),
            Number<Preferences>("away_answer_most", "How many people are answered at most within away_answer_seconds. The others are when they write again", p => p.AwayAnswersAtMost, (p, v) => p.AwayAnswersAtMost = v, 1, 100),
            Number<Preferences>("away_answer_seconds", "The time that away_answer_most is for", p => p.AwayAnswerSpanSeconds, (p, v) => p.AwayAnswerSpanSeconds = v, 1, 3600),
            Number<Preferences>("away_answer_newer", "Answers only messages from the last so many minutes, not older ones that a bouncer kept", p => p.AwayAnswerNewerThanMinutes, (p, v) => p.AwayAnswerNewerThanMinutes = v, 1, 1440),
            Number<Preferences>("away_announce_gap", "For how many minutes a channel isn't told again that you go away, or 0 to tell it every time", p => p.AwayNewsGapMinutes, (p, v) => p.AwayNewsGapMinutes = v, 0, 1440),
            Text<Preferences>("away_announce_text", $"What the channels that you chose with /awaytell are told when you go away, such as {Preferences.UsualAwayNews}", p => p.AwayNews, (p, v) => p.AwayNews = v),
            Text<Preferences>("back_announce_text", $"What the channels are told when you are back, such as {Preferences.UsualBackNews}", p => p.BackNews, (p, v) => p.BackNews = v),
            Switch<Preferences>("auto_away_bouncers", "Marks you away on bouncers too", p => p.AutoAwayOnBouncers, (p, v) => p.AutoAwayOnBouncers = v),
            Switch<Preferences>("channels_rejoin_unavailable", "Tries again every five minutes to join a channel that the server says is unavailable for now, as after a netsplit", p => p.RejoinsUnavailable, (p, v) => p.RejoinsUnavailable = v),
            Switch<Preferences>("rejoin_after_kick", "Joins a channel again after a kick, once", p => p.RejoinsAfterKick, (p, v) => p.RejoinsAfterKick = v),
            Switch<Preferences>("keep_left_channels", "Keeps a channel open after you leave it. /close closes it", p => p.KeepsLeftChannels, (p, v) => p.KeepsLeftChannels = v),
            BanType(),
            .. CtcpReplies.Known.Where(n => n != "CLIENTINFO").Select(n => Text<Preferences>(
                CtcpText.SettingOf(n), $"The reply to CTCP {n}, or nothing for none", p => p.CtcpReplies.GetValueOrDefault(n) ?? "", (p, v) => p.CtcpReplies = p.CtcpReplies.SetItem(n, v))),
        ]),

        .. In("history",
        [
            Switch<Preferences>("keep_history", "Keeps messages on this computer", p => p.KeepsHistory, (p, v) => p.KeepsHistory = v),
            Number<Preferences>("history_days", "How many days to keep them, or 0 for always", p => p.HistoryDays, (p, v) => p.HistoryDays = v, 0, 36500),
            Number<Preferences>("event_days", "How many days to keep joins, parts, modes and the like, or 0 for as long as messages", p => p.EventDays, (p, v) => p.EventDays = v, 0, 36500),
            Number<Preferences>("history_size", "How many megabytes the history can take, or 0 for any number. The oldest goes first", p => p.HistoryMegabytes, (p, v) => p.HistoryMegabytes = v, 0, 1000000),
            Choice<Preferences, ClosedHistory>("history_closed", "What becomes of a buffer's history on this computer when you close it: keep, delete, or ask each time", p => p.ClosedHistory, (p, v) => p.ClosedHistory = v),
            Switch<Preferences>("history_messages_only", "Brings only what people said when you go back in a buffer, and not joins, parts and the like", p => p.LoadsOnlyMessages, (p, v) => p.LoadsOnlyMessages = v),
            Switch<Preferences>("upload_clean_pictures", "Removes what is hidden in JPEG, PNG and GIF pictures before they are uploaded: where and when they were taken, with what, and the like. Other pictures and films that have such data aren't sent until you say so", p => p.CleansPictures, (p, v) => p.CleansPictures = v),
            new("upload_site", $"A web site that takes files on networks that don't, and answers with the link: {string.Join(", ", UploadSite.Known)}, the address of another, or the program that a site runs and its address. It gets the files and sees your address, or that of your proxy", [.. UploadSite.Known, .. UploadSite.Programs, UploadSite.None], p => p.UploadSite,
                (p, v) => UploadSite.WhyNot(v) ?? Done(() => p.UploadSite = v.Trim() is UploadSite.None ? "" : v.Trim())),
            Switch<Preferences>("upload_prefer_site", "Sends files to the upload site also on networks that take files themselves", p => p.UploadsToSiteFirst, (p, v) => p.UploadsToSiteFirst = v),
            Text<Preferences>("upload_field", "What an upload site that AppleCat doesn't know calls the file in its form", p => p.UploadField, (p, v) => p.UploadField = v),
            new("upload_headers", $"Headers that such a site wants, with ; between two. {UploadSite.KeyPlace} stands for the key", [], p => p.UploadHeaders, (p, v) => UploadSite.WhyNotHeaders(v) ?? Done(() => p.UploadHeaders = v.Trim())),
            new("upload_fields", $"More fields of the form that such a site wants, with ; between two. {UploadSite.KeyPlace} stands for the key", [], p => p.UploadFields, (p, v) => UploadSite.WhyNotFields(v) ?? Done(() => p.UploadFields = v.Trim())),
            new("upload_link", "Where the link is in the answer of such a site, or nothing for the first link in it", [], p => p.UploadLink, (p, v) => UploadSite.WhyNotLink(v) ?? Done(() => p.UploadLink = v.Trim())),
            Number<Preferences>("history_fetch", "How many messages of each buffer to ask the server for after you were away, or 0 for none", p => p.HistoryFetch, (p, v) => p.HistoryFetch = v, 0, 10000),
            Switch<Preferences>("keep_encrypted", "Keeps messages of encrypted channels and chats too, as text that anyone with your files can read", p => p.KeepsEncrypted, (p, v) => p.KeepsEncrypted = v) with { IsForUser = true },
            Switch<Preferences>("notify_encrypted", "Shows what encrypted messages say in notifications", p => p.NotifiesEncrypted, (p, v) => p.NotifiesEncrypted = v) with { IsForUser = true },
            Switch<Preferences>("scripts_read_encrypted", "Lets scripts and plugins see encrypted channels and chats. Only you can change this, no script can", p => p.ScriptsReadEncrypted, (p, v) => p.ScriptsReadEncrypted = v) with { IsForUser = true },
            Choice<Preferences, OtrAnswer>("otr_answer", "Who gets an answer when they want to talk Off-the-Record. The others you are asked about, except with no one", p => p.OtrAnswer, (p, v) => p.OtrAnswer = v) with { IsForUser = true },
            Switch<Preferences>("fish_ecb", "Reads FiSH messages in the older ECB form, which shows when parts of messages are the same", p => p.ReadsFishEcb, (p, v) => p.ReadsFishEcb = v) with { IsForUser = true },
            Switch<Preferences>("keep_events", "Keeps joins, parts, modes and the like with the messages", p => p.KeepsEvents, (p, v) => p.KeepsEvents = v),
            Number<Preferences>("scrollback_lines", "How many lines of a buffer are held at most. The history on this computer has the rest", p => p.ScrollbackLines, (p, v) => p.ScrollbackLines = v, 200, 100000),
            Switch<Preferences>("log", "Writes channels and chats to text files too", p => p.WritesLogs, (p, v) => p.WritesLogs = v),
            new("log_folder", "Where the text files go, or nothing for the default folder", [], p => p.LogFolder,
                (p, v) => v.Length > 0 && !Path.IsPathFullyQualified(v) ? "Type the whole path of a folder" : Done(() => p.LogFolder = v)),
            new("file_folder", "Where received files go, or nothing for Downloads", [], p => p.FileFolder,
                (p, v) => v.Length > 0 && !Path.IsPathFullyQualified(v) ? "Type the whole path of a folder" : Done(() => p.FileFolder = v)),
            Switch<Preferences>("file_encryption", "Encrypts files and direct chats that you start. Not every client can do that", p => p.EncryptsDcc, (p, v) => p.EncryptsDcc = v),
            Choice<Preferences, FileWay>("file_connection", "For files and direct chats that you start: listen for them to connect, or connect to them", p => p.FileWay, (p, v) => p.FileWay = v),
            new("file_ports", "The ports to listen on for files, such as 5000-5010, or nothing for any", [], p => p.FilePorts,
                (p, v) => v.Length > 0 && FileTransfers.Ports(v) is null ? "Type ports from 1024 to 65535, such as 5000-5010" : Done(() => p.FilePorts = v)),
            new("file_address", "The address that others connect to for files, or nothing for this computer's own", [], p => p.FileAddress,
                (p, v) => v.Length > 0 && !System.Net.IPAddress.TryParse(v, out _) ? "Type an address in numbers, such as 203.0.113.5" : Done(() => p.FileAddress = v)),
            new("log_name", "What the text files are called, with folders. There are " + LogStyle.AllWords, ["{network}/{name}.log", "{network}/{name}/{year}-{month}-{day}.log"], p => p.LogName,
                (p, v) => LogStyle.WhyNotName(v) ?? Done(() => p.LogName = v)),
            Number<Preferences>("log_size", "How many megabytes a text file gets before the next one is started, or 0 for no limit", p => p.LogMegabytes, (p, v) => p.LogMegabytes = v, 0, 10000),
            Number<Preferences>("log_days", "How many days a text file stays after its last line, or 0 for always. Then it is deleted", p => p.LogDays, (p, v) => p.LogDays = v, 0, 36500),
            new("log_timestamp", "The time before each line in the text files, or nothing for none", [], p => p.LogTime, (p, v) => LogStyle.WhyNotTime(v) ?? Done(() => p.LogTime = v)),
            Of("log_levels", "Lines that go in the text files", p => p.LogLevels, (p, v) => p.LogLevels = v, Levels.All),
            Switch<Preferences>("log_networks", "Writes what the network itself says to a text file too", p => p.LogsNetworks, (p, v) => p.LogsNetworks = v),
            Switch<Preferences>("log_formatting", "Keeps the characters for colors, bold and the like in the text files", p => p.LogsFormatting, (p, v) => p.LogsFormatting = v),
            Switch<Preferences>("log_marks", "A line in the text files when one is opened or closed, and when a new day starts", p => p.LogsMarks, (p, v) => p.LogsMarks = v),
            Choice<Preferences, UpdateCheck>("update_check", "When to look for newer versions of AppleCat", p => p.UpdateCheck, (p, v) => p.UpdateCheck = v),
            Choice<Preferences, UpdateCheck>("update_scripts", "When to look for newer versions of the scripts and plugins you have", p => p.ExtensionCheck, (p, v) => p.ExtensionCheck = v),
            Switch<Preferences>("update_window", "Opens the window with what is new when there is a newer version, instead of only telling of it", p => p.OpensUpdates, (p, v) => p.OpensUpdates = v),
            Switch<Preferences>("show_whats_new", "Shows what changed at the first start after an update", p => p.ShowsWhatIsNew, (p, v) => p.ShowsWhatIsNew = v),
            Choice<Preferences, UpdateChannel>("update_channel", "What AppleCat updates to: stable releases, or dev for development builds too, which are newer and may have bugs",
                p => p.TakesDevBuilds ? UpdateChannel.Dev : UpdateChannel.Stable, (p, v) => p.UpdateChannel = v),
            Switch<Preferences>("confirm_exit", "Asks before AppleCat closes while it is connected", p => p.AsksBeforeExit, (p, v) => p.AsksBeforeExit = v),
            Switch<Preferences>("keep_running", "Closing the window leaves AppleCat running", p => p.KeepsRunning, (p, v) => p.KeepsRunning = v),
        ]),
        .. In("sounds",
        [
            new("sound_profile", "Which sounds are on: default, essentials, conversations, channels, comings and goings, everything, or one of your own profiles",
                [.. SoundProfiles.BuiltIn.Select(p => p.Name)], p => SoundProfiles.Current(p).Name,
                (p, v) => (SoundProfiles.Use(p, v.Replace('_', ' ')) ?? SoundProfiles.Use(p, v)) is null ? $"There is no sound profile {v}. /soundprofile lists them" : null),
            Switch<Preferences>("person_sounds_everywhere", "People with a sound of their own are heard from every buffer, also when other sounds only play for the open one", p => p.PersonSoundsEverywhere, (p, v) => p.PersonSoundsEverywhere = v),
            Switch<Preferences>("person_sounds_muted", "People with a sound of their own are heard where you turned sounds off too", p => p.PersonSoundsWhereMuted, (p, v) => p.PersonSoundsWhereMuted = v),
            Choice<Preferences, MentionSound>("person_sounds_mention", "What plays when someone with a sound of their own mentions you", p => p.PersonSoundsOnMention, (p, v) => p.PersonSoundsOnMention = v),
            new("person_sounds", "Sounds for messages of certain people, with ; between them, such as: ann = private; bob = join -in #cats. /personsound has examples", [], p => PersonSounds.Write(p.SoundsOfPeople, "; "),
                (p, v) => PersonSounds.Read(v, out var sounds) ?? Done(() => p.SoundsOfPeople = sounds))
            {
                Entries = p => [.. p.SoundsOfPeople.Select(s => PersonSounds.Write([s], ""))],
                Keep = (p, all) => PersonSounds.Read(string.Join("; ", all), out var sounds) ?? Done(() => p.SoundsOfPeople = sounds),
            },
            .. Sounds.All.Select(s => new NamedSetting<Preferences>($"sound.{s.File}", $"The sound for: {s.Name}", OnOff,
                p => Sounds.IsOn(p, s.Event) ? "on" : "off",
                (p, v) => Turned(v, Sounds.IsOn(p, s.Event)) is not { } isOn ? $"sound.{s.File} is on or off" : Done(() => SoundProfiles.Turn(p, s.Event, isOn)))
            {
                IsSwitch = true,
            }),
            .. Sounds.All.Select(s => new NamedSetting<Preferences>($"sound_file.{s.File}", $"Your own file for: {s.Name}", [],
                p => p.SoundFiles.GetValueOrDefault(s.Event, ""),
                (p, v) => v.Length == 0 ? Done(() => p.SoundFiles.Remove(s.Event))
                    : !File.Exists(v) ? $"There is no file {v}"
                    : !OwnSounds.IsSound(v) ? $"Sounds can be {Phrases.Join(OwnSounds.Kinds)} files, which play on every system" : Done(() => p.SoundFiles[s.Event] = v))),
        ]),
    ];

    /// <summary>Settings of the program that a network can have its own value for.</summary>
    public static ImmutableArray<NamedSetting<Preferences>> Overridable { get; } =
    [
        .. new[]
        {
            "speech_open", "speech_mentions", "speech_private", "speech_own", "speech_formatting", "speech_connection", "speech_friends", "speech_typing", "speech_typing_background", "speech_away", "speech_away_background", "speech_summary", "speech_servers", "speech_busy_count", "speech_busy_seconds", "show_capabilities", "show_greeting", "show_server_support", "speech_topic_on_join",
            "highlight_nick", "notify_mentions", "notify_private", "notify_login", "notify_reconnect", "invite_ask", "show_topic_on_join", "away_reply_once", "history_fetch", "ip_version", "ipv4_fallback", "local_address", "connect_timeout", "reconnect_seconds", "reconnect_longest", "reconnect_tries", "rejoin_channels", "ping_seconds", "ping_timeout", "send_delay", "send_at_once", "smart_filter",
            "notify_kicks", "notify_connection", "notify_friends", "notify_reactions", "notify_encrypted",
            "link_titles", "show_hosts", "group_traffic", "notify_errors", "show_away", "show_away_message", "show_motd", "names_on_join", "names_columns", "names_max_columns", "names_max_width", "autocreate_own_query", "autocreate_query_level", "autofocus_query", "focus_joined", "join_on_invite", "rejoin_after_kick",
            "back_on_message", "away_answer", "away_answer_text", "away_answer_again",
            "show_bouncers", "ban_type", "show_joins_once", "show_quit_once", "show_own_nickchange_once", "show_away_once", "show_modes_in_words", "show_extended_join", "show_account_notify", "query_track_nick_changes", "auto_whowas", "channel_sync", "channel_max_who_sync", "account_max_chase", "notify_check_time", "notify_whois_time", "names_on_join_limit", "join_auto_chans_on_invite", "channels_rejoin_unavailable", "kick_first_on_kickban", "knockout_time", "max_wildcard_modes", "opermode", "notice_channel_context", "wall_format", "route_errors", "route_channel_errors", "route_wallops", "route_invites", "keep_encrypted", "keep_events",
        }.Select(n => Program.First(o => o.Name == n)),
    ];

    public static ImmutableArray<NamedSetting<NetworkConfig>> Network { get; } =
    [
        Text<NetworkConfig>("name", "What you call it", c => c.Name, (c, v) => c.Name = v),
        Text<NetworkConfig>("address", "The server's address", c => c.Host, (c, v) => c.Host = v),
        Number<NetworkConfig>("port", "The server's port", c => c.Port, (c, v) => c.Port = v, 1, 65535),
        Switch<NetworkConfig>("tls", "Encrypts the connection", c => c.UseTls, (c, v) => c.UseTls = v),
        new("trusted_certificates", "Fingerprints of the server's certificates to trust, even ones that have expired or that the server made itself. No others are taken then. Nothing to need a valid certificate", [],
            c => string.Join(' ', c.AcceptedCertificates),
            KeepFingerprints)
        {
            Entries = c => c.AcceptedCertificates,
            Keep = (c, all) => KeepFingerprints(c, string.Join(' ', all)),
            IsOfWords = true,
        },
        Switch<NetworkConfig>("connect_at_start", "Connects when AppleCat starts", c => c.ConnectAtStart, (c, v) => c.ConnectAtStart = v),
        Text<NetworkConfig>("nick", "Your nick", c => c.Nick, (c, v) => c.Nick = v),
        List<NetworkConfig>("other_nicks", "Nicks to use when it is taken", c => c.OtherNicks, (c, v) => c.OtherNicks = v),
        List<NetworkConfig>("known_people", "People whose private messages never wait, besides your friends", c => c.Known, (c, v) => c.Known = v),
        Text<NetworkConfig>("user_name", "The name before the @ in your address", c => c.UserName, (c, v) => c.UserName = v),
        Text<NetworkConfig>("real_name", "Your real name, or whatever you like there", c => c.RealName, (c, v) => c.RealName = v),
        Switch<NetworkConfig>("answer_nickserv", "Logs in again when NickServ asks who you are", c => c.AnswersNickServ, (c, v) => c.AnswersNickServ = v),
        Choice<NetworkConfig, LoginKind>("login", "How to log in. /network modify -sasl_password takes the password", c => c.Login, (c, v) => c.Login = v),
        Text<NetworkConfig>("account", "The account to log in to", c => c.Account, (c, v) => c.Account = v),
        Text<NetworkConfig>("services_host", "Where NickServ has to answer from to get your password, or nothing for the first that answers", c => c.NickServAddress, (c, v) => c.NickServAddress = v),
        Text<NetworkConfig>("certificate_file", "The certificate to log in with", c => c.CertificateFile, (c, v) => c.CertificateFile = v),
        Choice<NetworkConfig, SaslMethod>("sasl_method", "How the password is used: the best way that the server has, or only one of them", c => c.SaslMethod, (c, v) => c.SaslMethod = v),
        Switch<NetworkConfig>("connect_without_login", "Stays connected when logging in fails. Others may then see your address", c => c.ConnectsWithoutLogin, (c, v) => c.ConnectsWithoutLogin = v),
        Text<NetworkConfig>("nickserv_name", "Whom to tell the password, where that isn't NickServ, such as Q@CServe.quakenet.org", c => c.NickServName, (c, v) => c.NickServName = v),
        Text<NetworkConfig>("nickserv_command", "What to tell it, such as AUTH $account $password. Nothing for IDENTIFY", c => c.NickServCommand, (c, v) => c.NickServCommand = v),
        new("server_options", "What is special about connecting to the first server: -4 or -6 for only that kind of address, and -host for the address of this computer to use", ["-4", "-6"], c => c.ServerOptions,
            (c, v) => v.Length > 0 && ServerEntry.Read($"x {v}") is not { Port: null, UsesTls: null } ? "Type -4, -6, or -host and one of this computer's addresses" : Done(() => c.ServerOptions = v.Trim())),
        Texts<NetworkConfig>("other_servers", "Other servers to try when that one can't be reached, with ; between them, such as irc2.example.org 6697", c => c.OtherServers,
            (c, v) => v.Find(o => ServerEntry.Read(o) is null) is { } wrong ? $"{wrong} isn't an address with a port" : Done(() => c.OtherServers = v)),
        Switch<NetworkConfig>("reconnect", "Connects again after losing the connection", c => c.Reconnects, (c, v) => c.Reconnects = v),
        Number<NetworkConfig>("join_delay", "Seconds to wait after connecting, before the commands and joining channels", c => c.JoinDelay, (c, v) => c.JoinDelay = v, 0, 600),
        Choice<NetworkConfig, NetworkPace>("send_speed", "How fast to send, so that the server doesn't take it for a flood. Normal is what send_delay and send_at_once say", c => c.Pace, (c, v) => c.Pace = v),
        List<NetworkConfig>("disabled_extensions", "IRCv3 extensions not to use there, such as echo-message", c => c.UnwantedCapabilities, (c, v) => c.UnwantedCapabilities = v),
        Switch<NetworkConfig>("bouncer_certificate", "Logs in to soju with the certificate instead of the password", c => c.UsesBouncerCertificate, (c, v) => c.UsesBouncerCertificate = v),
        Switch<NetworkConfig>("share_mutes", "Mutes buffers in all programs that use this soju", c => c.SharesMutes, (c, v) => c.SharesMutes = v),
        Switch<NetworkConfig>("share_pins", "Pins buffers in all programs that use this soju", c => c.SharesPins, (c, v) => c.SharesPins = v),
        Choice<NetworkConfig, BouncerKind>("bouncer", "The bouncer it goes through", c => c.Bouncer, (c, v) => c.Bouncer = v),
        Text<NetworkConfig>("bouncer_user", "Your user name on the bouncer", c => c.BouncerUser, (c, v) => c.BouncerUser = v),
        Text<NetworkConfig>("bouncer_network", "The network's name on the bouncer", c => c.BouncerNetwork, (c, v) => (c.BouncerNetwork, c.BouncerNetworkId) = (v, "")),
        Choice<NetworkConfig, PlaybackRange>("playback", "How much of what ZNC kept to get: what you missed, everything or nothing", c => c.Playback, (c, v) => c.Playback = v),
        Switch<NetworkConfig>("clear_playback", "Has ZNC forget what it has played. Your other devices then can't get it", c => c.ClearsPlayback, (c, v) => c.ClearsPlayback = v),
        Text<NetworkConfig>("device", "This computer's name for bouncers", c => c.Device, (c, v) => c.Device = v),
        Choice<NetworkConfig, ProxyUse>("proxy", "Goes through a proxy of its own. Off, through none. Default is as in the settings", c => c.ProxyUse, (c, v) => c.ProxyUse = v),
        Choice<NetworkConfig, ProxyKind>("proxy_kind", "What sort of proxy", c => c.ProxyKind, (c, v) => c.ProxyKind = v),
        Text<NetworkConfig>("proxy_address", "The proxy's address", c => c.ProxyHost, (c, v) => c.ProxyHost = v),
        Number<NetworkConfig>("proxy_port", "The proxy's port", c => c.ProxyPort, (c, v) => c.ProxyPort = v, 1, 65535),
        Text<NetworkConfig>("proxy_user", "Your user name on the proxy", c => c.ProxyUser, (c, v) => c.ProxyUser = v),
        Text<NetworkConfig>("user_modes", "Your own modes to set after connecting, such as +ix", c => c.UserModes, (c, v) => c.UserModes = v),
        Texts<NetworkConfig>("commands", "What to do after connecting, with ; between commands", c => c.CommandsOnConnect, (c, v) => Done(() => c.CommandsOnConnect = v)),
        new("encoding", "What older messages that aren't UTF-8 are written in, or nothing for Western European", [], c => c.OldEncoding,
            (c, v) => ChatNetwork.WhyNotEncoding(v) ?? Done(() => c.OldEncoding = v)),
        Switch<NetworkConfig>("encoding_out", "Writes messages in that too, where others can't read UTF-8", c => c.SendsOldEncoding, (c, v) => c.SendsOldEncoding = v),
        Text<NetworkConfig>("spoken_name", "What the network is called in speech, or nothing for its name", c => c.SpokenName, (c, v) => c.SpokenName = v),
        new("color", "A color that marks the network and its buffers in lists: a name such as blue, or a number such as #0080FF. Nothing for none", [], c => c.Color,
            (c, v) => NickColors.WhyNot(v) ?? Done(() => c.Color = NickColors.Kept(v))),
        Texts<NetworkConfig>("person_colors", "Colors for certain nicks there, with ; between them, such as: ann = purple; bob = #FF8800", c => NickColors.Write(c.NickColors),
            (c, v) => NickColors.Read(v, out var colors) ?? Done(() => c.NickColors = colors)),
        Switch<NetworkConfig>("speech", "Speech. Mentions are spoken either way", c => c.Spoken.IsOn ?? true, (c, v) => c.Spoken.IsOn = v ? null : false),
        Switch<NetworkConfig>("speech_background", "Speech while AppleCat is in the background, if it is on in the settings", c => c.Spoken.InBackground ?? true, (c, v) => c.Spoken.InBackground = v ? null : false),
        Own("speech_channels", "Speaks messages in its channels that aren't open", p => p.SpeaksOtherChannels, c => c.Spoken.WhenNotOpen, (c, v) => c.Spoken.WhenNotOpen = v),
        .. SpeechFormats.Speech.All.Select(f => new NamedSetting<NetworkConfig>($"speech_format.{f.Name}", $"Speech format there, {f.Label.ToLowerInvariant()}. Nothing for the one in the settings", [],
            c => f.Read(c.SpeechFormats), (c, v) => SpeechFormats.WhyNot(v) ?? Done(() => f.Write(c.SpeechFormats, v)))),
        Switch<NetworkConfig>("sounds", "Its sounds", c => !c.MutesSounds, (c, v) => c.MutesSounds = !v),
        Switch<NetworkConfig>("notifications", "Its notifications", c => !c.MutesNotifications, (c, v) => c.MutesNotifications = !v),
        List<NetworkConfig>("highlight_words", "Words that count as a mention there, besides those everywhere", c => c.MentionWords, (c, v) => c.MentionWords = v),
        Texts<NetworkConfig>("filters", "Texts that hide what others say there, with ; between them", c => c.Filters, (c, v) => Done(() => c.Filters = v)),
        Texts<NetworkConfig>("speech_filters", "Texts that keep what others say there from being spoken, with ; between them", c => c.SpeechFilters,
            (c, v) => Done(() => c.SpeechFilters = v)),
        Of<NetworkConfig>("hide_levels", "Lines that aren't shown there, besides those that are hidden everywhere", c => c.Hidden, (c, v) => c.Hidden = v, Levels.None),
        Of<NetworkConfig>("show_levels", "Lines that are shown there although they are hidden everywhere else", c => c.Shown, (c, v) => c.Shown = v, Levels.None),
        Of<NetworkConfig>("speech_levels", "Lines that are spoken there", c => ChatNetwork.LevelsOn(c, c.Usual ?? new()),
            (c, v) => (c.AlsoSpoken, c.Unspoken) = (v & ~(c.Usual ?? new()).SpokenLevels, (c.Usual ?? new()).SpokenLevels & ~v), Preferences.UsualSpokenLevels),
        Own("history", "Saves message history there", p => p.KeepsHistory, c => c.KeepsHistory, (c, v) => c.KeepsHistory = v),
        new("log_name", "What its text files are called, or nothing for the same as elsewhere", [], c => c.LogName ?? "",
            (c, v) => v.Length == 0 ? Done(() => c.LogName = null) : LogStyle.WhyNotName(v) ?? Done(() => c.LogName = v)),
        Own("log", "Logs to text files there", p => p.WritesLogs, c => c.Logs, (c, v) => c.Logs = v),
        Own("typing", "Sends typing notifications there", p => p.SendsTyping, c => c.SendsTyping, (c, v) => c.SendsTyping = v),
        Text<NetworkConfig>("quit_message", "What others there see when you leave the network", c => c.QuitMessage, (c, v) => c.QuitMessage = v),
        Text<NetworkConfig>("part_message", "What others there see when you leave a channel", c => c.PartMessage, (c, v) => c.PartMessage = v),
        Text<NetworkConfig>("kick_message", "The reason for a kick there when you type none", c => c.KickMessage, (c, v) => c.KickMessage = v),
        Text<NetworkConfig>("away_message", "What others there see when you are away and typed no reason", c => c.AwayMessage, (c, v) => c.AwayMessage = v),
        new("away_nick", "The nick to have there while you are away, where $N is your usual one, or empty for the same as elsewhere", [], c => c.AwayNick,
            (c, v) => Variables.WhyNotAwayNick(v) ?? Done(() => c.AwayNick = v)),
        .. CtcpReplies.Known.Where(n => n != "CLIENTINFO").Select(n => new NamedSetting<NetworkConfig>(
            CtcpText.SettingOf(n), $"The reply to CTCP {n} there, nothing for none, or default", ["default"], c => c.CtcpReplies.GetValueOrDefault(n) ?? "default",
            (c, v) => Done(() => c.CtcpReplies = v.Equals("default", StringComparison.OrdinalIgnoreCase) ? c.CtcpReplies.Remove(n) : c.CtcpReplies.SetItem(n, v)))),
        List<NetworkConfig>("bridges", "Bots that pass on what others say in another chat. Their messages show who said them", c => c.Bridges, (c, v) => c.Bridges = v),
        List<NetworkConfig>("trusted_senders", "Accounts whose files are taken without asking, up to 1 GB", c => c.TrustedSenders, (c, v) => c.TrustedSenders = v),
        List<NetworkConfig>("upload_hosts", "Other hosts that may have your password when you send a file", c => c.UploadHosts, (c, v) => c.UploadHosts = v),
        .. Overridable.Select(o => new NamedSetting<NetworkConfig>(o.Name, o.About + ". Default is as in the settings", [.. o.Choices, "default"],
            c => c.Own.GetValueOrDefault(o.Name, "default"), (c, v) =>
            {
                if (v.Equals("default", StringComparison.OrdinalIgnoreCase))
                {
                    return Done(() => c.Own.Remove(o.Name));
                }

                // As it would be read, so that toggle and the like are kept as what they came to.
                var usual = new Preferences();
                if (c.Usual is { } its)
                {
                    o.Write(usual, o.Read(its));
                }

                if (c.Own.TryGetValue(o.Name, out var now))
                {
                    o.Write(usual, now);
                }

                return o.Write(usual, v) ?? Done(() => c.Own[o.Name] = o.Read(usual));
            })
            {
                IsForUser = o.IsForUser,
                TakesLevels = o.TakesLevels,
                IsSwitch = o.IsSwitch,
            }),
    ];

    /// <summary>Those of <see cref="Here"/>, and those that scripts and plugins have for this conversation.</summary>
    public static ImmutableArray<NamedSetting<Conversation>> For(Conversation where)
    {
        ArgumentNullException.ThrowIfNull(where);
        return [.. Here, .. where.Network.App.Extensions.Loaded.SelectMany(e => e.NamedSettingsOf(where))];
    }

    public static ImmutableArray<NamedSetting<Conversation>> Here { get; } =
    [
        new("speech", "What is spoken there: all, only mentions, or nothing. Default is as for its network", ["default", "all", "mentions", "nothing"], c => NameOf(c.Speech),
            (c, v) => v.ToUpperInvariant() switch
            {
                "ON" => Done(() => c.Speech = SpokenHere.All),
                "OFF" => Done(() => c.Speech = SpokenHere.Mentions),
                _ => Enum.TryParse<SpokenHere>(v, ignoreCase: true, out var part) && !char.IsAsciiDigit(v[0]) ? Done(() => c.Speech = part) : "speech is all, mentions, nothing or default",
            })
        {
            IsFixed = true,
        },
        Switch<Conversation>("speech_own", "Speaks your own messages there", c => c.SpeaksOwn, (c, v) => c.SpeaksOwn = v),
        Choice<Conversation, SpeechFormatting>("speech_formatting", "Which formatting of messages is spoken there", c => c.SpokenFormatting, (c, v) => c.SpokenFormatting = v),
        Switch<Conversation>("speech_summary", "Counts messages there instead of reading them when many come at once", c => c.SumsUp, (c, v) => c.SumsUp = v),
        Switch<Conversation>("speech_background", "Speech while AppleCat is in the background, if it is on in the settings", c => c.SpeaksInBackground, (c, v) => c.SpeaksInBackground = v),
        Switch<Conversation>("speech_not_open", "Speech while another buffer is open", c => c.SpeaksWhenNotOpen, (c, v) => c.SpeaksWhenNotOpen = v),
        Choice<Conversation, TypingNews>("typing", "How it tells that someone is typing there. sound_typing and speech_typing also say from where", c => c.Typing, (c, v) => c.Typing = v),
        TypedThere("sound_typing", "Plays a sound when someone types there", c => c.TypingSound, (c, v) => c.TypingSound = v),
        Kept("sound_typing_background", "Plays that sound while AppleCat is in the background", c => c.PlaysTypingInBackground, (c, v) => c.PlaysTypingInBackground = v),
        TypedThere("speech_typing", "Speaks who is typing there", c => c.TypingSpeech, (c, v) => c.TypingSpeech = v),
        Kept("speech_typing_background", "Speaks that while AppleCat is in the background", c => c.SpeaksTypingInBackground, (c, v) => c.SpeaksTypingInBackground = v),
        Switch<Conversation>("muted", "Mutes all of it: speech, sounds and notifications, mentions included", c => c.IsMuted, (c, v) => c.IsMuted = v),
        Muted("sounds", "Its sounds", c => c.SoundsMutedUntil, (c, v) => c.SoundsMutedUntil = v),
        Switch<Conversation>("notify_all", "Notifies you of every message there", c => c.NotifiesAll, (c, v) => c.NotifiesAll = v),
        new("away_announce", "Tells the channel when you go away with /away, and when you are back", OnOff, c => c.TellsAway ? "on" : "off",
            (c, v) => c.Kind != ConversationKind.Channel ? "Only channels have that"
                : Turned(v, c.TellsAway) is { } isOn ? Done(() => c.TellsAway = isOn) : "away_announce is on or off") { IsSwitch = true },
        Muted("notifications", "Its notifications", c => c.NotificationsMutedUntil, (c, v) => c.NotificationsMutedUntil = v),
        Texts<Conversation>("filters", "Texts that hide what others say there, with ; between them. Mentions still show", c => c.Filters,
            (c, v) => c.Kind != ConversationKind.Channel ? "Only channels have that" : Done(() => c.Filters = v)),
        Texts<Conversation>("speech_filters", "Texts that keep what others say there from being spoken, with ; between them. Mentions are still spoken", c => c.SpeechFilters,
            (c, v) => !c.IsTalk ? "Only channels and private chats have that" : Done(() => c.SpeechFilters = v)),
        Of<Conversation>("speech_levels", "Lines that are spoken there", c => c.SpokenLevels, (c, v) => c.SpokenLevels = v, Levels.All),
        Of<Conversation>("levels", "Lines it takes besides its own", c => c.Levels, (c, v) => c.Levels = v, Levels.None),
        Switch<Conversation>("smart_filter", "Hides joins, parts, quits and nick changes there of those who haven't said anything lately", c => c.HidesIdleTraffic, (c, v) => c.HidesIdleTraffic = v),
        Away("show_away", "Shows there who goes away and comes back", c => c.ShowsAway, (c, v) => c.ShowsAway = v),
        Away("speech_away", "Speaks that while AppleCat is in front", c => c.SpeaksAway, (c, v) => c.SpeaksAway = v),
        Away("speech_away_background", "Speaks that while AppleCat is in the background", c => c.SpeaksAwayInBackground, (c, v) => c.SpeaksAwayInBackground = v),
        Of<Conversation>("hide_levels", "Lines that aren't shown there. It can show what is hidden elsewhere", c => c.AllHidden, (c, v) => c.AllHidden = v, Levels.None),
        Switch<Conversation>("pictures", "Shows the pictures of links there", c => c.ShowsPictures, (c, v) => c.ShowsPictures = v),
        new("background_picture", "The picture behind the messages there, by its whole path, or none. Default is the one in the settings", ["default", "none"],
            c => !c.HasOwnBackground ? "default" : c.BackgroundPicture is { Length: > 0 } own ? own : "none",
            (c, v) => c.Kind == ConversationKind.Window ? "A buffer of your own has the picture in the settings" : v.ToUpperInvariant() switch
            {
                "DEFAULT" or "" => Done(() => c.BackgroundPicture = null),
                "NONE" => Done(() => c.BackgroundPicture = ""),
                _ => Backdrop.WhyNot(v) ?? Done(() => c.BackgroundPicture = Backdrop.PathOf(v)),
            }),
        Switch<Conversation>("pinned", "Keeps it above the others", c => c.IsPinned, (c, v) => c.IsPinned = v),
        Switch<Conversation>("protected", "Closing it by hand does nothing until you turn this off", c => c.IsProtected, (c, v) => c.IsProtected = v),
        Number<Conversation>("number", "Its number, or 0 for the next free one", c => c.Number, (c, v) => c.Network.App.SetNumber(c, v), 0, 999),
        Texts<Conversation>("highlight_words", "Words that count as a mention there, with ; between them", c => c.MentionWords,
            (c, v) => c.Kind != ConversationKind.Channel ? "Only channels have that" : Done(() => c.MentionWords = v)),
        new("join_on_connect", "Joins the channel when AppleCat connects. A bouncer has its own list", OnOff, c => c.JoinsOnConnect ? "on" : "off",
            (c, v) => c.Kind != ConversationKind.Channel ? "Only channels have that"
                : Turned(v, c.JoinsOnConnect) is { } isOn ? Done(() => c.JoinsOnConnect = isOn) : "join_on_connect is on or off") { IsSwitch = true },
        Kept("history", "Saves its message history", c => c.IsKept, (c, v) => c.IsKept = v),
        new("log_name", "What its text file is called, or nothing for the same as elsewhere", [], c => c.LogName ?? "",
            (c, v) => v.Length == 0 ? Done(() => c.LogName = null) : LogStyle.WhyNotName(v) ?? Done(() => c.LogName = v)),
        Kept("log", "Logs it to a text file", c => c.IsLogged, (c, v) => c.IsLogged = v),
    ];

    /// <summary>
    /// The settings that a name means: that one, or all that have it in theirs. The signs between
    /// words don't matter, so messagesize is message_size.
    /// </summary>
    public static ImmutableArray<NamedSetting<T>> Find<T>(ImmutableArray<NamedSetting<T>> options, string name)
    {
        static string Fold(string text) => text.Replace("_", "", StringComparison.Ordinal).Replace("-", "", StringComparison.Ordinal).ToUpperInvariant();
        name = Fold(name);
        return (options.FirstOrDefault(o => Fold(o.Name) == name) ?? options.FirstOrDefault(o => o.OldNames.Any(n => Fold(n) == name))) is { } exact ? [exact]
            : [.. options.Where(o => Fold(o.Name).Contains(name, StringComparison.Ordinal))];
    }

    internal static string NameOf<T>(T value) where T : struct, Enum => value switch
    {
        // That would make i_pv4 of it.
        AddressKind.PreferIPv4 => "prefer_ipv4",
        AddressKind.PreferIPv6 => "prefer_ipv6",
        AddressKind kind => kind.ToString().ToLowerInvariant(),
        _ => JsonNamingPolicy.SnakeCaseLower.ConvertName(value.ToString()),
    };

    internal static List<string> Parts(string text) => [.. text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    private static NamedSetting<Conversation> Muted(string name, string about, Func<Conversation, DateTimeOffset?> read, Action<Conversation, DateTimeOffset?> write) =>
        new(name, about, ["on", "off"], c => read(c) is null ? "on" : "off", (c, text) =>
            Turned(text, read(c) is null) is { } isOn ? Done(() => write(c, isOn ? null : DoNotDisturb.Always)) : $"{name} is on or off")
        { IsSwitch = true };

    /// <summary>From where typing is told. It was only on or off once, and on is still understood.</summary>
    private static NamedSetting<Preferences> Typed(string name, string about, Func<Preferences, TypingFrom> read, Action<Preferences, TypingFrom> write)
    {
        var usual = Choice(name, about + ": off, in the current buffer, in private chats too, or in all buffers", read, write);
        return usual with
        {
            Write = (p, text) => usual.Write(p, !text.Equals("on", StringComparison.OrdinalIgnoreCase) ? text : NameOf(read(p) is var now && now != TypingFrom.Off ? now : TypingFrom.Current)),
        };
    }

    /// <summary>The same for one conversation, where current means while it is open, and all means always.</summary>
    private static NamedSetting<Conversation> TypedThere(string name, string about, Func<Conversation, TypingFrom?> read, Action<Conversation, TypingFrom?> write) =>
        new(name, about + ": off, only while it is open, or always. Default is as in the settings", ["default", "off", "current", "all"],
            c => read(c) is { } from ? NameOf(from) : "default",
            (c, text) => !c.IsTalk ? "Only channels and private chats have that" : text.ToUpperInvariant() switch
            {
                "DEFAULT" => Done(() => write(c, null)),
                "OFF" => Done(() => write(c, TypingFrom.Off)),
                "ON" or "CURRENT" => Done(() => write(c, TypingFrom.Current)),
                "ALL" => Done(() => write(c, TypingFrom.All)),
                _ => $"{name} is off, current, all or default",
            })
        {
            IsFixed = true,
        };

    private static NamedSetting<Conversation> Kept(string name, string about, Func<Conversation, bool> read, Action<Conversation, bool> write) =>
        new(name, about, OnOff, c => read(c) ? "on" : "off", (c, text) =>
            !c.IsTalk ? "Only channels and private chats have that"
                : Turned(text, read(c)) is { } isOn ? Done(() => write(c, isOn)) : $"{name} is on or off")
        { IsSwitch = true };

    /// <summary>One of a network that is as in the settings until it is changed.</summary>
    private static NamedSetting<NetworkConfig> Own(
        string name, string about, Func<Preferences, bool> usual, Func<NetworkConfig, bool?> read, Action<NetworkConfig, bool?> write) =>
        new(name, about, ["on", "off", "default"], c => read(c) switch { true => "on", false => "off", _ => "default" }, (c, text) =>
            text.Equals("default", StringComparison.OrdinalIgnoreCase) ? Done(() => write(c, null))
                : Turned(text, read(c) ?? usual(c.Usual ?? new())) is { } isOn ? Done(() => write(c, isOn)) : $"{name} is on, off or default")
        { IsSwitch = true };

    private static NamedSetting<Conversation> Away(string name, string about, Func<Conversation, bool> read, Action<Conversation, bool> write) =>
        new(name, about, OnOff, c => read(c) ? "on" : "off", (c, v) => c.Kind != ConversationKind.Channel ? "Only channels have that"
            : Turned(v, read(c)) is { } isOn ? Done(() => write(c, isOn)) : $"{name} is on or off")
        { IsSwitch = true };

    /// <summary>One of the kinds, or custom with what it goes by, such as "custom nick domain".</summary>
    private static NamedSetting<Preferences> BanType()
    {
        var usual = Choice<Preferences, Irc.Protocol.BanKind>("ban_type", "What bans go by when you don't say: normal is user and domain, and custom takes any of nick, user, host and domain after it", p => p.BanType, (p, v) => p.BanType = v);
        return usual with
        {
            Read = p => p.BanType != Irc.Protocol.BanKind.Custom || p.BanParts == Irc.Protocol.BanParts.None ? usual.Read(p) : $"custom {p.BanParts.ToString().Replace(",", "", StringComparison.Ordinal).ToLowerInvariant()}",
            Write = (p, text) =>
            {
                var (kind, rest) = CommandCall.Split(text);
                if (!kind.Equals("custom", StringComparison.OrdinalIgnoreCase))
                {
                    return usual.Write(p, text);
                }

                var parts = Irc.Protocol.BanParts.None;
                foreach (var word in CommandCall.Words(rest))
                {
                    if (word.Any(c => !char.IsAsciiLetter(c)) || !Enum.TryParse<Irc.Protocol.BanParts>(word, ignoreCase: true, out var part) || part == Irc.Protocol.BanParts.None)
                    {
                        return "After custom come one or more of nick, user, host and domain";
                    }

                    parts |= part;
                }

                return Done(() => (p.BanType, p.BanParts) = (Irc.Protocol.BanKind.Custom, parts == Irc.Protocol.BanParts.None ? p.BanParts : parts));
            },
        };
    }

    private static string? Done(Action action)
    {
        action();
        return null;
    }

    private static bool? Turned(string text, bool now) => text.ToUpperInvariant() switch
    {
        "ON" or "YES" or "TRUE" or "1" => true,
        "OFF" or "NO" or "FALSE" or "0" => false,
        "TOGGLE" => !now,
        _ => null,
    };

    private static NamedSetting<Preferences> Of(string name, string about, Func<Preferences, Levels> read, Action<Preferences, Levels> write, Levels usual) =>
        Of<Preferences>(name, about, read, write, usual);

    private static NamedSetting<T> Of<T>(string name, string about, Func<T, Levels> read, Action<T, Levels> write, Levels usual) =>
        new(name, about, [], t => LevelText.Write(read(t)), (t, text) =>
        {
            var levels = read(t);
            if (LevelText.Change(text, ref levels, replaces: true, usual) is { } wrong)
            {
                return $"There is no level {wrong}";
            }

            write(t, levels);
            return null;
        })
        {
            TakesLevels = true,
        };

    /// <summary>In a terminal the time on the screen is the one that counts, and reading a line by its keys goes along.</summary>
    internal static NamedSetting<Preferences> TerminalTimestamps => Switch<Preferences>("timestamps", "The time of messages, on the screen and when you read them with Alt+Up and Alt+Down", p => p.ShownTime != TimePlace.None, (p, v) =>
    {
        if (v != (p.ShownTime != TimePlace.None))
        {
            p.ShownTime = p.ListTime = v ? TimePlace.Before : TimePlace.None;
        }
    }) with
    {
        Section = Program.First(o => o.Name == "timestamps").Section,
    };

    private static NamedSetting<T> Switch<T>(string name, string about, Func<T, bool> read, Action<T, bool> write) =>
        new(name, about, OnOff, t => read(t) ? "on" : "off", (t, text) =>
            Turned(text, read(t)) is { } isOn ? Done(() => write(t, isOn)) : $"{name} is on or off")
        {
            IsSwitch = true,
        };

    private static NamedSetting<T> Number<T>(string name, string about, Func<T, int> read, Action<T, int> write, int least, int most) =>
        new(name, about, [], t => read(t).ToString(CultureInfo.InvariantCulture), (t, text) =>
            int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value >= least && value <= most
                ? Done(() => write(t, value)) : $"{name} is a number from {least} to {most}")
        {
            IsNumber = true,
            Range = (least, most),
        };

    /// <summary>A number where 0 is for all takes that word too.</summary>
    private static NamedSetting<T> WithAll<T>(NamedSetting<T> number) =>
        number with { Write = (t, text) => number.Write(t, text.Equals("all", StringComparison.OrdinalIgnoreCase) ? "0" : text) };

    /// <summary>Numbers that were typed into the file and can't be, such as 0 lines to keep, are the usual ones.</summary>
    internal static void CheckNumbers(Preferences preferences)
    {
        var usual = new Preferences();
        foreach (var number in Program.Where(o => o.IsNumber && o.Write(preferences, o.Read(preferences)) is not null))
        {
            number.Write(preferences, number.Read(usual));
        }
    }

    private static NamedSetting<T> Choice<T, TValue>(string name, string about, Func<T, TValue> read, Action<T, TValue> write) where TValue : struct, Enum
    {
        ImmutableArray<string> names = [.. Enum.GetValues<TValue>().Select(NameOf)];
        return new(name, about, names, t => NameOf(read(t)), (t, text) =>
        {
            var at = names.FindIndex(n => n.Equals(text, StringComparison.OrdinalIgnoreCase));
            return at >= 0 ? Done(() => write(t, Enum.GetValues<TValue>()[at])) : $"{name} is one of {string.Join(", ", names)}";
        })
        {
            IsFixed = true,
        };
    }

    internal static ImmutableArray<string> NumberKeyChoices(bool mac) =>
        [.. Enum.GetValues<NumberKeys>().Where(k => mac || k != NumberKeys.CtrlAlt).Select(NameOf)];

    /// <summary>What is held with the numbers. The other uses keep theirs.</summary>
    private static NamedSetting<Preferences> Held(string name, string about, int use, Func<Preferences, NumberKeys> read, Action<Preferences, NumberKeys> write)
    {
        var usual = Choice(name, about, read, write);
        return usual with
        {
            Choices = NumberKeyChoices(OperatingSystem.IsMacOS()),
            Write = (p, text) =>
            {
                var choices = NumberKeyChoices(Needs.IsMac());
                if (!choices.Contains(text, StringComparer.OrdinalIgnoreCase))
                {
                    return $"{name} is one of {string.Join(", ", choices)}";
                }

                var before = read(p);
                if (usual.Write(p, text) is { } wrong)
                {
                    return wrong;
                }

                if (NumberKeyUses.Taken(p, read(p), use) is not { } by)
                {
                    return null;
                }

                write(p, before);
                return $"{text} with a number is for {by} already";
            },
        };
    }

    private static NamedSetting<T> Text<T>(string name, string about, Func<T, string> read, Action<T, string> write) =>
        new(name, about, [], read, (t, text) => Done(() => write(t, text)));

    private static NamedSetting<T> List<T>(string name, string about, Func<T, List<string>> read, Action<T, List<string>> write) =>
        new(name, about, [], t => string.Join(", ", read(t)), (t, text) =>
            Done(() => write(t, [.. text.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase)])))
        {
            Entries = read,
            Keep = (t, all) => Done(() => write(t, all)),
            IsOfWords = true,
        };

    /// <summary>A list of texts that can have spaces, with ; between them.</summary>
    private static NamedSetting<T> Texts<T>(string name, string about, Func<T, IReadOnlyList<string>> read, Func<T, List<string>, string?> write) =>
        new(name, about, [], t => string.Join("; ", read(t)), (t, text) => write(t, Parts(text))) { Entries = read, Keep = write };

    private static string? KeepFingerprints(NetworkConfig config, string text) =>
        OwnCertificate.ReadFingerprints(text) is { } all ? Done(() => config.AcceptedCertificates = all) : OwnCertificate.NoFingerprint;
}

file static class Lists
{
    public static int FindIndex(this ImmutableArray<string> list, Func<string, bool> where)
    {
        for (var i = 0; i < list.Length; i++)
        {
            if (where(list[i]))
            {
                return i;
            }
        }

        return -1;
    }
}
