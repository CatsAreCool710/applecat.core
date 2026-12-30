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
using AppleCat.Irc.Net;
using AppleCat.Irc.Session;

namespace AppleCat.Core;

/// <summary>
/// Which proxy the networks of another program went through. One that went through a proxy never
/// connects without it by itself, as the network would see the user's address then.
/// </summary>
public static partial class Importing
{
    private const int MostBeside = 50;
    private const int LargestBeside = 2_000_000;

    /// <param name="Kind">Null for one that AppleCat doesn't know.</param>
    private sealed record FoundProxy(ProxyKind? Kind, string Host, int Port, string User, string Password);

    /// <summary>The proxies in one or more files of a program, which can be in another one than its networks.</summary>
    private sealed class FoundProxies
    {
        public Dictionary<string, FoundProxy> Named { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>That of the whole program, or null when it uses none.</summary>
        public FoundProxy? ForAll { get; private set; }

        /// <summary>One of the files says whether there is one for the whole program.</summary>
        public bool KnowsForAll { get; private set; }

        /// <summary>Reads the lines about proxies, whatever else is in the file.</summary>
        public void Read(string text)
        {
            var section = "";
            Dictionary<string, Dictionary<string, string>> parts = new(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, string> all = [];
            foreach (var line in text.Split('\n').Select(l => l.Trim()))
            {
                if (line is ['[', .., ']'])
                {
                    section = line[1..^1];
                }
                else if (line.IndexOf('=', StringComparison.Ordinal) is > 0 and var at && !line.StartsWith('#'))
                {
                    var (name, value) = (line[..at].Trim(), line[(at + 1)..].Trim());
                    if (section.Length == 0 && name.StartsWith("net_proxy_", StringComparison.Ordinal))
                    {
                        all[name["net_proxy_".Length..]] = value;
                    }
                    else if (section == "proxy" && name.LastIndexOf('.') is > 0 and var dot)
                    {
                        var its = parts.TryGetValue(name[..dot], out var known) ? known : parts[name[..dot]] = [];
                        its[name[(dot + 1)..]] = value is ['"', .., '"'] ? value[1..^1].Replace("\\\"", "\"", StringComparison.Ordinal).Replace("\\\\", "\\", StringComparison.Ordinal) : value;
                    }
                }
            }

            foreach (var (name, its) in parts)
            {
                string Of(string option) => its.GetValueOrDefault(option, "");
                Named[name] = new FoundProxy(Of("type").ToUpperInvariant() switch { "SOCKS5" => ProxyKind.Socks5, "HTTP" => ProxyKind.Http, _ => null },
                    Of("address"), Of("port").Length == 0 ? 3128 : Port(Of("port")), Of("username"), Of("password"));
            }

            if (all.TryGetValue("type", out var type))
            {
                // Its use can be for everything, only for connecting to servers, or only for people.
                KnowsForAll = true;
                string Of(string option) => all.GetValueOrDefault(option, "");
                var needsLogin = Port(Of("auth")) != 0;
                ForAll = type == "0" || Of("use") == "2" ? null
                    : new FoundProxy(type switch { "3" => ProxyKind.Socks5, "4" => ProxyKind.Http, _ => null }, Of("host"), Port(Of("port")), needsLogin ? Of("user") : "", needsLogin ? Of("pass") : "");
            }
        }
    }

    /// <summary>
    /// Some programs keep their proxies in another file of the same folder than their networks. Only
    /// lines about proxies are looked at there, and what can't be read is as if it weren't there.
    /// </summary>
    private static async Task ReadBesideAsync(string path, FoundProxies proxies, CancellationToken cancellation)
    {
        try
        {
            if (Path.GetDirectoryName(Path.GetFullPath(path)) is not { } folder)
            {
                return;
            }

            foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*.conf").Take(MostBeside).Where(f => f.Length is > 0 and < LargestBeside && f.LinkTarget is null).ToList())
            {
                proxies.Read(TextOf(await File.ReadAllBytesAsync(file.FullName, cancellation)).ReplaceLineEndings("\n"));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Then nothing is known of them.
        }
    }

    /// <summary>The network goes through this one here too, or is held when that can't be.</summary>
    private static void SetProxy(ImportedNetwork to, FoundProxy? its)
    {
        var config = to.Config;
        if (its is not { Kind: { } kind, Port: > 0 and < 65536 } || its.Host.Contains("${", StringComparison.Ordinal) || Uri.CheckHostName(its.Host.Trim('[', ']')) == UriHostNameType.Unknown)
        {
            to.LacksProxy = true;
            return;
        }

        (config.ProxyUse, config.ProxyKind, config.ProxyHost, config.ProxyPort) = (ProxyUse.On, kind, its.Host.Trim('[', ']'), its.Port);
        config.ProxyUser = Readable(its.User);
        if (Readable(its.Password) is { Length: > 0 } password)
        {
            to.Secrets[Core.Secrets.Proxy(config.Id)] = password;
        }
        else if (its.Password.Length > 0)
        {
            to.Losses.Add($"The password of the proxy for {config} can't be read here. Set it with /network modify -proxy_password");
        }
    }

    /// <summary>The proxy in the settings of a program that writes a line of its own to it.</summary>
    private static FoundProxy WrittenProxy(string host, string port, string line, string password) =>
        new(line.Contains("HTTP/", StringComparison.OrdinalIgnoreCase) ? ProxyKind.Http : null, host, Port(port), "", password);

    /// <summary>A setting of a phone's backup that says that there is a proxy. None of them can be taken over.</summary>
    private static bool HasProxy(JsonElement network) => network.EnumerateObject().Any(p => p.Name.Contains("proxy", StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind switch
    {
        JsonValueKind.True or JsonValueKind.Object => true,
        JsonValueKind.String => p.Value.GetString()!.ToUpperInvariant() is not ("" or "NONE" or "OFF" or "NO" or "DIRECT" or "DEFAULT" or "SYSTEM"),
        _ => false,
    });

    /// <summary>Why a network that would be imported must not connect by itself.</summary>
    [Flags]
    private enum Hold
    {
        No = 0,

        /// <summary>It went through a proxy there, which isn't here.</summary>
        Proxy = 1,

        /// <summary>It may have, and the file doesn't say so.</summary>
        MaybeProxy = 2,

        /// <summary>It logged in there in a way that didn't come along, so everybody there would see the user's address.</summary>
        Login = 4,
    }

    /// <param name="app">The app that it comes into.</param>
    /// <param name="network">The network of the file.</param>
    /// <param name="target">The one of the user's that gets something of it and otherwise stays as it is, or null.</param>
    private static Hold HoldOf(ChatApp app, ImportedNetwork network, ChatNetwork? target)
    {
        var login = network is { LostLogin: not null, Config: { Login: LoginKind.None, Bouncer: BouncerKind.None } } && target?.Config is null or { Login: LoginKind.None, Bouncer: BouncerKind.None } ? Hold.Login : Hold.No;
        if (target is null)
        {
            return login | (network.LacksProxy ? Hold.Proxy : network.MayLackProxy && !app.Preferences.UsesProxy ? Hold.MaybeProxy : Hold.No);
        }

        // What is chosen here is never changed, also not to the proxy of a file.
        return login | (target.Config.ProxyUse != ProxyUse.Default || app.Preferences.UsesProxy ? Hold.No
            : network.LacksProxy || network.Config.ProxyUse == ProxyUse.On ? Hold.Proxy : network.MayLackProxy ? Hold.MaybeProxy : Hold.No);
    }

    /// <summary>It never connected, so the network doesn't know the user's address yet.</summary>
    private static bool IsNew(ChatNetwork network) => network is { State: ConnectionState.Disconnected, Config.SeenUpTo: null };

    /// <summary>What to tell of networks that are held.</summary>
    private static IEnumerable<string> Told(IReadOnlyList<(Hold Hold, ChatNetwork Network, string? LostLogin)> held)
    {
        foreach (var (hold, network, lost) in held)
        {
            if ((hold & Hold.Proxy) != 0)
            {
                yield return $"{network.Title} went through a proxy that isn't set here, so it doesn't connect by itself. Set the proxy in its settings first";
            }

            if ((hold & Hold.Login) != 0)
            {
                yield return $"{network.Title} logged in {lost}, so it doesn't connect by itself. Set the login in its settings first";
            }
        }

        if (held.Where(h => (h.Hold & Hold.MaybeProxy) != 0).Select(h => h.Network.Title).ToList() is { Count: > 0 } unsure)
        {
            yield return $"The file doesn't say whether {Wording.Names(unsure)} went through a proxy, so {(unsure.Count == 1 ? "it doesn't connect by itself" : "they don't connect by themselves")}. If you use one, set it before you connect";
        }
    }
}
