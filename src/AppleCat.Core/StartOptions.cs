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

using System.Text.Json;
using System.Text.Json.Serialization;

namespace AppleCat.Core;

/// <summary>What the options say that every AppleCat can be started with.</summary>
public sealed record StartOptions
{
    /// <summary>Where the data is, or null for the usual place.</summary>
    [JsonIgnore]
    public string? Folder { get; init; }

    /// <summary>The data is in a new folder, which is deleted when AppleCat closes.</summary>
    [JsonIgnore]
    public bool IsTemporary { get; init; }

    /// <summary>A network by its name, or the address of a server, to connect to.</summary>
    public string? Connect { get; init; }

    /// <summary>A channel to join there.</summary>
    public string? Channel { get; init; }

    /// <summary>The nick for this time.</summary>
    public string? Nick { get; init; }

    /// <summary>Commands to run once that is done.</summary>
    public IReadOnlyList<string> Commands { get; init; } = [];

    /// <summary>No network is connected to by itself.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool StaysOffline { get; init; }

    /// <summary>Scripts and plugins aren't loaded by themselves.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool LeavesExtensions { get; init; }

    /// <summary>It starts without coming to the front.</summary>
    [JsonIgnore]
    public bool IsQuiet { get; init; }

    /// <summary>The one that is running closes.</summary>
    [JsonIgnore]
    public bool Quits { get; init; }

    [JsonIgnore]
    public bool AsksForHelp { get; init; }

    [JsonIgnore]
    public bool AsksForVersion { get; init; }

    /// <summary>Links and packages to open, as they were given.</summary>
    [JsonIgnore]
    public IReadOnlyList<string> Items { get; init; } = [];

    /// <summary>The options that only this program has.</summary>
    [JsonIgnore]
    public IReadOnlyList<string> Own { get; init; } = [];

    /// <summary>Whether there is something that an AppleCat that is running can do as well, or has to say that it can't.</summary>
    [JsonIgnore]
    public bool HasWishes => Connect is not null || Channel is not null || Nick is not null || Commands.Count > 0 || StaysOffline || LeavesExtensions;

    /// <summary>The lines about these options for --help. The names are up to 18 characters wide.</summary>
    public const string Usage = """
          -c, --connect NETWORK
                         connects to a network by its name, or to an address such
                         as irc.example.org:6697
          --join CHANNEL
                         joins a channel there. The # can be left out
          -n, --nick NICK
                         uses this nick, for this time only
          --command COMMAND
                         runs a command after that, such as "/away lunch". You can
                         give this more than once
          --no-connect   doesn't connect to any network by itself
          --no-scripts   doesn't load scripts and plugins
          --temp         starts with new settings and no history, and deletes them
                         when it closes
        """;

    private const string Mark = "--start ";

    /// <summary>Reads what a program was started with. A link comes from others, so nothing after one is an option, not even after one that is wrong.</summary>
    /// <param name="args">What it was given.</param>
    /// <param name="itemOf">Reads a link or package, and gives null for anything else.</param>
    /// <param name="own">The options without a value that only this program has.</param>
    /// <exception cref="FormatException">Something is wrong, and the message says what.</exception>
    public static StartOptions Read(IReadOnlyList<string> args, Func<string, string?> itemOf, params string[] own)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(itemOf);
        ArgumentNullException.ThrowIfNull(own);
        var read = new StartOptions();
        List<string> commands = [];
        List<string> items = [];
        List<string> others = [];
        HashSet<string> given = [];
        var hasEnded = false;
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (hasEnded || !arg.StartsWith('-'))
            {
                if (itemOf(arg) is { } item)
                {
                    items.Add(item);
                }
                else if (!hasEnded && arg.Length > 0 && arg.AsSpan().IndexOfAny(":/\\\"") < 0)
                {
                    throw new FormatException($"AppleCat doesn't know {arg}. Use --help for the list of options.");
                }

                hasEnded = true;
                continue;
            }

            if (own.Contains(arg))
            {
                others.Add(arg);
                continue;
            }

