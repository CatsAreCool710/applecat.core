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

using System.Net;
using System.Text.RegularExpressions;
using AppleCat.Irc;
using AppleCat.Irc.Net;
using AppleCat.Irc.Session;

namespace AppleCat.Core;

/// <summary>Which of the imported networks to connect to right away.</summary>
public enum ImportConnect
{
    /// <summary>Those that connected by themselves in the other program.</summary>
    Starting,

    /// <summary>All that were imported.</summary>
    All,

    /// <summary>None of them.</summary>
    None,
}

/// <summary>What came of importing networks.</summary>
public sealed class ImportResult
{
    private readonly List<(ChatNetwork Network, bool Starts, bool HasMoved, List<string> Joins, bool IsHeld)> _all = [];

    /// <summary>Every network that was added, or that something was added to.</summary>
    public IReadOnlyList<ChatNetwork> Networks => [.. _all.Select(n => n.Network).Distinct()];

    /// <summary>What to tell the user.</summary>
    public string Text { get; internal set; } = "";

    /// <summary>Connects to them. One that got another way to its network connects anew, and one that is connected joins its new channels.</summary>
    public async Task ConnectAsync(ImportConnect which = ImportConnect.Starting)
    {
        foreach (var (network, starts, hasMoved, joins, isHeld) in _all.ToList())
        {
            if (which == ImportConnect.None || (which == ImportConnect.Starting && !starts) || !network.App.Networks.Contains(network))
            {
                continue;
            }

            if (isHeld && !network.IsConnected)
            {
                // It would go without the proxy that it had. The user can still do that.
                continue;
            }

            if (hasMoved && network.State != ConnectionState.Disconnected)
            {
                await network.DisconnectAsync();
            }

            if (network.State == ConnectionState.Disconnected)
            {
                await network.ConnectAsync();
            }
            else if (network.IsConnected)
            {
                await network.JoinAsync([.. joins.Select(channel => new ChannelToJoin(channel))]);
            }
        }
    }

    internal void Add(ChatNetwork network, bool starts, bool hasMoved, List<string> joins, bool isHeld) => _all.Add((network, starts, hasMoved, joins, isHeld));

    internal bool WillConnect(ImportConnect which) => which != ImportConnect.None && _all.Exists(n => (which == ImportConnect.All || n.Starts) && !n.IsHeld);
}

/// <summary>Putting imported networks together with those that are there, so that none is there twice.</summary>
public static partial class Importing
{
    private const string ItsCertificate = "your certificate";

    /// <summary>What importing a network would do.</summary>
    /// <param name="Target">The one of the user's networks that it goes into, or null for a new one.</param>
    /// <param name="IsFresh">That one was never used, so it becomes the imported one altogether.</param>
    /// <param name="Config">The settings afterwards.</param>
    /// <param name="Gains">What the target gets that it lacks.</param>
    /// <param name="Moves">It is reached another way from then on, through a bouncer.</param>
    /// <param name="Holds">The network that goes there in another way already, so that this one shouldn't connect by itself.</param>
    /// <param name="Leaves">What wasn't taken, and why, for the user.</param>
    /// <param name="Held">Why it doesn't connect by itself.</param>
    private sealed record Plan(ChatNetwork? Target, bool IsFresh, NetworkConfig Config, Dictionary<string, string> Secrets, List<string> Gains, List<string> Joins, bool Moves, ChatNetwork? Holds, string Leaves = "", Hold Held = Hold.No);

    /// <summary>Who logs in to a bouncer, and for which of its networks.</summary>
    internal sealed record BouncerPlace(string User, string Network);

