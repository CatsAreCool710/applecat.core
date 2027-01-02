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

using System.Text.RegularExpressions;

namespace AppleCat.Core;

/// <summary>A message that was taken for spam.</summary>
public sealed record SpamMessage(DateTimeOffset Time, string Nick, string Conversation, string Text, string Reason)
{
    /// <summary>The user name and host of whoever wrote it, or empty when they weren't known.</summary>
    public string Address { get; init; } = "";
}

/// <summary>
/// Notices messages that go on and on, and private ones that try to trick the user. Those whom the
/// user knows, and who have a status in the channel, never count.
/// </summary>
public sealed partial class SpamGuard(ChatNetwork network)
{
    private const int FewestLetters = 8;
    private const int MostRemembered = 500;
    private const int MostCaught = 50;

    /// <summary>Services that people like to pass for.</summary>
    private static readonly string[] Services = ["NickServ", "ChanServ", "MemoServ", "HostServ", "OperServ", "AuthServ", "SaslServ", "BouncerServ"];

    /// <summary>What was said, from which address, and who said it first.</summary>
    private readonly Queue<(long At, string Nick, string Address, string Text, string First)> _said = [];
    private readonly List<SpamMessage> _caught = [];
    private readonly HashSet<string> _warned = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What was caught last, the newest at the end.</summary>
    public IReadOnlyList<SpamMessage> Caught => _caught;

    public void Forget() => _caught.Clear();

    /// <summary>
    /// Why a message is spam, or null when it isn't. It is remembered, to know the next ones by. Others can
    /// repeat what somebody said, so whoever said it first counts only by what came from them, and nobody
    /// is to be ignored for what others wrote.
    /// </summary>
    /// <param name="nick">Who wrote it.</param>
    /// <param name="address">Their user name and host, or empty when they aren't known.</param>
    /// <param name="channel">The channel, or null in private.</param>
    /// <param name="where">Its name, for the list.</param>
    /// <param name="text">What they wrote.</param>
    /// <param name="time">When.</param>
    internal (string Reason, bool IsAllTheirs)? Check(string nick, string address, Conversation? channel, string where, string text, DateTimeOffset time)
    {
        var p = network.App.Preferences;
        if (!p.GuardsSpam || network.Strangers.IsFamiliar(nick) || channel?.FindPerson(nick)?.Member.Status.Length > 0)
        {
            return null;
        }

        var now = network.App.Clock.GetTimestamp();
        while (_said.TryPeek(out var first) && (_said.Count >= MostRemembered || network.App.Clock.GetElapsedTime(first.At, now) > TimeSpan.FromSeconds(p.SpamSeconds)))
        {
            _said.Dequeue();
        }

        string? reason = null;
        var isAllTheirs = true;
        var letters = string.Concat(text.Where(char.IsLetter)).ToLowerInvariant();
        var before = letters.Length >= FewestLetters ? _said.FirstOrDefault(s => s.Text == letters).First : null;
        _said.Enqueue((now, nick, address, letters, before ?? nick));
        if (letters.Length >= FewestLetters)
        {
            // It can come from many nicks, with other numbers at the end each time.
            var same = _said.Where(s => s.Text == letters).ToList();
            var theirs = same.Count(s => network.Names.Equals(s.Nick, nick) || (address.Length > 0 && s.Address.Equals(address, StringComparison.OrdinalIgnoreCase)));
            isAllTheirs = theirs >= p.SpamRepeats;
            var isFirst = before is null || network.Names.Equals(before, nick);
            if (isAllTheirs || (!isFirst && same.Count(s => !network.Names.Equals(s.Nick, before)) + 1 >= p.SpamRepeats))
            {
                reason = same.Select(s => s.Nick).Distinct(network.Names).Count() is > 1 and var many ? $"{many} people wrote the same" : $"Written {same.Count} times";
            }
        }

        if (reason is null && channel is not null && p.SpamNames > 0
            && text.Split([' ', ',', ':', ';'], StringSplitOptions.RemoveEmptyEntries).Select(w => w.TrimStart('@')).Distinct(network.Names).Count(w => channel.FindPerson(w) is not null) is var names && names >= p.SpamNames)
        {
            (reason, isAllTheirs) = ($"Names {names} people", true);
        }

        if (reason is not null)
        {
            _caught.Add(new SpamMessage(time, nick, where, text, reason) { Address = address });
            if (_caught.Count > MostCaught)
            {
                _caught.RemoveAt(0);
            }
        }

        return reason is null ? null : (reason, isAllTheirs);
    }

    /// <summary>What to be careful about with a private message, or null. The same is said once for each person.</summary>
    internal string? Warn(string nick, string text)
    {
        if (!network.App.Preferences.WarnsOfScams || Services.Contains(nick, StringComparer.OrdinalIgnoreCase) || network.Strangers.IsFamiliar(nick))
        {
            return null;
        }

        var seen = Looks(nick);
        var warning = Services.FirstOrDefault(s => Looks(s) == seen) is { } service
                ? $"Careful: {Wording.Spell(nick)} isn't {service}, though it looks like it. Don't send it a password"
            : network.Config.Friends.Concat(network.Config.Known).FirstOrDefault(f => !network.Names.Equals(f, nick) && Looks(f) == seen) is { } friend
                ? $"Careful: {Wording.Spell(nick)} isn't {friend}, though it looks like it"
            : TellsToType().IsMatch(text) ? $"Careful: {nick} wants you to type a command. Don't, if you don't know what it does"
            : null;
        return warning is not null && _warned.Add($"{nick} {warning}") ? warning : null;
    }

    /// <summary>A nick with one sign for all those that look alike.</summary>
    private static string Looks(string nick) => string.Concat(LinkGuard.Plain(nick).ToLowerInvariant().Select(c => c switch
    {
        '1' or 'i' or '|' or '!' => 'l',
        '0' => 'o',
        '5' => 's',
        '3' => 'e',
        _ => c,
    })).Replace("vv", "w", StringComparison.Ordinal).Replace("rn", "m", StringComparison.Ordinal);

    [GeneratedRegex(@"\$decode\s*\(|(?:^|\s)//?(?:run|exec|write|load|script|remini|dll|oper|quote|raw)\s+\S", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TellsToType();
}
