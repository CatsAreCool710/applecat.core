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

namespace AppleCat.Core;

/// <summary>Commands for what is hidden, and for what makes itself heard.</summary>
public static partial class Commands
{
    private static IEnumerable<Command> AlertCommands() =>
    [
        new("filter", "[-here] [TEXT, -TEXT or clear]",
            "Hides messages that have a text in them, or with a * in it, that are like it. With -here, only in this channel, and mentions still show. -TEXT takes one away. Alone, it lists them", c => Filter(c, _hiding)),
        new("speechfilter", "[-here] [TEXT, -TEXT or clear]",
            "Shows messages that have a text in them without speaking them. A * and -here work as in /filter, and -here also takes private chats. -TEXT takes one away. Alone, it lists them",
            c => Filter(c, _silencing)),
        new("sounds", "[CHANNEL] [on, off or off TIME]", "Turns the sounds of a buffer off or on. A time is 30 for minutes, 2h, 1d or until 14:30", c =>
            Turn(c, "sounds", "Sounds", w => w.SoundsMutedUntil, (w, v) => w.SoundsMutedUntil = v)),
        new("notifications", "[status, test, or [CHANNEL] [on, off or off TIME]]", "Turns the notifications of a buffer off or on, for a time as with /sounds. Status tells what you are notified of and where that goes, and test sends one", c =>
            c.Rest.Trim().ToUpperInvariant() switch { "STATUS" => NotificationStatus(c), "TEST" => TestNotification(c), _ => null } ?? Turn(c, "notifications", "Notifications", w => w.NotificationsMutedUntil, (w, v) => w.NotificationsMutedUntil = v)),
        new("alerts", "[CHANNEL] [on, off or off TIME]", "Turns everything you would hear of a buffer off or on, mentions too, for a time as with /sounds", c =>
            Turn(c, "alerts", "Alerts", w => w.MutedUntil, (w, v) => w.MutedUntil = v)),
        new("personsound", "[NICK [SOUND, FILE, choose, play, pause, resume or off] [-private, -channels or -in CHANNELS] [-network NETWORK]]", "A sound of their own for the messages of someone, everywhere or only in some places: one of AppleCat's, one of yours or a file. Alone, it lists them", PersonSound),
        new("nick_color", "[-network NETWORK] [NICK [COLOR or default]]", "A color of its own for a nick on this network, by a name such as purple or a number. Default is the automatic one. Alone, it lists them", NickColor),
        new("own_sounds", "[add [FILE], play NAME, rename NAME NEWNAME or remove NAME]", "Your own sounds, which AppleCat keeps a copy of, for people. Add takes a sound or a zip file with several", OwnSound),
        new("dnd", "[TIME, on, off, hours FROM-TO, hours off, allow NICK, deny NICK or list] [-a]",
            "Do not disturb: holds back speech, sounds and notifications. A time is 30 for minutes, 2h, 1d or until 14:30. -a says you are away meanwhile. Alone, it turns it on or off", Quiet),
    ];

    /// <summary>One of the two lists of texts, with the words for it.</summary>
    private sealed record TextList(
        string None, string NoneHere, string Listed, string Adding, string Removing, bool IsOnlyInChannels,
        Func<Preferences, List<string>> Everywhere, Func<Conversation, IReadOnlyList<string>> Here, Action<Conversation, IReadOnlyList<string>> Keep);

    private static readonly TextList _hiding = new(
        "No filters", "This channel has no filters", "Hidden", "Hiding", "No longer hiding", true, p => p.Filters, w => w.Filters, (w, v) => w.Filters = v);

    private static readonly TextList _silencing = new(
        "No speech filters", "This buffer has no speech filters", "Not spoken", "Not speaking messages with", "Speaking messages again with", false,
        p => p.SpeechFilters, w => w.SpeechFilters, (w, v) => w.SpeechFilters = v);

