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
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using AppleCat.Irc.Net;
using AppleCat.Irc.Protocol;
using AppleCat.Irc.Session;

namespace AppleCat.Core;

/// <summary>What is wrong with a network's settings. The field has the name of the setting it is about.</summary>
public sealed record ConfigProblem(string Field, string Text);

/// <summary>Checking and taking over what was changed in a network's settings, whatever window or command they come from.</summary>
public static partial class NetworkEdits
{
    /// <summary>The field for the password of the account.</summary>
    public const string Password = "Password";

    /// <summary>The first thing that is wrong, or null when it can be used.</summary>
    public static ConfigProblem? WhyNot(NetworkConfig config, bool hasPassword, string folder = "")
    {
        ArgumentNullException.ThrowIfNull(config);
        static bool IsBad(string text) => text.Length == 0 || text.Any(char.IsWhiteSpace);
        static bool IsPort(int port) => port is > 0 and < 65536;
        var hasBouncer = config.Bouncer != BouncerKind.None;
        var parsed = TypedServer.Read(config.Host).Server;
        return config switch
        {
            _ when IsBad(config.Host) => new(nameof(config.Host), "Type the server's address, such as irc.libera.chat"),
            _ when parsed?.Port is { } port => new(nameof(config.Host), $"Put {port} into the field for the port"),
            _ when parsed is null || (config.Host != parsed.Host && config.Host != $"[{parsed.Host}]") => new(nameof(config.Host), "Type only the server's address, such as irc.libera.chat"),
            _ when !IsPort(config.Port) => new(nameof(config.Port), "The port is a number from 1 to 65535, usually 6697"),
            _ when config.ProxyUse == ProxyUse.On && IsBad(config.ProxyHost) => new(nameof(config.ProxyHost), "Type the proxy's address"),
            _ when config.ProxyUse == ProxyUse.On && !IsPort(config.ProxyPort) => new(nameof(config.ProxyPort), "The proxy port is a number from 1 to 65535"),
            _ when ChatNetwork.WhyNotEncoding(config.OldEncoding) is { } problem => new(nameof(config.OldEncoding), problem),
            _ when IsBad(config.Nick) => new(nameof(config.Nick), "Type a nick, without spaces"),
            _ when hasBouncer && config.BouncerUser.Length == 0 => new(nameof(config.BouncerUser), "Type your username on the bouncer"),
            _ when !hasBouncer && config.Login is LoginKind.Password or LoginKind.NickServ && !hasPassword => new(Password, "Type the password"),
            _ when config.NeedsCertificate && !File.Exists(Path.Combine(folder, config.CertificateFile)) => new(nameof(config.CertificateFile), config.CertificateFile.Length == 0
                ? "Choose a certificate file, or make one" : "There is no such certificate file"),
            _ when config.OtherServers.Find(s => ServerEntry.Read(s) is null) is { } server =>
                new(nameof(config.OtherServers), $"{server} isn't an address with a port, such as irc2.example.org 6697"),
            _ when config.NickServName.Any(char.IsWhiteSpace) => new(nameof(config.NickServName), "A service's name has no spaces"),
            _ when WhyNotLogin(config) is { } wrong => new(nameof(config.NickServCommand), wrong),
            _ => null,
        };
    }

    /// <summary>Only a command whose password can be told from the rest of it, or it would be shown and logged.</summary>
    private static string? WhyNotLogin(NetworkConfig config)
    {
        if (config.NickServCommand.Length == 0)
        {
            return null;
        }

        const string Probe = "Zq7vXw2kPt";
        return !config.NickServCommand.Contains("$password", StringComparison.Ordinal) ? "The login command needs $password in it, such as IDENTIFY $account $password"
            : LineRedactor.RedactMessage("NickServ", FillLogin(config.NickServCommand, "account", Probe, "nick")).Contains(Probe, StringComparison.Ordinal)
                ? "AppleCat couldn't hide the password in that command. Start it with IDENTIFY, LOGIN or AUTH" : null;
    }