    /// <summary>Adds networks, or adds what they have to those that are there already.</summary>
    public static ImportResult AddAll(ChatApp app, IReadOnlyCollection<ImportedNetwork> networks, ImportConnect connects = ImportConnect.Starting)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(networks);
        var result = new ImportResult();
        // Taking over the first network can fill in the nick of all the others.
        var untouched = app.Networks.Where(IsFresh).ToHashSet();
        HashSet<ChatNetwork> taken = [];
        List<ImportedNetwork> added = [];
        List<string> told = [];
        List<(Hold Hold, ChatNetwork Network, string? LostLogin)> held = [];
        foreach (var network in networks.Select(n => Settle(app, n)).ToList())
        {
            var plan = PlanFor(app, network, taken, untouched.Contains);
            var before = plan.Target?.Title;
            var its = Carry(app, network, plan);
            var gains = plan.Gains.Where(g => g != ItsCertificate || !network.LacksCertificate).ToList();
            taken.Add(its);
            untouched.Remove(its);

            // Its certificate could only be read now.
            var hold = plan.Held | (plan.Target is null || plan.IsFresh ? HoldOf(app, network, null) & (its.Config.Login == LoginKind.None ? Hold.Login : Hold.No) : Hold.No);
            result.Add(its, its.Config.ConnectAtStart && network.Config.ConnectAtStart, plan.Moves, plan.Joins, hold != Hold.No);
            if (hold != Hold.No)
            {
                held.Add((hold, its, network.LostLogin));
                its.Config.ConnectAtStart = false;
                app.SaveSoon();
            }

            // What is told of it is what became of it.
            network.Config.ConnectAtStart &= its.Config.ConnectAtStart;
            if (plan.Target is null || plan.IsFresh)
            {
                added.Add(network);
            }
            else
            {
                told.Add((gains.Count == 0 ? $"{before} has everything already" : $"{before} was there already and got {Wording.And(gains)}")
                    + (gains.Count < plan.Gains.Count ? $". The certificate couldn't be read for {before}" : ""));
            }

            if (plan.Leaves.Length > 0)
            {
                told.Add(plan.Leaves);
            }

            if (plan.Target is null || plan.IsFresh || plan.Gains.Count > 0)
            {
                told.AddRange(network.Losses);
            }

            if (plan.Holds is { } other)
            {
                told.Add(other.Config.Bouncer != BouncerKind.None ? $"{its.Title} doesn't connect by itself, as {other.Title} goes through your bouncer already"
                    : $"{its.Title} goes to your bouncer without encryption. {other.Title} is encrypted, so it stays as it is, and {its.Title} doesn't connect by itself");
            }
        }

        told.AddRange(Told(held));
        var how = connects == ImportConnect.All && !result.WillConnect(connects) ? ImportConnect.None : connects;
        result.Text = string.Join(". ", (added.Count > 0 ? [Told(added, how)] : Array.Empty<string>()).Concat(told));
        if (added.Count == 0 && result.WillConnect(connects) && result.Networks.Any(n => !n.IsConnected))
        {
            result.Text += ". Connecting now";
        }

