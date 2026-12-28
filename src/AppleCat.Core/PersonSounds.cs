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
using AppleCat.Irc.Protocol;

namespace AppleCat.Core;

/// <summary>Where someone's own sound is heard.</summary>
public enum PersonPlace
{
    Anywhere,
    Private,
    Channels,
}

/// <summary>A sound of their own for the messages of someone.</summary>
public sealed record PersonSound
{
    /// <summary>A nick, or a mask with * in it, such as *!*@example.org.</summary>
    public string Who { get; init; } = "";

    /// <summary>One of AppleCat's sounds by its short name, one that the user imported, or a file.</summary>
    public string Sound { get; init; } = "";

    public PersonPlace Place { get; init; }

    /// <summary>The only channels, with commas between them, or empty for all.</summary>
    public string Channels { get; init; } = "";

    /// <summary>The only network, or empty for all.</summary>
    public string Network { get; init; } = "";

    /// <summary>It is kept, and doesn't play.</summary>
    public bool IsPaused { get; init; }

    /// <summary>About the same person in the same places, so one of the two is enough.</summary>
    public bool IsAbout(PersonSound other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Same(Who, other.Who) && Place == other.Place && Same(Channels, other.Channels) && Same(Network, other.Network);
    }

    internal bool Has(OwnSound sound) => Same(Sound, sound.Name);

    internal bool Fits(IrcSource who, Conversation where, bool isPrivate)
    {
        var mapping = where.Network.Rules.CaseMapping;
        return !IsPaused && (Network.Length == 0 || Same(Network, where.Network.Title))
            && Place switch { PersonPlace.Private => isPrivate, PersonPlace.Channels => !isPrivate && (Channels.Length == 0 || PersonSounds.Split(Channels).Any(c => IrcMask.IsMatch(c, where.Name, mapping))), _ => true }
            && IrcMask.IsMatch(Who, Who.AsSpan().ContainsAny('!', '@') ? $"{who.Name}!{who.User ?? "*"}@{who.Host ?? "*"}" : who.Name, mapping);
    }

    /// <summary>How closely it says what it is for. The closest one counts when several fit.</summary>
    internal int Closeness => (Who.Contains('*', StringComparison.Ordinal) || Who.Contains('?', StringComparison.Ordinal) ? 0 : 8) + (Network.Length > 0 ? 4 : 0) + (Channels.Length > 0 ? 2 : 0) + (Place != PersonPlace.Anywhere ? 1 : 0);

    /// <summary>Such as "ann: Private message sound, only in #cats on Libera".</summary>
    public override string ToString() => $"{Who}: {PersonSounds.NameOf(Sound)}{Places}{(IsPaused ? ", paused" : "")}";

    private string Places
    {
        get
        {
            var place = Place switch { PersonPlace.Private => " in private messages", PersonPlace.Channels => Channels.Length > 0 ? " in " + Phrases.Join(PersonSounds.Split(Channels)) : " in channels", _ => "" };
            return place.Length + Network.Length == 0 ? "" : $", only{place}{(Network.Length > 0 ? " on " + Network : "")}";
        }
    }

    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Sounds for messages of certain people, so that they can be told by ear.</summary>
public static partial class PersonSounds
{
    /// <summary>A network got another name, which its sounds go by.</summary>
    internal static void Renamed(Preferences preferences, string before, string now) =>
        preferences.SoundsOfPeople = [.. preferences.SoundsOfPeople.Select(p => p.Network.Equals(before, StringComparison.OrdinalIgnoreCase) ? p with { Network = now } : p)];

    internal static string[] Split(string channels) => channels.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries);

    /// <summary>One of AppleCat's sounds by its name or that of its file, such as "private", or null.</summary>
    internal static SoundEvent? Named(string sound) =>
        Sounds.All.Where(s => s.File.Equals(sound, StringComparison.OrdinalIgnoreCase) || s.Name.Equals(sound, StringComparison.OrdinalIgnoreCase)).Select(s => (SoundEvent?)s.Event).FirstOrDefault();

    /// <summary>What to call it, so that nobody takes the sound called private for a place.</summary>
    public static string NameOf(string sound)
    {
        ArgumentNullException.ThrowIfNull(sound);
        return Named(sound) is { } known ? Sounds.Of(known).Name + " sound" : sound.AsSpan().ContainsAny('/', '\\') ? Path.GetFileName(sound) : sound;
    }

