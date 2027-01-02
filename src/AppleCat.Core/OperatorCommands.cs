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
using AppleCat.Irc.Protocol;
using AppleCat.Irc.Session;

namespace AppleCat.Core;

/// <summary>What was typed after /ban and the like, taken apart.</summary>
internal sealed record BanRequest(string? Channel, BanKind Kind, DateTimeOffset? Until, string Rest, string? Wrong, bool IsChosen = false, bool IsSure = false)
{
    /// <summary>Options can go before, between or after names, up to the reason or --.</summary>
    public static BanRequest Read(CommandCall c, bool hasReason = false, bool onlyYes = false)
    {
        var request = new BanRequest(null, c.Network.Preferences.BanType, null, "", null);
        var names = new List<string>();
        var rest = c.Rest;
        while (rest.Length > 0)
        {
            var (word, after) = CommandCall.Split(rest);
            if (word == "--")
            {
                rest = after;
                break;
            }

            if (names.Count == 0 && request.Channel is null && c.Network.Rules.IsChannel(word))
            {
                request = request with { Channel = word };
            }
            else if (onlyYes && word.Equals("-yes", StringComparison.OrdinalIgnoreCase))
            {
                request = request with { IsSure = true };
            }
            else if (!onlyYes && word.Equals("-time", StringComparison.OrdinalIgnoreCase))
            {
                (word, after) = CommandCall.Split(after);
                if (DoNotDisturb.Read(word, c.App.Clock.GetUtcNow()) is not { } until)
                {
                    return request with { Wrong = $"{(word.Length == 0 ? "That" : word)} isn't a time. Type 30 for minutes, 2h, or 1d" };
                }

                request = request with { Until = until };
            }
            else if (word[0] == '-')
            {
                if (onlyYes || !Enum.TryParse<BanKind>(word[1..], ignoreCase: true, out var kind)
                    || !Enum.IsDefined(kind) || !word[1..].Equals(kind.ToString(), StringComparison.OrdinalIgnoreCase))
                {
                    return request with { Wrong = $"There is no option {word}" };
                }

                request = request with { Kind = kind, IsChosen = true };
            }
            else if (hasReason && names.Count > 0 && !names[^1].EndsWith(','))
            {
                break;
            }
            else
            {
                names.Add(word);
            }

            rest = after;
        }

        if (rest.Length > 0)
        {
            names.Add(rest);
        }

        return request with
        {
            Channel = request.Channel ?? (c.Conversation.Kind == ConversationKind.Channel ? c.Conversation.Name : null),
            Rest = string.Join(' ', names),
        };
    }
}

/// <summary>Commands for those who look after a channel, and for keeping others quiet.</summary>
public static partial class Commands
{
    private const string BanUsage = "[-host, -nick, -user, -domain, -normal or -account] [-time 30m] [CHANNEL] NICK OR MASK…";

    private static IEnumerable<Command> OperatorCommands() =>
    [
        new("ban", BanUsage, "Bans someone from the channel, for good or for a time", c => Ban(c, isAdded: true), "b"),
        new("unban", "[CHANNEL] NICK, MASK OR NUMBER…", "Removes bans. The numbers are those that /bans lists", c => Ban(c, isAdded: false)),
        new("kickban", "[-host, -nick, -user, -domain, -normal or -account] [-time 30m] [CHANNEL] NICK[,NICK…] [REASON]", "Kicks and bans someone, or several at once", KickBan),
        new("mute", BanUsage, "Stops someone from talking in the channel, on servers that can", c => Mute(c, isAdded: true), "quiet"),
        new("unmute", "[CHANNEL] NICK, MASK OR NUMBER…", "Removes a mute. The numbers are those that /quiets lists", c => Mute(c, isAdded: false), "unquiet"),
        new("knockout", "[TIME] NICK [REASON]", "Bans and removes someone, and lifts the ban after 5 minutes or as long as you say, such as 30 for minutes or 2h", KnockOut),
        new("umode", "[MODES]", "Shows or changes your own modes on the network, such as +i", c =>
            c.Rest.Length == 0 ? Answer(c, c.Network.OwnModeText) : c.Network.SendAsync("MODE", [c.Network.Nick, .. CommandCall.Words(c.Rest)])),
        new("ignore", "[-time 30m] [-all] [-except] [NICK, MASK OR CHANNEL] [LEVELS] [-pattern TEXT], or -bouncer [NICK]",
            "Hides someone's messages, or lists who is ignored. -all is for every network, NO_SPEECH only stops them from being spoken, and -bouncer blocks them in all your programs where the bouncer can do that", c => Ignore(c, speech: false)),
        new("unignore", "NICK OR MASK, or -bouncer NICK", "Removes an ignore", Unignore),
        new("speechignore", "[-time 30m] [-all] [NICK, MASK OR CHANNEL] [LEVELS] [-pattern TEXT]", "Shows someone's messages without speaking them, or lists for whom that is", c =>
            c.Rest.Length > 0 ? Ignore(c, speech: true) : ListIgnored(c, i => i.Levels.HasFlag(Levels.NoSpeech), "Not spoken")),
        new("speechunignore", "NICK OR MASK", "Speaks their messages again", Unignore),
        new("wait", "SECONDS", "Waits before the next of the commands on connecting, or in an alias. More than 300 is milliseconds", async c =>
        {
            if (NetworkDraft.ReadWait(c.Rest) is not { } seconds || seconds is <= 0 or > 300)
            {
                return await Usage(c, "wait");
            }

            await Task.Delay(TimeSpan.FromSeconds(seconds), c.App.Clock);
            return true;
        }),
    ];

