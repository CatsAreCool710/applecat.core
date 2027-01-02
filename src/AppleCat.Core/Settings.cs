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
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;
using AppleCat.Irc.Net;
using AppleCat.Irc.Session;

namespace AppleCat.Core;

/// <summary>How to log in to an account.</summary>
public enum LoginKind
{
    None,
    Password,
    Certificate,

    /// <summary>A password that NickServ gets, on servers that have no other way.</summary>
    NickServ,

    /// <summary>The key of the certificate, whose public half the account knows.</summary>
    Key,
}

/// <summary>Which buffer comes after one that is closed.</summary>
public enum AfterClosing
{
    /// <summary>The one that was used last and is still there.</summary>
    Last,

    /// <summary>The next one in the list.</summary>
    Neighbor,
}

/// <summary>What becomes of the history of a conversation that is closed.</summary>
public enum ClosedHistory
{
    Keep,
    Delete,

    /// <summary>The user is asked each time.</summary>
    Ask,
}

/// <summary>The keys that go with the numbers.</summary>
public enum NumberKeys
{
    Alt,
    Ctrl,
    AltShift,
    CtrlShift,

    /// <summary>The numbers do nothing.</summary>
    None,

    /// <summary>Command and Option on a Mac. On other systems these keys can type letters.</summary>
    CtrlAlt,
}

/// <summary>
/// What is held with the numbers for each of the things they do. Two of them can't have the
/// same keys, since only one would answer.
/// </summary>
public static class NumberKeyUses
{
    /// <summary>Who has these numbers, apart from use 0 (buffers), 1 or 2 (messages) or 3 (buffers 11 to 20).</summary>
    public static string? Taken(Preferences preferences, NumberKeys keys, int except)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        if (keys == NumberKeys.None)
        {
            return null;
        }

        NumberKeys[] all = [preferences.ConversationKeys, preferences.MessageKeys, preferences.OtherMessageKeys, preferences.MoreConversationKeys];
        var by = Array.FindIndex(all, k => k == keys);
        by = by == except ? Array.FindIndex(all, except + 1, k => k == keys) : by;
        if (by >= 0)
        {
            return new[] { "conversations", "messages", "more with messages", "buffers 11 to 20" }[by];
        }

        // Someone may already have these numbers, even as the start of a longer shortcut.
        return except == 3 && HasShortcut(preferences, keys) ? "a shortcut" : null;
    }

    private static bool HasShortcut(Preferences p, NumberKeys keys)
    {
        var prefix = keys switch
        {
            NumberKeys.Alt => "Alt+",
            NumberKeys.Ctrl => "Ctrl+",
            NumberKeys.AltShift => "Alt+Shift+",
            NumberKeys.CtrlShift => "Ctrl+Shift+",
            NumberKeys.CtrlAlt => "Ctrl+Alt+",
            _ => "",
        };

        bool Matches(string? text) => text is not null && text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            && text.Length > prefix.Length && char.IsAsciiDigit(text[prefix.Length])
            && (text.Length == prefix.Length + 1 || text[prefix.Length + 1] == ',');
        return p.Keys.Any(a => !a.Key.StartsWith(Shortcuts.TerminalPrefix, StringComparison.Ordinal) && Matches(a.Value))
            || Shortcuts.CommandsFor(p, ClientKind.Gui).Keys.Any(Matches);
    }

    /// <summary>After an edit to shortcuts, leave the user's own keys in place of the newer set of ten.</summary>
    public static void CheckMore(Preferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        if (Taken(preferences, preferences.MoreConversationKeys, 3) is not null)
        {
            preferences.MoreConversationKeys = NumberKeys.None;
        }
    }

    /// <summary>The first keeps its keys, and those after it have none, for settings that have two the same.</summary>
    internal static void Check(Preferences preferences)
    {
        // Settings brought over from a Mac mustn't take the right Alt key away from typing.
        if (!Needs.IsMac())
        {
            static NumberKeys ForTyping(NumberKeys keys) => keys == NumberKeys.CtrlAlt ? NumberKeys.None : keys;
            preferences.ConversationKeys = ForTyping(preferences.ConversationKeys);
            preferences.MessageKeys = ForTyping(preferences.MessageKeys);
            preferences.OtherMessageKeys = ForTyping(preferences.OtherMessageKeys);
            preferences.MoreConversationKeys = ForTyping(preferences.MoreConversationKeys);
        }

        preferences.MessageKeys = preferences.MessageKeys == preferences.ConversationKeys ? NumberKeys.None : preferences.MessageKeys;
        preferences.OtherMessageKeys = preferences.OtherMessageKeys == preferences.ConversationKeys || preferences.OtherMessageKeys == preferences.MessageKeys
            ? NumberKeys.None : preferences.OtherMessageKeys;
        CheckMore(preferences);
    }
}

/// <summary>What a double click or Enter on a nick does.</summary>
public enum NickAction
{
    /// <summary>Opens a private chat.</summary>
    Chat,
    Whois,

    /// <summary>Writes the nick in the message box.</summary>
    Mention,
}

/// <summary>What a click with the middle button on a conversation in the list does.</summary>
public enum MiddleClick
{
    Nothing,
    Close,

    /// <summary>Opens it in a window of its own, or puts it back.</summary>
    OwnWindow,
}

/// <summary>What a number key does with one of the newest messages.</summary>
public enum MessageAction
{
    Nothing,
    Read,

    /// <summary>In the format for copying.</summary>
    Copy,

    /// <summary>In the other format for copying.</summary>
    CopyOther,
    CopyLink,
    OpenLink,

    /// <summary>Selects it in the message list.</summary>
    GoTo,
    View,
    Reply,

    /// <summary>Shows the picture that its link goes to.</summary>
    Picture,
}

/// <summary>How one conversation tells that someone is typing in it.</summary>
public enum TypingNews
{
    /// <summary>As everywhere else.</summary>
    Usual,
    Nothing,
    Sound,
    Speech,
    Both,
}

/// <summary>Where someone has to type for it to be told.</summary>
public enum TypingFrom
{
    Off,

    /// <summary>In the buffer that is open.</summary>
    Current,

    /// <summary>There, and in every private chat.</summary>
    Private,
    All,
}

/// <summary>How the password is used to log in.</summary>
public enum SaslMethod
{
    /// <summary>The best that the server offers.</summary>
    Automatic,
    ScramSha512,
    ScramSha256,

    /// <summary>The password as it is, through the encrypted connection.</summary>
    Plain,
}

/// <summary>How fast to send, so that the server doesn't take it for a flood.</summary>
public enum NetworkPace
{
    Normal,
    Slow,
    Fast,

    /// <summary>For servers that let the user, such as their own.</summary>
    Unlimited,
}

/// <summary>Someone the user doesn't know, and what they wrote. See <see cref="Strangers"/>.</summary>
public sealed class HeldRequest
{
    public string Nick { get; set; } = "";

    public string Address { get; set; } = "";

    public DateTimeOffset Since { get; set; }

    public int Count { get; set; }

    public List<HeldText> Texts { get; set; } = [];
}

/// <summary>One message of someone who waits.</summary>
public sealed class HeldText
{
    public DateTimeOffset Time { get; set; }

    public string Text { get; set; } = "";

    public bool IsAction { get; set; }

    public string? Id { get; set; }
}

/// <summary>A mode of a channel, such as a ban, that is taken back at some time.</summary>
public sealed class TimedMode
{
    public string Channel { get; set; } = "";

    public char Mode { get; set; }

    public string Mask { get; set; } = "";

    public DateTimeOffset At { get; set; }

    /// <summary>When it was set, by the server's clock.</summary>
    public DateTimeOffset Made { get; set; }

    /// <summary>The nick that it was set with, or empty when that isn't known.</summary>
    public string By { get; set; } = "";
}

/// <summary>
/// What is spoken of a network or conversation. What is null is as in the network or the settings:
/// the user only ever sees whether something is on or off.
/// </summary>
public sealed class SpeechRules
{
    /// <summary>Whether it is spoken at all. Mentions are either way.</summary>
    public bool? IsOn { get; set; }

    /// <summary>While another conversation is open.</summary>
    public bool? WhenNotOpen { get; set; }

    /// <summary>While another program is in front, if the settings have that on.</summary>
    public bool? InBackground { get; set; }

    /// <summary>Mentions, also where nothing else is spoken.</summary>
    public bool? Mentions { get; set; }

    /// <summary>What the user writes there.</summary>
    public bool? Own { get; set; }

    /// <summary>Counting messages instead of reading them when many come at once.</summary>
    public bool? Summary { get; set; }

    /// <summary>Which formatting of a message is spoken.</summary>
    public SpeechFormatting? Formatting { get; set; }
}

/// <summary>What is spoken in one conversation.</summary>
public enum SpokenHere
{
    /// <summary>As for its network, and in the settings.</summary>
    Default,
    All,
    Mentions,
    Nothing,
}

/// <summary>What plays for a mention by someone who has a sound of their own: the usual one, theirs, or both.</summary>
public enum MentionSound
{
    Mention,
    Person,
    Both,
}

/// <summary>Where the time goes in what is said and shown.</summary>
public enum TimePlace
{
    None,
    Before,
    After,
}

/// <summary>What is spoken of the lines that a command lists, such as those of /lastlog.</summary>
public enum SpokenList
{
    /// <summary>How many there are, and then the lines.</summary>
    Both,

    /// <summary>The lines alone.</summary>
    Lines,

    /// <summary>How many there are, and nothing else.</summary>
    Count,

    Off,
}

/// <summary>When the time of a line is spoken as it arrives, by which program is in front.</summary>
public enum TimeWhen
{
    Always,

    /// <summary>While AppleCat is in front.</summary>
    Foreground,

    /// <summary>While another program is.</summary>
    Background,
}

/// <summary>How a time is written.</summary>
public enum TimeFormat
{
    /// <summary>As Windows is set.</summary>
    System,
    Hours24,
    Hours12,

    /// <summary>By a pattern of the user's own.</summary>
    Custom,
}

public enum ThemeChoice
{
    System,
    Light,
    Dark,
}

/// <summary>Why a channel is in the settings, and so for how long.</summary>
public enum ChannelKeeping
{
    /// <summary>It was joined, and is joined on connecting until it is left. So were all that are from before there was a choice.</summary>
    UntilLeft,

    /// <summary>The user chose it for being joined on connecting, or for being kept without that. Leaving it doesn't change that.</summary>
    Chosen,

    /// <summary>It was joined for now, and is gone from here with the next start.</summary>
    ForNow,
}

/// <summary>A channel to be in.</summary>
public sealed class ChannelConfig
{
    [JsonInclude, JsonExtensionData]
    internal Dictionary<string, JsonElement>? Unknown { get; set; }

    public string Name { get; set; } = "";

    /// <summary>It has a key, which is kept with the passwords.</summary>
    public bool HasKey { get; set; }

    public ChannelKeeping Keeping { get; set; }

    /// <summary>We were in this channel. A server that keeps us connected may have taken us out since.</summary>
    public bool WasJoined { get; set; }

    /// <summary>We left it, and it only stays open.</summary>
    public bool IsLeft { get; set; }

    /// <summary>
    /// Nicks or masks with spaces between them, one of which has to be there for the commands after
    /// joining. One with @ before it has to be an op. Without any, the commands always run. The
    /// commands themselves are kept with the passwords, under <see cref="Secrets.ChannelCommand"/>.
    /// </summary>
    public string Bots { get; set; } = "";
}

/// <summary>What is remembered about one conversation.</summary>
public sealed class ConversationConfig
{
    [JsonInclude, JsonExtensionData]
    internal Dictionary<string, JsonElement>? Unknown { get; set; }

    public string Name { get; set; } = "";

    /// <summary>Nothing of it is heard, mentions included.</summary>
    public bool IsMuted { get; set; }

    /// <summary>When that ends, or null for when it is turned off.</summary>
    public DateTimeOffset? MutedUntil { get; set; }

    /// <summary>What was typed there and not sent yet.</summary>
    public string Draft { get; set; } = "";

    /// <summary>A command in the draft was typed by hand, so it can be sent without asking.</summary>
    public bool IsDraftTyped { get; set; }

    /// <summary>Whether typing has a sound there, and whether it is spoken, in words of their own. Only what they can say in one.</summary>
    public TypingNews Typing
    {
        get => (TypingSound, TypingSpeech) switch
        {
            (null, _) or (_, null) => TypingNews.Usual,
            (TypingFrom.Off, TypingFrom.Off) => TypingNews.Nothing,
            (_, TypingFrom.Off) => TypingNews.Sound,
            (TypingFrom.Off, _) => TypingNews.Speech,
            _ => TypingNews.Both,
        };
        set
        {
            // The usual says nothing here, as each of the two can still have a choice.
            if (value != TypingNews.Usual)
            {
                TypingSound = Chosen(TypingSound, value is TypingNews.Sound or TypingNews.Both);
                TypingSpeech = Chosen(TypingSpeech, value is TypingNews.Speech or TypingNews.Both);
            }

            static TypingFrom Chosen(TypingFrom? before, bool isOn) =>
                !isOn ? TypingFrom.Off : before is { } from and not TypingFrom.Off ? from : TypingFrom.Current;
        }
    }

    /// <summary>From where typing there is heard and spoken. Null for as everywhere else.</summary>
    public TypingFrom? TypingSound { get; set; }

    public TypingFrom? TypingSpeech { get; set; }

    public bool? PlaysTypingInBackground { get; set; }

    public bool? SpeaksTypingInBackground { get; set; }

    /// <summary>Whether comings and goings of those who said nothing are hidden. Null for as everywhere else.</summary>
    public bool? HidesIdleTraffic { get; set; }

    /// <summary>Whether it is told there who goes away and comes back, and whether that is spoken. Null for as everywhere else.</summary>
    public bool? ShowsAway { get; set; }

    public bool? SpeaksAway { get; set; }

    public bool? SpeaksAwayInBackground { get; set; }

    /// <summary>A channel that isn't joined when AppleCat connects, only when the user joins it.</summary>
    public bool SkipsJoin { get; set; }

    public SpeechRules Spoken { get; set; } = new();

    /// <summary>Its sounds are off until then, or null when they aren't.</summary>
    public DateTimeOffset? SoundsMutedUntil { get; set; }

    /// <summary>Its notifications are off until then, or null when they aren't.</summary>
    public DateTimeOffset? NotificationsMutedUntil { get; set; }

    /// <summary>Every message there gets a notification.</summary>
    public bool NotifiesAll { get; set; }

    /// <summary>The channel is told when the user goes away and comes back.</summary>
    public bool TellsAway { get; set; }

    /// <summary>Texts that hide what others say there, unless it mentions the user.</summary>
    public List<string> Filters { get; set; } = [];

    /// <summary>Texts that keep what others say there from being spoken, unless it mentions the user.</summary>
    public List<string> SpeechFilters { get; set; } = [];

    /// <summary>Lines that aren't spoken there, though they are elsewhere.</summary>
    public Levels Unspoken { get; set; }

    /// <summary>Lines that are spoken there, though they aren't elsewhere.</summary>
    public Levels AlsoSpoken { get; set; }

    /// <summary>Words that count as a mention there, besides those everywhere.</summary>
    public List<string> MentionWords { get; set; } = [];

