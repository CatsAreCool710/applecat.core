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
using AppleCat.Irc.Net;
using AppleCat.Irc.Session;

namespace AppleCat.Core;

/// <summary>The commands for the list of networks, their servers and channels.</summary>
public static partial class Commands
{
    private static readonly ImmutableDictionary<string, bool> ChannelOptions = new Dictionary<string, bool>
    {
        ["auto"] = false,
        ["noauto"] = false,
        ["bots"] = true,
        ["botcmd"] = true,
        ["network"] = true,
    }.ToImmutableDictionary();

    private static IEnumerable<Command> NetworkCommands() =>
    [
        new("network", "[list [NAME], add [OPTIONS] NAME [ADDRESS [PORT]], modify [OPTIONS] NAME, remove [-history] [-yes] NAME, connect NAME, disconnect NAME, next, previous, move up or down, register [-email ADDRESS] [-password PASSWORD] [ACCOUNT], verify CODE, or set [-network NAME] [-add or -remove] [NAME] [VALUE]]",
            "Lists, adds, changes or removes your networks. Its set changes the one that is open", Network),
        new("server", "[OPTIONS] ADDRESS [PORT] [PASSWORD], or [list, add, modify or remove] [-network NAME] [-first] [OPTIONS] ADDRESS [PORT] [PASSWORD]",
            "Connects to a server, and adds it to your networks when it isn't there. Also lists and changes the servers of your networks", Server),
        new("channel", "[list, add or modify [-auto or -noauto] [-bots NICKS] [-botcmd COMMAND] CHANNEL [NETWORK] [KEY], or remove CHANNEL [NETWORK]]",
            "Lists, adds, changes or removes the channels that your networks know, and what to do after joining one", Channels),
    ];