    /// <summary>The file of a sound that isn't one of AppleCat's, or null when there is none.</summary>
    public static string? FileOf(string dataFolder, string sound) =>
        OwnSounds.Find(dataFolder, sound)?.Path ?? (Path.IsPathFullyQualified(sound) && File.Exists(sound) ? sound : null);

    /// <summary>Why it can't be used, or null.</summary>
    public static string? WhyNot(string dataFolder, string sound) => Named(sound) is not null || FileOf(dataFolder, sound) is not null ? null
        : $"There is no sound or file called {sound}. /own_sounds lists yours";

    /// <summary>The one that counts for a message, or null when they have the usual sounds there.</summary>
    internal static PersonSound? For(IEnumerable<PersonSound> all, IrcSource who, Conversation where, bool isPrivate) =>
        all.Where(p => p.Fits(who, where, isPrivate)).MaxBy(p => p.Closeness);

    /// <summary>Such as "ann = private -in #cats -network Libera", as commands and settings take it.</summary>
    public static string Write(IEnumerable<PersonSound> all, string between) => string.Join(between, all.Select(p => $"{p.Who} = {p.Sound}{OptionsOf(p)}"));

    private static string OptionsOf(PersonSound p) =>
        (p.Place == PersonPlace.Private ? " -private" : p.Channels.Length > 0 ? " -in " + p.Channels : p.Place == PersonPlace.Channels ? " -channels" : "")
        + (p.Network.Length == 0 ? "" : p.Network.Contains(' ', StringComparison.Ordinal) ? $" -network \"{p.Network}\"" : " -network " + p.Network)
        + (p.IsPaused ? " -paused" : "");

    /// <summary>Takes the options off the end of a sound, whose path can have spaces. Gives what is wrong, or null.</summary>
    internal static string? ReadOptions(string text, string who, out PersonSound its)
    {
        its = new() { Who = who };
        while (Option().Match(text) is { Success: true } found)
        {
            text = text[..found.Index];
            var value = found.Groups["value"].Value.Trim('"');
            switch (found.Groups["name"].Value.ToUpperInvariant())
            {
                case "PAUSED":
                    its = its with { IsPaused = true };
                    break;
                case "NETWORK":
                    its = its with { Network = value };
                    break;
                case var _ when its.Place != PersonPlace.Anywhere:
                    return "Only one of -private, -channels and -in can be given";
                case "PRIVATE":
                    its = its with { Place = PersonPlace.Private };
                    break;
                default:
                    its = its with { Place = PersonPlace.Channels, Channels = string.Join(',', Split(value)) };
                    break;
            }
        }

        its = its with { Sound = text.Trim().Trim('"') };
        return null;
    }

    /// <summary>Reads what <see cref="Write"/> gives, or says what is wrong with it.</summary>
    public static string? Read(string text, out List<PersonSound> sounds)
    {
        ArgumentNullException.ThrowIfNull(text);
        sounds = [];
        foreach (var part in text.Split([';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part.Split('=', 2, StringSplitOptions.TrimEntries) is not [{ Length: > 0 } who, { Length: > 0 } sound] || who.Any(char.IsWhiteSpace))
            {
                return $"{part} isn't a nick, a = and a sound";
            }

            if (ReadOptions(sound, who, out var its) is { } wrong)
            {
                return wrong;
            }

            if (its.Sound.Length == 0)
            {
                return $"{who} needs a sound";
            }

            Set(sounds, its);
        }

        return null;
    }

    /// <summary>Adds one, in place of one about the same person in the same places.</summary>
    public static void Set(IList<PersonSound> all, PersonSound its)
    {
        ArgumentNullException.ThrowIfNull(all);
        for (var i = 0; i < all.Count; i++)
        {
            if (all[i].IsAbout(its))
            {
                all[i] = its;
                return;
            }
        }

        all.Add(its);
    }

    [GeneratedRegex("""(?:^|\s)-(?:(?<name>private|channels|paused)|(?<name>in|network)\s+(?<value>"[^"]*"|[^\s"]+))\s*$""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Option();
}
