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
        new("filter", "[here] [TEXT, -TEXT or clear]",
            "Hides messages that have a text in them, or with a * in it, that are like it. With here, only in this channel, and mentions still show. -TEXT takes one away. Alone, it lists them", c => Filter(c, _hiding)),
        new("speechfilter", "[here] [TEXT, -TEXT or clear]",
            "Shows messages that have a text in them without speaking them. A * and here work as in /filter, and here also takes private chats. -TEXT takes one away. Alone, it lists them",
            c => Filter(c, _silencing)),
        new("sounds", "[CHANNEL] [on, off or off TIME]", "Turns the sounds of a conversation off or on. A time is 30 for minutes, 2h, 1d or until 14:30", c =>
            Turn(c, "sounds", "Sounds", w => w.SoundsMutedUntil, (w, v) => w.SoundsMutedUntil = v)),
        new("notifications", "[CHANNEL] [on, off or off TIME]", "Turns the notifications of a conversation off or on, for a time as with /sounds", c =>
            Turn(c, "notifications", "Notifications", w => w.NotificationsMutedUntil, (w, v) => w.NotificationsMutedUntil = v)),
        new("alerts", "[CHANNEL] [on, off or off TIME]", "Turns everything you would hear of a conversation off or on, mentions too, for a time as with /sounds", c =>
            Turn(c, "alerts", "Alerts", w => w.MutedUntil, (w, v) => w.MutedUntil = v)),
        new("personsound", "[NICK [SOUND, FILE, choose or off]]", "A sound of their own for the messages of someone: one of AppleCat's, such as private, or a file, which choose finds in a window. Alone, it lists them", PersonSound),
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
        "No speech filters", "This conversation has no speech filters", "Not spoken", "Not speaking messages with", "Speaking messages again with", false,
        p => p.SpeechFilters, w => w.SpeechFilters, (w, v) => w.SpeechFilters = v);

    private static Task<bool> Filter(CommandCall c, TextList list)
    {
        var (first, rest) = CommandCall.Split(c.Rest);
        var isHere = first.Equals("here", StringComparison.OrdinalIgnoreCase);
        var where = c.Conversation;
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
        var its = c.App.Preferences.PersonSounds;
        var (nick, sound) = CommandCall.Split(c.Rest);
        var known = its.Keys.FirstOrDefault(k => k.Equals(nick, StringComparison.OrdinalIgnoreCase));
        sound = sound.Trim().Trim('"');
        if (nick.Length == 0)
        {
            return await Answer(c, its.Count == 0 ? "Nobody has a sound of their own" : PersonSounds.Write(its, ", "));
        }

        if (sound.Length == 0)
        {
            return await Answer(c, known is null ? $"{nick} has no sound of their own" : $"{known}: {its[known]}");
        }

        if (sound.Equals("choose", StringComparison.OrdinalIgnoreCase))
        {
            if (await (c.App.Client?.PickFileAsync($"A sound for {nick}", PersonSounds.Kinds) ?? Task.FromResult<string?>(null)) is not { Length: > 0 } file)
            {
                return await Problem(c, "No sound was chosen. /personsound NICK FILE takes one by its name");
            }

            sound = file;
        }

        var isOff = sound.Equals("off", StringComparison.OrdinalIgnoreCase);
        if (!isOff && PersonSounds.WhyNot(sound) is { } wrong)
        {
            return await Problem(c, wrong);
        }

        its.Remove(known ?? nick);
        if (!isOff)
        {
            its[nick] = sound;
        }

        c.App.ApplyPreferences();
        if (!isOff)
        {
            c.App.TryPersonSound(sound, nick);
        }

        return await Answer(c, isOff ? $"{nick} has the usual sounds" : $"{nick}: {sound}");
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