    /// <summary>
    /// What a ban or quiet is for. For a nick that isn't here, the server is asked who that is.
    /// Null when it can't be found out, and then the user knows why.
    /// </summary>
    private static async Task<string?> MaskAsync(CommandCall c, string channel, string who, BanKind kind, bool isChosen)
    {
        // A mask already, or one of the server's own kinds, such as $a:account.
        if (who.AsSpan().ContainsAny(MaskSigns))
        {
            return who;
        }

        var where = c.Network.Find(channel);
        var user = where?.FindPerson(who)?.Member.User ?? where?.FindGone(who);
        if (kind != BanKind.Nick && user is not { Host.Length: > 0 })
        {
            user = await c.Network.LookUpAsync(who) ?? user;
        }

        if (c.Network.Rules.BanMask(user ?? new UserInfo(who), kind, c.Network.ServerName, c.Network.Preferences.BanParts) is { } mask)
        {
            return mask;
        }

        // By account is only what the user prefers, and most people have none.
        if (kind == BanKind.Account && !isChosen && user is { Host.Length: > 0 } && c.Network.Rules.BanMask(user, BanKind.Host, c.Network.ServerName) is { } instead)
        {
            return instead;
        }

        await Problem(c, user is null ? $"The server doesn't know {who}. Ban -nick {who}, or a mask such as *!*@example.org"
            : kind == BanKind.Account ? $"{who} can't be banned by account here" : $"There is nothing to ban {who} by. Try -nick");
        return null;
    }

    private static string[] BanNames(string text) =>
        [.. CommandCall.Words(text).SelectMany(n => n.AsSpan().ContainsAny(MaskSigns) ? new[] { n } : n.Split(',', StringSplitOptions.RemoveEmptyEntries))];

    private static async Task<bool> Ban(CommandCall c, bool isAdded)
    {
        var request = BanRequest.Read(c);
        if (request.Wrong is { } wrong)
        {
            return await Problem(c, wrong);
        }

        var names = BanNames(request.Rest);
        if (request.Channel is not { } channel || names.Length == 0)
        {
            return await Usage(c, isAdded ? "ban" : "unban");
        }

        return isAdded ? await Add(c, request, channel, 'b', names, m => ('b', m)) : await TakeBack(c, request, channel, 'b', names, m => ('b', m));
    }

    private static async Task<bool> Mute(CommandCall c, bool isAdded)
    {
        var request = BanRequest.Read(c);
        if (request.Wrong is { } wrong)
        {
            return await Problem(c, wrong);
        }

        var names = BanNames(request.Rest);
        if (request.Channel is not { } channel || names.Length == 0)
        {
            return await Usage(c, isAdded ? "mute" : "unmute");
        }

        if (c.Network.Rules.QuietFor("a!*@*") is not { Mode: var list })
        {
            return await Problem(c, "This server has no way to mute someone");
        }

        (char, string) As(string mask) => c.Network.Rules.QuietFor(mask) ?? ('q', mask);
        return isAdded ? await Add(c, request, channel, list, names, As) : await TakeBack(c, request, channel, list, names, As);
    }

