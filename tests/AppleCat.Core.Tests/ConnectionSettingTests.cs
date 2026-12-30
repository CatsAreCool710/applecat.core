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

using AppleCat.Core;
using AppleCat.Irc.Net;

namespace AppleCat.Core.Tests;

/// <summary>What the settings say about connecting, for all networks and for one.</summary>
public sealed class ConnectionSettingTests
{
    [Fact]
    public void Settings_count_for_all_networks_unless_one_has_its_own() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(pace: SendPace.Usual);
        Task<bool> Type(string line) => Commands.TypedAsync(t.App, t.Network.Server, line);
        NetworkSettings Made() => t.Network.BuildSettings(null);
        var usual = new NetworkSettings { Host = "irc.test", Nick = "me" };
        Assert.Equal(
            (usual.AddressKind, usual.FallsBackToIPv4, usual.ConnectTimeout, usual.PingEvery, usual.PingTimeout, usual.ReconnectDelay, usual.LongestReconnectDelay, usual.ReconnectTries, usual.Rejoins),
            (Made().AddressKind, Made().FallsBackToIPv4, Made().ConnectTimeout, Made().PingEvery, Made().PingTimeout, Made().ReconnectDelay, Made().LongestReconnectDelay, Made().ReconnectTries, Made().Rejoins));
        Assert.True(usual.FallsBackToIPv4);

        foreach (var line in (string[])["ip_version prefer_ipv4", "ipv4_fallback off", "local_address 192.0.2.1", "connect_timeout 20", "ping_seconds 90", "ping_timeout 30",
            "reconnect_longest 120", "reconnect_tries 4", "rejoin_channels none"])
        {
            Assert.True(await Type("/set " + line), line);
        }

        var made = Made();
        Assert.Equal((AddressKind.PreferIPv4, false, "192.0.2.1"), (made.AddressKind, made.FallsBackToIPv4, made.LocalAddress?.ToString()));
        Assert.Equal((20, 90, 30, 120, 4), ((int)made.ConnectTimeout.TotalSeconds, (int)made.PingEvery.TotalSeconds, (int)made.PingTimeout.TotalSeconds, (int)made.LongestReconnectDelay.TotalSeconds, made.ReconnectTries));
        Assert.Equal(RejoinKind.None, made.Rejoins);
        Assert.False(await Type("/set local_address cats"));

        Assert.Same(SendPace.Usual, made.Pace);
        Assert.True(await Type("/set send_delay 500"));
        Assert.True(await Type("/set send_at_once 8"));
        Assert.Equal(new SendPace(TimeSpan.FromSeconds(0.5), 480, TimeSpan.FromSeconds(4)), Made().Pace);
        Assert.True(await Type("/network set send_delay 0"));
        Assert.Same(SendPace.None, Made().Pace);