    internal static string FillLogin(string command, string account, string password, string nick) =>
        Placeholder().Replace(command, m => m.Value switch { "$account" => account, "$password" => password, _ => nick });

    [System.Text.RegularExpressions.GeneratedRegex(@"\$(?:account|password|nick)\b")]
    private static partial System.Text.RegularExpressions.Regex Placeholder();

    /// <summary>Whether something changed that only matters while connecting.</summary>
    public static bool NeedNewConnection(NetworkConfig a, NetworkConfig b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        static object Of(NetworkConfig c) => (
            (c.Host, c.Port, c.UseTls, c.ServerOptions, c.Nick, c.UserName, c.RealName, c.Device),
            (c.Bouncer, c.BouncerUser, c.BouncerNetwork, c.BouncerNetworkId, c.Playback),
            (c.ProxyUse, c.ProxyKind, c.ProxyHost, c.ProxyPort, c.ProxyUser), (c.OldEncoding, c.SendsOldEncoding), c.CertificateFile,
            (c.Own.GetValueOrDefault("ip_version"), c.Own.GetValueOrDefault("local_address"), c.Pace, c.UsesBouncerCertificate, c.SharesMutes, c.SharesPins, string.Join(' ', c.UnwantedCapabilities)));
        return !Of(a).Equals(Of(b)) || (a.Login == LoginKind.Certificate) != (b.Login == LoginKind.Certificate);
    }

    /// <summary>Take the edits made since the window opened, keeping what changed on the network in the meantime.</summary>
    public static bool Change(ChatNetwork network, NetworkConfig before, NetworkConfig after,
        IReadOnlyDictionary<string, string> secrets, List<string>? trusted = null)
    {
        ArgumentNullException.ThrowIfNull(network);
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var now = network.Config;
        var config = WithChanges(before, after, now, SettingsJson.Default.NetworkConfig);
        config.Friends = Entries(before.Friends, after.Friends, now.Friends, s => s, network.Names);
        config.Ignored = Entries(before.Ignored, after.Ignored, now.Ignored, IgnoreName, StringComparer.OrdinalIgnoreCase);
        config.Channels = Entries(before.Channels, after.Channels, now.Channels, c => c.Name, network.Names,
            SettingsJson.Default.ChannelConfig);
        foreach (var channel in config.Channels)
        {
            if (JoinsOnConnect(before, channel.Name) == JoinsOnConnect(after, channel.Name))
            {
                SetJoinsOnConnect(config, channel.Name, JoinsOnConnect(now, channel.Name));
            }
        }

        return Change(network, config, secrets, trusted);

        static string IgnoreName(string entry)
        {
            var ignored = IgnoredLines.Parse(entry);
            return $"{ignored.Mask}\n{ignored.Pattern}";
        }
    }

    private static T WithChanges<T>(T before, T after, T now, JsonTypeInfo<T> type)
    {
        var original = JsonSerializer.SerializeToNode(before, type)!.AsObject();
        var edits = JsonSerializer.SerializeToNode(after, type)!.AsObject();
        var result = JsonSerializer.SerializeToNode(now, type)!.AsObject();
        foreach (var (name, value) in edits)
        {
            if (!original.ContainsKey(name) || !JsonNode.DeepEquals(original[name], value))
            {
                result[name] = value?.DeepClone();
            }
        }

        return result.Deserialize(type)!;
    }