    /// <summary>The time and the id of the line that the user was at.</summary>
    public DateTimeOffset? PlaceTime { get; set; }

    public string? PlaceId { get; set; }

    /// <summary>It is a private chat that was open.</summary>
    public bool IsOpenChat { get; set; }

    /// <summary>How far it was read.</summary>
    public DateTimeOffset? ReadUpTo { get; set; }

    /// <summary>Everything said there until then is here, so only what came later has to be asked for.</summary>
    public DateTimeOffset? CaughtUpTo { get; set; }

    /// <summary>
    /// The user closed this private chat after what was said until then, by the server's clock. Only
    /// what others write later opens it again.
    /// </summary>
    public DateTimeOffset? ClosedAt { get; set; }

    /// <summary>The lines it takes besides its own, or null for the usual.</summary>
    [JsonConverter(typeof(LevelsConverter))]
    public Levels? Levels { get; set; }

    /// <summary>Levels that aren't shown there, besides those hidden everywhere.</summary>
    [JsonConverter(typeof(LevelsConverter))]
    public Levels Hidden { get; set; }

    /// <summary>Levels that are shown there all the same when they are hidden more widely.</summary>
    public Levels Shown { get; set; }

    /// <summary>What scripts and plugins keep about it, by names such as NowPlaying.announce.</summary>
    public Dictionary<string, string> Added { get; set; } = [];

    /// <summary>Its number, or 0 for the next free one.</summary>
    public int Number { get; set; }

    /// <summary>It is above the others.</summary>
    public bool IsPinned { get; set; }

    /// <summary>Closing it by hand does nothing.</summary>
    public bool IsProtected { get; set; }

    /// <summary>Shows the pictures of links there, or null for as in the settings.</summary>
    public bool? ShowsPictures { get; set; }

    /// <summary>The picture behind its messages, empty for none, or null for as in the settings.</summary>
    public string? BackgroundPicture { get; set; }

    /// <summary>What soju and we last agreed on, which tells whose change is newer.</summary>
    public bool WasSharedMuted { get; set; }

    public bool WasSharedPinned { get; set; }

    /// <summary>Its place among the pinned ones, the lowest first.</summary>
    public int PinPlace { get; set; }

    /// <summary>Its place among the others when they are in an order made by hand, the lowest first, or 0 for by name.</summary>
    public int ListPlace { get; set; }

    /// <summary>Whether it is kept, or null for the usual.</summary>
    public bool? KeepsHistory { get; set; }

    /// <summary>Whether it is written to a text file, or null for the usual.</summary>
    public bool? Logs { get; set; }

    /// <summary>Where they are logged to, or null for as elsewhere.</summary>
    public string? LogName { get; set; }

    /// <summary>It has a FiSH key, which is with the passwords.</summary>
    public bool IsEncrypted { get; set; }

    /// <summary>The person has another nick now, and this only keeps the key under the one they had.</summary>
    public bool WasRenamed { get; set; }
}

/// <summary>Through which proxy a network goes.</summary>
public enum ProxyUse
{
    /// <summary>The one in the settings, if there is one.</summary>
    Default,

    /// <summary>One of its own.</summary>
    On,

    /// <summary>None, whatever the settings say.</summary>
    Off,
}

/// <summary>Everything about a network except its passwords.</summary>
public sealed class NetworkConfig
{
    [JsonInclude, JsonExtensionData]
    internal Dictionary<string, JsonElement>? Unknown { get; set; }

    /// <summary>The settings for everywhere, while one here is being changed that starts from them.</summary>
    [JsonIgnore]
    internal Preferences? Usual { get; set; }

    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Name { get; set; } = "";

    /// <summary>The user closed its Status window.</summary>
    public bool HidesStatus { get; set; }

    /// <summary>Closing its Status window by hand does nothing.</summary>
    public bool ProtectsStatus { get; set; }

    public string Host { get; set; } = "";

    public int Port { get; set; } = 6697;

    public bool UseTls { get; set; } = true;

    public bool ConnectAtStart { get; set; } = true;

    public string Nick { get; set; } = "";

    public List<string> OtherNicks { get; set; } = [];

    public string UserName { get; set; } = "";

    public string RealName { get; set; } = "";

    public LoginKind Login { get; set; }

    /// <summary>Logs in again when NickServ asks who we are.</summary>
    public bool AnswersNickServ { get; set; } = true;

    /// <summary>The user and host of the NickServ that a login worked with, the only one that is answered by itself.</summary>
    public string NickServAddress { get; set; } = "";

    public string Account { get; set; } = "";

    /// <summary>A PFX or PEM file that says who we are.</summary>
    public string CertificateFile { get; set; } = "";

    /// <summary>Which of the ways to log in with a password to use.</summary>
    public SaslMethod SaslMethod { get; set; }

    /// <summary>
    /// The method that never showed the server the password and worked, and the host and account it
    /// was for, with spaces between. From then on the password itself isn't sent there by itself.
    /// </summary>
    public string KnownLogin { get; set; } = "";

    /// <summary>
    /// The host and account, with a space between, for which the user was told that the server got the
    /// password itself, so that they hear it once and not on every connection.
    /// </summary>
    public string ToldOfPassword { get; set; } = "";

    /// <summary>The account to log in to, which is the nick when none is set.</summary>
    internal string LoginAccount => Account.Trim() is { Length: > 0 } account ? account : Nick.Trim();

    /// <summary>The method of <see cref="KnownLogin"/>, or null when that was for another server or account, or the user chose to send the password itself.</summary>
    internal string? KnownLoginMethod =>
        Login == LoginKind.Password && Bouncer == BouncerKind.None && SaslMethod != SaslMethod.Plain && KnownLogin.Split(' ', 3) is [var method, var host, var account]
            && host.Equals(Host.Trim(), StringComparison.OrdinalIgnoreCase) && account.Equals(LoginAccount, StringComparison.OrdinalIgnoreCase) ? method : null;

    /// <summary>The only method to log in with, or null for the best one that the server has.</summary>
    internal string? LoginMethod => SaslMethod switch
    {
        SaslMethod.ScramSha512 => "SCRAM-SHA-512",
        SaslMethod.ScramSha256 => "SCRAM-SHA-256",
        SaslMethod.Plain => "PLAIN",
        _ => null,
    };

    /// <summary>Whether the user chose that the server never gets the password itself.</summary>
    internal bool NeverSendsPassword => Login == LoginKind.Password && Bouncer == BouncerKind.None && SaslMethod is SaslMethod.ScramSha512 or SaslMethod.ScramSha256;

    /// <summary>Stays connected when logging in fails, though others may then see the user's address.</summary>
    public bool ConnectsWithoutLogin { get; set; }

    /// <summary>Whom to tell the password, where that isn't NickServ, such as Q@CServe.quakenet.org.</summary>
    public string NickServName { get; set; } = "";

    /// <summary>What to tell it, with $account, $password and $nick. Empty for IDENTIFY.</summary>
    public string NickServCommand { get; set; } = "";

    /// <summary>
    /// Other servers of the network, which are tried in turn when the first can't be reached: an
    /// address, and after it a port and options if need be. See <see cref="ServerEntry"/>.
    /// </summary>
    public List<string> OtherServers { get; set; } = [];

    /// <summary>The options of the first server, such as -4 for only IPv4.</summary>
    public string ServerOptions { get; set; } = "";

    /// <summary>All servers in the order they are tried. None when it has no address yet.</summary>
    [JsonIgnore]
    public ImmutableArray<ServerEntry> Servers => Host.Trim() is not { Length: > 0 } first ? []
        : [(ServerEntry.Read($"x {ServerOptions}") ?? new ServerEntry("x")) with { Host = first, Port = Port, UsesTls = UseTls }, .. OtherServers.Select(ServerEntry.Read).OfType<ServerEntry>()];