        Assert.True(await Type("/network set ip_version ipv6"));
        Assert.True(await Type("/network set local_address"));
        Assert.True(await Type("/network set -clear local_address"));
        Assert.Equal((AddressKind.IPv6, null), (Made().AddressKind, Made().LocalAddress));
        Assert.True(await Type("/network set ip_version default"));
        Assert.True(await Type("/network set local_address default"));
        Assert.Equal((AddressKind.PreferIPv4, "192.0.2.1"), (Made().AddressKind, Made().LocalAddress?.ToString()));
    });

    [Fact]
    public void One_proxy_is_for_every_network_that_has_no_say_of_its_own() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Task<bool> Type(string line) => Commands.TypedAsync(t.App, t.Network.Server, line);
        string? Used() => t.Network.BuildSettings(null).Proxy is { } p ? $"{p.Kind} {p.Host}:{p.Port} {p.UserName} {p.Password}" : null;
        Assert.False(await Type("/set proxy on"));
        Assert.Null(Used());
        foreach (var line in (string[])["proxy_address proxy.test", "proxy_port 9050", "proxy_kind http", "proxy_user ann", "proxy_password cats", "proxy on"])
        {
            Assert.True(await Type("/set " + line), line);
        }

        Assert.Equal("Http proxy.test:9050 ann cats", Used());
        Assert.False(await Type("/set -clear proxy_address"));

        // The password is nowhere to be seen.
        await Type("/set proxy");
        Assert.DoesNotContain(t.App.Networks.SelectMany(n => n.Conversations).SelectMany(c => c.Lines), l => l.Text.Contains("cats", StringComparison.Ordinal));
        Assert.DoesNotContain("proxy.test", DebugReport.Of(t.App, ""), StringComparison.Ordinal);

        Assert.True(await Type("/network set proxy off"));
        Assert.Null(Used());
        Assert.True(await Type("/network set proxy default"));
        Assert.NotNull(Used());

        // What AppleCat gets from the web goes there too, for as long as it is on.
        var web = new WebThroughSettings(t.App);
        var site = new Uri("https://site.test/");
        Assert.Equal(new Uri("http://proxy.test:9050/"), web.GetProxy(site));
        Assert.Equal("cats", web.Credentials?.GetCredential(site, "Basic")?.Password);
        Assert.True(await Type("/set proxy off"));
        Assert.NotEqual("proxy.test", web.GetProxy(site)?.Host);
        Assert.Null(Used());
    });

    [Fact]
    public async Task Old_settings_of_a_network_become_its_own()
    {
        var folder = Directory.CreateTempSubdirectory("applecat-tests-");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "settings.json"),
                """{"Version":4,"Networks":[{"Name":"A","Host":"a.test","AddressKind":"IPv4","LocalAddress":"192.0.2.1","UseProxy":true,"ProxyHost":"p.test"},{"Name":"B","Host":"b.test","AddressKind":"Any","LocalAddress":"","UseProxy":false}],"Preferences":{"PingSeconds":0,"ReconnectTries":-1}}""",
                TestContext.Current.CancellationToken);
            var settings = new SettingsStore(folder.FullName).Load();
            var (a, b) = (settings.Networks.Find(n => n.Name == "A")!, settings.Networks.Find(n => n.Name == "B")!);
            Assert.Equal(("ipv4", "192.0.2.1", ProxyUse.On), (a.Own["ip_version"], a.Own["local_address"], a.ProxyUse));
            Assert.Equal((0, ProxyUse.Default), (b.Own.Count, b.ProxyUse));

            // What makes no sense there is as usual again.
            Assert.Equal((60, 0), (settings.Preferences.PingSeconds, settings.Preferences.ReconnectTries));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void Going_over_to_IPv4_is_told_with_the_loss()
    {
        var lost = new DisconnectedEvent(DisconnectReason.Lost, "", TimeSpan.FromSeconds(5), null);
        Assert.Equal("Connection lost. Trying again in 5 seconds", Wording.Disconnected(lost));
        Assert.Equal("Connection lost. Trying again in 5 seconds, over IPv4 if possible", Wording.Disconnected(lost with { LeavesIPv6 = true }));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_certificate_that_cannot_be_read_is_told_once(bool isThere) => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var folder = Directory.CreateTempSubdirectory("applecat-certificate-").FullName;
        try
        {
            var config = server.Config();
            config.CertificateFile = "damaged.pfx";
            if (isThere)
            {
                await File.WriteAllTextAsync(Path.Combine(folder, config.CertificateFile), "not a certificate");
            }

            await using var t = new TestApp(config, folder: folder) { Server = server };
            int Told() => t.Network.Server.Lines.Count(l => l.Text.StartsWith("Your certificate couldn't be read: ", StringComparison.Ordinal) && l.Text.EndsWith(", so the server doesn't get it", StringComparison.Ordinal));
            _ = t.Network.ConnectAsync();
            await server.Accept();
            await t.Until(() => t.Network.IsConnected, "connected");
            Assert.Equal(1, Told());

            // Not each time that it comes back by itself, nor when something else is changed meanwhile.
            for (var i = 0; i < 3; i++)
            {
                t.Network.RefreshSettings();
                server.Hang();
                await t.Until(() => t.Network.State == ConnectionState.WaitingToReconnect, "lost");
                t.Network.CheckNow();
                await server.Accept();
                await t.Until(() => t.Network.IsConnected, "back");
            }

            await t.Network.ConnectAsync();
            Assert.Equal(1, Told());

            // Once it is right, there is nothing to tell.
            await t.Network.DisconnectAsync();
            OwnCertificate.Make(Path.Combine(folder, "good.pfx"), "pw", "me", DateTimeOffset.UtcNow);
            t.Secrets.Keep(Secrets.Certificate(config.Id), "pw");
            config.CertificateFile = "good.pfx";
            _ = t.Network.ConnectAsync();
            await server.Accept();
            await t.Until(() => t.Network.IsConnected, "again");
            Assert.Equal(1, Told());
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    });
}