    private static List<T> Entries<T>(List<T> before, List<T> after, List<T> now, Func<T, string> name,
        IEqualityComparer<string> names, JsonTypeInfo<T>? type = null) where T : class
    {
        if (before.SequenceEqual(after))
        {
            return now;
        }

        var originals = before.ToLookup(name, names);
        var present = now.ToLookup(name, names);
        var kept = after.Select(name).ToHashSet(names);
        List<T> result = [];
        foreach (var edited in after)
        {
            var key = name(edited);
            var current = present[key].FirstOrDefault();
            if (originals[key].FirstOrDefault() is not { } original)
            {
                result.Add(edited);
            }
            else if (type is null ? Equals(original, edited)
                : JsonNode.DeepEquals(JsonSerializer.SerializeToNode(original, type), JsonSerializer.SerializeToNode(edited, type)))
            {
                if (current is not null)
                {
                    result.Add(current);
                }
            }
            else
            {
                result.Add(current is null || type is null ? edited : WithChanges(original, edited, current, type));
            }
        }

        result.AddRange(now.Where(item => !originals.Contains(name(item)) && !kept.Contains(name(item))));
        return result;
    }

    /// <summary>
    /// Takes over changed settings with their secrets, and logs in again where that is enough. True
    /// when the network is connected with settings that only count after connecting again. The
    /// certificates to trust are apart, because one may be accepted while the settings are open.
    /// </summary>
    public static bool Change(ChatNetwork network, NetworkConfig config, IReadOnlyDictionary<string, string> secrets, List<string>? trusted = null)
    {
        ArgumentNullException.ThrowIfNull(network);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(secrets);
        var app = network.App;
        var old = network.Config;
        bool IsNew(string name) => secrets.TryGetValue(name, out var value) && value != (app.Secrets.Find(name) ?? "");
        var hasNewPassword = IsNew(Secrets.Account(old.Id));
        var needsConnecting = NeedNewConnection(old, config) || new[]
        {
            Secrets.Server(old.Id), Secrets.Bouncer(old.Id), Secrets.Proxy(old.Id), Secrets.Certificate(old.Id),
        }.Any(IsNew);
        Keep(app, secrets);
        if (!config.Host.Equals(old.Host, StringComparison.OrdinalIgnoreCase) && !CommonNetworks.SameKnownNetwork(old.Host, config.Host))
        {
            // Another server has another NickServ.
            config.NickServAddress = "";
        }

        // What is kept of conversations comes from the network, so what was chosen for its channels goes there.
        foreach (var channel in config.Channels)
        {
            if (channel.Keeping != ChannelKeeping.ForNow)
            {
                SetSkips(old, channel.Name, !JoinsOnConnect(config, channel.Name));
            }
        }

        if (hasNewPassword)
        {
            // How the old one was taken says nothing about it.
            old.KnownLogin = "";
        }

        network.MoveBouncer(config);
        app.ChangeNetwork(network, config);
        if (trusted is not null)
        {
            config.AcceptedCertificates = trusted;
        }

        app.UseNick(config.Nick);
        if (network.State == ConnectionState.Disconnected)
        {
            return false;
        }

        if (needsConnecting || !network.IsConnected)
        {
            return true;
        }

        // An account can be logged in to on the connection there is.
        if (network.HasLogin && (network.Account is null || old.Account != config.Account)
            && (old.Login != config.Login || old.Account != config.Account || hasNewPassword))
        {
            _ = network.LogInAsync();
        }

        return false;
    }

    /// <summary>Whether a channel is joined on connecting, as far as the settings of the network say.</summary>
    public static bool JoinsOnConnect(NetworkConfig config, string channel)
    {
        ArgumentNullException.ThrowIfNull(config);
        return config.Channels.Find(c => c.Name.Equals(channel, StringComparison.OrdinalIgnoreCase)) is not { Keeping: ChannelKeeping.ForNow }
            && config.Conversations.Find(c => c.Name.Equals(channel, StringComparison.OrdinalIgnoreCase)) is not { SkipsJoin: true };
    }

    /// <summary>Sets that. The channel itself has to be among those of the network.</summary>
    public static void SetJoinsOnConnect(NetworkConfig config, string channel, bool joins)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (config.Channels.Find(c => c.Name.Equals(channel, StringComparison.OrdinalIgnoreCase)) is { Keeping: ChannelKeeping.ForNow } passing)
        {
            if (!joins)
            {
                // It isn't anyway.
                return;
            }

            passing.Keeping = ChannelKeeping.Chosen;
        }