    /// <summary>How it was kept before there was one for all networks. It is read and not written.</summary>
    [JsonPropertyName("AddressKind"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AddressKind? OldAddressKind { get; set; }

    /// <summary>The same for the local address.</summary>
    [JsonPropertyName("LocalAddress"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OldLocalAddress { get; set; }

    /// <summary>Connects again after losing the connection.</summary>
    public bool Reconnects { get; set; } = true;

    /// <summary>Seconds to wait after connecting, before the commands and joining channels.</summary>
    public int JoinDelay { get; set; }

    public NetworkPace Pace { get; set; }

    /// <summary>Extensions of the server that aren't used.</summary>
    public List<string> UnwantedCapabilities { get; set; } = [];

    /// <summary>Levels that are spoken on this network besides those in the settings.</summary>
    public Levels AlsoSpoken { get; set; }

    /// <summary>Levels of the settings that aren't spoken on this network.</summary>
    public Levels Unspoken { get; set; }

    /// <summary>Settings of the program that differ here, by name.</summary>
    public Dictionary<string, string> Own { get; set; } = [];

    /// <summary>Logs in to soju with the certificate.</summary>
    public bool UsesBouncerCertificate { get; set; }

    /// <summary>Muted and pinned conversations are the same in all programs that use this soju.</summary>
    public bool SharesMutes { get; set; } = true;

    public bool SharesPins { get; set; } = true;

    /// <summary>Whether it can't connect without the certificate.</summary>
    internal bool NeedsCertificate => Bouncer == BouncerKind.None ? Login is LoginKind.Certificate or LoginKind.Key : UsesBouncerCertificate && Bouncer == BouncerKind.Soju;

    public BouncerKind Bouncer { get; set; }

    public string BouncerUser { get; set; } = "";

    public string BouncerNetwork { get; set; } = "";

    /// <summary>soju's own identifier for that network, which stays the same when it is renamed. Empty when not known.</summary>
    public string BouncerNetworkId { get; set; } = "";

    /// <summary>How much of what ZNC kept to get on connecting.</summary>
    public PlaybackRange Playback { get; set; }

    /// <summary>Has ZNC forget what it has played.</summary>
    public bool ClearsPlayback { get; set; }

    /// <summary>Other hosts that may have the password when a file is sent.</summary>
    public List<string> UploadHosts { get; set; } = [];

    /// <summary>Accounts whose files are taken without asking.</summary>
    public List<string> TrustedSenders { get; set; } = [];

    /// <summary>This computer's name, for bouncers and servers that keep track of each device.</summary>
    public string Device { get; set; } = "applecat";

    /// <summary>Through which proxy it goes.</summary>
    public ProxyUse ProxyUse { get; set; }

    /// <summary>How it was kept before there was a proxy for all networks. It is read and not written.</summary>
    [JsonPropertyName("UseProxy"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? OldUseProxy { get; set; }

    public ProxyKind ProxyKind { get; set; }

    public string ProxyHost { get; set; } = "";

    public int ProxyPort { get; set; } = 1080;

    public string ProxyUser { get; set; } = "";

    public List<string> AcceptedCertificates { get; set; } = [];

    public List<ChannelConfig> Channels { get; set; } = [];

    public List<string> CommandsOnConnect { get; set; } = [];

    /// <summary>Our own modes to set after connecting, such as +ix.</summary>
    public string UserModes { get; set; } = "";

    /// <summary>Bans and the like that end at some time.</summary>
    public List<TimedMode> TimedModes { get; set; } = [];

    public List<string> Friends { get; set; } = [];

    /// <summary>People whose private messages the user took, so that they never wait again.</summary>
    public List<string> Known { get; set; } = [];

    /// <summary>What strangers wrote who still wait, so that closing AppleCat loses nothing.</summary>
    public List<HeldRequest> Requests { get; set; } = [];

    /// <summary>How the server compares names, so that the history is found before it says so again.</summary>
    public string CaseMapping { get; set; } = "";

    /// <summary>When the server was last asked who wrote while we were away, and everything came.</summary>
    public DateTimeOffset? ChatsSeenUpTo { get; set; }

    /// <summary>How far a bouncer played what it kept.</summary>
    public DateTimeOffset? SeenUpTo { get; set; }

    /// <summary>Takes what happened with a network, rather than what the user set, from its settings of before.</summary>
    internal void KeepStateOf(NetworkConfig other)
    {
        (Conversations, OtrKeys, OtrFingerprint, OtrInstance, OtrChats) = (other.Conversations, other.OtrKeys, other.OtrFingerprint, other.OtrInstance, other.OtrChats);
        (KnownLogin, ToldOfPassword) = (other.KnownLogin, other.ToldOfPassword);
        (CaseMapping, ChatsSeenUpTo, SeenUpTo, TimedModes, Requests) = (other.CaseMapping, other.ChatsSeenUpTo, other.SeenUpTo, other.TimedModes, other.Requests);
    }

    /// <summary>Bots that pass on what others say in another chat.</summary>
    public List<string> Bridges { get; set; } = [];

    /// <summary>The Off-the-Record keys that others used.</summary>
    public List<OtrKnownKey> OtrKeys { get; set; } = [];

    /// <summary>The fingerprint of our own, to notice when it is lost.</summary>
    public string OtrFingerprint { get; set; } = "";

    /// <summary>What tells this program from others of the same person, or 0 for none yet.</summary>
    public uint OtrInstance { get; set; }

    /// <summary>With whom there is an Off-the-Record conversation, or was one that the user didn't end, so that it doesn't go on in plain text after a start.</summary>
    public List<OtrKeptChat> OtrChats { get; set; } = [];

    /// <summary>Whom to ignore: a nick, mask or channel, and after it the levels when not all.</summary>
    public List<string> Ignored { get; set; } = [];

    /// <summary>The nicks that the bouncer said it blocks, for the time until it says so again.</summary>
    public List<string> Blocked { get; set; } = [];

    public List<ConversationConfig> Conversations { get; set; } = [];

    // ---- What differs from the settings for every network.

    /// <summary>The color of the mark that it and its conversations have in lists, or empty for none.</summary>
    public string Color { get; set; } = "";

    /// <summary>Nicks that have a color of their own there.</summary>
    public List<NickColor> NickColors { get; set; } = [];

    /// <summary>What the network is called in speech, or empty for its name.</summary>
    public string SpokenName { get; set; } = "";

    /// <summary>What is spoken of its conversations that have no choice of their own.</summary>
    public SpeechRules Spoken { get; set; } = new();

    /// <summary>How its messages are put into words, where that differs from the settings.</summary>
    public SpeechFormats SpeechFormats { get; set; } = new();

    public bool MutesSounds { get; set; }

    public bool MutesNotifications { get; set; }

    /// <summary>Words that count as a mention there, besides those everywhere.</summary>
    public List<string> MentionWords { get; set; } = [];

    /// <summary>Texts that hide what others say there, besides those everywhere.</summary>
    public List<string> Filters { get; set; } = [];

    /// <summary>Texts that keep what others say there from being spoken, besides those everywhere.</summary>
    public List<string> SpeechFilters { get; set; } = [];

    /// <summary>Levels that aren't shown there, besides those hidden everywhere.</summary>
    [JsonConverter(typeof(LevelsConverter))]
    public Levels Hidden { get; set; }

    /// <summary>Levels that are shown there all the same when they are hidden more widely.</summary>
    public Levels Shown { get; set; }

    /// <summary>Whether its messages are kept, or null for as everywhere.</summary>
    public bool? KeepsHistory { get; set; }

    /// <summary>Whether they are written to text files, or null for as everywhere.</summary>
    public bool? Logs { get; set; }

    /// <summary>Where they are logged to, or null for as elsewhere.</summary>
    public string? LogName { get; set; }

    /// <summary>Whether others see that the user is typing, or null for as everywhere.</summary>
    public bool? SendsTyping { get; set; }

    /// <summary>Replies to CTCP requests that differ there. One without a text isn't sent.</summary>
    public ImmutableDictionary<string, string> CtcpReplies { get; set; } = CtcpText.None;

    /// <summary>What others see when the user leaves the network, or empty for the same as everywhere.</summary>
    public string QuitMessage { get; set; } = "";

    public string PartMessage { get; set; } = "";

    public string KickMessage { get; set; } = "";

    public string AwayMessage { get; set; } = "";

    /// <summary>The nick to have while away there, or empty for the same as elsewhere.</summary>
    public string AwayNick { get; set; } = "";

    /// <summary>What older messages that aren't UTF-8 are written in. Empty for Western European.</summary>
    public string OldEncoding { get; set; } = "";

    /// <summary>Writes messages in that too, where others can't read UTF-8.</summary>
    public bool SendsOldEncoding { get; set; }

    /// <summary>A copy, for editing.</summary>
    public NetworkConfig Copy() => JsonSerializer.Deserialize(
        JsonSerializer.Serialize(this, SettingsJson.Default.NetworkConfig), SettingsJson.Default.NetworkConfig)!;

    public override string ToString() => Name.Length > 0 ? Name : Host;
}

/// <summary>Everything the user can choose, apart from networks.</summary>
public sealed class Preferences : ISoundChoice
{
    [JsonInclude, JsonExtensionData]
    internal Dictionary<string, JsonElement>? Unknown { get; set; }

    internal const Levels UsualSpokenLevels = Levels.All;

    internal const Levels UsualActivityLevels =
        Levels.Msgs | Levels.Public | Levels.Notices | Levels.PubNotices | Levels.Actions | Levels.DccMsgs | Levels.Hilight;

    internal const Levels UsualChatLevels = Levels.Msgs | Levels.DccMsgs;

    /// <summary>A reply in a channel starts with the nick it is for.</summary>
    public bool NamesInReplies { get; set; } = true;

    /// <summary>A reply starts with the message it answers, for those whose programs don't show that.</summary>
    public bool QuotesReplies { get; set; }

    /// <summary>Shows what can come next as commands, nicks and emoji are typed.</summary>
    public bool ShowsSuggestions { get; set; } = true;

    /// <summary>Speaks the first suggestion after a pause in typing.</summary>
    public bool SpeaksSuggestions { get; set; } = true;

    /// <summary>Says and shows which keys choose a suggestion.</summary>
    public bool TellsSuggestionKeys { get; set; } = true;

    /// <summary>Enter puts in the first suggestion when none was chosen, and sends when there is nothing left to put in.</summary>
    public bool EnterTakesSuggestion { get; set; }

    /// <summary>/help and a name opens the help window at that, instead of answering in the message list.</summary>
    public bool HelpOpensWindow { get; set; }

    /// <summary>Turns a name between colons into its emoji, as it is typed.</summary>
    public bool WritesEmoji { get; set; } = true;

    /// <summary>Who is ignored on every network.</summary>
    public List<string> Ignored { get; set; } = [];

    /// <summary>A copy, for a network that has some settings of its own.</summary>
    internal Preferences Copy() => JsonSerializer.Deserialize(JsonSerializer.Serialize(this, SettingsJson.Default.Preferences), SettingsJson.Default.Preferences)!;

    /// <summary>Opens a private chat when the user writes to someone with a command.</summary>
    public bool OpensOwnChats { get; set; } = true;

    /// <summary>Private messages from people the user doesn't know wait until the user takes them.</summary>
    public bool HoldsStrangers { get; set; }

    /// <summary>Whoever is in a channel with the user counts as known.</summary>
    public bool KnowsChannels { get; set; } = true;

    /// <summary>Minutes after which a private chat that nothing happens in is closed, or 0 for never.</summary>
    public int ChatsCloseAfter { get; set; }

    /// <summary>Goes to a channel that the user joins.</summary>
    public bool GoesToJoined { get; set; } = true;

    /// <summary>
    /// Goes to a private chat that opens by itself, as when someone writes. Off, since what is
    /// typed next could go to the wrong person.
    /// </summary>
    public bool GoesToNewChats { get; set; }

    /// <summary>One Status window has what the servers of all networks write. Otherwise each network has its own.</summary>
    public bool UsesStatusWindow { get; set; }

    /// <summary>
    /// A buffer that the user made closes when the last channel or chat in it does. Off, since a
    /// channel comes back into it when it is joined again.
    /// </summary>
    public bool ClosesEmptyWindows { get; set; }

    /// <summary>In a buffer with several channels, lines of the one that the user types to say its name too.</summary>
    public bool NamesActiveChannel { get; set; } = true;

    /// <summary>Joins channels that others invite the user to.</summary>
    public bool JoinsOnInvite { get; set; }

    /// <summary>A channel that is joined is joined on connecting from then on, until it is left. Otherwise only those that the user chose are.</summary>
    public bool KeepsJoined { get; set; }

    /// <summary>Asks whether to join a channel that someone invites the user to.</summary>
    public bool AsksOnInvite { get; set; }

    /// <summary>The topic of a channel is written into it when it is joined.</summary>
    public bool ShowsTopicOnJoin { get; set; } = true;

    /// <summary>What someone away says is shown once, and then only when it is another.</summary>
    public bool ShowsAwayReplyOnce { get; set; } = true;

    /// <summary>Lists who is in a channel after joining it.</summary>
    public bool ListsNicksOnJoin { get; set; }

    /// <summary>What Tab puts after a nick at the start of a message.</summary>
    public string NickSuffix { get; set; } = ":";

    /// <summary>A text that makes this many messages or more is asked about first: it was most likely pasted by mistake. 0 for never.</summary>
    public int PasteAsksFrom { get; set; } = 5;

    /// <summary>What happens with such a text.</summary>
    public LongPaste LongPaste { get; set; }

    /// <summary>One of <see cref="Core.PasteSite.Known"/>, the address of another, with "privatebin" before it if it runs that, or "none".</summary>
    public string PasteSite { get; set; } = Core.PasteSite.Known[0];

    /// <summary>What another site calls the text in its form. Empty for one that takes the text as it is.</summary>
    public string PasteField { get; set; } = "content";

    /// <summary>After how many days a paste site should delete a text.</summary>
    public int PasteDays { get; set; } = 7;

    /// <summary>What goes at the end of a part of a message that is too long for one line.</summary>
    public string SplitLineEnd { get; set; } = "";

    /// <summary>What the next part starts with.</summary>
    public string SplitLineStart { get; set; } = "";

    [JsonIgnore]
    internal Irc.Text.SplitMarks SplitMarks => new(SplitLineEnd, SplitLineStart);

    /// <summary>Milliseconds from one line to the next when many are sent. 0 sends them all at once.</summary>
    public int SendDelay { get; set; } = 2000;

    /// <summary>So many lines go out before that begins.</summary>
    public int SendAtOnce { get; set; } = 5;

    /// <summary>Writing something ends being away.</summary>
    public bool ReturnsOnWriting { get; set; }

    /// <summary>When to ask GitHub whether there is a newer AppleCat.</summary>
    public UpdateCheck UpdateCheck { get; set; } = UpdateCheck.Daily;

    /// <summary>When to ask AppleCat's site whether there is something newer of the scripts and plugins here.</summary>
    public UpdateCheck ExtensionCheck { get; set; } = UpdateCheck.Daily;

    /// <summary>Opens the window with what is new when there is a newer version, instead of only telling of it.</summary>
    public bool OpensUpdates { get; set; }

    /// <summary>Shows what changed when AppleCat starts for the first time after an update.</summary>
    public bool ShowsWhatIsNew { get; set; } = true;

    /// <summary>What programs that update themselves update to. Null for the kind that is installed now.</summary>
    public UpdateChannel? UpdateChannel { get; set; }

    /// <summary>Updates to development builds too.</summary>
    [JsonIgnore]
    public bool TakesDevBuilds
    {
        get => TakesDev(ChatApp.Version);
        set
        {
            if (value != TakesDevBuilds)
            {
                UpdateChannel = value ? Core.UpdateChannel.Dev : Core.UpdateChannel.Stable;
            }
        }
    }

    /// <summary>Whoever has a development build wants the next one, unless they chose otherwise.</summary>
    internal bool TakesDev(string version) => (UpdateChannel ?? (version.Contains('-', StringComparison.Ordinal) ? Core.UpdateChannel.Dev : Core.UpdateChannel.Stable)) == Core.UpdateChannel.Dev;

    /// <summary>Asks before AppleCat closes while it is connected.</summary>
    public bool AsksBeforeExit { get; set; }

    /// <summary>Joins a channel again after a kick.</summary>
    public bool RejoinsAfterKick { get; set; }

    /// <summary>A channel that was left stays open until it is closed.</summary>
    public bool KeepsLeftChannels { get; set; }

    /// <summary>After how many minutes without the keyboard or mouse to be away, or 0 for never.</summary>
    public int AutoAwayMinutes { get; set; }

    public bool IsAwayWhenLocked { get; set; }

    /// <summary>Answers those who write privately while the user is away, once each.</summary>
    public bool AnswersWhenAway { get; set; }

    public string AwayAnswer { get; set; } = UsualAwayAnswer;

    /// <summary>After how many minutes the same person is answered again, or 0 for once until the user is back.</summary>
    public int AwayAnswerAgainMinutes { get; set; }

    /// <summary>So many people at most are answered within <see cref="AwayAnswerSpanSeconds"/>.</summary>
    public int AwayAnswersAtMost { get; set; } = 4;

    public int AwayAnswerSpanSeconds { get; set; } = 10;

    /// <summary>What is older than this many minutes was kept by a bouncer or the server, and isn't answered.</summary>
    public int AwayAnswerNewerThanMinutes { get; set; } = 5;

    /// <summary>For how many minutes a channel isn't told again of the user going away, or 0 to tell it every time.</summary>
    public int AwayNewsGapMinutes { get; set; } = 5;

    public const string UsualAwayAnswer = "I'm away[: $A]";

    /// <summary>What the channels with <see cref="ConversationConfig.TellsAway"/> are told.</summary>
    public string AwayNews { get; set; } = UsualAwayNews;

    public string BackNews { get; set; } = UsualBackNews;

    public const string UsualAwayNews = "/me is away[: $A]";

    public const string UsualBackNews = "/me is back[ after $awaytime]";

    /// <summary>Also on networks that a bouncer stays connected to.</summary>
    public bool AutoAwayOnBouncers { get; set; }

    /// <summary>What a ban goes by when nothing else is said.</summary>
    public AppleCat.Irc.Protocol.BanKind BanType { get; set; }

    /// <summary>Texts that hide what others say anywhere.</summary>
    public List<string> Filters { get; set; } = [];

    /// <summary>Texts that keep what others say from being spoken. It is still shown.</summary>
    public List<string> SpeechFilters { get; set; } = [];

    // ---- Do not disturb.

    /// <summary>It is on until then, or null when it is off.</summary>
    public DateTimeOffset? QuietUntil { get; set; }

    /// <summary>The hours of each day when it turns itself on, such as "22:00-07:00", or empty.</summary>
    public string QuietHours { get; set; } = "";

    /// <summary>When these hours last began, so that turning it off holds until the next day.</summary>
    public DateTimeOffset? QuietHoursBegan { get; set; }

    /// <summary>It marks the user away this time.</summary>
    public bool IsQuietAway { get; set; }

    /// <summary>It marks the user away unless told otherwise.</summary>
    public bool QuietIsAway { get; set; }

    public bool QuietAllowsPrivate { get; set; }

    /// <summary>It holds back Windows notifications too. A screen reader would read them.</summary>
    public bool QuietStopsNotifications { get; set; } = true;

    /// <summary>The nicks that get through it.</summary>
    public List<string> QuietAllowed { get; set; } = [];

    // ---- What is spoken.

    public bool Speaks { get; set; } = true;

    /// <summary>Messages in the conversation that is open.</summary>
    public bool SpeaksOpenConversation { get; set; } = true;

    /// <summary>Messages in other channels.</summary>
    public bool SpeaksOtherChannels { get; set; }

    /// <summary>What servers say while another conversation is open.</summary>
    public bool SpeaksServerWindows { get; set; } = true;

    /// <summary>The two of them as one choice, besides the conversation that is open.</summary>
    [JsonIgnore]
    public SpokenPlaces SpokenPlaces
    {
        get => (SpeaksOtherChannels, SpeaksServerWindows) switch
        {
            (false, false) => SpokenPlaces.Current,
            (false, true) => SpokenPlaces.CurrentAndServers,
            (true, true) => SpokenPlaces.All,
            _ => SpokenPlaces.AllButServers,
        };
        set
        {
            SpeaksOtherChannels = value is SpokenPlaces.All or SpokenPlaces.AllButServers;
            SpeaksServerWindows = value is SpokenPlaces.All or SpokenPlaces.CurrentAndServers;
        }
    }

    public bool SpeaksMentions { get; set; } = true;

    /// <summary>For a nick that is a common word: it counts as a mention only where a message starts with it.</summary>
    public bool IsNickAtStartOnly { get; set; }

    /// <summary>The user's nick in a message is a mention. Without it only highlight words are.</summary>
    public bool HighlightsNick { get; set; } = true;

    public bool SpeaksPrivateMessages { get; set; } = true;

    /// <summary>Whether what is spoken still is while another program is in front.</summary>
    public bool SpeaksInBackground { get; set; } = true;

    /// <summary>In the background only what is meant for the user is spoken: mentions, private messages and notices to them.</summary>
    public bool SpeaksOnlyPersonalInBackground { get; set; }

    /// <summary>Speech goes on while the computer is locked.</summary>
    public bool SpeaksWhenLocked { get; set; } = true;

    /// <summary>Says of each encrypted message that it is.</summary>
    public bool SpeaksEncrypted { get; set; }

    /// <summary>Scripts and plugins can speak.</summary>
    public bool SpeaksScripts { get; set; } = true;

    /// <summary>How much they can say in ten seconds, or 0 for any number.</summary>
    public int ScriptSpeechLimit { get; set; } = 10;

    /// <summary>With more messages than this from one channel in <see cref="BusySeconds"/>, the rest are counted and not read.</summary>
    public int BusyCount { get; set; } = 6;

    public int BusySeconds { get; set; } = 8;

    public bool SpeaksOwnMessages { get; set; } = true;

    /// <summary>The lines that are spoken in the conversation that is open. Mentions always are.</summary>
    [JsonConverter(typeof(LevelsConverter))]
    public Levels SpokenLevels { get; set; } = UsualSpokenLevels;

    public SpeechFormatting SpokenFormatting { get; set; } = SpeechFormatting.StruckOut;

    public bool SpeaksConnection { get; set; } = true;

    public bool SpeaksFriends { get; set; } = true;

    /// <summary>When a line that is spoken comes with its network, where its format has a place for it.</summary>
    public SpokenNetwork SpokenNetwork { get; set; } = SpokenNetwork.Several;

    /// <summary>Whether typing is spoken at all. <see cref="TypingSpeech"/> says from where.</summary>
    public bool SpeaksTyping
    {
        get => TypingSpeech != TypingFrom.Off;
        set => TypingSpeech = !value ? TypingFrom.Off : TypingSpeech == TypingFrom.Off ? TypingFrom.Current : TypingSpeech;
    }

    /// <summary>From where typing is spoken.</summary>
    public TypingFrom TypingSpeech { get; set; } = TypingFrom.Current;

    /// <summary>Also while another program is in front.</summary>
    public bool SpeaksTypingInBackground { get; set; } = true;

    /// <summary>The topic of a channel that was just joined, and who set it.</summary>
    public bool SpeaksTopicOnJoin { get; set; } = true;

    /// <summary>Windows' own voice speaks while no screen reader is running.</summary>
    public bool UsesWindowsVoice { get; set; }

    /// <summary>The name of the system's voice to use, or empty for its usual one.</summary>
    public string Voice { get; set; } = "";

    /// <summary>From 0 to 100. In the middle, the voice speaks at its own speed.</summary>
    public int VoiceSpeed { get; set; } = 50;

    /// <summary>How high the voice of the system is, from 0 to 100.</summary>
    public int VoicePitch { get; set; } = 50;

    public int VoiceVolume { get; set; } = 100;

    /// <summary>Up and Down in the message box go through what was sent in that conversation, not everywhere.</summary>
    public bool KeepsSentApart { get; set; } = true;

    /// <summary>Counts messages instead of reading them when many come at once.</summary>
    public bool SumsUpBusyChannels { get; set; }

    // ---- How a message reads.

    public SpeechFormats SpeechFormats { get; set; } = new();

    public SpokenEmoji SpokenEmoji { get; set; }

    public SpokenLinks SpokenLinks { get; set; }

    /// <summary>What a message replies to is read with it.</summary>
    public bool SpeaksReplies { get; set; } = true;

    /// <summary>Reactions are read with their message.</summary>
    public bool SpeaksReactions { get; set; } = true;

    /// <summary>The time of a line that is spoken as it arrives.</summary>
    public TimePlace SpokenTime { get; set; } = TimePlace.Before;

    /// <summary>When that time is spoken.</summary>
    public TimeWhen SpokenTimeWhen { get; set; }

    /// <summary>What a command lists, such as /help and /names, is read without the times that it has in the list.</summary>
    public bool SkipsAnswerTimes { get; set; }

    /// <summary>What is spoken when a command lists lines, such as /lastlog.</summary>
    public SpokenList SpokenList { get; set; }

    /// <summary>A list with more lines than this isn't read out, and only how many there are is said.</summary>
    public int SpokenListLines { get; set; } = 20;

    /// <summary>What a command answers is moved in a little on screen where it has no time, to tell it from messages.</summary>
    public bool IndentsAnswers { get; set; }

    /// <summary>The time of a line that is read in the list or by its keys.</summary>
    public TimePlace ListTime { get; set; } = TimePlace.Before;

    /// <summary>Whoever left the message list on its last line comes back to the newest, not to the one selected then.</summary>
    public bool ListStartsAtNewest { get; set; } = true;

    /// <summary>The time on screen.</summary>
    public TimePlace ShownTime { get; set; } = TimePlace.Before;

    public TimeFormat TimeFormat { get; set; }

    /// <summary>
    /// Settings that AppleCat has only on one system, by their names. What isn't here is as usual,
    /// and a version that doesn't know one keeps it.
    /// </summary>
    public Dictionary<string, string> OfSystem { get; set; } = [];

    /// <summary>What /exec runs commands with on Windows.</summary>
    public ExecShell ExecShell { get; set; }

    /// <summary>Where it runs them, or empty for the user's own folder.</summary>
    public string ExecFolder { get; set; } = "";

    /// <summary>When it says that a program ended.</summary>
    public ExecEnding ExecEnding { get; set; }

    /// <summary>So many lines of one program are shown at most. 0 is all.</summary>
    public int ExecShown { get; set; } = 1000;

    /// <summary>So many are sent to others at most, 0 is all.</summary>
    public int ExecSent { get; set; }

    /// <summary>The pattern for <see cref="TimeFormat.Custom"/>, such as "HH:mm:ss".</summary>
    public string TimePattern { get; set; } = "HH:mm";

    public bool TimeHasSeconds { get; set; }

    /// <summary>
    /// New messages show when they got here by this computer's clock, instead of when the server says
    /// they were sent. Older ones always have the server's time. Both are shown in the local time zone.
    /// </summary>
    public bool UsesOwnClock { get; set; }

    /// <summary>The lines that have a time.</summary>
    [JsonConverter(typeof(LevelsConverter))]
    public Levels TimeLevels { get; set; } = Levels.All;

    /// <summary>A line of its own for each new day.</summary>
    public bool ShowsDays { get; set; } = true;

    // ---- What is shown.

    /// <summary>Lines that aren't shown anywhere.</summary>
    [JsonConverter(typeof(LevelsConverter))]
    public Levels HiddenLevels { get; set; }

    /// <summary>The server's message of the day.</summary>
    public bool ShowsMessageOfTheDay { get; set; } = true;

    public ThemeChoice Theme { get; set; }

    public double TextScale { get; set; } = 1;

    public string Font { get; set; } = "";

    /// <summary>The font of everything but the messages, or empty for the system's.</summary>
    public string WindowFont { get; set; } = "";

    /// <summary>The title bar has the colors of the theme.</summary>
    public bool ColorsTitleBar { get; set; } = true;

    /// <summary>The message under the mouse has buttons to reply, react and so on.</summary>
    public bool HasMessageButtons { get; set; } = true;

    /// <summary>A picture behind the messages, or empty for none.</summary>
    public string BackgroundPicture { get; set; } = "";

    /// <summary>How much of that picture is shown, in percent. Less when text would be hard to read.</summary>
    public int BackgroundStrength { get; set; } = 15;

    /// <summary>How much of what is behind the window it covers, in percent.</summary>
    public int WindowOpacity { get; set; } = 100;

    /// <summary>When pictures with several frames move. Strangers send them, so they are still at first.</summary>
    public Motion Animations { get; set; }

    public MessageLayout Layout { get; set; }

    /// <summary>The space between one message and the next.</summary>
    public MessageSpacing Spacing { get; set; } = MessageSpacing.Normal;

    /// <summary>The height of each line of text, in percent of what the font asks for.</summary>
    public int LineHeight { get; set; } = 100;

    /// <summary>Lists, the topic and the status bar take less room.</summary>
    public bool IsCompact { get; set; }

    /// <summary>Messages with more characters than this show only their start, until they are opened. 0 for never.</summary>
    public int FoldsMessagesAt { get; set; }

    /// <summary>Lines of text art are never broken, and shrink to fit.</summary>
    public bool FitsArt { get; set; } = true;

    public bool HasBoldText { get; set; }

    /// <summary>What is around a nick before its message.</summary>
    public NickMarks NickMarks { get; set; }

    /// <summary>/names shows the nicks in columns, not one after the other in one line.</summary>
    public bool ListsNicksInColumns { get; set; } = true;

    /// <summary>The most columns for /names, or 0 for as many as fit across the message list.</summary>
    public int NamesColumns { get; set; }

    /// <summary>The most letters across for /names, or 0 for all that the message list has room for.</summary>
    public int NamesWidth { get; set; }

    /// <summary>Owner, op, bot and the like, beside nicks in the message list.</summary>
    public RoleStyle MessageRoles { get; set; } = RoleStyle.Signs;

    /// <summary>The same in the nick list.</summary>
    public RoleStyle NickListRoles { get; set; } = RoleStyle.Signs;

    public bool ColorsRoles { get; set; } = true;

    /// <summary>Icons for joins, parts and other events, for encrypted messages, and in the list of conversations.</summary>
    public bool ShowsIcons { get; set; } = true;

    /// <summary>What lines look like in the list when the layout is Custom.</summary>
    public SpeechFormats ListFormats { get; set; } = new();

    /// <summary>How lines read in the list, in any layout.</summary>
    public SpeechFormats ReadFormats { get; set; } = new();

    /// <summary>What is copied of a message, or empty for the default.</summary>
    public string CopyFormat { get; set; } = "";

    /// <summary>What is copied in the other way, or empty for the default.</summary>
    public string OtherCopyFormat { get; set; } = "";

    /// <summary>The colors that the user chose, by name. They come before those of the color theme.</summary>
    public Dictionary<string, string> Colors { get; set; } = [];

    /// <summary>The color theme in use, or null for the usual colors.</summary>
    public ColorTheme? ColorTheme { get; set; }

    /// <summary>The names of the themes for when the system uses light and dark colors. Empty for whichever is in use.</summary>
    public string DayColorTheme { get; set; } = "";

    public string NightColorTheme { get; set; } = "";

    /// <summary>The accent color is the system's, unless the user chose one of their own.</summary>
    public bool FollowsSystemAccent { get; set; }

    /// <summary>Shows *this* in bold and _this_ underlined.</summary>
    public bool ShowsEmphasis { get; set; } = true;

    /// <summary>And /this/ in italics.</summary>
    public bool HasEmphasisItalics { get; set; }

    /// <summary>Also when there are several words between the signs.</summary>
    public bool HasEmphasisOfWords { get; set; }

    /// <summary>Without the signs.</summary>
    public bool ReplacesEmphasis { get; set; }

    /// <summary>A line above the message box that shows how the message will look, while there is formatting in it.</summary>
    public bool ShowsFormatPreview { get; set; } = true;

    /// <summary>Buttons for text styles, colors and emoji beside the message box.</summary>
    public bool ShowsFormatBar { get; set; } = true;

    /// <summary>The conversations in a row, besides the list or in place of it.</summary>
    public TabPlace ConversationTabs { get; set; }

    /// <summary>People who are away are fainter in the nick list.</summary>
    public bool DimsAway { get; set; } = true;

    /// <summary>Pointing at a nick shows what is known about them.</summary>
    public bool ShowsNickCards { get; set; } = true;

    /// <summary>Asks sites for the pictures that people chose. They see the address of who asks, so this is off at first.</summary>
    public bool ShowsAvatars { get; set; }

    /// <summary>The same for the pictures of networks.</summary>
    public bool ShowsNetworkIcons { get; set; }

    /// <summary>The list of networks has only those that the user did something with, not all that came with AppleCat.</summary>
    public bool ListsOnlyUsedNetworks { get; set; }

    /// <summary>The width of the column of nicks, when they have one.</summary>
    public int NickColumnWidth { get; set; } = 130;

    /// <summary>A line between one message and the next.</summary>
    public bool HasDividers { get; set; }

    /// <summary>Every other message has a background of its own.</summary>
    public bool ShadesRows { get; set; }

    /// <summary>Emoji have their colors, and not that of the text.</summary>
    public bool ColorsEmoji { get; set; } = true;

    /// <summary>A message of only a few emoji shows them larger.</summary>
    public bool EnlargesEmoji { get; set; } = true;

    /// <summary>What is searched for has a background of its own in the messages.</summary>
    public bool MarksFound { get; set; } = true;

    /// <summary>Beside the scroll bar, marks show where mentions, bookmarks, found messages and the first unread one are.</summary>
    public bool ShowsScrollMarks { get; set; } = true;

    public Brackets TimeBrackets { get; set; }

    /// <summary>Leaves out a time that is the same as that of the line before.</summary>
    public bool ShowsTimeOnce { get; set; }

    /// <summary>Colors that people put in their messages.</summary>
    public bool ShowsColors { get; set; } = true;

    /// <summary>Joins in one color, and parts, quits and kicks in another.</summary>
    public bool ColorsEvents { get; set; } = true;

    public bool ShowsTopic { get; set; } = true;

    public bool ShowsStatusBar { get; set; } = true;

    /// <summary>The size of the nick list in percent of the rest.</summary>
    public int NickListSize { get; set; } = 100;

    /// <summary>The size of the messages in percent of the rest.</summary>
    public int MessageSize { get; set; } = 100;

    /// <summary>The size of the message box in percent of the rest.</summary>
    public int BoxSize { get; set; } = 100;

    /// <summary>The size of the conversation list in percent of the rest.</summary>
    public int TreeSize { get; set; } = 100;

    /// <summary>Asks sites for the titles of links that are sent. They see the address of who asks, so this is off at first.</summary>
    public bool ShowsLinkTitles { get; set; }

    /// <summary>Shows the pictures of links too, small and under their message.</summary>
    public bool ShowsLinkPictures { get; set; }

    /// <summary>How wide these pictures are at most.</summary>
    public int LinkPictureWidth { get; set; } = 320;

    /// <summary>The nick that new networks begin with, or empty for the one of the first network.</summary>
    public string UsualNick { get; set; } = "";

    /// <summary>The nicks to take, with spaces between them, when the usual one is in use. They are for networks without any of their own.</summary>
    public string AlternateNicks { get; set; } = "";

    /// <summary>Tells the user when they write to someone who has left the channel.</summary>
    public bool WarnsOfAbsent { get; set; } = true;

    /// <summary>After how many minutes in other programs it says what was missed, or 0 for never.</summary>
    public int CatchUpMinutes { get; set; }

    /// <summary>What is told about missed messages, besides how many there were: who wrote them.</summary>
    public bool MissedPeople { get; set; } = true;

    /// <summary>Who wrote most of them.</summary>
    public bool MissedMost { get; set; }

    public bool MissedMentions { get; set; } = true;

    public bool MissedLinks { get; set; }

    /// <summary>When the first and the last one came.</summary>
    public bool MissedTimes { get; set; }

    /// <summary>Sounds for messages of certain people.</summary>
    public List<PersonSound> SoundsOfPeople { get; set; } = [];

    /// <summary>How they were kept before they could be for some places only. It is read and not written.</summary>
    [JsonPropertyName("PersonSounds"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? OldPersonSounds { get; set; }

    /// <summary>People with a sound of their own are heard from conversations that aren't open too, whatever else is.</summary>
    public bool PersonSoundsEverywhere { get; set; }

    /// <summary>And from where the user turned sounds off.</summary>
    public bool PersonSoundsWhereMuted { get; set; }

    /// <summary>What plays when one of them mentions the user.</summary>
    public MentionSound PersonSoundsOnMention { get; set; }

    /// <summary>Says a nick only once when the same person goes on.</summary>
    public bool SpeaksNickOnce { get; set; }

    /// <summary>Asks before it opens a link that may pretend to go somewhere else.</summary>
    public bool GuardsLinks { get; set; } = true;

    /// <summary>Sites that <see cref="GuardsLinks"/> never asks about, and those it always does.</summary>
    public List<string> TrustedSites { get; set; } = [];

    public List<string> UnwantedSites { get; set; } = [];

    /// <summary>E-mail addresses in messages are links too.</summary>
    public bool LinksMail { get; set; } = true;

    /// <summary>Keeps messages quiet that go on and on.</summary>
    public bool GuardsSpam { get; set; }

    /// <summary>Doesn't show them at all.</summary>
    public bool HidesSpam { get; set; }

    /// <summary>How often the same text makes it spam.</summary>
    public int SpamRepeats { get; set; } = 3;

    /// <summary>The seconds in which that counts.</summary>
    public int SpamSeconds { get; set; } = 60;

    /// <summary>How many people in a channel a message names to be spam, or 0 for any number.</summary>
    public int SpamNames { get; set; } = 6;

    /// <summary>What someone can flood us with, to be ignored for it by itself. Nothing for not at all.</summary>
    public Levels AutoIgnoreLevels { get; set; }

    /// <summary>For how many minutes.</summary>
    public int AutoIgnoreMinutes { get; set; } = 5;

    /// <summary>More than this many of a kind within <see cref="AutoIgnoreSeconds"/> are a flood.</summary>
    public int AutoIgnoreLines { get; set; } = 4;

    public int AutoIgnoreSeconds { get; set; } = 8;

    /// <summary>A private chat goes along when someone writes from another nick, but the same account and address.</summary>
    public bool FollowsChats { get; set; } = true;

    /// <summary>Who goes away and comes back is only shown in the channel that is open, and not in all of them.</summary>
    public bool ShowsAwayOnce { get; set; } = true;

    /// <summary>Asks for what is known of someone who left when a /whois finds nobody.</summary>
    public bool AsksWhowas { get; set; } = true;

    /// <summary>Shows a new nick of the user's own once, and not in every channel.</summary>
    public bool ShowsOwnNickOnce { get; set; }

    /// <summary>/kickban kicks and then bans.</summary>
    public bool KicksBeforeBan { get; set; }

    /// <summary>In a channel with more people than this, they aren't listed after joining. 0 is for any number.</summary>
    public int MostNicksOnJoin { get; set; }

    /// <summary>Joins say the account and the real name too.</summary>
    public bool ShowsExtendedJoins { get; set; }

    /// <summary>Changes of modes in words, such as "ann made bob op", in place of +o bob.</summary>
    public bool ShowsModesInWords { get; set; }

    /// <summary>Tells in channels who logs in to an account or out of it.</summary>
    public bool ShowsAccounts { get; set; }

    /// <summary>A /whois leaves out the letters and digits that some networks put in the names of ! channels.</summary>
    public bool HidesChannelIds { get; set; } = true;

    /// <summary>Asks the server for the details of the people in a channel after joining it.</summary>
    public bool SyncsChannels { get; set; } = true;

    /// <summary>In channels with at most this many of them.</summary>
    public int MostToAskAbout { get; set; } = 1000;

    /// <summary>How many people who join at most are asked about at once, on servers that don't say the account of who joins. 0 never asks.</summary>
    public int MostAccountsToAsk { get; set; } = 10;

    /// <summary>Minutes between two questions for which friends are online, on servers that can't tell by themselves.</summary>
    public int FriendCheckMinutes { get; set; } = 1;

    /// <summary>Minutes between two questions whether a friend is away, on servers that don't tell. 0 never asks.</summary>
    public int FriendWhoisMinutes { get; set; } = 5;

    /// <summary>Goes to a channel that is joined on connecting when someone invites the user to it.</summary>
    public bool JoinsKnownOnInvite { get; set; } = true;

    /// <summary>Tries again every five minutes when a channel is unavailable for a while, as after a netsplit.</summary>
    public bool RejoinsUnavailable { get; set; } = true;

    /// <summary>Minutes until /knockout lets someone in again.</summary>
    public int KnockoutMinutes { get; set; } = 5;

    /// <summary>One wildcard kicks or changes at most this many people. 0 is for any number.</summary>
    public int MostByWildcard { get; set; } = 6;

    /// <summary>A line about a netsplit names at most this many. 0 is for all.</summary>
    public int MostSplitNicks { get; set; } = 10;

    /// <summary>The same for those who are back.</summary>
    public int MostNetjoinNicks { get; set; } = 10;

    /// <summary>The user's own modes after connecting, unless the network has some.</summary>
    public string UserModes { get; set; } = "+i";

    /// <summary>Their modes after becoming a server operator with /oper.</summary>
    public string OperModes { get; set; } = "";

    /// <summary>A notice to the user that begins with [#cats] is shown in that channel.</summary>
    public bool PutsNoticesInChannels { get; set; } = true;

    /// <summary>How /wall writes to the ops of a channel.</summary>
    public string WallFormat { get; set; } = UsualWallFormat;

    public const string UsualWallFormat = "[Wall/$0] $1-";

    /// <summary>/3 goes to window 3.</summary>
    public bool HasNumberCommands { get; set; } = true;

    /// <summary>What a command can begin with. The / always works.</summary>
    public string CommandMarks { get; set; } = "/";

    /// <summary>What <see cref="Irc.Protocol.BanKind.Custom"/> goes by.</summary>
    public Irc.Protocol.BanParts BanParts { get; set; }

    /// <summary>Shows bouncers themselves in the list, and chats with their services. Otherwise they are there only when there is a reason.</summary>
    public bool ShowsBouncers { get; set; }

    /// <summary>Networks that were added to a bouncer elsewhere are added here too, without asking.</summary>
    public bool AddsBouncerNetworks { get; set; }

    /// <summary>Tells once that the user is away or back on several networks, and not for each of them.</summary>
    public bool ShowsOwnAwayOnce { get; set; }

    /// <summary>In a buffer with several channels, tells once when someone joins or leaves more than one of them together.</summary>
    public bool ShowsJoinsOnce { get; set; }

    /// <summary>Shows a quit in one of the channels that someone was in, with the names of all of them.</summary>
    public bool ShowsQuitOnce { get; set; }

    /// <summary>A space stands where the sign of someone's status would, so that the nicks are in line.</summary>
    public bool ShowsEmptyMode { get; set; } = true;

    /// <summary>The status bar has the lag when it is more than this, in hundredths of a second.</summary>
    public int LeastLag { get; set; } = 100;

    /// <summary>For how many minutes whoever sent spam is ignored, or 0 for not at all.</summary>
    public int SpamIgnoreMinutes { get; set; }

    /// <summary>Warns of private messages that try to trick the user.</summary>
    public bool WarnsOfScams { get; set; } = true;

    /// <summary>Server notices that have a place of their own. The others go to the server window.</summary>
    public Dictionary<ServerNoticeKind, NoticePlace> NoticePlaces { get; set; } = [];

    /// <summary>Tells of a netsplit in one line for each channel, and the same when they are back.</summary>
    public bool FoldsNetsplits { get; set; } = true;

    /// <summary>Shows three or more joins, parts and quits in a row as one line.</summary>
    public bool GroupsTraffic { get; set; }

    /// <summary>Plays the sounds of joins, parts and the like that aren't shown.</summary>
    public bool SoundsHiddenEvents { get; set; }

    /// <summary>Shows the lines in which a server says what it supports.</summary>
    public bool ShowsServerSupport { get; set; }

    /// <summary>What the server offers besides plain IRC, and what of it is used, as lines when connecting.</summary>
    public bool ShowsCapabilities { get; set; }

    /// <summary>What the server says to everyone who connects: its name and version, and how many users it has.</summary>
    public bool ShowsGreeting { get; set; } = true;

    /// <summary>Shows the modes of channels in the channel list, where the server tells them.</summary>
    public bool ListsChannelModes { get; set; }

    /// <summary>Hides joins, parts, quits and nick changes of those who haven't said anything lately.</summary>
    public bool HidesIdleTraffic { get; set; }

    /// <summary>How many minutes lately is.</summary>
    public int IdleMinutes { get; set; } = 10;

    /// <summary>A color for each nick. One that the user gave a color has it either way.</summary>
    public bool ColorsNicks { get; set; } = true;

    /// <summary>Colors for conversations in which something is new.</summary>
    public bool ColorsActivity { get; set; } = true;

    public bool ShowsFormatting { get; set; } = true;

    public bool ShowsPeople { get; set; } = true;

    // ---- Where lines go.

    /// <summary>The lines that count as unread.</summary>
    [JsonConverter(typeof(LevelsConverter))]
    public Levels ActivityLevels { get; set; } = UsualActivityLevels;

    /// <summary>The private lines that open a chat of their own.</summary>
    [JsonConverter(typeof(LevelsConverter))]
    public Levels ChatLevels { get; set; } = UsualChatLevels;

    /// <summary>The levels of conversations that weren't given any.</summary>
    [JsonConverter(typeof(LevelsConverter))]
    public Levels DefaultLevels { get; set; }

    /// <summary>A window with a line's level goes before the channel or chat that the line is from.</summary>
    public bool ChecksLevelFirst { get; set; }

    public RoutePlace ErrorsGo { get; set; } = RoutePlace.ServerAndCurrent;

    /// <summary>Errors about a channel. They are always in the channel too, when it is open.</summary>
    public RoutePlace ChannelErrorsGo { get; set; } = RoutePlace.ServerAndCurrent;

    public RoutePlace WallopsGo { get; set; }

    public RoutePlace InvitesGo { get; set; } = RoutePlace.ServerAndCurrent;

    // ---- Alerts.

    /// <summary>Words that count as a mention, as well as the nick.</summary>
    public List<string> MentionWords { get; set; } = [];

    /// <summary>Commands that keys run, such as "Ctrl+F2" for "/away lunch".</summary>
    public Dictionary<string, string> CommandKeys { get; set; } = [];

    /// <summary>The terminal has taken what it can from the old, shared list, even if it has no commands now.</summary>
    [JsonInclude]
    internal bool HasTerminalCommands { get; set; }

    /// <summary>Joins, parts and quits say where someone connects from.</summary>
    public bool ShowsHosts { get; set; }

    /// <summary>Tells in channels when people go away and come back. Few want that from every channel, and one can have it on its own.</summary>
    public bool ShowsAway { get; set; }

    /// <summary>Speaks it where it is shown, while the program is in front.</summary>
    public bool SpeaksAway { get; set; } = true;

    public bool SpeaksAwayInBackground { get; set; } = true;

    /// <summary>The reason for being away is told with it, also the user's own.</summary>
    public bool ShowsAwayMessage { get; set; } = true;

    /// <summary>The language to check spelling in, such as "de-DE", or empty for that of Windows.</summary>
    public string SpellingLanguage { get; set; } = "";

    /// <summary>Words that are spelled right, whatever the dictionary says.</summary>
    public List<string> SpellingWords { get; set; } = [];

    /// <summary>How wide the lists beside the messages are.</summary>
    public int TreeWidth { get; set; } = 220;

    public int NickListWidth { get; set; } = 180;

    public Side TreeSide { get; set; } = Side.Left;

    public Side NickListSide { get; set; } = Side.Right;

    /// <summary>In a window that is too narrow, the nick list goes away first, and then the list of buffers.</summary>
    public bool HidesListsWhenNarrow { get; set; } = true;

    public TreeFilter TreeFilter { get; set; }

    public PeopleOrder PeopleOrder { get; set; }

    /// <summary>The first of each role in the nick list has its name above it.</summary>
    public bool HasRoleHeadings { get; set; }

    /// <summary>How many people there are is above the nick list.</summary>
    public bool CountsPeople { get; set; } = true;

    /// <summary>The message box grows to this many lines.</summary>
    public int BoxLines { get; set; } = 6;

    /// <summary>It is never lower than this many.</summary>
    public int BoxLinesAtLeast { get; set; } = 1;

    public int TopicLines { get; set; } = 3;

    /// <summary>The widest that lines of messages get, in characters, or 0 for the whole list.</summary>
    public int MessageWidth { get; set; }

    public bool ShowsMenuBar { get; set; } = true;

    /// <summary>The own nick is a button beside the message box.</summary>
    public bool ShowsNickButton { get; set; } = true;

    /// <summary>What is behind a link is shown while the mouse points at it.</summary>
    public bool ShowsLinkCards { get; set; }

    public bool KeepsDialogSizes { get; set; } = true;

    /// <summary>Notifications pop up also for what a screen reader has just read.</summary>
    public bool PopsUpSpoken { get; set; }

    public bool NotifiesKicks { get; set; } = true;

    public bool NotifiesConnection { get; set; }

    public bool NotifiesFriends { get; set; }

    /// <summary>When they go offline too.</summary>
    public bool NotifiesFriendsGone { get; set; }

    public bool NotifiesReactions { get; set; }

    /// <summary>Minutes until the sound for a mention or private message that still waits comes again, or 0 for never.</summary>
    public int RemindMinutes { get; set; }

    /// <summary>How many times at most, or 0 for until it is read.</summary>
    public int RemindTimes { get; set; }

    public bool NotifiesMentions { get; set; } = true;
    public bool NotifiesPrivateMessages { get; set; } = true;
    public bool NotifiesFailedLogins { get; set; } = true;
    public bool NotifiesReconnects { get; set; }

    /// <summary>Tells of errors from the server, and of what goes wrong with a connection.</summary>
    public bool NotifiesErrors { get; set; }

    /// <summary>When a file transfer is over, whether it worked or not.</summary>
    public bool NotifiesFiles { get; set; } = true;

    /// <summary>Notifications come while AppleCat is in front too, for conversations that aren't on screen.</summary>
    public bool NotifiesInFront { get; set; }

    /// <summary>Shows what each sound is for in the status bar.</summary>
    public bool ShowsSounds { get; set; }

    /// <summary>Says "op", "bot" and the like before the nick of who speaks.</summary>
    public bool SpeaksRoles { get; set; }

    /// <summary>The nick list says what someone is before the nick, not after it.</summary>
    public bool ReadsRolesFirst { get; set; }

    /// <summary>Nothing is in a paler color than the rest.</summary>
    public bool HasFullContrast { get; set; }

    /// <summary>Black and white with strong colors, in light and dark, without a contrast theme of the whole system.</summary>
    public bool HasHighContrast { get; set; }

    /// <summary>Everyone has a shape before the nick, always the same one, for telling people apart without colors.</summary>
    public bool ShowsNickShapes { get; set; }

    /// <summary>Buttons, check boxes and rows of lists are taller, so that they are easier to hit.</summary>
    public bool HasLargeTargets { get; set; }

    /// <summary>A frame shows around the window for a moment when someone mentions or writes to the user.</summary>
    public bool FlashesWindow { get; set; }

    /// <summary>How many of the buffers used last the menu of the program's icon has. The system can keep their names, so 0 is for those who don't want that.</summary>
    public int IconMenuBuffers { get; set; } = 10;

    /// <summary>The taskbar button shows how many mentions and private messages wait.</summary>
    public bool ShowsWaitingOnTaskbar { get; set; } = true;

    /// <summary>The windows stay in front of other programs.</summary>
    public bool StaysOnTop { get; set; }

    /// <summary>Asks about Caps Lock after a message that was all in capitals.</summary>
    public bool ChecksCapsLock { get; set; } = true;

    /// <summary>The outline around what has the keyboard is twice as thick.</summary>
    public bool HasThickFocus { get; set; }

    public bool PlaysSounds { get; set; } = true;

    public int SoundVolume { get; set; } = 50;

    /// <inheritdoc/>
    public string SoundProfile { get; set; } = "";

    /// <inheritdoc/>
    public Dictionary<string, List<SoundEvent>> OwnSoundProfiles { get; set; } = [];

    /// <inheritdoc/>
    public Dictionary<SoundEvent, bool> SoundSwitches { get; set; } = [];

    /// <summary>The user's own files, instead of AppleCat's.</summary>
    public Dictionary<SoundEvent, string> SoundFiles { get; set; } = [];

    /// <summary>The sound theme in use, or empty for AppleCat's own.</summary>
    public string SoundTheme { get; set; } = "";

    /// <summary>The skin tone of the emoji that the user writes.</summary>
    public SkinTone SkinTone { get; set; }

    /// <summary>The conversations whose messages and events have a sound.</summary>
    public SoundPlace SoundPlace { get; set; }

    public bool PlaysSoundsInBackground { get; set; } = true;

    /// <summary>From where typing has its sound.</summary>
    public TypingFrom TypingSound { get; set; } = TypingFrom.Current;

    /// <summary>The sound for typing too.</summary>
    public bool PlaysTypingInBackground { get; set; } = true;

    /// <summary>Keeps sounds from piling up.</summary>
    public bool LimitsSounds { get; set; } = true;

    /// <summary>Milliseconds before the same sound of a message or event plays again. Only a few different ones play in that time.</summary>
    public int SoundGap { get; set; } = 250;

    /// <summary>So many different sounds may play within <see cref="SoundGap"/>, such as a server's notice of a quit and the quit itself.</summary>
    public int SoundsTogether { get; set; } = 4;

    /// <summary>Milliseconds between the sounds of mentions and private messages.</summary>
    public int AlertGap { get; set; } = 250;

    /// <summary>Being kicked, a failed login and the like sound however soon they come after another.</summary>
    public bool AlwaysPlaysImportant { get; set; } = true;

    /// <summary>Goes quiet when many mentions and private messages come at once, until there is a lull.</summary>
    public bool QuietsFloods { get; set; } = true;

    public int FloodCount { get; set; } = 8;

    /// <summary>The seconds that <see cref="FloodCount"/> is counted in.</summary>
    public int FloodSeconds { get; set; } = 10;

    /// <summary>How many seconds without any end a flood.</summary>
    public int FloodLull { get; set; } = 3;

    /// <summary>Mentions and private messages that were missed have one sound together, or none.</summary>
    public bool PlaysMissedSound { get; set; } = true;

    /// <summary>Every one that was missed has its sound, as if it were new.</summary>
    public bool PlaysEveryMissed { get; set; }

    /// <summary>Mentions and private messages sound in the conversation that the user is reading too.</summary>
    public bool PlaysWhenReading { get; set; } = true;

    /// <summary>How many minutes old a message is when it counts as missed.</summary>
    public int MissedMinutes { get; set; } = 2;

    public bool ShowsNotifications { get; set; } = true;

    public bool FlashesTaskbar { get; set; } = true;

    // ---- Writing.

    public bool SendsTyping { get; set; } = true;

    /// <summary>Tells people in private chats when their messages were read, and shows when they read ours.</summary>
    public bool SendsReadReceipts { get; set; }

    /// <summary>Has servers hold back the private messages of those who are ignored.</summary>
    public bool IgnoresOnServer { get; set; }

    /// <summary>Asks for the password when NickServ wants to know who we are and no login is set.</summary>
    public bool OffersLogin { get; set; } = true;

    public bool ChecksSpelling { get; set; } = true;

    public bool TabCompletes { get; set; } = true;

    /// <summary>Channel names are spoken as words: "my cats" for #my_cats.</summary>
    public bool SpeaksPlainNames { get; set; }

    // ---- Encrypted conversations.

    /// <summary>They are kept in the history and the text files, where anyone who gets those can read them.</summary>
    public bool KeepsEncrypted { get; set; }

    /// <summary>Notifications show what they say.</summary>
    public bool NotifiesEncrypted { get; set; }

    /// <summary>Scripts and plugins see them.</summary>
    public bool ScriptsReadEncrypted { get; set; }

    /// <summary>Reads the older form of FiSH too, which shows when parts of messages are the same.</summary>
    public bool ReadsFishEcb { get; set; }

    /// <summary>Who gets an answer when they want an Off-the-Record conversation.</summary>
    public OtrAnswer OtrAnswer { get; set; }

    // ---- What others get to see. All of it can have variables in it.

    /// <summary>Replies to CTCP requests by name. One without a text isn't sent.</summary>
    public ImmutableDictionary<string, string> CtcpReplies { get; set; } = CtcpText.Usual;

    public string QuitMessage { get; set; } = "Leaving";

    public string PartMessage { get; set; } = "";

    public string KickMessage { get; set; } = "";

    public string AwayMessage { get; set; } = "Away";

    /// <summary>The nick to have while away, where $N is the usual one, or empty to keep it.</summary>
    public string AwayNick { get; set; } = "";

    /// <summary>What others see when AppleCat marks the user away by itself, or empty for the same.</summary>
    public string AutoAwayMessage { get; set; } = "";

    /// <summary>Networks connect when AppleCat starts, those that are set to.</summary>
    public bool ConnectsAtStart { get; set; } = true;

    /// <summary>Seconds until the first try to connect again.</summary>
    public int ReconnectSeconds { get; set; } = 5;

    /// <summary>The most seconds between two tries.</summary>
    public int LongestReconnectSeconds { get; set; } = 300;

    /// <summary>How many tries may fail before it gives up, or 0 to go on for ever.</summary>
    public int ReconnectTries { get; set; }

    /// <summary>Which channels are joined after a lost connection.</summary>
    public RejoinKind Rejoins { get; set; }

    /// <summary>Which kind of internet address to use.</summary>
    public AddressKind AddressKind { get; set; }

    /// <summary>After a connection over IPv6 broke because of this computer or its router, prefers IPv4 there.</summary>
    public bool FallsBackToIPv4 { get; set; } = true;

    /// <summary>This computer's address to connect from, or empty for any.</summary>
    public string LocalAddress { get; set; } = "";

    /// <summary>Seconds that a server has to take a connection.</summary>
    public int ConnectTimeout { get; set; } = 30;

    /// <summary>Seconds between two questions whether the server is still there.</summary>
    public int PingSeconds { get; set; } = 60;

    /// <summary>Seconds that it has to answer.</summary>
    public int PingTimeout { get; set; } = 45;

    /// <summary>A proxy for all networks that have none of their own, and for what AppleCat gets from the web.</summary>
    public bool UsesProxy { get; set; }

    public ProxyKind ProxyKind { get; set; }

    public string ProxyHost { get; set; } = "";

    public int ProxyPort { get; set; } = 1080;

    public string ProxyUser { get; set; } = "";

    /// <summary>Others can offer files. Off, offers are refused.</summary>
    public bool TakesFileOffers { get; set; } = true;

    /// <summary>Who is typing is shown.</summary>
    public bool ShowsTyping { get; set; } = true;

    /// <summary>With more people than this, only how many are typing is shown. 0 names everyone.</summary>
    public int MostTypingNames { get; set; } = 2;

    public bool ShowsConversations { get; set; } = true;

    /// <summary>Enter sends. Off, it starts a new line and Ctrl+Enter sends.</summary>
    public bool SendsOnEnter { get; set; } = true;

    /// <summary>Opening a conversation goes to its first unread message.</summary>
    public bool OpensAtUnread { get; set; }

    /// <summary>Page up and Page down in the message box scroll the messages.</summary>
    public bool PagesFromBox { get; set; } = true;

    /// <summary>They scroll half a page, so that some lines stay in sight.</summary>
    public bool ScrollsHalfPages { get; set; }

    /// <summary>How many newer messages are below before Jump to latest shows. It takes a whole screen in any case. 0 never shows it.</summary>
    public int JumpsToLatestAfter { get; set; } = 50;

    /// <summary>Jump to first unread shows while that message is out of sight.</summary>
    public bool JumpsToUnread { get; set; } = true;

    /// <summary>Windows are drawn with the graphics card. Off, the processor does it, for a driver that makes trouble.</summary>
    public bool UsesGraphicsCard { get; set; } = true;

    /// <summary>Ctrl with the mouse wheel changes the zoom.</summary>
    public bool ZoomsWithWheel { get; set; } = true;

    public NickAction NickClick { get; set; }

    public MiddleClick MiddleClick { get; set; }

    /// <summary>What is held with the numbers to go to a conversation.</summary>
    public NumberKeys ConversationKeys { get; set; } = NumberKeys.Alt;

    /// <summary>What is held with the numbers to go to buffers 11 to 20.</summary>
    public NumberKeys MoreConversationKeys { get; set; } = Needs.IsMac() ? NumberKeys.CtrlAlt : NumberKeys.AltShift;

    /// <summary>What is held with the numbers to read one of the newest messages.</summary>
    public NumberKeys MessageKeys { get; set; } = NumberKeys.Ctrl;

    /// <summary>What those keys do when pressed once, twice and three times.</summary>
    public MessageAction MessageOnce { get; set; } = MessageAction.Read;

    public MessageAction MessageTwice { get; set; } = MessageAction.Copy;

    public MessageAction MessageThrice { get; set; } = MessageAction.CopyLink;

    /// <summary>What is held with the numbers for more of these. On a Mac, Command+Shift+3 to 5 take pictures of the screen.</summary>
    public NumberKeys OtherMessageKeys { get; set; } = Needs.IsMac() ? NumberKeys.AltShift : NumberKeys.CtrlShift;

    public MessageAction OtherMessageOnce { get; set; } = MessageAction.CopyOther;

    public MessageAction OtherMessageTwice { get; set; } = MessageAction.GoTo;

    public MessageAction OtherMessageThrice { get; set; } = MessageAction.OpenLink;

    /// <summary>What a number key does after so many presses.</summary>
    public MessageAction ActionFor(bool isOther, int presses) => (isOther, presses) switch
    {
        (false, 1) => MessageOnce,
        (false, 2) => MessageTwice,
        (false, _) => MessageThrice,
        (true, 1) => OtherMessageOnce,
        (true, 2) => OtherMessageTwice,
        _ => OtherMessageThrice,
    };

    // ---- History.

    public bool KeepsHistory { get; set; } = true;

    /// <summary>Joins, parts, modes and the like are kept with the messages.</summary>
    public bool KeepsEvents { get; set; } = true;

    /// <summary>How many lines of a conversation are held at most. The rest is in the history file.</summary>
    public int ScrollbackLines { get; set; } = 5000;

    /// <summary>Writes conversations to text files too.</summary>
    public bool WritesLogs { get; set; }

    /// <summary>Where, or empty for the usual folder.</summary>
    public string LogFolder { get; set; } = "";

    /// <summary>How many days text files stay after the last line was written to them, or 0 for always.</summary>
    public int LogDays { get; set; }

    /// <summary>Where files from people go, or nothing for the usual folder.</summary>
    public string FileFolder { get; set; } = "";

    public FileWay FileWay { get; set; }

    /// <summary>The ports to listen on for files, such as 5000-5010, or nothing for any.</summary>
    public string FilePorts { get; set; } = "";

    /// <summary>The address to give to others for files, when it isn't this computer's own.</summary>
    public string FileAddress { get; set; } = "";

    /// <summary>Files and direct chats that the user starts are encrypted, which not every client can do.</summary>
    public bool EncryptsDcc { get; set; }

    /// <summary>Where the logs go in their folder, such as "{network}/{name}.log".</summary>
    public string LogName { get; set; } = LogStyle.UsualName;

    /// <summary>How big a log gets before the next file is started, in megabytes, or 0 for no limit.</summary>
    public int LogMegabytes { get; set; }

    /// <summary>More logs beside these, as <see cref="ExtraLog"/> reads them.</summary>
    public List<string> ExtraLogs { get; set; } = [];

    /// <summary>The time before each line of a log, or nothing for none.</summary>
    public string LogTime { get; set; } = LogStyle.UsualTime;

    /// <summary>The lines that go in the logs.</summary>
    [JsonConverter(typeof(LevelsConverter))]
    public Levels LogLevels { get; set; } = Levels.All;

    /// <summary>What the network itself says is logged too.</summary>
    public bool LogsNetworks { get; set; }

    public bool LogsFormatting { get; set; }

    /// <summary>A line when a log is opened or closed, and when a new day starts in it.</summary>
    public bool LogsMarks { get; set; } = true;

    /// <summary>How long to keep it, or 0 for always.</summary>
    public int HistoryDays { get; set; }

    /// <summary>How many days joins, parts, modes and the like are kept, or 0 for as long as messages.</summary>
    public int EventDays { get; set; }

    /// <summary>How many megabytes the history may take, or 0 for any number. The oldest goes first.</summary>
    public int HistoryMegabytes { get; set; }

    /// <summary>The computer doesn't go to sleep by itself while a network is connected.</summary>
    public bool KeepsAwake { get; set; }

    /// <summary>What plays the sounds, by the name that the system has for it, or empty for the usual.</summary>
    public string SoundDevice { get; set; } = "";

    /// <summary>A command that was pasted is asked about before it runs.</summary>
    public bool AsksAboutPastedCommands { get; set; } = true;

    /// <summary>What becomes of the history on this computer when a conversation is closed.</summary>
    public ClosedHistory ClosedHistory { get; set; }

    /// <summary>Which buffer to go to when the open one is closed.</summary>
    public AfterClosing AfterClosing { get; set; }

    public JoinedClosing JoinedClosing { get; set; }

    /// <summary>What Ctrl+W closes. It is only another way to change the keys of the two, so that menus and the list of shortcuts have the same.</summary>
    [JsonIgnore]
    public CloseKey CloseKey
    {
        get => Keys.GetValueOrDefault("close_window") == UsualCloseKey ? CloseKey.Window : CloseKey.Buffer;
        set
        {
            if (value == CloseKey)
            {
                return;
            }

            if (value == CloseKey.Window)
            {
                (Keys["close_window"], Keys["close"]) = (UsualCloseKey, "");
                return;
            }

            Keys.Remove("close_window");
            Keys.Remove("close");
        }
    }

    private const string UsualCloseKey = "Ctrl+W";

    /// <summary>What earlier versions had for that.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool DeletesClosedHistory { get; set; }

    /// <summary>Scrolling back brings what people said, and not who came and went.</summary>
    public bool LoadsOnlyMessages { get; set; }

    /// <summary>Takes out of pictures where and when they were taken, before they are uploaded.</summary>
    public bool CleansPictures { get; set; } = true;

    /// <summary>Where files go on networks that take none, or empty. It gets them as a form, and answers with the link.</summary>
    public string UploadSite { get; set; } = "";

    /// <summary>What that site calls the file in the form.</summary>
    public string UploadField { get; set; } = "file";

    /// <summary>What goes along in the head of what is sent to that site, such as "Authorization: {key}", with ; between two.</summary>
    public string UploadHeaders { get; set; } = "";

    /// <summary>More fields of its form, such as "expires=24", with ; between two.</summary>
    public string UploadFields { get; set; } = "";

    /// <summary>Where the link is in the site's answer, such as data.url. Empty for the first link in it.</summary>
    public string UploadLink { get; set; } = "";

    /// <summary>Files go to the site also where the network takes them.</summary>
    public bool UploadsToSiteFirst { get; set; }

    /// <summary>How many messages of each conversation are asked of the server after being away, or 0 for none.</summary>
    public int HistoryFetch { get; set; } = 1000;

    // ---- The program.

    /// <summary>Closing the window leaves it running in the notification area.</summary>
    public bool KeepsRunning { get; set; }

    /// <summary>Keys that differ from the usual ones, by the name of what they do. Empty for none.</summary>
    public Dictionary<string, string> Keys { get; set; } = [];
}

/// <summary>Where the window was.</summary>
public sealed class WindowPlace
{
    public double Left { get; set; } = double.NaN;

    public double Top { get; set; } = double.NaN;

    public double Width { get; set; } = 1100;

    public double Height { get; set; } = 700;

    public bool IsMaximized { get; set; }

    public bool IsFullScreen { get; set; }

    /// <summary>For a conversation with a window of its own: it is open, or was when AppleCat closed.</summary>
    public bool IsOpen { get; set; }

    /// <summary>The network of the conversation that is in it, or was last, or empty for a window of the user's.</summary>
    public string OpenNetwork { get; set; } = "";

    /// <summary>That conversation, or empty for the network itself.</summary>
    public string OpenName { get; set; } = "";

    internal WindowPlace Copy() => (WindowPlace)MemberwiseClone();
}

/// <summary>How long to keep history and text logs. Zero leaves that limit open.</summary>
public sealed record HistoryLimits(int Days, int EventDays, int Megabytes, int LogDays)
{
    public static HistoryLimits Of(Preferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        return new(preferences.HistoryDays, preferences.EventDays, preferences.HistoryMegabytes, preferences.LogDays);
    }

    internal HistoryLimits KeepAtLeast(HistoryLimits other)
    {
        static int Longer(int a, int b) => a == 0 || b == 0 ? 0 : Math.Max(a, b);
        return new(Longer(Days, other.Days), Longer(EventDays, other.EventDays),
            Longer(Megabytes, other.Megabytes), Longer(LogDays, other.LogDays));
    }

    internal HistoryLimits With(string name, int value) => name switch
    {
        "history_days" => this with { Days = value },
        "event_days" => this with { EventDays = value },
        "history_size" => this with { Megabytes = value },
        "log_days" => this with { LogDays = value },
        _ => this,
    };
}

/// <summary>What is saved in settings.json.</summary>
public sealed class Settings
{
    [JsonInclude, JsonExtensionData]
    internal Dictionary<string, JsonElement>? Unknown { get; set; }

    /// <summary>Goes up when what is usual changes for those who never chose something else.</summary>
    public int Version { get; set; } = 1;

    /// <summary>AppleCat is running, or ended without closing.</summary>
    public bool IsRunning { get; set; }

    /// <summary>AppleCat ended to go on right away, after an update or in another place, so it goes back to all channels.</summary>
    public bool GoesOn { get; set; }

    /// <summary>The user has been through the setup, or skipped it.</summary>
    public bool IsSetUp { get; set; }

    public List<NetworkConfig> Networks { get; set; } = [];

    /// <summary>The windows that the user made.</summary>
    public List<WindowConfig> Windows { get; set; } = [];

    /// <summary>Files from people that didn't arrive whole.</summary>
    public List<PartialFile> PartialFiles { get; set; } = [];

    /// <summary>Messages that go out at a time.</summary>
    public List<LaterMessage> Later { get; set; } = [];

    /// <summary>Commands that the user made, by name, with what each stands for.</summary>
    public Dictionary<string, string> Aliases { get; set; } = [];

    /// <summary>The default aliases that were added before, so that none comes back after the user removed it.</summary>
    public List<string>? AliasesOffered { get; set; }

    /// <summary>Networks of bouncers that the user was told of once, or that are or were here.</summary>
    public List<string> BouncerNetworksKnown { get; set; } = [];

    /// <summary>Which of the aliases, keys and other commands that are kept a script set, by a sum of each.</summary>
    public List<string> ScriptCommands { get; set; } = [];

    /// <summary>The user was told of networks of a bouncer that send the same password on connecting, as one may have it from the other.</summary>
    public bool HasToldCopiedCommands { get; set; }

    /// <summary>What the user chose for scripts and plugins, by name.</summary>
    public Dictionary<string, Extensions.ExtensionConfig> Extensions { get; set; } = [];

    /// <summary>When the site was last asked for scripts and plugins.</summary>
    public DateTimeOffset CatalogCheckedAt { get; set; }

    /// <summary>How long that hasn't worked.</summary>
    public UpdateTrouble CatalogTrouble { get; set; } = new();

    /// <summary>The version of AppleCat that ran last, or empty the first time.</summary>
    public string LastVersion { get; set; } = "";

    /// <summary>When a program that updates itself last asked for a newer version.</summary>
    public DateTimeOffset ProgramCheckedAt { get; set; }

    /// <summary>How long that hasn't worked.</summary>
    public UpdateTrouble ProgramTrouble { get; set; } = new();

    /// <summary>A version that the user doesn't want to hear of again.</summary>
    public string SkippedVersion { get; set; } = "";

    public Preferences Preferences { get; set; } = new();

    /// <summary>The limits the user agreed to. In older files these are the ones in the preferences.</summary>
    public HistoryLimits? AgreedLimits { get; set; }

    public WindowPlace Window { get; set; } = new();

    /// <summary>Where conversations with a window of their own have it, and those that had one.</summary>
    public List<WindowPlace> OwnWindows { get; set; } = [];

    /// <summary>The conversations that are beside each other in the window. None while there is only one.</summary>
    public SavedSplits Splits { get; set; } = new();

    /// <summary>The sizes that the user gave to dialogs, by the name of each, for text of the usual size.</summary>
    public Dictionary<string, DialogSize> DialogSizes { get; set; } = [];

    /// <summary>Orders of the conversations to change between, by name.</summary>
    public Dictionary<string, SavedLayout> Layouts { get; set; } = [];

    public Settings Copy() => JsonSerializer.Deserialize(
        JsonSerializer.Serialize(this, SettingsJson.Default.Settings), SettingsJson.Default.Settings)!;
}

[JsonSourceGenerationOptions(
    WriteIndented = true,
    UseStringEnumConverter = true,
    NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals)]
[JsonSerializable(typeof(Settings))]
[JsonSerializable(typeof(Preferences))]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(Dictionary<string, SecurePromise>), TypeInfoPropertyName = "Promises")]
internal sealed partial class SettingsJson : JsonSerializerContext;

/// <summary>Reads and writes a file so that a crash or a full disk can't leave half of one.</summary>
internal static class SafeFile
{
    /// <summary>A backup or a virus scanner can have the file for a moment. Share the wait among the files opened at startup.</summary>
    internal static async Task<(string? Text, string? Problem)> ReadAsync(string path, long? started = null)
    {
        while (true)
        {
            try
            {
                return (await File.ReadAllTextAsync(path).ConfigureAwait(false), null);
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
            {
                return (null, null);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                var left = started is { } start ? 2000 - Stopwatch.GetElapsedTime(start).TotalMilliseconds : 0;
                if (left <= 0)
                {
                    return (null, e.Message);
                }

                await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(100, Math.Ceiling(left)))).ConfigureAwait(false);
            }
        }
    }

    public static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var newer = path + ".new";
        using (var file = PrivateFile.Create(newer))
        using (var writer = new StreamWriter(file))
        {
            writer.Write(text);
            writer.Flush();
            file.Flush(flushToDisk: true);
        }

        if (File.Exists(path))
        {
            File.Replace(newer, path, path + ".old");
        }
        else
        {
            File.Move(newer, path);
        }
    }
}

/// <summary>Keeps the settings file.</summary>
public sealed partial class SettingsStore(string folder)
{
    private readonly string _path = Path.Combine(folder, "settings.json");

    /// <summary>Set when the file couldn't be read, to tell the user.</summary>
    public string? Problem { get; private set; }

    /// <summary>The file couldn't be read, but the one saved before it could.</summary>
    public bool IsOlder { get; private set; }

    /// <summary>True only if the unreadable file was copied to settings.json.broken.</summary>
    public bool HasCopy { get; private set; }

    /// <summary>What AppleCat started with when the file couldn't be read, and where any copy is.</summary>
    public string? ReadingProblem => Problem is { } unread
        ? $"Your settings couldn't be read\n\nAppleCat starts with {(IsOlder ? "the ones saved before" : "the defaults")}. "
            + (HasCopy ? $"A copy of the file is in {Path.GetDirectoryName(_path)}. " : "No copy was made at startup. ")
            + unread
        : null;

    /// <summary>Neither settings file existed when the settings were opened.</summary>
    public bool IsNew { get; private set; }

    private readonly List<string> _toCopy = [];
    private string? _skippedIn;

    internal string? SkippedText => Skipped.Count == 0 ? null
        : $"{Wording.Count(Skipped.Count, "setting", "settings")} couldn't be read as written: {string.Join(", ", Skipped.Take(5))}."
            + (_skippedIn is null ? "" : $" The file from before is {_skippedIn}");

    public Settings Load() => LoadAsync().GetAwaiter().GetResult();

    public Task<Settings> LoadAsync() => Task.Run(() => ReadAsync(Stopwatch.GetTimestamp()));

    /// <summary>Opens both files together, so that a busy folder holds up the start only once.</summary>
    public Task<(Settings Settings, PromiseStore Promises)> LoadForStartAsync() => Task.Run(async () =>
    {
        var started = Stopwatch.GetTimestamp();
        var promises = PromiseStore.OpenAsync(Path.GetDirectoryName(_path)!, started);
        return (await ReadAsync(started), await promises);
    });

    private async Task<Settings> ReadAsync(long started)
    {
        HasUnreadableIgnoreTimes = false;
        HasCopy = IsOlder = IsNew = false;
        Skipped = [];
        Problem = _skippedIn = null;
        _toCopy.Clear();
        var settings = CommonNetworks.AddTo(await ReadFilesAsync(started));
        if (settings.Version < 3)
        {
            // Three in ten seconds was too few for an ordinary private chat.
            if (settings.Preferences is { FloodCount: 3, FloodSeconds: 10, FloodLull: 5 } its)
            {
                var usual = new Preferences();
                (its.FloodCount, its.FloodLull) = (usual.FloodCount, usual.FloodLull);
            }

            settings.Version = 3;
        }

        if (settings.Version < 4)
        {
            // It was off for everyone at first, and is on as the time in the list is.
            if (settings.Preferences.SpokenTime == TimePlace.None)
            {
                settings.Preferences.SpokenTime = new Preferences().SpokenTime;
            }

            settings.Version = 4;
        }

        if (settings.Version < 5)
        {
            // Everything goes out now, until the user stops it.
            if (settings.Preferences.ExecSent == 100)
            {
                settings.Preferences.ExecSent = new Preferences().ExecSent;
            }

            settings.Version = 5;
        }

        // The long list came with 6.
        if (settings.Version < 8)
        {
            // 7 turned it on for everyone, which was too much. Whoever had it on before chose that.
            settings.Preferences.ShowsAway &= settings.Version != 7;
            settings.Version = 8;
        }

        if (settings.Version < 9)
        {
            // It was off for everyone at first, and whoever left the list at its end came back to older messages.
            settings.Preferences.ListStartsAtNewest = true;
            settings.Version = 9;
        }

        return settings;
    }

    /// <summary>Settings with a value that this version doesn't know, which have their usual one now.</summary>
    public IReadOnlyList<string> Skipped { get; private set; } = [];

    private async Task<Settings> ReadFilesAsync(long started)
    {
        foreach (var path in new[] { _path, _path + ".old" })
        {
            var (text, problem) = await SafeFile.ReadAsync(path, started);
            if (problem is not null)
            {
                Problem ??= problem;
                _toCopy.Add(path);
                continue;
            }

            if (text is null)
            {
                continue;
            }

            Settings settings;
            try
            {
                settings = ReadAll(text) ?? throw new JsonException("The settings are empty");
            }
            catch (JsonException e)
            {
                Problem ??= e.Message;
                TryCopy(path);
                continue;
            }

            if (Skipped.Count > 0 && TryCopy(path))
            {
                _skippedIn = Path.GetFileName(path) + ".broken";
            }

            IsOlder = path != _path;
            return Clean(settings);
        }

        IsNew = Problem is null;
        return new Settings();
    }

    private bool TryCopy(string path)
    {
        try
        {
            KeepFile(path);
            return true;
        }
        catch (IOException)
        {
            _toCopy.Add(path);
            return false;
        }
    }

    private void KeepFile(string path)
    {
        try
        {
            File.Copy(path, path + ".broken", overwrite: true);
            HasCopy |= path == _path;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"AppleCat couldn't keep a copy of {Path.GetFileName(path)}. {e.Message}", e);
        }
    }

    /// <summary>
    /// One value that can't be read, such as a choice that only a newer version has, costs that
    /// value and not all the settings.
    /// </summary>
    private Settings? ReadAll(string text)
    {
        using var document = JsonDocument.Parse(text);
        var reading = new Reading();
        var all = reading.Nodes(document.RootElement, SettingsJson.Default.Settings, "$");
        while (true)
        {
            try
            {
                var settings = all.Deserialize(SettingsJson.Default.Settings);
                Skipped = reading.Skipped;
                return settings;
            }
            catch (JsonException e) when (e.Path is { } path)
            {
                if (all is null || !Remove(all, path))
                {
                    throw;
                }

                reading.Skip(path);
            }
        }
    }

    private sealed class Reading
    {
        private readonly Dictionary<Type, Dictionary<string, JsonPropertyInfo>> _properties = [];
        private readonly HashSet<string> _kinds = [];

        internal List<string> Skipped { get; } = [];

        internal void Skip(string path)
        {
            // One new choice on a hundred networks is only one unfamiliar setting.
            var kind = string.Join('.', PathPart().Matches(path).Where(m => m.Groups[3].Success).Select(m => m.Groups[3].Value));
            if (Skipped.Count >= 10_000 || (_kinds.Add(kind) && _kinds.Count > 100))
            {
                throw new JsonException("Too many of the settings couldn't be read");
            }

            Skipped.Add(path.TrimStart('$', '.'));
        }

        internal JsonNode? Nodes(JsonElement value, JsonTypeInfo? type, string path)
        {
            var item = type?.ElementType is { } element ? SettingsJson.Default.GetTypeInfo(element) : null;
            if (value.ValueKind == JsonValueKind.Array)
            {
                var list = new JsonArray();
                var index = 0;
                foreach (var entry in value.EnumerateArray())
                {
                    var at = $"{path}[{index++}]";
                    if (entry.ValueKind == JsonValueKind.Null && item is not null && Nullable.GetUnderlyingType(item.Type) is null)
                    {
                        Skip(at);
                    }
                    else
                    {
                        list.Add(Nodes(entry, item, at));
                    }
                }

                return list;
            }

            if (value.ValueKind != JsonValueKind.Object)
            {
                return JsonValue.Create(value);
            }

            Dictionary<string, JsonPropertyInfo>? properties = null;
            if (type?.Kind == JsonTypeInfoKind.Object && !_properties.TryGetValue(type.Type, out properties))
            {
                _properties[type.Type] = properties = type.Properties.ToDictionary(p => p.Name);
            }

            var some = new JsonObject();
            foreach (var entry in value.EnumerateObject())
            {
                var name = entry.Name;
                var at = item is null ? $"{path}.{name}" : $@"{path}['{name.Replace(@"\", @"\\", StringComparison.Ordinal).Replace("'", @"\'", StringComparison.Ordinal)}']";
                var property = properties?.GetValueOrDefault(name);
                if (some.Remove(name))
                {
                    Skip(at);
                }

                if (entry.Value.ValueKind == JsonValueKind.Null
                    && (property is { IsSetNullable: false } || item is not null && Nullable.GetUnderlyingType(item.Type) is null))
                {
                    Skip(at);
                    continue;
                }

                var child = property is null ? item : SettingsJson.Default.GetTypeInfo(property.PropertyType);
                some[name] = Nodes(entry.Value, child, at);
            }

            return some;
        }
    }

    /// <summary>Takes away what is at a path such as $.Networks[0].Kind or $.Keys['a b'].</summary>
    private static bool Remove(JsonNode root, string path)
    {
        var parts = PathPart().Matches(path).Select(m => m.Groups[1].Success
            ? m.Groups[1].Value.Replace(@"\'", "'", StringComparison.Ordinal).Replace(@"\\", @"\", StringComparison.Ordinal)
            : m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value).ToList();
        JsonNode? at = root;
        for (var i = 0; i < parts.Count; i++)
        {
            var isLast = i == parts.Count - 1;
            switch (at)
            {
                case JsonObject some when isLast:
                    return some.Remove(parts[i]);
                case JsonArray list when int.TryParse(parts[i], CultureInfo.InvariantCulture, out var index) && index < list.Count:
                    if (isLast)
                    {
                        list.RemoveAt(index);
                        return true;
                    }

                    at = list[index];
                    break;
                case JsonObject some:
                    at = some[parts[i]];
                    break;
                default:
                    return false;
            }
        }

        return false;
    }

    [GeneratedRegex(@"\['((?:\\.|[^'\\]|'(?!\]))*)'\]|\[(\d+)\]|\.([^.\[]+)")]
    private static partial Regex PathPart();

    private readonly Lock _writing = new();
    private long _asked;
    private long _written;

    /// <summary>Writes settings as they are in the file.</summary>
    internal static void Write(Stream to, Settings settings) => JsonSerializer.Serialize(to, settings, SettingsJson.Default.Settings);

    public void Save(Settings settings) => Write(JsonSerializer.Serialize(settings, SettingsJson.Default.Settings), ++_asked);

    /// <summary>Saves the settings as they are now, without waiting for the disk.</summary>
    public Task SaveAsync(Settings settings)
    {
        var text = JsonSerializer.Serialize(settings, SettingsJson.Default.Settings);
        var turn = ++_asked;
        return Task.Run(() => Write(text, turn));
    }

    internal void Write(string text, long turn)
    {
        lock (_writing)
        {
            // One that was asked for later can get here first, and stays.
            if (turn > _written)
            {
                foreach (var path in _toCopy)
                {
                    KeepFile(path);
                }

                _toCopy.Clear();
                SafeFile.Write(_path, text);
                _written = turn;
            }
        }
    }

    internal bool HasUnreadableIgnoreTimes { get; private set; }

    private List<string> CleanIgnored(List<string>? list)
    {
        List<string> cleaned = [];
        var year = DateTime.UtcNow.Year;
        foreach (var entry in list ?? [])
        {
            if (string.IsNullOrWhiteSpace(entry))
            {
                continue;
            }

            if (IgnoredLines.Repair(entry, year, out var unreadable) is { } kept)
            {
                cleaned.Add(kept);
            }

            HasUnreadableIgnoreTimes |= unreadable;
        }

        return cleaned;
    }

    /// <summary>Check values and bring older settings up to date.</summary>
    private Settings Clean(Settings settings)
    {
        settings.Preferences.Keys ??= [];
        settings.Preferences.CommandKeys ??= [];
        settings.Preferences.TextScale = Math.Clamp(settings.Preferences.TextScale, 0.5, 4);
        settings.Preferences.FoldsMessagesAt = settings.Preferences.FoldsMessagesAt <= 0 ? 0 : Math.Max(100, settings.Preferences.FoldsMessagesAt);
        settings.Preferences.LineHeight = Math.Clamp(settings.Preferences.LineHeight, 100, 250);
        settings.Preferences.NickListSize = Math.Clamp(settings.Preferences.NickListSize, 50, 300);
        settings.Preferences.MessageSize = Math.Clamp(settings.Preferences.MessageSize, 50, 300);
        settings.Preferences.BoxSize = Math.Clamp(settings.Preferences.BoxSize, 50, 300);
        settings.Preferences.TreeSize = Math.Clamp(settings.Preferences.TreeSize, 50, 300);
        settings.Preferences.SoundVolume = Math.Clamp(settings.Preferences.SoundVolume, 0, 100);
        settings.Preferences.OfSystem = (settings.Preferences.OfSystem ?? []).Where(o => o.Value is not null).ToDictionary(o => o.Key, o => o.Value);
        Options.CheckNumbers(settings.Preferences);
        settings.Preferences.OwnSoundProfiles = (settings.Preferences.OwnSoundProfiles ?? []).Where(p => p.Value is not null).ToDictionary(p => p.Key, p => p.Value);
        settings.Preferences.SoundsOfPeople = [.. (settings.Preferences.SoundsOfPeople ?? []).Where(p => p is { Who.Length: > 0, Sound.Length: > 0, Channels: not null, Network: not null })];
        foreach (var (who, sound) in settings.Preferences.OldPersonSounds ?? [])
        {
            if (who.Length > 0 && sound is { Length: > 0 })
            {
                PersonSounds.Set(settings.Preferences.SoundsOfPeople, new() { Who = who, Sound = sound });
            }
        }

        settings.Preferences.OldPersonSounds = null;
        NumberKeyUses.Check(settings.Preferences);
        settings.Preferences.ProxyHost ??= "";
        settings.Preferences.ProxyUser ??= "";
        settings.Preferences.LinkPictureWidth = Math.Clamp(settings.Preferences.LinkPictureWidth, 80, 1200);
        settings.Preferences.QuietHours = DoNotDisturb.WhyNotHours(settings.Preferences.QuietHours ?? "") is null ? settings.Preferences.QuietHours! : "";
        settings.Layouts = (settings.Layouts ?? []).Where(l => l.Value is { Places: not null, OwnWindows: not null }).ToDictionary(l => l.Key, l => l.Value);
        settings.Splits = SavedSplits.Checked(settings.Splits);
        settings.DialogSizes = (settings.DialogSizes ?? []).Where(d => d.Value is { Width: >= 100 and < 20_000, Height: >= 100 and < 20_000 }).Take(200).ToDictionary();
        foreach (var layout in settings.Layouts.Values)
        {
            layout.Splits = SavedSplits.Checked(layout.Splits);
        }

        settings.Preferences.CtcpReplies = CtcpText.Checked(settings.Preferences.CtcpReplies ?? CtcpText.Usual);
        settings.Preferences.LogName = LogStyle.WhyNotName(settings.Preferences.LogName ?? "") is null ? settings.Preferences.LogName! : LogStyle.UsualName;
        settings.Preferences.Ignored = CleanIgnored(settings.Preferences.Ignored);
        settings.Preferences.TrustedSites ??= [];

        // The names of actions had hyphens in earlier versions.
        settings.Preferences.Keys = (settings.Preferences.Keys ?? []).DistinctBy(k => k.Key.Replace('-', '_')).ToDictionary(k => k.Key.Replace('-', '_'), k => k.Value);
        if (settings.Preferences.DeletesClosedHistory)
        {
            (settings.Preferences.ClosedHistory, settings.Preferences.DeletesClosedHistory) = (ClosedHistory.Delete, false);
        }

        settings.Preferences.LogTime = LogStyle.WhyNotTime(settings.Preferences.LogTime ??= "") is null ? settings.Preferences.LogTime : LogStyle.UsualTime;
        settings.ScriptCommands ??= [];
        settings.CatalogTrouble ??= new();
        settings.ProgramTrouble ??= new();
        settings.Extensions = (settings.Extensions ?? []).Where(e => e.Value is not null).ToDictionary(e => e.Key, e => e.Value);
        foreach (var extension in settings.Extensions.Values)
        {
            extension.Values ??= [];
        }

        settings.Windows.RemoveAll(w => w is null || string.IsNullOrWhiteSpace(w.Name));
        settings.Networks.RemoveAll(n => n is null);
        foreach (var network in settings.Networks)
        {
            network.Id = string.IsNullOrEmpty(network.Id) ? Guid.NewGuid().ToString("N") : network.Id;
            if (network.OldAddressKind is { } kind and not AddressKind.Any)
            {
                network.Own["ip_version"] = Options.NameOf(kind);
            }

            if (network.OldLocalAddress is { Length: > 0 } address)
            {
                network.Own["local_address"] = address;
            }

            if (network.OldUseProxy == true)
            {
                network.ProxyUse = ProxyUse.On;
            }

            (network.OldAddressKind, network.OldLocalAddress, network.OldUseProxy) = (null, null, null);
            network.CertificateFile = OwnCertificate.PathFor(network.CertificateFile ?? "");
            network.LogName = LogStyle.WhyNotName(network.LogName ?? "") is null ? network.LogName : null;
            network.OtrKeys ??= [];
            network.OtrFingerprint ??= "";
            network.OtrChats = [.. (network.OtrChats ?? []).Where(c => !string.IsNullOrEmpty(c?.Nick))];
            network.Ignored = CleanIgnored(network.Ignored);
            network.Conversations.RemoveAll(c => c?.Name is null);
            network.AcceptedCertificates ??= [];
            network.CtcpReplies = CtcpText.Checked(network.CtcpReplies ?? CtcpText.None);
        }

        return settings;
    }
}

/// <summary>Keeps passwords, encrypted, apart from the settings.</summary>
public interface ISecretStore
{
    /// <summary>A secret, or null when there is none or it can't be read on this computer.</summary>
    string? Find(string name);

    /// <summary>Keeps a secret, or forgets it when null or empty.</summary>
    void Keep(string name, string? value);

    /// <summary>What secrets there are.</summary>
    IReadOnlyCollection<string> Names { get; }

    /// <summary>What to tell the user when secrets couldn't be read or kept, or null.</summary>
    string? Problem => null;

    /// <summary>
    /// Whether there may be a secret that <see cref="Find"/> doesn't give now, as while a keyring is
    /// locked. Nothing is made in its place then. False only when there surely is none.
    /// </summary>
    bool MayHave(string name) => Problem is not null || Names.Contains(name);

    /// <summary>Whether a secret is still there after closing the program.</summary>
    bool IsKept(string name) => Problem is null && Names.Contains(name);
}

/// <summary>The names secrets are kept under.</summary>
public static class Secrets
{
    /// <summary>The password of the proxy that all networks use.</summary>
    public const string UsualProxy = "settings/proxy";

    /// <summary>The key for the paste site that needs one.</summary>
    public const string PasteKey = "settings/paste";

    /// <summary>The key for the upload site, together with the site that it is for.</summary>
    public const string UploadKey = "settings/upload";

    public static string Account(string networkId) => networkId + "/account";

    public static string Server(string networkId) => networkId + "/server";

    /// <summary>What to do after joining a channel, which often has a password for a bot.</summary>
    public static string ChannelCommand(string networkId, string channel) => $"{networkId}/channel_command/{channel.ToUpperInvariant()}";

    /// <summary>The password of another server of the network than the first.</summary>
    public static string OtherServer(string networkId, string host, int port) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{networkId}/server/{host.ToUpperInvariant()}:{port}");

    public static string Bouncer(string networkId) => networkId + "/bouncer";

    public static string Proxy(string networkId) => networkId + "/proxy";

    public static string Certificate(string networkId) => networkId + "/certificate";

    /// <summary>What is sent on connecting, when it has passwords in it.</summary>
    public static string Commands(string networkId) => networkId + "/commands";

    /// <summary>The user's own commands that have passwords in them.</summary>
    public const string Aliases = "aliases";
    public const string CommandKeys = "command-keys";

    /// <summary>What encrypts a conversation.</summary>
    public static string FishKey(string networkId, string conversation) => networkId + "/fish/" + conversation.ToUpperInvariant();

    /// <summary>Our own key for Off-the-Record.</summary>
    public static string OtrKey(string networkId) => networkId + "/otr";

    public static string ChannelKey(string networkId, string channel) => networkId + "/key/" + channel.ToUpperInvariant();
}

/// <summary>Keeps secrets only until the program closes.</summary>
public sealed class MemorySecretStore : ISecretStore
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _secrets = [];

    public string? Find(string name) => _secrets.GetValueOrDefault(name);

    public IReadOnlyCollection<string> Names => [.. _secrets.Keys];

    public void Keep(string name, string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            _secrets.TryRemove(name, out _);
        }
        else
        {
            _secrets[name] = value;
        }
    }
}

/// <summary>Remembers which servers promised to always use encryption.</summary>
public sealed class PromiseStore : ISecurePromiseStore
{
    private readonly string _path;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, SecurePromise> _promises = new(StringComparer.OrdinalIgnoreCase);