        return result;
    }

    /// <summary>What importing it would do to a network that is there, for a list to choose from, or empty when it is new.</summary>
    public static string Fate(ChatApp app, ImportedNetwork network)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(network);
        return Doubt(app, network) is { } doubt ? $"asks what {doubt.Host} is"
            : PlanFor(app, Settle(app, network)) is not { Target: { } target, IsFresh: false } plan ? ""
            : plan.Gains.Count == 0 ? "in your networks already" : $"adds {Wording.And(plan.Gains)} to {target.Title}";
    }

    private static ChatNetwork Carry(ChatApp app, ImportedNetwork network, Plan plan)
    {
        var (config, secrets) = (plan.Config, plan.Secrets);
        if (plan.Target is { } target)
        {
            if (!plan.IsFresh && plan.Gains.Count == 0)
            {
                return target;
            }

            if (plan.IsFresh || target.Config.CertificateFile.Length == 0)
            {
                TakeCertificate(app, network, config, secrets);
            }

            NetworkEdits.Change(target, config, secrets, config.AcceptedCertificates.Count > 0 ? config.AcceptedCertificates : null);
            return target;
        }

        var name = config.ToString();
        for (var i = 2; app.Networks.Any(n => n.Title.Equals(config.ToString(), StringComparison.OrdinalIgnoreCase)); i++)
        {
            config.Name = $"{name} ({i})";
        }

        TakeCertificate(app, network, config, secrets);
        return NetworkEdits.Add(app, config, secrets);
    }

    private static Plan PlanFor(ChatApp app, ImportedNetwork network, HashSet<ChatNetwork>? taken = null, Func<ChatNetwork, bool>? unused = null)
    {
        unused ??= IsFresh;
        var target = TargetOf(app, network, taken, unused);
        var isFresh = target is not null && unused(target);
        var its = network.Config;
        if (target is not null && !isFresh)
        {
            return Merge(target, network);
        }

        var held = HoldOf(app, network, null);
        var config = its.Copy();
        config.ConnectAtStart &= held == Hold.No;
        config.Id = target?.Config.Id ?? its.Id;
        config.Name = config.Name.Length > 0 ? config.Name : target?.Config.Name ?? "";
        config.Nick = config.Nick.Length > 0 ? config.Nick : target?.Config.Nick is { Length: > 0 } nick ? nick : app.UsualNick;
        if (config.AcceptedCertificates.Count == 0)
        {
            // Another of the bouncer's networks is at the same place, with the same certificate.
            config.AcceptedCertificates = [.. app.Networks.Where(n => n.Config.Host.Equals(config.Host, StringComparison.OrdinalIgnoreCase) && n.Config.Port == config.Port)
                .SelectMany(n => n.Config.AcceptedCertificates).Distinct()];
        }

        // Going there both ways at once would have two with the same nick.
        var place = PlaceOf(network);
        var other = config.ConnectAtStart ? app.Networks.FirstOrDefault(n => n != target && taken?.Contains(n) != true && (place is null
            ? n.Config.Bouncer != BouncerKind.None && n.Config.BouncerNetwork.Length > 0 && CommonNetworks.IsNetwork(config, n.Config.BouncerNetwork, null)
            : n.Config is { Bouncer: BouncerKind.None, ConnectAtStart: true } && !network.IsMeantAsBouncer && WouldExpose(n.Config, its) && IsThatOf(n.Config, place, its))) : null;
        config.ConnectAtStart &= other is null;
        return new Plan(target, isFresh, config, network.Secrets.ToDictionary(s => s.Key.Replace(its.Id, config.Id, StringComparison.Ordinal), s => s.Value), [],
            [.. config.Channels.Select(c => c.Name).Where(c => NetworkEdits.JoinsOnConnect(config, c))], Moves: false, other, Held: held);
    }

    /// <summary>The user's network that this is, or null when it isn't there.</summary>
    /// <param name="taken">Those that came with the same import. Two that the user had there are two here.</param>
    /// <param name="unused">Which entries were untouched before importing.</param>
    private static ChatNetwork? TargetOf(ChatApp app, ImportedNetwork network, HashSet<ChatNetwork>? taken, Func<ChatNetwork, bool> unused)
    {
        var its = network.Config;
        var place = PlaceOf(network);
        bool IsCalledSo(ChatNetwork n) => n.Title.Equals(its.ToString(), StringComparison.OrdinalIgnoreCase);
        bool IsOneAccount(ChatNetwork n) => its.Account.Length == 0 || n.Config.Account.Length == 0 || its.Account.Equals(n.Config.Account, StringComparison.OrdinalIgnoreCase);
        bool IsThere(ChatNetwork n)
        {
            var own = PlaceOf(n.Config, name => app.Secrets.Find(name));
            return (own is null) == (place is null)
                && (place is null || n.Config.Bouncer == BouncerKind.None || its.Bouncer == BouncerKind.None || n.Config.Bouncer == its.Bouncer)
                && n.Config.Servers.Any(s => its.Servers.Any(o => s.Host.Equals(o.Host, StringComparison.OrdinalIgnoreCase)
                    && (!IsLocal(s.Host) || s.PortIn(n.Config.UseTls) == o.PortIn(its.UseTls)
                        || (place is not null && s.IsEncrypted(n.Config.UseTls) != o.IsEncrypted(its.UseTls)))))
                && (place is null ? IsOneAccount(n) : own!.Network.Equals(place.Network, StringComparison.OrdinalIgnoreCase)
                    && (own.User.Length == 0 || place.User.Length == 0 || own.User.Equals(place.User, StringComparison.OrdinalIgnoreCase)));
        }

        // A bouncer's network that is in the list as reached directly goes through the bouncer instead,
        // as it did there. One that didn't connect by itself there changes nothing that is in use.
        bool IsReached(ChatNetwork n) => PlaceOf(n.Config, name => app.Secrets.Find(name)) is null && (place is null
            ? (IsOneAccount(n) && !IsLocal(its.Host) && CommonNetworks.IsCommon(n.Config) && IsRelated(n.Config, its.Host)) || (network.OwnHosts.Contains(its.Host) && CommonNetworks.IsNetwork(n.Config, its.Name, null))
            : (unused(n) || network.IsMeantAsBouncer || (its.ConnectAtStart && !WouldExpose(n.Config, its))) && !IsLocal(n.Config.Host) && IsThatOf(n.Config, place, its));

        ChatNetwork? Best(Func<ChatNetwork, bool> fits) => app.Networks.Where(n => fits(n) && (taken?.Contains(n) != true || IsCalledSo(n)))
            .OrderBy(unused).ThenByDescending(IsCalledSo).FirstOrDefault();
        return Best(IsThere) ?? Best(IsReached);
    }

    private static bool IsThatOf(NetworkConfig config, BouncerPlace place, NetworkConfig its) =>
        CommonNetworks.IsNetwork(config, place.Network, null) || CommonNetworks.IsNetwork(config, its.Name, null);

    /// <summary>Whether what is said on an encrypted network would go over the internet without encryption that way.</summary>
    private static bool WouldExpose(NetworkConfig config, NetworkConfig its) => config.UseTls && !its.UseTls && !IsLocal(its.Host);

    /// <summary>
    /// Whether a server can be one of a network by its address. A name says nothing, as anyone can
    /// give one, and another server of a network gets its passwords when the first is gone.
    /// </summary>
    private static bool IsRelated(NetworkConfig config, string host) => CommonNetworks.IsNetwork(config, "", host)
        || config.Servers.Any(s => SiteOf(s.Host) is { } site && site.Equals(SiteOf(host), StringComparison.OrdinalIgnoreCase));

    /// <summary>What someone owns of an address, such as example.org or example.co.uk, or null for a number.</summary>
    private static string? SiteOf(string host)
    {
        var parts = host.Trim().TrimEnd('.').Split('.');
        var own = parts is [.., { Length: <= 3 }, { Length: 2 }] ? 3 : 2;
        return Uri.CheckHostName(host.Trim('[', ']')) is UriHostNameType.IPv4 or UriHostNameType.IPv6 || parts.Length < own ? null : string.Join('.', parts[^own..]);
    }

    /// <summary>What is set here stays, and what is missing comes from there.</summary>
    private static Plan Merge(ChatNetwork target, ImportedNetwork network)
    {
        var app = target.App;
        var (its, config) = (network.Config, target.Config.Copy());
        Dictionary<string, string> secrets = [];
        List<string> gains = [];
        List<string> leaves = [];
        var mayTake = true;
        string? Its(string name) => network.Secrets.GetValueOrDefault(name);
        bool Lacks(string name) => string.IsNullOrEmpty(app.Secrets.Find(name));
        void Take(string to, string? secret)
        {
            if (mayTake && !string.IsNullOrEmpty(secret))
            {
                secrets[to] = secret;
            }
        }

        var moves = its.Bouncer != BouncerKind.None && config.Bouncer == BouncerKind.None;
        if (moves)
        {
            // The ways around the bouncer go too.
            foreach (var old in config.Servers)
            {
                secrets[NetworkEdits.PasswordName(config, old)] = "";
            }

            (config.Host, config.Port, config.UseTls, config.ServerOptions, config.OtherServers) = (its.Host, its.Port, its.UseTls, its.ServerOptions, [.. its.OtherServers]);
            (config.Bouncer, config.BouncerUser, config.BouncerNetwork, config.Login) = (its.Bouncer, its.BouncerUser, its.BouncerNetwork, LoginKind.None);
            config.Device = its.Device;
            Take(Core.Secrets.Bouncer(config.Id), Its(Core.Secrets.Bouncer(its.Id)));
            gains.Add($"your bouncer at {its.Host}");
        }
        else
        {
            if (!config.UseTls && its.UseTls && config.Host.Equals(its.Host, StringComparison.OrdinalIgnoreCase))
            {
                // Otherwise its passwords would go there without it.
                (config.Port, config.UseTls) = (its.Port, true);
                gains.Add("encryption");
            }

            // A network that is encrypted now doesn't get a server that isn't.
            var isNew = its.Servers.Where(s => !config.Servers.Any(o => o.Host.Equals(s.Host, StringComparison.OrdinalIgnoreCase)) && (s.IsEncrypted(its.UseTls) || !config.UseTls)).ToList();
            if (isNew.Where(s => !network.OwnHosts.Contains(s.Host) && !IsRelated(config, s.Host)).ToList() is { Count: > 0 } foreign)
            {
                isNew.RemoveAll(foreign.Contains);
                leaves.Add($"{Wording.And(foreign.ConvertAll(s => s.Host))} {(foreign.Count == 1 ? "wasn't" : "weren't")} added to {target.Title}, as the address isn't like its own. /server add adds one");
            }

            foreach (var server in isNew)
            {
                var full = server with { Port = server.PortIn(its.UseTls), UsesTls = server.IsEncrypted(its.UseTls) };
                config.OtherServers.Add(full.ToString());
                Take(NetworkEdits.PasswordName(config, full), Its(NetworkEdits.PasswordName(its, server)));
            }

            if (isNew.Count > 0)
            {
                gains.Add(Wording.Count(isNew.Count, "server", "servers"));
            }

            mayTake = config.UseTls || !its.UseTls || IsLocal(config.Host);
            if (!mayTake && (network.Secrets.Count > 0 || its.CommandsOnConnect.Count > 0))
            {
                leaves.Add($"Passwords and commands weren't added to {target.Title}, as they were for a server with encryption, and it has none");
            }

            var (own, from) = config.Bouncer != BouncerKind.None ? (Core.Secrets.Bouncer(config.Id), Core.Secrets.Bouncer(its.Id)) : (Core.Secrets.Server(config.Id), Core.Secrets.Server(its.Id));
            if (mayTake && Its(from) is { Length: > 0 } password && Lacks(own) && config.Host.Equals(its.Host, StringComparison.OrdinalIgnoreCase))
            {
                secrets[own] = password;
                gains.Add(config.Bouncer != BouncerKind.None ? "the bouncer's password" : "the server's password");
            }
        }

        if (mayTake && config.Bouncer == BouncerKind.None && Its(Core.Secrets.Account(its.Id)) is { Length: > 0 } login
            && (config.Login == LoginKind.None || (config.Login == LoginKind.Password && Lacks(Core.Secrets.Account(config.Id)))))
        {
            (config.Login, config.Account) = (its.Login, config.Account.Length > 0 ? config.Account : its.Account);
            secrets[Core.Secrets.Account(config.Id)] = login;
            gains.Add("your account");
        }

        if (network.Certificate is not null && config.CertificateFile.Length == 0)
        {
            gains.Add(ItsCertificate);
        }

        if (its.AcceptedCertificates.Except(config.AcceptedCertificates).ToList() is { Count: > 0 } trusted

            // Only that one is trusted from then on, so a network that connects without it doesn't get it.
            && (moves || (config.Host.Equals(its.Host, StringComparison.OrdinalIgnoreCase) && (config.SeenUpTo is null || trusted.Contains(target.RefusedCertificate ?? "")))))
        {
            config.AcceptedCertificates.AddRange(trusted);
            gains.Add("the certificate that it trusts");
        }

        List<string> joins = [];
        var commands = 0;
        foreach (var channel in its.Channels)
        {
            if (config.Channels.Find(c => c.Name.Equals(channel.Name, StringComparison.OrdinalIgnoreCase)) is not { Keeping: not ChannelKeeping.ForNow } known)
            {
                channel.HasKey &= mayTake;
                channel.HasKey |= config.Channels.RemoveAll(c => c.HasKey && c.Name.Equals(channel.Name, StringComparison.OrdinalIgnoreCase)) > 0;
                config.Channels.RemoveAll(c => c.Name.Equals(channel.Name, StringComparison.OrdinalIgnoreCase));
                config.Channels.Add(channel);
                NetworkEdits.SetJoinsOnConnect(config, channel.Name, NetworkEdits.JoinsOnConnect(its, channel.Name));
                Take(Core.Secrets.ChannelKey(config.Id, channel.Name), Its(Core.Secrets.ChannelKey(its.Id, channel.Name)));
                Take(Core.Secrets.ChannelCommand(config.Id, channel.Name), Its(Core.Secrets.ChannelCommand(its.Id, channel.Name)));
                joins.Add(channel.Name);
                commands += mayTake && Its(Core.Secrets.ChannelCommand(its.Id, channel.Name)) is not null ? 1 : 0;
            }
            else if (mayTake && !known.HasKey && Its(Core.Secrets.ChannelKey(its.Id, channel.Name)) is { Length: > 0 } key)
            {
                known.HasKey = true;
                secrets[Core.Secrets.ChannelKey(config.Id, known.Name)] = key;
                gains.Add($"the key of {known.Name}");
            }
        }

        if (joins.Count > 0)
        {
            gains.Add(Wording.Count(joins.Count, "channel", "channels") + (commands > 0 ? " with commands on joining" : ""));
        }

        if (mayTake && config.CommandsOnConnect.Count == 0 && its.CommandsOnConnect.Count > 0)
        {
            config.CommandsOnConnect = [.. its.CommandsOnConnect];
            gains.Add("commands on connecting");
        }

        config.Nick = config.Nick.Length > 0 ? config.Nick : its.Nick.Length > 0 ? its.Nick : app.UsualNick;
        if (config.OtherNicks.Count == 0 && its.OtherNicks.Count > 0)
        {
            config.OtherNicks = [.. its.OtherNicks];
            gains.Add("alternate nicks");
        }

        if (config.RealName.Length == 0 && its.RealName.Length > 0)
        {
            config.RealName = its.RealName;
            gains.Add("your real name");
        }

        // One that is in use goes on as it is, but the file doesn't make it connect by itself.
        var held = HoldOf(app, network, target);
        if (!IsNew(target))
        {
            leaves.AddRange((held & Hold.Proxy) != 0 ? [$"{target.Title} went through a proxy there, and goes on without one here"] : Array.Empty<string>());
            leaves.AddRange((held & Hold.Login) != 0 ? [$"{target.Title} logged in {network.LostLogin}"] : Array.Empty<string>());
        }

        if (held == Hold.No && its.ConnectAtStart && !config.ConnectAtStart)
        {
            config.ConnectAtStart = true;
            gains.Add("connecting when AppleCat starts");
        }

        return new Plan(target, false, config, secrets, gains, [.. joins.Where(c => NetworkEdits.JoinsOnConnect(its, c))], moves, null, string.Join(". ", leaves), IsNew(target) ? held : Hold.No);
    }

    /// <summary>Nothing about it is the user's yet, so nothing is lost when it becomes another.</summary>
    private static bool IsFresh(ChatNetwork network) => IsUntouched(network) && network.Config is { ConnectAtStart: false, Bouncer: BouncerKind.None, ProxyUse: ProxyUse.Default, CommandsOnConnect.Count: 0, CertificateFile.Length: 0 }
        && string.IsNullOrEmpty(network.App.Secrets.Find(Core.Secrets.Server(network.Config.Id)));

    private static BouncerPlace? PlaceOf(ImportedNetwork network) => PlaceOf(network.Config, name => network.Secrets.GetValueOrDefault(name));

    /// <summary>Which of a bouncer's networks this is, also when it isn't set up as a bouncer, or null when it goes there directly.</summary>
    internal static BouncerPlace? PlaceOf(NetworkConfig config, Func<string, string?> secret)
    {
        if (config.Bouncer != BouncerKind.None)
        {
            return new(config.BouncerUser, config.BouncerNetwork);
        }

        var password = secret(Core.Secrets.Server(config.Id)) ?? "";
        return ReadLogin(password, config) is { } its ? new(its.User, its.Network)
            : config.Login == LoginKind.Password && WithNetwork().Match(config.Account) is { Success: true } account ? new(account.Groups["user"].Value, account.Groups["network"].Value)
            : password.Length > 0 && WithNetwork().Match(config.UserName) is { Success: true } user ? new(user.Groups["user"].Value, user.Groups["network"].Value) : null;
    }

    /// <summary>
    /// The login of a bouncer that is written into a server password, as user@device/network:password.
    /// Without a network, a name and password can also be for an account, so then the names have to tell.
    /// </summary>
    private static (string User, string Device, string Network, string Password)? ReadLogin(string password, NetworkConfig config) =>
        InPassword().Match(password) is { Success: true } its && (its.Groups["network"].Success || SoundsLikeBouncer().IsMatch(config.Name) || SoundsLikeBouncer().IsMatch(config.Host))
            ? (its.Groups["user"].Value, its.Groups["device"].Value, its.Groups["network"].Value, its.Groups["password"].Value) : null;

    /// <summary>Which of the servers of a network belong together. Those that go through a bouncer and those that don't are kept apart.</summary>
    private static string PartOf(string name, string host, string password, string account) =>
        ReadLogin(password, new NetworkConfig { Name = name, Host = host }) is { } its ? $"{its.User}/{its.Network}".ToUpperInvariant()
        : InPassword().IsMatch(password) && IsLocal(host) ? "\0local"
        : WithNetwork().IsMatch(account) && !CommonNetworks.IsCommonHost(host) ? account.ToUpperInvariant() : "";

    /// <summary>
    /// Sets one that logs in to a bouncer up as that, so that it never goes around it. What isn't
    /// certain stays the way it was there, which works as well.
    /// </summary>
    private static void SetUpBouncer(ImportedNetwork network)
    {
        var config = network.Config;
        if (config.Bouncer != BouncerKind.None)
        {
            return;
        }

        var name = Core.Secrets.Server(config.Id);
        if (network.Secrets.GetValueOrDefault(name) is { } whole && ReadLogin(whole, config) is { } its)
        {
            // Other servers with a login of their own, or that are the network itself, are ways around it.
            string Of(ServerEntry s) => network.Secrets.GetValueOrDefault(NetworkEdits.PasswordName(config, s)) ?? "";
            foreach (var server in config.Servers.Skip(1).ToList())
            {
                var password = Of(server);
                if (CommonNetworks.IsCommonHost(server.Host) || (password.Length > 0 && password != whole))
                {
                    config.OtherServers.RemoveAll(s => ServerEntry.Read(s) == server);
                }

                network.Secrets.Remove(NetworkEdits.PasswordName(config, server));
            }

            network.Secrets.Remove(name);
            (config.Bouncer, config.BouncerUser, config.BouncerNetwork) = (BouncerKind.Znc, its.User, its.Network);
            config.Device = its.Device;
            network.Secrets[Core.Secrets.Bouncer(config.Id)] = its.Password;
        }
        else if (config.Login == LoginKind.Password && ForSoju().Match(config.Account) is { Success: true } account && !CommonNetworks.IsCommonHost(config.Host)
            && network.Secrets.Remove(Core.Secrets.Account(config.Id), out var password))
        {
            (config.Bouncer, config.BouncerUser, config.BouncerNetwork) = (BouncerKind.Soju, account.Groups["user"].Value, account.Groups["network"].Value);
            (config.Device, config.Account) = (account.Groups["device"].Value, "");
            network.Secrets[Core.Secrets.Bouncer(config.Id)] = password;
        }
        else
        {
            return;
        }

        // The bouncer logs in to the network, not we.
        (config.Login, network.LogsInWithCertificate, network.LacksPassword, network.IsOwn) = (LoginKind.None, false, false, true);
        config.Name = config.Name.Length > 0 ? config.Name : config.BouncerNetwork;
    }

    /// <summary>Somewhere close by, such as a bouncer on this computer or one end of a tunnel. What is there shows only from the port.</summary>
    internal static bool IsLocal(string host)
    {
        host = host.Trim().TrimEnd('.').ToLowerInvariant();
        if (IPAddress.TryParse(host.Trim('[', ']'), out var address))
        {
            address = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
            return IPAddress.IsLoopback(address) || address.IsIPv6LinkLocal || address.IsIPv6UniqueLocal || (address.GetAddressBytes() is { Length: 4 } b
                && (b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and < 32) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254) || (b[0] == 100 && b[1] is >= 64 and < 128)));
        }

        return !host.Contains('.', StringComparison.Ordinal) || host[host.LastIndexOf('.')..] is ".localhost" or ".local" or ".lan" or ".home" or ".internal" or ".arpa" or ".onion"

            // Tailscale's names lead through its own encrypted tunnels.
            || host.EndsWith(".ts.net", StringComparison.Ordinal);
    }

    [GeneratedRegex(@"^(?<user>[^:/@\s]+(?:@[^:/@\s]*\.[^:/@\s]*)?)(?:@(?<device>[^:/@\s]+))?(?:/(?<network>[^:/\s]+))?:(?<password>.+)$")]
    private static partial Regex InPassword();

    [GeneratedRegex(@"^(?<user>[^/@\s]+)(?:@[^/@\s]+)?/(?<network>[^/@\s]+)(?:@[^/@\s]+)?$")]
    private static partial Regex WithNetwork();

    /// <summary>In the order that AppleCat writes it too.</summary>
    [GeneratedRegex(@"^(?<user>[^/@\s]+)/(?<network>[^/@\s]+)(?:@(?<device>[^/@\s]+))?$")]
    private static partial Regex ForSoju();

    [GeneratedRegex(@"znc|bnc|bouncer", RegexOptions.IgnoreCase)]
    private static partial Regex SoundsLikeBouncer();
}
