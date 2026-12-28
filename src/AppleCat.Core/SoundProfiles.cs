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

namespace AppleCat.Core;

/// <summary>Which sounds are on. A sound theme says what they sound like, and goes with any profile.</summary>
public sealed record SoundProfile(string Name, string About, ImmutableHashSet<SoundEvent> On, bool IsOwn = false)
{
    /// <summary>"Essentials, 10 of 58 sounds: connection problems, mentions and private messages".</summary>
    public override string ToString() => $"{Name}, {On.Count} of {Sounds.All.Length} sounds{(About.Length > 0 ? ": " + About : "")}";
}

/// <summary>What is kept of the user's choice of sounds.</summary>
public interface ISoundChoice
{
    /// <summary>The profile in use, or empty when only <see cref="SoundSwitches"/> counts.</summary>
    string SoundProfile { get; set; }

    /// <summary>What the custom profile has on or off that usually isn't.</summary>
    Dictionary<SoundEvent, bool> SoundSwitches { get; set; }

    /// <summary>The profiles that the user made, with the sounds that are on in each.</summary>
    Dictionary<string, List<SoundEvent>> OwnSoundProfiles { get; set; }
}

/// <summary>A choice of sounds to work on, which changes nothing until it is applied.</summary>
public sealed class SoundChoice : ISoundChoice
{
    public SoundChoice(ISoundChoice from)
    {
        ArgumentNullException.ThrowIfNull(from);
        (SoundProfile, SoundSwitches, OwnSoundProfiles) =
            (from.SoundProfile, new(from.SoundSwitches), from.OwnSoundProfiles.ToDictionary(p => p.Key, p => p.Value.ToList()));
    }

    public string SoundProfile { get; set; }

    public Dictionary<SoundEvent, bool> SoundSwitches { get; set; }

    public Dictionary<string, List<SoundEvent>> OwnSoundProfiles { get; set; }

    public void ApplyTo(ISoundChoice to)
    {
        ArgumentNullException.ThrowIfNull(to);
        (to.SoundProfile, to.SoundSwitches, to.OwnSoundProfiles) = (SoundProfile, SoundSwitches, OwnSoundProfiles);
    }
}

/// <summary>
/// The sound profiles: AppleCat's, the user's own, and Custom. Changing a sound in one of
/// AppleCat's makes it Custom, and in one of the user's own changes that.
/// </summary>
public static class SoundProfiles
{
    public const string Default = "Default";

    public const string Custom = "Custom";

    private const int LongestName = 40;

    private static readonly SoundEvent[] Essential =
    [
        SoundEvent.Connected, SoundEvent.Disconnected, SoundEvent.ConnectFailed, SoundEvent.SendFailed, SoundEvent.IdentifyFailed, SoundEvent.DccFailed,
        SoundEvent.Mention, SoundEvent.HighlightWord, SoundEvent.Private, SoundEvent.Kicked,
    ];

    private static readonly SoundEvent[] Talk =
    [
        SoundEvent.Message, SoundEvent.Action, SoundEvent.Notice, SoundEvent.Reacted, SoundEvent.Invite, SoundEvent.Banned, SoundEvent.Locked, SoundEvent.Memo,
        SoundEvent.DccOffer, SoundEvent.DccDone, SoundEvent.NotifyOnline, SoundEvent.NotifyOffline, SoundEvent.Identified, SoundEvent.Encrypted, SoundEvent.Unencrypted,
        SoundEvent.UploadDone,
    ];

    private static readonly SoundEvent[] InChannels =
    [
        SoundEvent.Op, SoundEvent.Deop, SoundEvent.Voice, SoundEvent.Devoice, SoundEvent.Topic, SoundEvent.Knock, SoundEvent.OwnMessage, SoundEvent.OwnAction,
        SoundEvent.OwnNotice, SoundEvent.OwnPrivate, SoundEvent.OwnReaction, SoundEvent.OwnKick, SoundEvent.Identify,
        SoundEvent.OwnBan, SoundEvent.OwnUnban, SoundEvent.OwnOp, SoundEvent.OwnDeop, SoundEvent.OwnVoice, SoundEvent.OwnDevoice,
        SoundEvent.OwnTopic, SoundEvent.OwnInvite, SoundEvent.OwnNick, SoundEvent.OwnJoin, SoundEvent.OwnPart,
        SoundEvent.BufferOpened, SoundEvent.BufferClosed, SoundEvent.CommandFailed,
    ];

    private static readonly SoundEvent[] Coming =
    [
        SoundEvent.Join, SoundEvent.Part, SoundEvent.Quit, SoundEvent.Kick, SoundEvent.Nick, SoundEvent.Netsplit,
        SoundEvent.GoneAway, SoundEvent.Back, SoundEvent.OwnAway, SoundEvent.OwnBack,
    ];

    /// <summary>Those that AppleCat has. From Essentials on, each has the sounds of the one before too.</summary>
    public static ImmutableArray<SoundProfile> BuiltIn { get; } =
    [
        new(Default, "what AppleCat starts with", [.. Sounds.All.Where(s => s.IsUsuallyOn).Select(s => s.Event)]),
        new("Essentials", "connection problems, mentions and private messages", [.. Essential]),
        new("Conversations", "also messages, friends and files", [.. Essential, .. Talk]),
        new("Channels", "also your own messages, topics and modes", [.. Essential, .. Talk, .. InChannels]),
        new("Comings and goings", "also joins, parts, quits and away", [.. Essential, .. Talk, .. InChannels, .. Coming]),
        new("Everything", "", [.. Sounds.All.Select(s => s.Event)]),
    ];