            var equals = arg.StartsWith("--", StringComparison.Ordinal) ? arg.IndexOf('=', StringComparison.Ordinal) : -1;
            var name = (equals < 0 ? arg : arg[..equals]) switch
            {
                "-c" => "--connect",
                "-n" => "--nick",
                "-h" or "-?" => "--help",
                "-v" => "--version",
                "--background" => "--quiet",
                var other => other,
            };
            switch (name)
            {
                case "--data":
                    read = read with { Folder = Path.GetFullPath(Value("a folder")) };
                    break;
                case "--connect":
                    read = read with { Connect = Value("the name of a network or an address") };
                    break;
                case "--join":
                    var channel = Value("a channel");
                    if (channel.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c == ','))
                    {
                        throw new FormatException("Give one channel after --join, such as cats or \"#cats\".");
                    }

                    read = read with { Channel = channel };
                    break;
                case "--nick":
                    var nick = Value("a nick");
                    if (Nicks.WhyDoubtful(nick).Problem is not null)
                    {
                        throw new FormatException("A nick is one word that starts with a letter, such as ann or ann_away.");
                    }

                    read = read with { Nick = nick };
                    break;
                case "--command":
                    var command = Value("a command", isRepeated: true);
                    commands.Add(command[0] == '/' ? command : "/" + command);
                    break;
                case "--no-connect":
                    read = Flag(read with { StaysOffline = true });
                    break;
                case "--no-scripts":
                    read = Flag(read with { LeavesExtensions = true });
                    break;
                case "--temp":
                    read = Flag(read with { IsTemporary = true });
                    break;
                case "--quiet":
                    read = Flag(read with { IsQuiet = true });
                    break;
                case "--quit":
                    read = Flag(read with { Quits = true });
                    break;
                case "--help":
                    return Flag(new StartOptions { AsksForHelp = true });
                case "--version":
                    return Flag(new StartOptions { AsksForVersion = true });
                default:
                    throw new FormatException($"AppleCat doesn't know {arg}. Use --help for the list of options.");
            }

            StartOptions Flag(StartOptions then) =>
                equals < 0 ? then : throw new FormatException($"{name} takes nothing after it.");

            string Value(string what, bool isRepeated = false)
            {
                if (!given.Add(name) && !isRepeated)
                {
                    throw new FormatException($"Give {name} only once.");
                }

                // An option in its place means that it was forgotten.
                var value = equals >= 0 ? arg[(equals + 1)..] : i + 1 < args.Count && !args[i + 1].StartsWith('-') ? args[++i] : "";
                value = value.Trim();
                return value.Length > 0 && !value.Any(char.IsControl) ? value : throw new FormatException($"Give {what} after {name}.");
            }
        }

        if (read.IsTemporary && read.Folder is { } folder && !TemporaryData.IsOne(folder))
        {
            throw new FormatException("Give --data or --temp, and not both.");
        }

        return read with { Commands = commands, Items = items, Own = others };
    }

    /// <summary>What is asked of an AppleCat that is running, as one line to send to it. No link looks like that.</summary>
    public string ToText() => Mark + JsonSerializer.Serialize(this, StartOptionsJson.Default.StartOptions);

    /// <summary>Reads that line again, or gives null for anything else.</summary>
    public static StartOptions? FromText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!text.StartsWith(Mark, StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize(text[Mark.Length..], StartOptionsJson.Default.StartOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

[JsonSerializable(typeof(StartOptions))]
internal sealed partial class StartOptionsJson : JsonSerializerContext;

/// <summary>Data folders for one time.</summary>
public static class TemporaryData
{
    private const string Start = "applecat-temp-";

    /// <summary>Makes a new, empty one that only the user can look into.</summary>
    public static string Make() => Directory.CreateTempSubdirectory(Start).FullName;

    /// <summary>Whether a folder is one of these, so that nothing else is ever deleted.</summary>
    public static bool IsOne(string folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        if (folder.Length == 0)
        {
            return false;
        }

        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        return Path.GetFileName(folder).StartsWith(Start, StringComparison.Ordinal)
            && string.Equals(Path.GetDirectoryName(folder), Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Deletes one with everything in it. Nothing may use it any more.</summary>
    /// <returns>What went wrong, or null.</returns>
    public static Exception? Delete(string folder)
    {
        if (!IsOne(folder))
        {
            throw new ArgumentException("That isn't a folder for one time.", nameof(folder));
        }

        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }

            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return e;
        }
    }
}
