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
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using AppleCat.Core;
using AppleCat.Irc.Session;
using Microsoft.Extensions.Time.Testing;

namespace AppleCat.Core.Tests;

/// <summary>Another network of the same bouncer is reached in the same way, and has nothing else of the first.</summary>
public class BouncerCopyTests
{
    private const string Soju = "sasl soju.im/bouncer-networks";

    /// <summary>What a new network has of the one it is added from.</summary>
    private static readonly string[] Shared =
    [
        "AcceptedCertificates", "Bouncer", "BouncerUser", "CertificateFile", "ClearsPlayback", "ConnectAtStart", "Device", "Host", "Nick", "OtherServers", "Playback", "Port",
        "ProxyHost", "ProxyKind", "ProxyPort", "ProxyUse", "ProxyUser", "RealName", "ServerOptions", "SharesMutes", "SharesPins", "UnwantedCapabilities", "UseTls", "UserName", "UsesBouncerCertificate",
    ];

    private static BouncerNetwork Its(string id, string name) => new(id, ImmutableSortedDictionary<string, string>.Empty.Add("name", name));

    /// <summary>A value that isn't the usual one, for whatever kind of setting.</summary>
    private static JsonNode? Another(JsonNode? usual, PropertyInfo property) => usual switch
    {
        JsonArray => property.PropertyType == typeof(List<string>) ? new JsonArray("filled") : usual.DeepClone(),
        JsonObject when property.PropertyType == typeof(Dictionary<string, string>) => new JsonObject { ["ip_version"] = "ipv6", ["local_address"] = "192.0.2.1", ["send_delay"] = "5000" },
        JsonObject => usual.DeepClone(),
        JsonValue value when value.GetValueKind() is JsonValueKind.True or JsonValueKind.False => !value.GetValue<bool>(),
        JsonValue value when value.GetValueKind() == JsonValueKind.Number => 7,
        _ when property.PropertyType.IsEnum => Enum.GetValues(property.PropertyType).GetValue(1)!.ToString(),
        _ when Nullable.GetUnderlyingType(property.PropertyType) == typeof(bool) => true,
        _ when property.PropertyType == typeof(string) => "filled",
        _ => usual?.DeepClone(),
    };

    [Fact]
    public void Only_what_reaches_the_bouncer_is_the_same() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var usual = JsonSerializer.SerializeToNode(new NetworkConfig(), SettingsJson.Default.NetworkConfig)!.AsObject();
        var saved = typeof(NetworkConfig).GetProperties().Where(p => p is { CanWrite: true } && p.GetCustomAttribute<JsonIgnoreAttribute>() is null).ToList();
        var filled = new JsonObject();
        foreach (var property in saved)
        {
            filled[property.Name] = Another(usual[property.Name], property);
        }

        // One that this test can't fill needs a line here, and a thought about whether it may be copied.
        string[] complex = ["Channels", "Conversations", "CtcpReplies", "NickColors", "OtrChats", "OtrKeys", "Requests", "SpeechFormats", "Spoken", "TimedModes", "ChatsSeenUpTo", "SeenUpTo", "Hidden"];
        Assert.Empty(saved.Where(p => JsonNode.DeepEquals(filled[p.Name], usual[p.Name])).Select(p => p.Name).Except(complex));
        var config = JsonSerializer.Deserialize(filled, SettingsJson.Default.NetworkConfig)!;
        (config.Hidden, config.SeenUpTo, config.ChatsSeenUpTo) = (Levels.Joins, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);
        config.Channels = [new ChannelConfig { Name = "#a" }];
        config.Conversations = [new ConversationConfig { Name = "#a", IsMuted = true }];
        config.CtcpReplies = CtcpText.None.Add("VERSION", "filled");
        config.NickColors = [new NickColor()];
        config.OtrChats = [new OtrKeptChat { Nick = "filled" }];
        config.OtrKeys = [new OtrKnownKey()];
        config.TimedModes = [new TimedMode()];
        config.Requests = [new HeldRequest()];
        var bouncer = t.App.AddNetwork(config);
        foreach (var secret in new[] { Secrets.Account(config.Id), Secrets.Server(config.Id), Secrets.Bouncer(config.Id), Secrets.Proxy(config.Id), Secrets.Certificate(config.Id), Secrets.Commands(config.Id) })
        {
            t.Secrets.Keep(secret, "of " + secret[config.Id.Length..]);
        }