        SetSkips(config, channel, !joins);
    }

    private static void SetSkips(NetworkConfig config, string channel, bool skips)
    {
        var its = config.Conversations.Find(c => c.Name.Equals(channel, StringComparison.OrdinalIgnoreCase));
        if (its is null && skips)
        {
            config.Conversations.Add(its = new ConversationConfig { Name = channel });
        }

        _ = its?.SkipsJoin = skips;
    }

    /// <summary>
    /// The channels of a network after the user edited the list of them. Those that weren't in that list stay:
    /// the ones that were left and are only open, and the ones that were joined for now.
    /// </summary>
    /// <param name="edited">The list, with a name, whether there is a key, and the bots for each.</param>
    /// <param name="names">Compares the names.</param>
    public static List<ChannelConfig> ChannelsAfter(NetworkConfig config, IReadOnlyList<(string Name, bool HasKey, string Bots, bool Joins)> edited, IEqualityComparer<string> names)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(edited);
        ArgumentNullException.ThrowIfNull(names);
        return
        [
            .. edited.Select(e => new ChannelConfig { Name = e.Name, HasKey = e.HasKey, Bots = e.Bots, Keeping = KeepingOf(e) }),
            .. config.Channels.Where(c => !IsInList(c) && !edited.Any(e => names.Equals(e.Name, c.Name))),
        ];

        // One that nothing was changed about goes on as it was.
        ChannelKeeping KeepingOf((string Name, bool HasKey, string Bots, bool Joins) e) =>
            config.Channels.Find(c => names.Equals(c.Name, e.Name)) is { Keeping: ChannelKeeping.UntilLeft } old && IsInList(old) && e.Joins == JoinsOnConnect(config, e.Name)
                ? ChannelKeeping.UntilLeft : ChannelKeeping.Chosen;
    }

    /// <summary>Whether the list of channels in the settings of a network has it.</summary>
    public static bool IsInList(ChannelConfig channel)
    {
        ArgumentNullException.ThrowIfNull(channel);
        return channel is { IsLeft: false, Keeping: not ChannelKeeping.ForNow } or { Keeping: ChannelKeeping.Chosen };
    }

    /// <summary>What the password of one of the network's servers is kept under.</summary>
    public static string PasswordName(NetworkConfig config, ServerEntry server)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(server);
        var port = server.PortIn(config.UseTls);
        return config.Host.Equals(server.Host, StringComparison.OrdinalIgnoreCase) && config.Port == port ? Secrets.Server(config.Id) : Secrets.OtherServer(config.Id, server.Host, port);
    }

    /// <summary>
    /// Puts servers with their passwords into the settings, in the order to try them. What to keep
    /// and to forget goes to <paramref name="secrets"/>.
    /// </summary>
    public static void PlaceServers(NetworkConfig config, IReadOnlyList<(ServerEntry Server, string Password)> servers, IDictionary<string, string> secrets)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(servers);
        ArgumentNullException.ThrowIfNull(secrets);
        foreach (var old in config.Servers)
        {
            secrets[PasswordName(config, old)] = "";
        }

        // Those that go by what the first one does are told now, as that may be another one.
        var isEncrypted = config.UseTls;
        var all = servers.Select(s => s.Server with { Port = s.Server.PortIn(isEncrypted), UsesTls = s.Server.IsEncrypted(isEncrypted) }).ToList();
        (config.Host, config.ServerOptions, config.OtherServers) = (all.Count == 0 ? "" : all[0].Host, all.Count == 0 ? "" : all[0].Options, [.. all.Skip(1).Select(s => s.ToString())]);
        if (all.Count > 0)
        {
            (config.Port, config.UseTls) = (all[0].Port!.Value, all[0].UsesTls!.Value);
        }

        for (var i = 0; i < all.Count; i++)
        {
            secrets[PasswordName(config, all[i])] = servers[i].Password;
        }
    }

    /// <summary>Adds a network with its secrets. It isn't connected to yet.</summary>
    public static ChatNetwork Add(ChatApp app, NetworkConfig config, IReadOnlyDictionary<string, string> secrets)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(secrets);
        Keep(app, secrets);
        var network = app.AddNetwork(config);
        app.UseNick(config.Nick);
        return network;
    }

    private static void Keep(ChatApp app, IReadOnlyDictionary<string, string> secrets)
    {
        foreach (var (name, value) in secrets)
        {
            app.Secrets.Keep(name, value);
        }
    }

    /// <summary>The network that goes through a bouncer to one of its networks, when it is in the list already.</summary>
    public static ChatNetwork? FindBouncerNetwork(ChatApp app, ChatNetwork bouncer, BouncerNetwork network)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(bouncer);
        ArgumentNullException.ThrowIfNull(network);
        return app.Networks.FirstOrDefault(n => n.IsOnSameBouncer(bouncer)
            && (n.Config.BouncerNetwork.Equals(network.Name, StringComparison.OrdinalIgnoreCase) || (network.Id.Length > 0 && n.Config.BouncerNetworkId == network.Id)));
    }

    /// <summary>The same network in the list without a bouncer. One that is in use goes before one that never was.</summary>
    public static ChatNetwork? FindDirect(ChatApp app, BouncerNetwork network)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(network);
        return app.Networks.Where(n => n.Config.Bouncer == BouncerKind.None && CommonNetworks.IsNetwork(n.Config, network.Name, network.Attributes.GetValueOrDefault("host")))
            .OrderBy(n => n.State == ConnectionState.Disconnected).ThenBy(Importing.IsUntouched).FirstOrDefault();
    }

    /// <summary>Lets a network go through a bouncer. Everything about its channels, chats and history stays.</summary>
    internal static void PutOnBouncer(ChatNetwork network, ChatNetwork bouncer, BouncerNetwork its)
    {
        var app = network.App;
        var (config, from) = (network.Config.Copy(), bouncer.Config);
        (config.Bouncer, config.BouncerUser, config.BouncerNetwork, config.BouncerNetworkId) = (from.Bouncer, from.BouncerUser, its.Name, its.Id);
        (config.Host, config.Port, config.UseTls, config.ServerOptions, config.OtherServers) = (from.Host, from.Port, from.UseTls, from.ServerOptions, [.. from.OtherServers]);
        (config.Device, config.Playback, config.ClearsPlayback) = (from.Device, from.Playback, from.ClearsPlayback);
        (config.ProxyUse, config.ProxyKind, config.ProxyHost, config.ProxyPort, config.ProxyUser) = (from.ProxyUse, from.ProxyKind, from.ProxyHost, from.ProxyPort, from.ProxyUser);
        (config.UsesBouncerCertificate, config.CertificateFile, config.ConnectAtStart) = (from.UsesBouncerCertificate, from.CertificateFile, from.ConnectAtStart);

        // The bouncer logs in to the network. The password stays, for when it doesn't go through a bouncer any more.
        config.Login = from.Login;
        config.Nick = from.Nick.Length > 0 ? from.Nick : config.Nick;
        string Of(Func<string, string> name) => app.Secrets.Find(name(from.Id)) ?? "";
        var needsConnecting = Change(network, config, new Dictionary<string, string>
        {
            [Secrets.Bouncer(config.Id)] = Of(Secrets.Bouncer),
            [Secrets.Proxy(config.Id)] = Of(Secrets.Proxy),
            [Secrets.Certificate(config.Id)] = Of(Secrets.Certificate),
        }, [.. from.AcceptedCertificates]);
        network.IsMovingToBouncer = needsConnecting;
    }

    /// <summary>Connects one that was added from a bouncer. One that was connected without it does that anew.</summary>
    public static async Task ConnectBouncerNetworkAsync(ChatNetwork network)
    {
        ArgumentNullException.ThrowIfNull(network);
        if (network.IsMovingToBouncer)
        {
            network.IsMovingToBouncer = false;
            await network.DisconnectAsync();
        }

        await network.ConnectAsync();
    }
}

