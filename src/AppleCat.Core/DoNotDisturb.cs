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

namespace AppleCat.Core;

/// <summary>
/// Holds back speech, sounds and notifications until a time or until it is turned off. Messages
/// still arrive and count as unread. Connections, errors and answers to what the user does get
/// through, and so do the people chosen for it.
/// </summary>
public sealed class DoNotDisturb(ChatApp app)
{
    /// <summary>Until it is turned off.</summary>
    public static readonly DateTimeOffset Always = DateTimeOffset.MaxValue;

    private const string Away = "Do not disturb";
    private static readonly TimeSpan Longest = TimeSpan.FromDays(366);

    /// <summary>The networks that it marked away.</summary>
    private readonly HashSet<ChatNetwork> _away = [];
    private readonly HashSet<ChatNetwork> _back = [];

    private Preferences Preferences => app.Preferences;

    /// <summary>The system is quiet now and the user wants AppleCat to follow it for sounds.</summary>
    public bool SystemMutesSounds { get; set; }

    /// <summary>The same for speech about what happens, never for answers.</summary>
    public bool SystemMutesSpeech { get; set; }

    internal bool HoldsSpeech(string? from, bool isPrivate) => WhyNotSpeech(from, isPrivate) is not null;

    /// <summary>Why quiet is wanted for speech about what happens, in words for /debug speech, or null.</summary>
    internal string? WhyNotSpeech(string? from = null, bool isPrivate = false) =>
        SystemMutesSpeech ? "the system is quiet, and the setting dnd_system_speech is on" : Holds(from, isPrivate) ? "Do not disturb is on" : null;

    public bool IsOn => Preferences.QuietUntil is { } until && until > app.Clock.GetUtcNow();

    public string Text => !IsOn ? "Do not disturb is off"
        : Preferences.QuietUntil == Always ? "Do not disturb is on"
        : $"Do not disturb is on until {Wording.Until(Preferences.QuietUntil!.Value, app.Clock.GetUtcNow())}";

    /// <summary>Turns it on, or off with null. Without <paramref name="isAway"/>, the settings say whether to be away.</summary>
    public void Set(DateTimeOffset? until, bool? isAway = null)
    {
        if (!IsOn || until is null)
        {
            _back.Clear();
        }

        Preferences.QuietUntil = until;
        Preferences.IsQuietAway = until is not null && (isAway ?? Preferences.QuietIsAway);
        app.ApplyPreferences();
        foreach (var network in app.Networks.Where(n => n.IsConnected))
        {
            ShowAway(network, network.IsAway);
        }
    }

    public void Toggle() => Set(IsOn ? null : Always);

    /// <summary>Whether something from someone is held back.</summary>
    internal bool Holds(string? from, bool isPrivate) =>
        IsOn && !(isPrivate && Preferences.QuietAllowsPrivate) && !(from is { Length: > 0 } && Lets(from));

    /// <summary>Whether this person always gets through.</summary>
    public bool Lets(string nick) => Preferences.QuietAllowed.Contains(nick, StringComparer.OrdinalIgnoreCase);

    public void Let(string nick, bool isAllowed)
    {
        Preferences.QuietAllowed.RemoveAll(n => n.Equals(nick, StringComparison.OrdinalIgnoreCase));
        if (isAllowed)
        {
            Preferences.QuietAllowed.Add(nick);
        }

        app.ApplyPreferences();
    }

    /// <summary>The user went away with a message of their own, which stays when this ends.</summary>
    internal void WentAway(ChatNetwork network) => _away.Remove(network);

    internal void CameBack(ChatNetwork network)
    {
        _away.Remove(network);
        if (IsOn)
        {
            _back.Add(network);
        }
    }

    internal void Forget(ChatNetwork network)
    {
        _away.Remove(network);
        _back.Remove(network);
    }

    /// <summary>Whether it marked the user away there.</summary>
    internal bool IsAway(ChatNetwork network) => _away.Contains(network);

    internal void Connected(ChatNetwork network) => ShowAway(network, network.WasAway);

    /// <summary>Ends it when its time has come.</summary>
    internal void Tick()
    {
        BeginHours();
        if (Preferences.QuietUntil is not null && !IsOn)
        {
            Set(null);
            app.Announcer.Problem(Text);
        }
    }