        var added = t.App.AddBouncerNetwork(bouncer, Its("9", "efnet")).Config;
        var (from, to) = (JsonSerializer.SerializeToNode(config, SettingsJson.Default.NetworkConfig)!, JsonSerializer.SerializeToNode(added, SettingsJson.Default.NetworkConfig)!);
        Assert.Equal(Shared, saved.Select(p => p.Name).Where(n => !JsonNode.DeepEquals(to[n], usual[n]) && JsonNode.DeepEquals(from[n], to[n])).Order(StringComparer.Ordinal));
        Assert.Equal(new[] { "BouncerNetwork", "BouncerNetworkId", "Id", "Name", "Own" },
            saved.Select(p => p.Name).Where(n => !JsonNode.DeepEquals(to[n], usual[n]) && !JsonNode.DeepEquals(from[n], to[n])).Order(StringComparer.Ordinal));
        Assert.Equal(["ip_version", "local_address"], added.Own.Keys.Order());
        Assert.Equal(new[] { Secrets.Bouncer(added.Id), Secrets.Certificate(added.Id), Secrets.Proxy(added.Id) }.Order(), t.Secrets.Names.Where(n => n.StartsWith(added.Id, StringComparison.Ordinal)).Order());
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void No_password_goes_to_a_network_that_is_added(bool byItself) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var config = server.Config();
        (config.Bouncer, config.BouncerUser, config.BouncerNetwork, config.SpokenName, config.LogName) = (BouncerKind.Soju, "me", "libera", "Libera Chat", "libera");
        (config.CommandsOnConnect, config.Friends, config.MentionWords) = (["/msg NickServ IDENTIFY hunter2"], ["ann"], ["fish"]);
        await using var t = new TestApp(config, clock: clock) { Server = server };
        t.Secrets.Keep(Secrets.Bouncer(config.Id), "pa55");
        t.App.Preferences.AddsBouncerNetworks = byItself;
        await t.App.StartAsync();
        await server.Accept(Soju, "BOUNCER_NETID=1 ");
        await server.Expect("PRIVMSG NickServ");
        await t.Until(() => t.Network.IsConnected, "connected");

        // The next connection is that of the network which is added.
        if (byItself)
        {
            t.Network.Handle(new BouncerNetworkEvent(Its("2", "efnet"), IsRemoved: false));
            clock.Advance(TimeSpan.FromSeconds(4));
            t.App.Tick();
        }
        else
        {
            var typed = Commands.TypedAsync(t.App, t.Network.Server, "/bouncer import efnet");
            await server.Expect("PING applecat-networks");
            await server.Send(":s BOUNCER NETWORK 2 name=efnet;state=connected", ":s PONG s applecat-networks");
            await t.Until(() => t.App.Networks.Count == 2, "added");
            _ = typed;
        }

        var efnet = Assert.Single(t.App.Networks, n => n.Title == "efnet");
        server.Received.Clear();
        await server.Accept(Soju, "BOUNCER_NETID=2 ");
        await t.Until(() => efnet.IsConnected, "efnet");
        await efnet.SendAsync("PING", "end");
        await server.Expect("PING end");
        Assert.DoesNotContain(server.Received, l => l.Contains("hunter2", StringComparison.Ordinal) || l.Contains("ann", StringComparison.Ordinal));
        Assert.Equal(("efnet", null), (efnet.SpokenName, efnet.Config.LogName));
        Assert.Equal(["/msg NickServ IDENTIFY hunter2"], t.Network.Config.CommandsOnConnect);
    });

    [Fact]
    public void Commands_that_were_copied_before_are_told_once_and_stay() => OneThread.Run(async () =>
    {
        NetworkConfig Of(string name, string command, string user = "me") => new()
        {
            Name = name,
            Host = "bnc.example",
            Bouncer = BouncerKind.Soju,
            BouncerUser = user,
            BouncerNetwork = name,
            Nick = "me",
            ConnectAtStart = false,
            CommandsOnConnect = [command],
        };
        const string Login = "/msg NickServ IDENTIFY hunter2";
        var settings = new Settings { Networks = [Of("libera", Login), Of("efnet", Login), Of("oftc", "/msg NickServ IDENTIFY other1"), Of("else", Login, "ann"), Of("a", "/join #a"), Of("b", "/join #a")] };
        await using var t = new TestApp(settings: settings);
        await t.App.StartAsync();
        var told = Assert.Single(t.Listener.Take(), s => s.Contains("autosendcmd", StringComparison.Ordinal));
        Assert.Contains("libera and efnet send the same commands", told, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", told, StringComparison.Ordinal);
        Assert.Equal([Login], t.App.Networks[1].Config.CommandsOnConnect);
        Assert.Contains(t.App.Networks[1].Server.Lines, l => l.Text.Contains("autosendcmd", StringComparison.Ordinal));

        // What it says to type works.
        Assert.True(await Commands.TypedAsync(t.App, t.App.Networks[0].Server, "/network modify -autosendcmd '' efnet"));
        Assert.Empty(t.App.Networks[1].Config.CommandsOnConnect);
        Assert.Equal([Login], t.App.Networks[0].Config.CommandsOnConnect);

        await using var again = new TestApp(settings: settings);
        again.App.Networks[1].Config.CommandsOnConnect = [Login];
        await again.App.StartAsync();
        Assert.DoesNotContain(again.Listener.Take(), s => s.Contains("autosendcmd", StringComparison.Ordinal));
    });
}