/// <summary>What an irc: link leads to. Links can come from anywhere, so nothing is joined unasked.</summary>
/// <param name="Place">Where to go right away, or null.</param>
/// <param name="ToAdd">Settings of a network that isn't in the list yet, or null.</param>
/// <param name="Network">The network that it is about, when it is in the list.</param>
/// <param name="Question">What to ask before going on.</param>
public sealed record LinkPlan(Conversation? Place, NetworkConfig? ToAdd, ChatNetwork? Network, string Question)
{
    /// <summary>Networks to choose from when more than one fits just as well.</summary>
    public IReadOnlyList<ChatNetwork> Choices { get; init; } = [];

    public static LinkPlan For(ChatApp app, IrcLink link)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(link);
        var found = At(link.Port);
        if (found.Count == 0 && CommonNetworks.KnownAt(link.Host) is { } common)
        {
            found = [.. app.Networks.Where(n => n.Config.Bouncer != BouncerKind.None
                ? CommonNetworks.IsNetwork(common, n.Config.BouncerNetwork, null)
                : n.Config.Servers.Any(s => CommonNetworks.IsNetwork(common, "", s.Host)))];
        }

        if (found.Count == 0)
        {
            found = At(null);
        }

        if (found.Count == 0)
        {
            var config = new NetworkConfig { Host = link.Host, Port = link.Port, UseTls = link.UseTls };
            if (link.Channel is not null)
            {
                config.Channels.Add(new ChannelConfig { Name = link.Channel, HasKey = link.Key is not null, Keeping = ChannelKeeping.ForNow });
            }

            return new(null, config, null, "");
        }