    /// <summary>All there are to choose from. Custom is among them once the user has changed something.</summary>
    public static ImmutableArray<SoundProfile> List(ISoundChoice choice)
    {
        ArgumentNullException.ThrowIfNull(choice);
        var own = choice.OwnSoundProfiles.OrderBy(p => p.Key, StringComparer.CurrentCultureIgnoreCase).Select(p => new SoundProfile(p.Key, "", [.. p.Value], IsOwn: true));
        var custom = choice.SoundSwitches.Count > 0 && !(choice.SoundProfile.Length == 0 && Same(CustomSet(choice)) is not null);
        return [.. BuiltIn, .. own, .. custom ? new SoundProfile[] { new(Custom, "your own changes", CustomSet(choice)) } : []];
    }

    /// <summary>The profile in use.</summary>
    public static SoundProfile Current(ISoundChoice choice)
    {
        ArgumentNullException.ThrowIfNull(choice);
        return Find(choice, choice.SoundProfile) ?? Same(CustomSet(choice)) ?? new SoundProfile(Custom, "your own changes", CustomSet(choice));
    }

    public static SoundProfile? Find(ISoundChoice choice, string name) =>
        List(choice).FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    public static bool IsOn(ISoundChoice choice, SoundEvent sound)
    {
        ArgumentNullException.ThrowIfNull(choice);

        // Asked for each sound, so without making a list first.
        var name = choice.SoundProfile;
        if (name.Length > 0 && name != Custom)
        {
            if (BuiltIn.FirstOrDefault(p => p.Name == name) is { } known)
            {
                return known.On.Contains(sound);
            }

            if (choice.OwnSoundProfiles.TryGetValue(name, out var own))
            {
                return own.Contains(sound);
            }
        }

        return choice.SoundSwitches.TryGetValue(sound, out var isOn) ? isOn : Sounds.Of(sound).IsUsuallyOn;
    }

    /// <summary>Uses a profile, and gives it, or null when there is none of that name.</summary>
    public static SoundProfile? Use(ISoundChoice choice, string name)
    {
        var found = Find(choice, name);
        if (found is not null)
        {
            choice.SoundProfile = found.Name;
        }

        return found;
    }

    /// <summary>Turns one sound on or off in the profile in use.</summary>
    public static void Turn(ISoundChoice choice, SoundEvent sound, bool isOn)
    {
        var on = Current(choice).On;
        Set(choice, isOn ? on.Add(sound) : on.Remove(sound));
    }

    public static void TurnAll(ISoundChoice choice, bool isOn) => Set(choice, isOn ? [.. Sounds.All.Select(s => s.Event)] : []);

    /// <summary>Keeps the sounds that are on now as a profile of that name, and uses it.</summary>
    public static void Save(ISoundChoice choice, string name)
    {
        var on = Current(choice).On;
        var known = Find(choice, name);
        name = known is { IsOwn: true } ? known.Name : name;
        choice.OwnSoundProfiles[name] = [.. on.Order()];
        choice.SoundProfile = name;
    }

    /// <summary>Renames or removes one of the user's own.</summary>
    public static void Rename(ISoundChoice choice, string name, string? to)
    {
        ArgumentNullException.ThrowIfNull(choice);
        if (!choice.OwnSoundProfiles.Remove(name, out var on))
        {
            return;
        }

        if (to is not null)
        {
            choice.OwnSoundProfiles[to] = on;
        }

        if (choice.SoundProfile == name)
        {
            choice.SoundProfile = to ?? Default;
        }
    }

    /// <summary>What is wrong with a name for one of the user's own, or null. <paramref name="now"/> is the name it has.</summary>
    public static string? WhyNot(ISoundChoice choice, string name, string? now = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        name = name.Trim();
        return name.Length is 0 or > LongestName ? $"Type a name of up to {LongestName} characters"
            : name.Equals(Custom, StringComparison.OrdinalIgnoreCase) || BuiltIn.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ? $"{name} is one of AppleCat's profiles"
            : now is not null && !name.Equals(now, StringComparison.OrdinalIgnoreCase) && Find(choice, name) is not null ? $"There is a profile {name} already" : null;
    }

    private static void Set(ISoundChoice choice, ImmutableHashSet<SoundEvent> on)
    {
        var now = Current(choice);
        if (now.IsOwn)
        {
            choice.OwnSoundProfiles[now.Name] = [.. on.Order()];
            return;
        }

        if (Same(on) is { } known)
        {
            choice.SoundProfile = known.Name;
            return;
        }

        var switches = new Dictionary<SoundEvent, bool>();
        foreach (var sound in Sounds.All)
        {
            Sounds.Switch(switches, sound.Event, on.Contains(sound.Event));
        }

        (choice.SoundSwitches, choice.SoundProfile) = (switches, Custom);
    }

    private static ImmutableHashSet<SoundEvent> CustomSet(ISoundChoice choice) =>
        [.. Sounds.All.Where(s => choice.SoundSwitches.TryGetValue(s.Event, out var isOn) ? isOn : s.IsUsuallyOn).Select(s => s.Event)];

    private static SoundProfile? Same(ImmutableHashSet<SoundEvent> on) => BuiltIn.FirstOrDefault(p => p.On.SetEquals(on));
}