    private static Task<bool> Filter(CommandCall c, TextList list)
    {
        var (first, rest) = CommandCall.Split(c.Rest);
        var where = c.Conversation;

        // -here alone takes away a filter with that text, when there is one.
        var isHere = IsWordOrOption(first, "here")
            && !(first[0] == '-' && rest.Length == 0 && list.Everywhere(c.App.Preferences).Contains("here", StringComparer.OrdinalIgnoreCase));
        var hasOwn = where.Kind == ConversationKind.Channel || (where.IsTalk && !list.IsOnlyInChannels);
        if (isHere && !hasOwn)
        {
            return Problem(c, list.IsOnlyInChannels ? "Only channels have filters of their own" : "Only channels and private chats have speech filters of their own");
        }

        var text = isHere ? rest.Trim() : c.Rest.Trim();
        var all = list.Everywhere(c.App.Preferences);
        var here = hasOwn ? list.Here(where) : [];
        if (text.Length == 0)
        {
            var lists = new List<string>();
            if (!isHere && all.Count > 0)
            {
                lists.Add($"{list.Listed} everywhere: {string.Join(", ", all)}");
            }

            if (here.Count > 0)
            {
                lists.Add($"{list.Listed} here: {string.Join(", ", here)}");
            }

            return Answer(c, lists.Count == 0 ? list.None : string.Join(". ", lists));
        }

        var changed = (isHere ? here : all).ToList();
        string said;
        if (text.Equals("clear", StringComparison.OrdinalIgnoreCase))
        {
            changed.Clear();
            said = (isHere ? list.NoneHere : list.None) + " now";
        }
        else if (text[0] == '-')
        {
            text = text[1..].Trim();
            if (changed.RemoveAll(f => f.Equals(text, StringComparison.OrdinalIgnoreCase)) == 0)
            {
                return Problem(c, $"There is no filter {text}");
            }

            said = $"{list.Removing} {text}";
        }
        else
        {
            if (!changed.Contains(text, StringComparer.OrdinalIgnoreCase))
            {
                changed.Add(text);
            }

            said = $"{list.Adding} {text}{(isHere ? " here" : "")}";
        }

        if (isHere)
        {
            list.Keep(where, changed);
        }
        else
        {
            all.Clear();
            all.AddRange(changed);
            c.App.ApplyPreferences();
        }

        return Answer(c, said);
    }

    private static Task<bool> TestNotification(CommandCall c) => c.App.TryNotification(c.Network)
        ? Answer(c, $"A test notification comes in {(int)ChatApp.TestAlertAfter.TotalSeconds} seconds. You can go to another program first")
        : Problem(c, NotificationsOff);

    private const string NotificationsOff = "Notifications are off. /set notifications on turns them on";

    /// <summary>What the user is notified of, what holds that back, and what the program says about where it goes.</summary>
    private static Task<bool> NotificationStatus(CommandCall c)
    {
        var (app, p, now) = (c.App, c.Network.Preferences, c.App.Clock.GetUtcNow());
        (string Name, bool IsOn)[] kinds =
        [
            ("mentions", p.NotifiesMentions), ("private messages", p.NotifiesPrivateMessages), ("reactions", p.NotifiesReactions), ("kicks", p.NotifiesKicks),
            ("lost connections", p.NotifiesConnection), ("new connections", p.NotifiesReconnects), ("failed logins", p.NotifiesFailedLogins), ("errors", p.NotifiesErrors),
            ("file transfers", p.NotifiesFiles), ("friends who come online", p.NotifiesFriends), ("friends who go offline", p.NotifiesFriendsGone),
        ];
        var all = app.AllConversations.ToList();
        List<string> off =
        [
            .. app.Networks.Where(n => n.Config.MutesNotifications).Select(n => $"everything on {n.Title}"),
            .. all.Select(w => (Where: w, Until: w.MutedUntil ?? (w.IsMuted ? DoNotDisturb.Always : w.NotificationsMutedUntil))).Where(m => m.Until is not null)
                .Select(m => m.Where.Title + (m.Until == DoNotDisturb.Always ? "" : $" until {Wording.Until(m.Until!.Value, now)}")),
        ];
        var whole = all.Where(w => w.NotifiesAll).Select(w => w.Title).ToList();
        string Of(bool isOn) => kinds.Where(k => k.IsOn == isOn).Select(k => k.Name).ToList() is { Count: > 0 } names ? string.Join(", ", names) : "nothing";
        List<string> lines =
        [
            app.Preferences.ShowsNotifications ? "Notifications are on" : NotificationsOff,
            $"You are notified of: {Of(true)}",
            $"Not of: {Of(false)}",
            app.Preferences.NotifiesInFront ? "They come while AppleCat is in front too, for buffers that aren't open" : "They come only while AppleCat isn't in front",
            app.Quiet.Text + (!app.Quiet.IsOn ? "" : app.Preferences.QuietStopsNotifications ? ", and holds them back" : ", but lets them through"),
        ];
        if (whole.Count > 0)
        {
            lines.Insert(3, $"Of every message in: {string.Join(", ", whole)}");
        }

        if (off.Count > 0)
        {
            lines.Add($"Turned off for: {string.Join(", ", off)}");
        }

        app.Write(c.Conversation, lines.Concat((app.Client?.DescribeNotifications() ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)));
        return Yes;
    }