    private static async Task<bool> Add(CommandCall c, BanRequest request, string channel, char list, string[] names, Func<string, (char Mode, string Value)> form, Func<Task<bool>>? first = null)
    {
        var values = new List<string>();
        foreach (var name in names)
        {
            if (await MaskAsync(c, channel, name, request.Kind, request.IsChosen) is not { } mask)
            {
                return false;
            }

            values.Add(form(mask).Value);
        }

        // What has to come before it, now that the addresses are known.
        // Those that were sent end when they should, even if a later one can't be.
        void Sent(string value)
        {
            if (request.Until is { } until)
            {
                c.Network.TakeBackLater(channel, list, value, until);
            }
            else
            {
                c.Network.Forget(channel, list, value);
            }
        }

        if ((first is not null && !await first()) || !await SetModes(c, channel, '+', list, values, Sent))
        {
            return false;
        }

        return request.Until is not { } end || await Answer(c, $"Ends {When(c, end)}");
    }

    private static string When(CommandCall c, DateTimeOffset time) => "at " + Wording.Until(time, c.App.Clock.GetUtcNow());

    private static async Task<bool> TakeBack(CommandCall c, BanRequest request, string channel, char list, string[] names, Func<string, (char Mode, string Value)> form)
    {
        var where = c.Network.Find(channel);
        static bool IsNumber(string name) => int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out _);

        // A number is one of the list that was shown. For a nick it has to be the list as it is now.
        var numbered = where?.Numbered.GetValueOrDefault(list);
        IReadOnlyList<ChannelListEntry>? entries = null;
        if (where is not null && names.Any(n => IsNumber(n) ? numbered is null : !n.AsSpan().ContainsAny(MaskSigns)))
        {
            entries = await c.Network.FetchListAsync(where, list);
            if (entries is null && names.Any(IsNumber) && numbered is null)
            {
                return await Problem(c, $"The server didn't say what is on that list of {channel}. Try again, or type the mask");
            }
        }

        numbered ??= entries;
        var isGuess = false;

        // Some servers have the quiets among the bans. Letting someone talk again doesn't lift a ban, nor the other way.
        var isAmongBans = list == 'b' && c.Network.Rules.QuietFor("") is { Mode: 'b' };
        var isQuiet = isAmongBans && BanMasks.IsQuiet(form("a!*@*").Value);
        string[] Masks(IReadOnlyList<ChannelListEntry>? of) => [.. (of ?? []).Select(e => e.Mask).Where(m => !isQuiet || BanMasks.IsQuiet(m))];
        var (known, shown) = (Masks(entries), Masks(numbered));
        var values = new List<string>();
        var unknown = new HashSet<string>();
        var kind = list switch { _ when isQuiet => "quiet", 'q' => "quiet", 'e' or 'I' => "exception", _ => "ban" };
        string LeftAlone() => $"{Wording.Count(unknown.Count, kind, kind + "s")} can't be judged and {(unknown.Count == 1 ? "stays" : "stay")}: {string.Join(", ", unknown)}";

        foreach (var name in names)
        {
            if (int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            {
                if (number < 1 || number > shown.Length)
                {
                    return await Problem(c, $"There is no number {number}. List them first with /{(isQuiet ? "quiets" : ListCommand(list))}");
                }

                values.Add(shown[number - 1]);
                continue;
            }

            // However they were banned: every entry that fits them has to go, or they stay out.
            if (entries is not null && !name.AsSpan().ContainsAny(MaskSigns))
            {
                var user = where?.FindPerson(name)?.Member.User ?? where?.FindGone(name);
                user = user is { Host.Length: > 0 } ? user : await c.Network.LookUpAsync(name) ?? user ?? new UserInfo(name);
                var fitting = new List<string>();
                foreach (var entry in known.Where(k => !isAmongBans || BanMasks.IsQuiet(k) == isQuiet))
                {
                    switch (BanMasks.Match(entry, user, c.Network.Rules.CaseMapping))
                    {
                        case true:
                            fitting.Add(entry);
                            break;
                        case null:
                            unknown.Add(entry);
                            break;
                    }
                }

                if (fitting.Count == 0)
                {
                    return await Problem(c, $"No {kind} in {channel} that can be seen fits {name}" + (unknown.Count > 0 ? ". " + LeftAlone() : ""));
                }

                values.AddRange(fitting);
                continue;
            }

            if (await MaskAsync(c, channel, name, request.Kind, request.IsChosen) is not { } mask)
            {
                return false;
            }

            isGuess |= where is not null && entries is null && !name.AsSpan().ContainsAny(MaskSigns);
            values.Add(form(mask).Value);
        }

        values = [.. values.Distinct()];
        unknown.ExceptWith(values);
        return await SetModes(c, channel, '-', list, values, v => c.Network.Forget(channel, list, v))
            && (unknown.Count == 0 || await Answer(c, LeftAlone()))
            && (!isGuess || await Answer(c, $"Asked to remove {string.Join(", ", values)}. The server didn't say what else is on the list of {channel}, so another {kind} can still be there"));
    }