        if (found.Count > 1)
        {
            var which = Wording.Or(found.Select(n => "on " + n.Title));
            return new(null, null, null, $"Open {link.Channel ?? link.Host} {which}?") { Choices = found };
        }

        return For(found[0], link);

        List<ChatNetwork> At(int? port) => [.. app.Networks.Where(n => n.Config.Servers.Any(s => s.IsAt(link.Host, port, n.Config.UseTls)))];
    }

    /// <summary>What to do on the network the user chose.</summary>
    public static LinkPlan For(ChatNetwork network, IrcLink link)
    {
        ArgumentNullException.ThrowIfNull(network);
        ArgumentNullException.ThrowIfNull(link);
        if (link.Channel is { } wanted && network.Find(wanted) is { IsIn: true } known)
        {
            return new(known, null, network, "");
        }

        var key = link is { Channel: { } channel, Key.Length: > 0 } && network.App.Secrets.Find(Secrets.ChannelKey(network.Config.Id, channel)) is { Length: > 0 } saved && saved != link.Key
            ? " with the key from the link, and not the one that is saved" : "";
        return network.IsConnected && link.Channel is null ? new(network.Server, null, network, "")
            : new(null, null, network, (network.IsConnected, link.Channel) switch
            {
                (true, _) => $"Join {link.Channel} on {network.Title}{key}?",
                (false, null) => $"Connect to {network.Title}?",
                _ => $"Connect to {network.Title} and join {link.Channel}{key}?",
            });
    }

    /// <summary>Goes on once the user agreed.</summary>
    public Task FollowAsync(IrcLink link)
    {
        ArgumentNullException.ThrowIfNull(link);
        return Network switch
        {
            null => Task.CompletedTask,
            _ when !Network.App.Networks.Contains(Network) => Task.CompletedTask,
            { IsConnected: true } => link.Channel is { } wanted ? Network.App.JoinAsync(Network, wanted, link.Key) : Task.CompletedTask,
            _ => link.Channel is { } channel ? Network.App.ConnectToJoinAsync(Network, channel, link.Key) : Network.ConnectAsync(),
        };
    }
}