    // If the file couldn't be read at first, keep track of any changes made in the meantime.
    private HashSet<string>? _changed;

    private static string PathOf(string folder) => Path.Combine(folder, "secure-servers.json");

    public PromiseStore(string folder) : this(folder, SafeFile.ReadAsync(PathOf(folder), Stopwatch.GetTimestamp()).GetAwaiter().GetResult())
    {
    }

    internal static async Task<PromiseStore> OpenAsync(string folder, long started) =>
        new(folder, await SafeFile.ReadAsync(PathOf(folder), started));

    private PromiseStore(string folder, (string? Text, string? Problem) read)
    {
        _path = PathOf(folder);
        Load(read);
    }

    private void Load((string? Text, string? Problem) read)
    {
        var (text, problem) = read;
        if (problem is not null)
        {
            _changed ??= new(StringComparer.OrdinalIgnoreCase);
            return;
        }

        try
        {
            if (text is not null && JsonSerializer.Deserialize(text, SettingsJson.Default.Promises) is { } saved)
            {
                foreach (var (host, promise) in saved)
                {
                    if (_changed?.Contains(host) != true)
                    {
                        _promises[host] = promise;
                    }
                }
            }
        }
        catch (JsonException)
        {
            // Servers say it again each time.
        }

        _changed = null;
    }