    /// <summary>
    /// Turns it on when its hours of the day begin, or when AppleCat starts in the middle of them.
    /// Only once each day, so that the user can turn it off early.
    /// </summary>
    private void BeginHours()
    {
        if (Hours(Preferences.QuietHours) is not { } hours)
        {
            return;
        }

        var now = app.Clock.GetUtcNow().ToLocalTime();
        var day = DateOnly.FromDateTime(now.DateTime);
        day = At(day, hours.From) > now ? day.AddDays(-1) : day;
        var (began, ends) = (At(day, hours.From), At(day.AddDays(hours.To > hours.From ? 0 : 1), hours.To));
        if (now >= ends || Preferences.QuietHoursBegan >= began)
        {
            return;
        }

        Preferences.QuietHoursBegan = began;
        if (Preferences.QuietUntil is { } until && until >= ends)
        {
            app.SaveSoon();
            return;
        }

        Set(ends);
        app.Announcer.Problem(Text);
    }

    private static DateTimeOffset At(DateOnly day, TimeOnly time) => new(day.ToDateTime(time, DateTimeKind.Local));

    /// <summary>Why these aren't hours of the day, or null. Empty is none.</summary>
    public static string? WhyNotHours(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Trim().Length == 0 || Hours(text) is not null ? null : "The hours are like 22:00-07:00";
    }

    private static (TimeOnly From, TimeOnly To)? Hours(string text)
    {
        static bool IsTime(string text, out TimeOnly time) =>
            TimeOnly.TryParse(text, CultureInfo.InvariantCulture, out time) || TimeOnly.TryParse(text, CultureInfo.CurrentCulture, out time);
        return text.Split('-', 2, StringSplitOptions.TrimEntries) is [var first, var last] && IsTime(first, out var from) && IsTime(last, out var to) && from != to ? (from, to) : null;
    }

    /// <summary>Marks us away on a network while it lasts, and back after it. Someone's own away message is left alone.</summary>
    private void ShowAway(ChatNetwork network, bool isAwayAlready)
    {
        if (IsOn && Preferences.IsQuietAway)
        {
            if (!_back.Contains(network) && (_away.Contains(network) || !isAwayAlready))
            {
                _away.Add(network);
                _ = network.SendAsync("AWAY", Away);
            }
        }
        else if (_away.Remove(network))
        {
            _ = network.SendAsync("AWAY");
        }
    }

    /// <summary>
    /// Reads until when: "30" for minutes, "2h", "1h30m" or "1d", or "until 14:30" for when the
    /// clock next says that. Null when it is none of these.
    /// </summary>
    public static DateTimeOffset? Read(string text, DateTimeOffset now)
    {
        text = text.Trim();
        const string Until = "until ";
        if (text.StartsWith(Until, StringComparison.OrdinalIgnoreCase))
        {
            if (!TimeOnly.TryParse(text.AsSpan(Until.Length), CultureInfo.CurrentCulture, out var clock)
                && !TimeOnly.TryParse(text.AsSpan(Until.Length), CultureInfo.InvariantCulture, out clock))
            {
                return null;
            }

            var local = now.ToLocalTime();
            var day = DateOnly.FromDateTime(local.DateTime);
            var at = new DateTimeOffset(day.ToDateTime(clock, DateTimeKind.Local));
            return at > now ? at : new DateTimeOffset(day.AddDays(1).ToDateTime(clock, DateTimeKind.Local));
        }

        var length = TimeSpan.Zero;
        for (var rest = text.AsSpan(); rest.Length > 0;)
        {
            var digits = rest.IndexOfAnyExceptInRange('0', '9');
            digits = digits < 0 ? rest.Length : digits;
            if (!int.TryParse(rest[..digits], NumberStyles.None, CultureInfo.InvariantCulture, out var count) || count > 1_000_000)
            {
                return null;
            }

            var unit = digits < rest.Length ? char.ToLowerInvariant(rest[digits]) : digits == text.Length ? 'm' : ' ';
            if (unit is not ('m' or 'h' or 'd'))
            {
                return null;
            }

            length += unit switch { 'm' => TimeSpan.FromMinutes(count), 'h' => TimeSpan.FromHours(count), _ => TimeSpan.FromDays(count) };
            rest = rest[Math.Min(rest.Length, digits + 1)..];
        }

        return length > TimeSpan.Zero && length <= Longest ? now + length : null;
    }
}