    /// <summary>Sets or removes a mode for many, as many at once as the server takes, and tells of each that was sent.</summary>
    private static async Task<bool> SetModes(CommandCall c, string channel, char sign, char mode, List<string> values, Action<string> sent)
    {
        foreach (var some in values.Chunk(Math.Max(1, c.Network.Rules.ModesPerLine)))
        {
            if (!await c.Network.SendAsync("MODE", [channel, sign + new string(mode, some.Length), .. some]))
            {
                return false;
            }

            Array.ForEach(some, sent);
        }

        return true;
    }

    private static async Task<bool> KickBan(CommandCall c)
    {
        var request = BanRequest.Read(c, hasReason: true);
        if (request.Wrong is { } wrong)
        {
            return await Problem(c, wrong);
        }

        var (nicks, reason) = TakeNicks(request.Rest);
        if (request.Channel is not { } channel || nicks.Count == 0)
        {
            return await Usage(c, "kickban");
        }

        if (nicks.Exists(n => n.AsSpan().ContainsAny("!@*?$")))
        {
            return await Problem(c, "/kickban needs a nick. /ban bans a mask");
        }

        Task<bool> KickThem() => Kick(c.With($"{channel} {string.Join(',', nicks)} -- {reason}"));
        return c.Network.Preferences.KicksBeforeBan ? await Add(c, request, channel, 'b', [.. nicks], m => ('b', m), KickThem)
            : await Add(c, request, channel, 'b', [.. nicks], m => ('b', m)) && await KickThem();
    }

    private static async Task<bool> KnockOut(CommandCall c)
    {
        var (first, after) = CommandCall.Split(c.Rest);
        var until = first.Length > 0 && char.IsAsciiDigit(first[0]) ? DoNotDisturb.Read(first, c.App.Clock.GetUtcNow()) : null;
        var rest = until is null ? c.Rest : after;
        return rest.Length == 0 || c.Conversation.Kind != ConversationKind.Channel
            ? await Usage(c, "knockout") : await KickBan(c.With($"-time {(until is null ? c.Network.Preferences.KnockoutMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture) : first)} {rest}"));
    }