    public SecurePromise? Find(string host)
    {
        lock (_lock)
        {
            return _promises.GetValueOrDefault(host);
        }
    }

    public void Keep(string host, SecurePromise? promise)
    {
        lock (_lock)
        {
            if (promise is null)
            {
                _promises.Remove(host);
            }
            else
            {
                _promises[host] = promise;
            }

            if (_changed is not null)
            {
                _changed.Add(host);
                Load(SafeFile.ReadAsync(_path).GetAwaiter().GetResult());
                if (_changed is not null)
                {
                    return;
                }
            }

            try
            {
                SafeFile.Write(_path, JsonSerializer.Serialize(_promises, SettingsJson.Default.Promises));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Kept until the program closes, at least.
            }
        }
    }
}

/// <summary>The versions that AppleCat updates to.</summary>
public enum UpdateChannel
{
    /// <summary>Only releases that are finished.</summary>
    Stable,

    /// <summary>Development builds too, which are newer and may have bugs.</summary>
    Dev,
}

/// <summary>When to look for updates.</summary>
public enum UpdateCheck
{
    Never,
    AtStart,
    Daily,
    Weekly,
}

/// <summary>The conversations whose messages are spoken. Mentions and private messages have settings of their own.</summary>
public enum SpokenPlaces
{
    Current,
    CurrentAndServers,
    All,
    AllButServers,
}

/// <summary>When the network is said.</summary>
public enum SpokenNetwork
{
    Always,
    Never,

    /// <summary>Only while more than one is connected.</summary>
    Several,
}

/// <summary>How large a dialog is.</summary>
public sealed record DialogSize(double Width, double Height);
