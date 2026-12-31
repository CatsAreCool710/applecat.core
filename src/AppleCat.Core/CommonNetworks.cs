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

using System.Collections.Frozen;
using AppleCat.Irc.Session;

namespace AppleCat.Core;

/// <summary>The networks that everyone's list starts with, so that they needn't be typed in.</summary>
public static class CommonNetworks
{
    /// <summary>
    /// By name. A host after a * has no certificate that can be trusted, or doesn't encrypt at all, and
    /// is reached without. Each one answered in December 2026.
    /// </summary>
    private static readonly (string Name, string Host)[] All =
    [
        ("2600net", "irc.scuttled.net"),
        ("AfterNET", "irc.afternet.org"),
        ("Aitvaras", "irc.data.lt"),
        ("AlphaChat", "irc.alphachat.net"),
        ("Aniverse", "irc.aniverse.com"),
        ("AnthroChat", "irc.anthrochat.net"),
        ("AustNet", "irc.austnet.org"),
        ("Azzurra", "irc.azzurra.chat"),
        ("BrasIRC", "irc.brasirc.com.br"),
        ("CanterNet", "irc.canternet.org"),
        ("Chat4all", "*irc.chat4all.org"),
        ("ChatJunkies", "irc.chatjunkies.org"),
        ("ChatSpike", "*irc.chatspike.net"),
        ("CnCIRC", "irc.cncirc.net"),
        ("Coolsmile", "irc.coolsmile.net"),
        ("CyberIRC", "irc.cyberirc.org"),
        ("DALnet", "irc.dal.net"),
        ("Darkfasel", "irc.darkfasel.net"),
        ("DarkMyst", "irc.darkmyst.org"),
        ("DarkScience", "irc.darkscience.net"),
        ("Darkworld", "irc.darkworld.network"),
        ("DigitalIRC", "irc.digitalirc.org"),
        ("EfesNet", "irc.efes.net"),
        ("EFnet", "*irc.efnet.org"),
        ("EntropyNet", "irc.entropynet.net"),
        ("EpiKnet", "irc.epiknet.org"),
        ("Ergo", "irc.ergo.chat"),
        ("EsperNet", "irc.esper.net"),
        ("euIRCnet", "irc.euirc.net"),
        ("EuropNet", "irc.europnet.org"),
        ("GameSurge", "*irc.gamesurge.net"),
        ("GeekNode", "irc.geeknode.org"),
        ("GeekShed", "*irc.geekshed.net"),
        ("German-Elite", "irc.german-elite.net"),
        ("GIMPNet", "*irc.gimp.org"),
        ("GlobalGamers", "*irc.globalgamers.net"),
        ("hackint", "irc.hackint.org"),
        ("Hashmark", "irc.hashmark.net"),
        ("HybridIRC", "irc.hybridirc.com"),
        ("Indymedia", "irc.indymedia.org"),
        ("Interlinked", "irc.interlinked.me"),
        ("IRC-Hispano", "*irc.irc-hispano.org"),
        ("IRC-Nerds", "irc.irc-nerds.net"),
        ("IRC2.hu", "irc.irc2.hu"),
        ("IRC4Fun", "irc.irc4fun.net"),
        ("IRCnet", "*open.ircnet.net"),
        ("IRCsource", "*irc.ircsource.net"),
        ("IrcWorld", "irc.ircworld.org"),
        ("KampungChat", "irc.kampungchat.org"),
        ("KnightIRC", "irc.knightirc.net"),
        ("Kreynet", "irc.krey.net"),
        ("Krstarica", "irc.krstarica.com"),
        ("Libera.Chat", "irc.libera.chat"),
        ("LibertaCasa", "irc.liberta.casa"),
        ("LibraIRC", "irc.librairc.net"),
        ("LinkNet", "irc.link-net.be"),
        ("MagNET", "*irc.perl.org"),
        ("MindForge", "*irc.mindforge.org"),
        ("MIXXnet", "irc.mixxnet.net"),
        ("NullIRC", "irc.nullirc.net"),
        ("OFTC", "irc.oftc.net"),
        ("Orixon", "irc.orixon.org"),
        ("OzOrg", "*irc.oz.org"),
        ("PIRC.pl", "irc.pirc.pl"),
        ("PTirc", "irc.ptirc.org"),
        ("PTnet", "irc.ptnet.org"),
        ("QuakeNet", "*irc.quakenet.org"),
        ("Rezosup", "irc.rezosup.org"),
        ("Rizon", "irc.rizon.net"),
        ("Serenity-IRC", "*irc.serenity-irc.net"),
        ("SimosNap", "irc.simosnap.com"),
        ("SlashNET", "*irc.slashnet.org"),
        ("Snoonet", "irc.snoonet.org"),
        ("SorceryNet", "*irc.sorcery.net"),
        ("SpotChat", "irc.spotchat.org"),
        ("ST-City", "irc.st-city.net"),
        ("Stormux", "irc.stormux.org"),
        ("SwiftIRC", "irc.swiftirc.net"),
        ("synIRC", "irc.synirc.net"),
        ("TechNet", "irc.technet.chat"),
        ("Techtronix", "irc.techtronix.net"),
        ("tilde.chat", "irc.tilde.chat"),
        ("TripSit", "irc.tripsit.me"),
        ("TURLINet", "irc.servx.org"),
        ("Undernet", "*irc.undernet.org"),
        ("Xertion", "irc.xertion.org"),
    ];

    /// <summary>Those that the list had at first. The user may have removed some since.</summary>
    private static readonly FrozenSet<string> First = new[]
    {
        "irc.stormux.org", "irc.afternet.org", "irc.libera.chat", "irc.rizon.net", "irc.undernet.org", "irc.efnet.org", "irc.quakenet.org", "irc.dal.net",
    }.ToFrozenSet();