    private static async Task<bool> Ignore(CommandCall c, bool speech)
    {
        // Options go anywhere before the pattern, which can hold any words.
        var rest = c.Rest;
        var words = new List<string>();
        while (rest.Length > 0)
        {
            var (word, after) = CommandCall.Split(rest);
            if (word.Equals("-pattern", StringComparison.OrdinalIgnoreCase))
            {
                if (after.Length == 0)
                {
                    return await Problem(c, "-pattern needs some text after it");
                }

                break;
            }

            words.Add(word);
            rest = after;
        }

        if (!speech && words.RemoveAll(IsBouncerWord) > 0)
        {
            return words.Count > 1 || rest.Length > 0 ? await Problem(c, "-bouncer goes with a nick and nothing else")
                : words is [var nick] ? await Block(c, nick, true)
                : c.Network.Blocks.WhyNot is { } none ? await Problem(c, none)
                : await Answer(c, $"Blocked in all your programs: {(c.Network.Blocks.Nicks.Count == 0 ? "none" : string.Join(", ", c.Network.Blocks.Nicks))}");
        }

        var isEverywhere = words.RemoveAll(w => w.Equals("-all", StringComparison.OrdinalIgnoreCase)) > 0;
        var isExcept = words.RemoveAll(w => w.Equals("-except", StringComparison.OrdinalIgnoreCase)) > 0;
        DateTimeOffset? until = null;
        if (words.FindIndex(w => w.Equals("-time", StringComparison.OrdinalIgnoreCase)) is >= 0 and var place)
        {
            var time = words.ElementAtOrDefault(place + 1) ?? "";
            until = DoNotDisturb.Read(time, c.App.Clock.GetUtcNow());
            if (until is null)
            {
                return await Problem(c, $"{(time.Length == 0 ? "That" : time)} isn't a time. Type 30 for minutes, 2h, or 1d");
            }

            words.RemoveRange(place, 2);
        }

        if (words.Count == 0)
        {
            return await ListIgnored(c, _ => true, "Ignored");
        }

        var who = words[0];
        if (who.StartsWith('-'))
        {
            return await Problem(c, $"There is no option {who}");
        }

        var what = string.Join(' ', words.Skip(1)
            .Concat(speech ? [LevelText.Name(Levels.NoSpeech)] : [])
            .Concat(isExcept ? ["-except"] : [])
            .Concat(until is { } end ? [IgnoredLines.WriteUntil(end)] : [])
            .Concat(rest.Length == 0 ? [] : [rest]));
        var ignored = IgnoredLines.Read($"{who} {what}", out var wrong);
        if (wrong is not null)
        {
            return await Problem(c, $"There is no level {wrong}");
        }

        if (ignored.Until == DateTimeOffset.MinValue)
        {
            return await Problem(c, "That isn't a time. Type -time 30 for minutes, 2h, or 1d");
        }

        if ((ignored.Levels & Levels.All) == Levels.None)
        {
            return await Problem(c, "That leaves nothing to ignore");
        }

        c.Network.SetIgnored(who, true, what, isEverywhere);
        return await Answer(c, (isExcept ? "Never ignoring " : ignored.Levels.HasFlag(Levels.NoSpeech) ? "Not speaking " : "Ignoring ")
            + ignored.Describe(c.App.Clock.GetUtcNow()) + (isEverywhere ? ", on every network" : $", on {c.Network.Title}"));
    }

    private static Task<bool> Unignore(CommandCall c)
    {
        var (who, rest) = CommandCall.Split(c.Rest);
        if (IsBouncerWord(who))
        {
            who = CommandCall.Split(rest).First;
            return who.Length == 0 ? Usage(c, "unignore") : Block(c, who, false);
        }

        if (who.Length == 0)
        {
            return Usage(c, "unignore");
        }

        var wasThere = c.Network.HasIgnored(who);
        c.Network.SetIgnored(who, false);
        return Answer(c, (wasThere ? $"No longer ignoring {who}" : $"{who} wasn't ignored")
            + (c.Network.Blocks.IsAvailable && c.Network.Blocks.Has(who) ? $". {who} is blocked in all your programs. /unignore -bouncer {who} stops that" : ""));
    }

    private static bool IsBouncerWord(string word) => word.Equals("-bouncer", StringComparison.OrdinalIgnoreCase);

    /// <summary>Blocks someone in all programs that use the bouncer, or stops that.</summary>
    private static Task<bool> Block(CommandCall c, string nick, bool isBlocked)
    {
        var blocks = c.Network.Blocks;
        if ((blocks.WhyNot ?? blocks.WhyNotNick(nick)) is { } wrong)
        {
            return Problem(c, wrong);
        }

        var was = blocks.Has(nick);
        blocks.Set(nick, isBlocked);
        return Answer(c, BouncerBlocks.Said(c.Network, nick, isBlocked, was));
    }

    private static Task<bool> ListIgnored(CommandCall c, Func<IgnoredLines, bool> which, string title)
    {
        var now = c.App.Clock.GetUtcNow();
        var all = c.Network.Config.Ignored.Select(i => IgnoredLines.Parse(i)).Where(which).Select(i => i.Describe(now))
            .Concat(c.App.Preferences.Ignored.Select(i => IgnoredLines.Parse(i)).Where(which).Select(i => i.Describe(now) + ", on every network"))
            .Concat(title == "Ignored" && c.Network.Blocks.IsAvailable ? c.Network.Blocks.Nicks.Select(n => $"{n}, blocked in all your programs") : []).ToList();
        return Answer(c, $"{title}: {(all.Count == 0 ? "none" : string.Join(". ", all))}");
    }
}