    /// <summary>Turns something of a conversation off or on, or says which it is.</summary>
    private static Task<bool> Turn(CommandCall c, string command, string name, Func<Conversation, DateTimeOffset?> read, Action<Conversation, DateTimeOffset?> write)
    {
        var (first, rest) = CommandCall.Split(c.Rest);
        var named = first is "on" or "off" ? null : c.Network.Find(first);
        var where = named ?? c.Conversation;
        var (what, time) = CommandCall.Split(named is null ? c.Rest : rest);
        var now = c.App.Clock.GetUtcNow();
        if (what.Equals("on", StringComparison.OrdinalIgnoreCase) && time.Length == 0)
        {
            write(where, null);
        }
        else if (what.Equals("off", StringComparison.OrdinalIgnoreCase))
        {
            if ((time.Length == 0 ? DoNotDisturb.Always : DoNotDisturb.Read(time, now)) is not { } until)
            {
                return Usage(c, command);
            }

            write(where, until);
        }
        else if (what.Length > 0)
        {
            return Usage(c, command);
        }

        return Answer(c, $"{where.Title}: {name.ToLowerInvariant()} {Wording.Muted(read(where), now)}");
    }

    private static async Task<bool> PersonSound(CommandCall c)
    {
        var all = c.App.Preferences.SoundsOfPeople;
        var (who, rest) = CommandCall.Split(c.Rest);
        if (who.Length == 0)
        {
            all.ForEach(p => Show(c, p.ToString()));
            return await Answer(c, all.Count == 0 ? "Nobody has a sound of their own" : Listed(c, Wording.Count(all.Count, "sound", "sounds")));
        }

        if (PersonSounds.ReadOptions(rest, who, out var its) is { } wrong)
        {
            return await Problem(c, wrong);
        }

        // With a place or network it is about that entry, and without one about all of theirs.
        var hasPlace = its is not { Place: PersonPlace.Anywhere, Network: "" };
        var theirs = all.Where(p => hasPlace ? p.IsAbout(its) : p.Who.Equals(who, StringComparison.OrdinalIgnoreCase)).ToList();
        switch (its.Sound.ToUpperInvariant())
        {
            case "":
                theirs.ForEach(p => Show(c, p.ToString()));
                return await Answer(c, theirs.Count == 0 ? $"{who} has no sound of their own" : Listed(c, Wording.Count(theirs.Count, "sound", "sounds")));
            case "OFF" or "PLAY" or "PAUSE" or "RESUME" when theirs.Count == 0:
                return await Problem(c, $"{who} has no sound of their own{(hasPlace ? " there" : "")}");
            case "OFF":
                all.RemoveAll(theirs.Contains);
                c.App.ApplyPreferences();
                return await Answer(c, $"{who} has the usual sounds{(all.Any(p => p.Who.Equals(who, StringComparison.OrdinalIgnoreCase)) ? " there" : "")}");
            case "PLAY":
                c.App.TryPersonSound(theirs[0].Sound, who);
                return await Answer(c, theirs[0].ToString());
            case "PAUSE" or "RESUME":
                var isPaused = its.Sound.Equals("pause", StringComparison.OrdinalIgnoreCase);
                theirs.ForEach(p => PersonSounds.Set(all, p with { IsPaused = isPaused }));
                c.App.ApplyPreferences();
                return await Answer(c, isPaused ? $"{who} has the usual sounds until /personsound {who} resume" : string.Join(". ", theirs.Select(p => p with { IsPaused = false })));
            case "CHOOSE":
                if (await PickSoundAsync(c, $"A sound for {who}") is not { Length: > 0 } file)
                {
                    return await Problem(c, "No sound was chosen. /personsound NICK SOUND takes one by its name");
                }

                its = its with { Sound = file };
                break;
        }

        // A file that is given by hand can start at the user's folder.
        if (its.Sound.AsSpan().ContainsAny('/', '\\'))
        {
            its = its with { Sound = Path.GetFullPath(Uploads.PathOf(its.Sound)) };
        }

        if (PersonSounds.WhyNot(c.App.DataFolder, its.Sound) is { } missing)
        {
            return await Problem(c, missing);
        }

        PersonSounds.Set(all, its);
        c.App.ApplyPreferences();
        c.App.TryPersonSound(its.Sound, who);
        return await Answer(c, its.ToString());
    }

    private static Task<string?> PickSoundAsync(CommandCall c, string title) => c.App.Client?.PickFileAsync(title, OwnSounds.Kinds) ?? Task.FromResult<string?>(null);