    private static readonly FrozenSet<string> Hosts = All.Select(n => n.Host.TrimStart('*')).ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    public static int Count => All.Length;

    /// <summary>One that came with AppleCat and that the user never did anything with.</summary>
    internal static bool IsUnused(ChatNetwork network) => IsUnused(network, "");

    /// <summary>For setup, which fills in the usual nick on every network.</summary>
    public static bool IsUnused(ChatNetwork network, string usualNick)
    {
        ArgumentNullException.ThrowIfNull(network);
        return !network.IsShown && !network.Config.ConnectAtStart && Hosts.Contains(network.Config.Host) && Importing.IsUntouched(network, usualNick);
    }

    /// <summary>The original settings for that network, with the same id for comparison.</summary>
    internal static NetworkConfig? Original(NetworkConfig network)
    {
        var at = Array.FindIndex(All, n => n.Host.TrimStart('*').Equals(network.Host, StringComparison.OrdinalIgnoreCase));
        if (at < 0)
        {
            return null;
        }

        var original = Make(All[at]);
        original.Id = network.Id;
        return original;
    }

    /// <summary>The settings for one that is new in the list, or null when none is called that.</summary>
    internal static NetworkConfig? Named(string name)
    {
        var at = Array.FindIndex(All, n => n.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        return at < 0 ? null : Make(All[at]);
    }

    /// <summary>Adds those that aren't there, once. Any that the user removes later stay away.</summary>
    internal static Settings AddTo(Settings settings)
    {
        if (settings.Version < 6)
        {
            var isNew = settings.Version < 2;
            foreach (var network in settings.Networks.Where(IsAsAtFirst))
            {
                // These were in the list with encryption that they don't have, and never connected.
                (network.UseTls, network.Port) = (false, 6667);
            }

            // A network that goes through a bouncer needn't be there a second time, never used.
            settings.Networks.RemoveAll(c => c is { Bouncer: BouncerKind.None, ConnectAtStart: false, SeenUpTo: null, Login: LoginKind.None, Channels.Count: 0, Conversations.Count: 0 }
                && Hosts.Contains(c.Host) && settings.Networks.Exists(n => n.Bouncer != BouncerKind.None && IsSame(n, c)));
            settings.Networks.AddRange(All.Select(Make)
                .Where(c => (isNew || !First.Contains(c.Host)) && !settings.Networks.Exists(n => IsSame(n, c)))
                .ToList());
            settings.Version = Math.Max(settings.Version, 2);
        }

        return settings;
    }

    private static NetworkConfig Make((string Name, string Host) one) => one.Host is ['*', .. var host]
        ? new() { Name = one.Name, Host = host, UseTls = false, Port = 6667, ConnectAtStart = false }
        : new() { Name = one.Name, Host = one.Host, ConnectAtStart = false };

    /// <summary>The user's own entry for a network can be another of its servers, or go through a bouncer.</summary>
    private static bool IsSame(NetworkConfig own, NetworkConfig common) => own.Bouncer != BouncerKind.None
        ? own.BouncerNetwork.Length > 0 && IsNetwork(common, own.BouncerNetwork, null)
        : own.Host.Equals(common.Host, StringComparison.OrdinalIgnoreCase) || own.Name.Equals(common.Name, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether an entry is for the network that a bouncer calls so and reaches at a server. People
    /// write "libera" for Libera.Chat, and a network's servers are all under one name.
    /// </summary>
    internal static bool IsNetwork(NetworkConfig entry, string name, string? host)
    {
        static string Bare(string text) => new string([.. text.Where(char.IsLetterOrDigit)]).ToLowerInvariant();

        // "libera.chat" of irc.libera.chat.
        static string Domain(string host) => host.Split('.') is { Length: > 2 } parts ? string.Join('.', parts[1..]) : host;
        static bool IsUnder(string host, string domain) => host.Equals(domain, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);

        var isCommon = Hosts.Contains(entry.Host);
        var called = Bare(name);
        return (called.Length > 0 && (called == Bare(entry.ToString()) || (isCommon && called == Bare(Domain(entry.Host).Split('.')[0]))))
            || (host is { Length: > 0 } && (entry.Servers.Any(s => s.Host.Equals(host, StringComparison.OrdinalIgnoreCase)) || (isCommon && IsUnder(host, Domain(entry.Host)))));
    }

    internal static bool SameKnownNetwork(string first, string second) => Hosts.Any(host =>
    {
        var common = new NetworkConfig { Host = host };
        return IsNetwork(common, "", first) && IsNetwork(common, "", second);
    });

    /// <summary>Whether it is one of the well-known networks, at its usual server.</summary>
    internal static bool IsCommon(NetworkConfig entry) => Hosts.Contains(entry.Host);

    /// <summary>Whether it is what people call a well-known network.</summary>
    internal static bool IsCommonName(string name) => All.Any(c => IsNetwork(new NetworkConfig { Name = c.Name, Host = c.Host.TrimStart('*') }, name, null));

    /// <summary>The well-known network at this server, even if another server is in the list.</summary>
    internal static NetworkConfig? KnownAt(string host) => All.Select(Make).FirstOrDefault(c => IsNetwork(c, "", host));

    /// <summary>Whether a server is one of a well-known network.</summary>
    internal static bool IsCommonHost(string host) => Hosts.Any(h => IsNetwork(new NetworkConfig { Host = h }, "", host));

    private static bool IsAsAtFirst(NetworkConfig network) => network is { UseTls: true, Port: 6697, ConnectAtStart: false, Account.Length: 0 }
        && First.Contains(network.Host) && All.Any(c => c.Host == "*" + network.Host && c.Name == network.Name);
}