    private static ChatNetwork? NamedNetwork(ChatApp app, string name) => app.Networks.FirstOrDefault(n => n.Title.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The name of a network that something is about, with -network before it or without.</summary>
    private static string NetworkName(string text)
    {
        text = text.Trim();
        return (text.StartsWith("-network ", StringComparison.OrdinalIgnoreCase) ? text[9..] : text).Trim().Trim('"');
    }

    /// <summary>The network whose name comes first, which can have spaces, and what is after it.</summary>
    private static (ChatNetwork Network, List<string> After)? NetworkIn(ChatApp app, List<string> words)
    {
        for (var count = words.Count; count > 0; count--)
        {
            if (NamedNetwork(app, string.Join(' ', words.Take(count))) is { } network)
            {
                return (network, words[count..]);
            }
        }

        return null;
    }

    /// <summary>Whether a password is among what was typed after /network, /server or /channel.</summary>
    private static bool HasNetworkSecret(string command, string typed)
    {
        var (first, rest) = CommandCall.Split(typed);
        var verb = first.ToLowerInvariant();
        switch (command.ToUpperInvariant())
        {
            case "NETWORK":
                return (verb is "add" or "modify" && NetworkDraft.HasSecret(rest, isServer: false)) || (verb == "register" && HasRegisterSecret(rest));
            case "SERVER" when !Verbs.Of(command).Contains(verb) && IsPlace(verb):
                return HasNetworkSecret("network", typed);
            case "SERVER":
                return verb is "add" or "modify" or "connect" ? NetworkDraft.HasSecret(rest, isServer: true)
                    : !Verbs.Of(command).Contains(verb) && NetworkDraft.HasSecret(typed, isServer: true);
            default:
                // The last word can be a key, or a part of the network's name.
                var read = CommandOptions.Read(rest, ChannelOptions);
                return verb is "add" or "modify" && (read.Words.Count > (read.Has("network") ? 1 : 2) || (read.Has("botcmd") && NetworkDraft.ReadCommands(read["botcmd"]).Any(HasSecret)));
        }

        static bool IsPlace(string word) => Verbs.Of("network").Contains(word);
    }

    /// <summary>/connect takes what /server does. The words of a network's name are no password.</summary>
    private static bool HasConnectSecret(string typed) => HasNetworkSecret("server", "connect " + typed)
        && (typed.Contains('.', StringComparison.Ordinal) || typed.Contains(':', StringComparison.Ordinal)
            || CommandCall.Split(CommandCall.Split(typed).After).First.TrimStart('+') is { Length: > 0 } port && port.All(char.IsAsciiDigit));

    private static async Task<bool> Network(CommandCall c)
    {
        var app = c.App;
        var (what, rest) = CommandCall.Split(c.Rest);
        var name = NetworkName(rest);
        ChatNetwork? Named() => NamedNetwork(app, name)
            ?? (name.Length > 0 && app.Networks.Where(n => n.Title.StartsWith(name, StringComparison.OrdinalIgnoreCase)).ToList() is [var only] ? only : null);
        switch (what.ToUpperInvariant())
        {
            case "LIST" when name.Length > 0:
                return Named() is { } listed ? await ListNetwork(c, listed) : await Problem(c, $"There is no network {name}");
            case "" or "LIST":
                var all = app.ListedNetworks;
                foreach (var network in all)
                {
                    var servers = network.Config.Servers;
                    Show(c, $"{network.Title}: {Wording.State(network.State).ToLowerInvariant()}, {(servers.IsEmpty ? "no server yet" : servers[0].Describe(network.Config.UseTls))}{(servers.Length > 1 ? $", and {Wording.Count(servers.Length - 1, "other server", "other servers")}" : "")}");
                }

                return await Answer(c, all.Count == 0 ? "No networks" : Listed(c, Wording.Count(all.Count, "network", "networks")));
            case "ADD" or "MODIFY":
                return rest.Length == 0 ? await Usage(c, "network") : await Draft(c, NetworkDraft.Read(app, rest, isServer: false, isChange: what.Equals("modify", StringComparison.OrdinalIgnoreCase)));
            case "REMOVE":
                return await RemoveNetwork(c, rest);
            case "REGISTER":
                return await Register(c, rest);
            case "VERIFY":
                return await Verify(c, rest);
            case "MOVE":
                var (place, title) = CommandCall.Split(rest);
                var moved = title.Length == 0 ? c.Network : NamedNetwork(app, title.Trim('"'));
                int? by = place.ToUpperInvariant() switch { "UP" => -1, "DOWN" => 1, "FIRST" => -app.Networks.Count, "LAST" => app.Networks.Count, _ => null };
                return by is null ? await Usage(c, "network")
                    : moved is null ? await Problem(c, $"There is no network {title}")
                    : !app.MoveListedNetwork(moved, by.Value) ? await Problem(c, $"{moved.Title} is {(by < 0 ? "first" : "last")} already")
                    : await Answer(c, $"{moved.Title} is number {app.ListedNetworks.ToList().IndexOf(moved) + 1} of {app.ListedNetworks.Count}");
            case "NEXT" or "PREVIOUS" or "PREV":
                if (app.NeighborNetwork(what.Equals("next", StringComparison.OrdinalIgnoreCase) ? 1 : -1) is not { } neighbor)
                {
                    return await Problem(c, "There is no other network open");
                }

                app.Current = neighbor;
                return neighbor.Kind == ConversationKind.Server || await Answer(c, neighbor.Network.SpokenName);
            case "CONNECT" or "DISCONNECT" when name.Length == 0:
                return await Usage(c, "network");
            case "CONNECT" when Named() is { } network:
                app.Current = network.Server;
                await network.ConnectAsync();
                return true;
            case "DISCONNECT" when Named() is { } network:
                if (network.State == Irc.Net.ConnectionState.Disconnected)
                {
                    return await Problem(c, $"{network.Title} isn't connected");
                }

                await network.DisconnectAsync();
                return true;
            case "CONNECT" or "DISCONNECT":
                return await Problem(c, $"There is no network {name}");
            case "SET":
                var target = c.Network;
                if (CommandCall.Split(rest) is { First: var option, After: var after } && option.Equals("-network", StringComparison.OrdinalIgnoreCase))
                {
                    if (CommandOptions.SplitWords(after) is not [var (wanted, _), ..] || NamedNetwork(app, wanted) is not { } other)
                    {
                        return await Problem(c, "Type the network's name after -network, in quotes when it has spaces");
                    }

                    target = other;
                    rest = after.TrimStart()[(after.TrimStart()[0] == '"' ? wanted.Length + 2 : wanted.Length)..].Trim();
                }

                var changed = target.Config.Copy();
                changed.Usual = app.Preferences;
                return await SetOption(c.With(rest), Options.Network, changed, new NetworkConfig { Usual = app.Preferences }, () => TakeNetwork(target, changed));
            default:
                return await Usage(c, "network");
        }
    }

    /// <summary>Takes over a changed setting of a network, as the window does. Gives what is wrong, or what to say after it.</summary>
    private static (string? Wrong, string Note) TakeNetwork(ChatNetwork network, NetworkConfig changed)
    {
        // Only what this made wrong: one that was half done before can be finished one setting after the other.
        var hasPassword = network.App.Secrets.Find(Secrets.Account(changed.Id)) is { Length: > 0 };
        if (NetworkEdits.WhyNot(changed, hasPassword, network.App.DataFolder) is { } problem
            && NetworkEdits.WhyNot(network.Config, hasPassword, network.App.DataFolder)?.Field != problem.Field)
        {
            return (problem.Text, "");
        }

        return (null, NetworkEdits.Change(network, changed, ImmutableDictionary<string, string>.Empty, changed.AcceptedCertificates)
            ? ". It counts from the next connection on. /reconnect connects again" : "");
    }

    private static readonly ImmutableDictionary<string, bool> RemoveOptions = new Dictionary<string, bool> { ["history"] = false, ["yes"] = false }.ToImmutableDictionary();

    /// <summary>What was said there stays, unless that is to go too. It can't be undone, so the word for it is asked for.</summary>
    private static async Task<bool> RemoveNetwork(CommandCall c, string text)
    {
        var app = c.App;
        var typed = CommandOptions.Read(text, RemoveOptions);
        var name = string.Join(' ', typed.Words);
        if (typed.Problem is { } wrong)
        {
            return await Problem(c, wrong);
        }

        if (name.Length == 0)
        {
            return await Usage(c, "network");
        }

        if (NamedNetwork(app, name) is not { } unwanted)
        {
            return await Problem(c, $"There is no network {name}. To remove one, type its whole name");
        }

        var saved = (await app.History.ReadListAsync()).Where(s => s.NetworkId == unwanted.Config.Id).ToList();
        var forgets = typed.Has("history");
        if (forgets && saved.Count > 0 && !typed.Has("yes"))
        {
            return await Answer(c, $"{unwanted.Title} has {Wording.Count(saved.Sum(s => s.Count), "line", "lines")} from {Wording.Count(saved.Count, "conversation", "conversations")} in the history. "
                + $"To remove it and delete them for good, type /network remove -history -yes {CommandOptions.Quoted(unwanted.Title)}");
        }

        var problem = await app.RemoveNetworkAsync(unwanted, forgets);
        if (c.Conversation.Network == unwanted && (app.Current ?? app.Networks.FirstOrDefault()?.Server) is { } here)
        {
            c = new CommandCall(app, here, c.Rest);
        }

        if (problem is not null)
        {
            return await Problem(c, problem);
        }

        return await Answer(c, $"Removed {unwanted.Title}{(saved.Count == 0 ? "" : forgets ? " and its history" : ". Its history stays")}");
    }

    /// <summary>What is set for one network, and its servers and channels.</summary>
    private static Task<bool> ListNetwork(CommandCall c, ChatNetwork network)
    {
        var config = network.Config;
        Show(c, $"{network.Title}: {Wording.State(network.State).ToLowerInvariant()}{(config.ConnectAtStart ? ", connects when AppleCat starts" : "")}");
        ListServers(c, network);
        Show(c, $"Nick: {config.Nick}{(config.OtherNicks.Count > 0 ? $", or {string.Join(", ", config.OtherNicks)}" : "")}");
        if (config.Login != LoginKind.None)
        {
            Show(c, $"Login: {(config.Account.Length > 0 ? config.Account : config.Nick)}, {config.Login switch { LoginKind.Password => "with a password", LoginKind.NickServ => "through NickServ", LoginKind.Key => "with a key", _ => "with a certificate" }}");
        }

        if (config.Bouncer != BouncerKind.None)
        {
            Show(c, $"Bouncer: {network.BouncerName}, user {config.BouncerUser}{(config.BouncerNetwork.Length > 0 ? $", network {config.BouncerNetwork}" : "")}{(config.Device.Length > 0 ? $", device {config.Device}" : "")}");
        }

        if (config.Color.Length > 0)
        {
            Show(c, $"Color: {config.Color}");
        }

        if (config.ProxyUse == ProxyUse.On)
        {
            Show(c, $"Proxy: {Options.NameOf(config.ProxyKind)}, {config.ProxyHost} {config.ProxyPort.ToString(CultureInfo.InvariantCulture)}{(config.ProxyUser.Length > 0 ? $", user {config.ProxyUser}" : "")}");
        }

        foreach (var command in config.CommandsOnConnect)
        {
            Show(c, $"After connecting: {command}", isSecret: HasSecret(command));
        }

        ListChannels(c, network);
        return Answer(c, Listed(c, network.Title));
    }

    /// <summary>Adds or changes what was typed.</summary>
    private static Task<bool> Draft(CommandCall c, NetworkDraft draft)
    {
        if (draft.Problem is { } problem)
        {
            return Problem(c, problem);
        }

        var done = draft.Apply();
        return done.Network is null ? Problem(c, done.Text) : Answer(c, done.Text);
    }

    private static async Task<bool> Server(CommandCall c)
    {
        var (what, rest) = CommandCall.Split(c.Rest);
        switch (what.ToUpperInvariant())
        {
            case "" or "LIST":
                var name = NetworkName(rest);
                if (name.Length > 0 && NamedNetwork(c.App, name) is null)
                {
                    return await Problem(c, $"There is no network {name}");
                }

                var networks = c.App.Networks.Where(n => name.Length == 0 || n.Title.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
                networks.ForEach(n => ListServers(c, n));
                return await Answer(c, Listed(c, Wording.Count(networks.Sum(n => n.Config.Servers.Length), "server", "servers")));
            case "ADD" or "MODIFY":
                if (rest.Length == 0)
                {
                    return await Usage(c, "server");
                }

                var draft = NetworkDraft.Read(c.App, rest, isServer: true, isChange: what.Equals("modify", StringComparison.OrdinalIgnoreCase));
                return draft is { Problem: null, At: not null, ChangesKnown: false } && what.Equals("add", StringComparison.OrdinalIgnoreCase)
                    ? await Problem(c, $"There is a server {draft.Server?.Host} in {draft.Network?.Title} already. /server modify changes it")
                    : await Draft(c, draft);
            case "REMOVE":
                return await RemoveServer(c, rest);
            case "CONNECT":
                return rest.Length == 0 ? await Usage(c, "server") : await GoTo(c, rest);
            case "DISCONNECT":
                return await Network(c);
            default:
                // The other words of /network, such as next.
                return Verbs.Of("network").Contains(what, StringComparer.OrdinalIgnoreCase) || what.Equals("prev", StringComparison.OrdinalIgnoreCase)
                    ? await Network(c) : await GoTo(c, c.Rest);
        }
    }

    private static void ListServers(CommandCall c, ChatNetwork network)
    {
        var config = network.Config;
        if (config.Servers.IsEmpty)
        {
            Show(c, $"{network.Title} has no server yet");
        }

        foreach (var server in config.Servers)
        {
            var hasPassword = c.App.Secrets.Find(NetworkEdits.PasswordName(config, server)) is { Length: > 0 };
            Show(c, $"{server.Describe(config.UseTls)}, {network.Title}{(hasPassword ? ", with a password" : "")}");
        }
    }

    private static async Task<bool> RemoveServer(CommandCall c, string text)
    {
        var typed = CommandOptions.Read(text, NetworkDraft.ServerOptions);
        var words = typed.Words;
        if (typed.Problem is { } wrong)
        {
            return await Problem(c, wrong);
        }

        if (words.Count == 0)
        {
            return await Usage(c, "server");
        }

        // An address, perhaps a port, and perhaps a network.
        var count = words.Count > 1 && TypedServer.ReadPort(words[1]) is not null ? 2 : 1;
        var name = typed.Has("network") ? typed["network"] : string.Join(' ', words.Skip(count));
        if (TypedServer.Read(words[..count]) is not { Server: { } server })
        {
            return await Problem(c, $"{words[0]} isn't an address");
        }

        if (name.Length > 0 && NamedNetwork(c.App, name) is null)
        {
            return await Problem(c, $"There is no network {name}");
        }

        var found = c.App.Networks.Where(n => name.Length == 0 || n.Title.Equals(name, StringComparison.OrdinalIgnoreCase))
            .SelectMany(n => n.Config.Servers.Where(s => s.IsAt(server.Host, server.Port, n.Config.UseTls)).Select(s => (Network: n, Server: s))).ToList();
        if (found.Count != 1)
        {
            return await Problem(c, found.Count > 0 ? $"Which one: {string.Join("; ", found.Select(f => $"{f.Server.Host} {f.Server.PortIn(f.Network.Config.UseTls)} {f.Network.Title}"))}?"
                : NamedNetwork(c.App, string.Join(' ', words)) is { } network ? $"{network.Title} is a network. /network remove removes it"
                : $"There is no server {string.Join(' ', words[..count])}");
        }

        var (at, removed) = found[0];
        var config = at.Config.Copy();
        config.Usual = c.App.Preferences;
        Dictionary<string, string> secrets = [];
        NetworkEdits.PlaceServers(config, [.. config.Servers.Where(s => !s.Equals(removed)).Select(s => (s, c.App.Secrets.Find(NetworkEdits.PasswordName(config, s)) ?? ""))], secrets);
        NetworkEdits.Change(at, config, secrets, config.AcceptedCertificates);
        return await Answer(c, $"Removed {removed.Host} from {at.Title}{(config.Servers.IsEmpty ? $", which has no server now. /network remove {CommandOptions.Quoted(at.Title)} removes the network too" : "")}");
    }

    /// <summary>
    /// The network that a name or an address means, for the start. One that isn't in the list yet is added,
    /// unless it can't be read: then there is none, and the problem says why.
    /// </summary>
    /// <param name="at">Which of its servers, or null when it is meant as it is set.</param>
    internal static ChatNetwork? ServerFor(ChatApp app, string text, out int? at, out string problem)
    {
        (at, problem) = (null, "");
        text = text.Trim().Trim('"');
        if (NamedNetwork(app, text) is { } named)
        {
            return named;
        }

        if (CommonNetworks.Named(text) is { } common)
        {
            // It was in the list once, and the user removed it.
            return app.AddNetwork(common);
        }

        var draft = NetworkDraft.Read(app, text, isServer: true);
        if (draft.Problem is not null || (draft.At is null && draft.Server is { Port: null } server && !TypedServer.LooksLikeOne(server.Host)))
        {
            problem = draft.Problem ?? $"There is no network {text}. For a server without a dot in its name, add its port";
            return null;
        }

        draft.JoinsForNow();
        var network = draft.Network;
        at = draft.At;
        if (at is null || draft.ChangesKnown)
        {
            var done = draft.Apply();
            if (done.Network is null)
            {
                problem = done.Text;
                return null;
            }

            network = done.Network;
            at = draft.IsFirst ? 0 : at ?? network.Config.Servers.Length - 1;
        }

        return network;
    }

    /// <summary>Goes to a server right away. One that is known by its name or address is connected to as it is set.</summary>
    private static async Task<bool> GoTo(CommandCall c, string text)
    {
        var app = c.App;
        if (NamedNetwork(app, text.Trim().Trim('"')) is { } named)
        {
            app.Current = named.Server;
            if (!named.IsConnected)
            {
                await named.ConnectAsync();
            }

            return true;
        }

        var draft = NetworkDraft.Read(app, text, isServer: true);
        if (draft.Problem is not null)
        {
            return await Draft(c, draft);
        }

        draft.JoinsForNow();
        var network = draft.Network;
        var at = draft.At;
        if (at is null && draft.Server is { Port: null } server && !TypedServer.LooksLikeOne(server.Host))
        {
            return await Problem(c, $"There is no network {server.Host}. For a server without a dot in its name, add its port");
        }

        if (at is null || draft.ChangesKnown)
        {
            var done = draft.Apply();
            if (done.Network is null)
            {
                return await Problem(c, done.Text);
            }

            app.Announcer.Answer(network is null ? $"Added {done.Network.Title} to your networks" : at is null ? done.Text : $"{done.Network.Title} has this from now on");
            network = done.Network;
            at = draft.IsFirst ? 0 : at ?? network.Config.Servers.Length - 1;
        }

        app.Current = network!.Server;
        if (!network.IsConnected || draft.ChangesKnown || network.ServerIndex != at)
        {
            await network.ConnectAsync(at);
        }

        return true;
    }

    private static async Task<bool> Channels(CommandCall c)
    {
        var (what, rest) = CommandCall.Split(c.Rest);
        what = what.ToLowerInvariant();
        if (what is "" or "list")
        {
            var name = NetworkName(rest);
            if (name.Length > 0 && NamedNetwork(c.App, name) is null)
            {
                return await Problem(c, $"There is no network {name}");
            }

            var networks = c.App.Networks.Where(n => name.Length == 0 || n.Title.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
            networks.ForEach(n => ListChannels(c, n));
            var count = networks.Sum(n => n.Config.Channels.Count(k => k.Keeping != ChannelKeeping.ForNow));
            return await Answer(c, count == 0 ? "No channels" : Listed(c, Wording.Count(count, "channel", "channels")));
        }

        var typed = CommandOptions.Read(rest, ChannelOptions, ("auto", "noauto"));
        if (typed.Problem is { } problem)
        {
            return await Problem(c, problem);
        }

        if (what is not ("add" or "modify" or "remove") || typed.Words.Count == 0)
        {
            return await Usage(c, "channel");
        }

        var words = typed.Words;
        var (channel, after) = (words[0], words[1..]);
        var network = c.Network;
        if (typed.Has("network"))
        {
            if (NamedNetwork(c.App, typed["network"]) is not { } wanted)
            {
                return await Problem(c, $"There is no network {typed["network"]}");
            }

            network = wanted;
        }
        else if (after.Count > 0)
        {
            if (NetworkIn(c.App, after) is not { } found)
            {
                return await Problem(c, $"There is no network {after[0]}. The network comes after the channel, and then its key");
            }

            (network, after) = found;
        }

        if (after.Count > 1)
        {
            return await Usage(c, "channel");
        }

        if (channel.Length == 0)
        {
            return await Usage(c, "channel");
        }

        channel = channel[0] is '#' or '&' or '+' or '!' ? channel : "#" + channel;
        if (what == "add" && channel.Contains(',', StringComparison.Ordinal))
        {
            var names = channel.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(network.Rules.ReadChannelName).ToArray();
            if (names.Length == 0 || names.Contains(null))
            {
                return await Usage(c, "channel");
            }

            var keys = after.Count > 0 ? after[0].Split(',') : [];
            if (keys.Length > names.Length)
            {
                return await Problem(c, "There are more keys than channels. They go in the same order, with a comma after each");
            }

            // One that is there twice counts once, with its first key.
            var keyOf = names.OfType<string>().Select((name, i) => (Name: name, Key: i < keys.Length ? keys[i] : "")).GroupBy(k => k.Name, network.Names)
                .ToDictionary(g => g.Key, g => g.Select(k => k.Key).FirstOrDefault(k => k.Length > 0), network.Names);
            var channels = names.OfType<string>().Distinct(network.Names).ToList();
            var plain = after.Count == 0 && !typed.Given.Any(o => o != "network");
            if (plain && channels.Find(name => network.Config.Channels.Exists(ch => network.Names.Equals(ch.Name, name) && network.JoinsOnConnect(ch))) is { } duplicate)
            {
                return await Problem(c, $"There is a channel {duplicate} in {network.Title} already. /channel modify changes it");
            }

            foreach (var name in channels)
            {
                network.KeepChannel(name, keyOf[name] == "-" ? "" : keyOf[name], typed.Has("auto") || plain ? true : typed.Has("noauto") ? false : null,
                    typed.Has("bots") ? typed["bots"] : null, typed.Has("botcmd") ? NetworkDraft.JoinCommands(NetworkDraft.ReadCommands(typed["botcmd"])) : null);
            }

            return await Answer(c, $"Channels in {network.Title}: {Wording.Names(channels)}");
        }

        // One that was only joined for now isn't in the list.
        var isPassing = network.Config.Channels.Exists(k => k.Keeping == ChannelKeeping.ForNow && network.Names.Equals(k.Name, channel));
        var known = isPassing ? null : network.Config.Channels.Find(k => network.Names.Equals(k.Name, channel));
        if (what == "remove")
        {
            if (known is null)
            {
                return await Problem(c, $"{network.Title} has no channel {channel}");
            }

            network.ForgetChannel(known);
            return await Answer(c, $"Removed {channel} from {network.Title}");
        }

        if (known is null && what == "modify" && !isPassing)
        {
            return await Problem(c, $"{network.Title} has no channel {channel}. /channel add adds it");
        }

        var saysNothing = after.Count == 0 && !typed.Given.Any(o => o != "network");
        if (saysNothing && what == "modify")
        {
            return await Problem(c, "Say what to change, such as -auto");
        }

        if (saysNothing && known is not null && network.JoinsOnConnect(known))
        {
            return await Problem(c, $"There is a channel {channel} in {network.Title} already. /channel modify changes it");
        }

        // One that is added is joined on connecting, unless something else is said.
        bool? joins = typed.Has("auto") || (what == "add" && saysNothing) ? true : typed.Has("noauto") || (isPassing && what == "modify") ? false : isPassing ? true : null;
        network.KeepChannel(channel, after.Count == 0 ? null : after[0] == "-" ? "" : after[0], joins,
            typed.Has("bots") ? typed["bots"] : null, typed.Has("botcmd") ? NetworkDraft.JoinCommands(NetworkDraft.ReadCommands(typed["botcmd"])) : null);
        var lacksBot = network.Config.Channels.Find(k => network.Names.Equals(k.Name, channel)) is { } kept && ChatNetwork.LacksBot(kept, c.App.Secrets.Find(Secrets.ChannelCommand(network.Config.Id, kept.Name)));
        return await Answer(c, $"{(known is null ? "Added" : "Changed")} {channel} {(known is null ? "to" : "in")} {network.Title}{(lacksBot ? ". " + ChatNetwork.WithoutBot(channel) : "")}");
    }

    private static void ListChannels(CommandCall c, ChatNetwork network)
    {
        foreach (var channel in network.Config.Channels.Where(k => k.Keeping != ChannelKeeping.ForNow))
        {
            var command = c.App.Secrets.Find(Secrets.ChannelCommand(network.Config.Id, channel.Name)) ?? "";
            var parts = new List<string> { network.Title, network.JoinsOnConnect(channel) ? "joined on connecting" : "not joined on connecting" };
            if (channel.HasKey)
            {
                parts.Add("with a key");
            }

            if (command.Length > 0)
            {
                parts.Add($"after joining {(HasSecret(command) ? "a command with a password in it" : command)}{(channel.Bots.Length > 0 ? $", when one of these is there: {channel.Bots}" : "")}");
            }

            Show(c, $"{channel.Name}, {string.Join(", ", parts)}");
        }
    }
}