    private static async Task<bool> OwnSound(CommandCall c)
    {
        var folder = c.App.DataFolder;
        var (what, rest) = CommandCall.Split(c.Rest);
        rest = rest.Trim().Trim('"');
        var (name, newer) = CommandCall.Split(rest);
        if (what.Length == 0)
        {
            var all = OwnSounds.List(folder);
            foreach (var sound in all)
            {
                var people = c.App.Preferences.SoundsOfPeople.Where(p => p.Has(sound)).Select(p => p.Who).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                Show(c, sound.Name + (people.Count > 0 ? ", for " + Phrases.Join(people) : ""));
            }

            return await Answer(c, all.IsEmpty ? "You have no sounds of your own. /own_sounds add finds some" : Listed(c, Wording.Count(all.Length, "sound of your own", "sounds of your own")));
        }

        try
        {
            switch (what.ToUpperInvariant())
            {
                case "ADD":
                    var file = rest.Length > 0 ? Uploads.PathOf(rest) : c.App.Client is { } client ? await client.PickFileAsync("Add sounds", [.. OwnSounds.Kinds, "zip"]) : null;
                    if (file is not { Length: > 0 })
                    {
                        return await Problem(c, "No file was chosen. /own_sounds add FILE takes one by its name");
                    }

                    var added = OwnSounds.Add(folder, file);
                    if (added.Length == 1)
                    {
                        c.App.TryPersonSound(added[0].Name, added[0].Name);
                    }

                    return await Answer(c, "Added " + Phrases.Join(added.Select(s => s.Name)));
                case "PLAY" or "REMOVE" or "RENAME" when OwnSounds.Find(folder, name) is not { } known:
                    return await Problem(c, name.Length == 0 ? "Which one? /own_sounds lists them" : $"You have no sound called {name}. /own_sounds lists yours");
                case "PLAY":
                    c.App.TryPersonSound(name, name);
                    return await Answer(c, name);
                case "RENAME":
                    if (OwnSounds.WhyNot(folder, newer, now: name) is { } wrong)
                    {
                        return await Problem(c, wrong);
                    }

                    OwnSounds.Rename(folder, c.App.Preferences, OwnSounds.Find(folder, name)!, newer);
                    c.App.ApplyPreferences();
                    return await Answer(c, $"{name} is {newer} now");
                case "REMOVE":
                    var gone = OwnSounds.Find(folder, name)!;
                    if (c.App.Preferences.SoundsOfPeople.Where(p => p.Has(gone)).Select(p => p.Who).Distinct(StringComparer.OrdinalIgnoreCase).ToList() is { Count: > 0 } people)
                    {
                        return await Problem(c, $"{Phrases.Join(people)} {(people.Count == 1 ? "has" : "have")} it. Give them another sound first");
                    }

                    OwnSounds.Remove(gone);
                    return await Answer(c, $"{gone.Name} removed");
                default:
                    return await Usage(c, "own_sounds");
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return await Problem(c, $"That didn't work: {e.Message}");
        }
    }

    private static Task<bool> Quiet(CommandCall c)
    {
        var quiet = c.App.Quiet;
        var words = c.Rest.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        bool? isAway = words.RemoveAll(w => w.Equals("-a", StringComparison.OrdinalIgnoreCase)) > 0 ? true : null;
        var what = words.Count > 0 ? words[0].ToUpperInvariant() : "";
        switch (what, words.Count)
        {
            case ("", _):
                // With -a it is always to be on.
                quiet.Set(quiet.IsOn && isAway is null ? null : DoNotDisturb.Always, isAway);
                break;
            case ("ON", 1):
                quiet.Set(DoNotDisturb.Always, isAway);
                break;
            case ("OFF", 1):
                quiet.Set(null);
                break;
            case ("LIST", 1):
                var allowed = c.App.Preferences.QuietAllowed;
                return Answer(c, allowed.Count == 0 ? "No allowed nicks" : string.Join(", ", allowed) + " can get through");
            case ("HOURS", 1):
                return Answer(c, c.App.Preferences.QuietHours is { Length: > 0 } hours ? $"Do not disturb is on from {hours.Replace("-", " to ", StringComparison.Ordinal)} each day" : "Do not disturb has no hours");
            case ("HOURS", _):
                var wanted = string.Concat(words.Skip(1));
                wanted = wanted.Equals("off", StringComparison.OrdinalIgnoreCase) ? "" : wanted;
                if (DoNotDisturb.WhyNotHours(wanted) is { } wrong)
                {
                    return Problem(c, wrong);
                }

                (c.App.Preferences.QuietHours, c.App.Preferences.QuietHoursBegan) = (wanted, null);
                c.App.ApplyPreferences();
                return Answer(c, wanted.Length == 0 ? "Do not disturb no longer turns itself on" : $"Do not disturb is on from {wanted.Replace("-", " to ", StringComparison.Ordinal)} each day");
            case ("ALLOW" or "DENY", 2):
                quiet.Let(words[1], what == "ALLOW");
                return Answer(c, $"{words[1]} {(what == "ALLOW" ? "gets" : "no longer gets")} through Do not disturb");
            default:
                if (DoNotDisturb.Read(string.Join(' ', words), c.App.Clock.GetUtcNow()) is not { } until)
                {
                    return Usage(c, "dnd");
                }

                quiet.Set(until, isAway);
                break;
        }

        return Answer(c, quiet.Text);
    }
}
