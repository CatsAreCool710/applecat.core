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

using AppleCat.Irc.Session;

namespace AppleCat.Core;

/// <summary>What a server in an imported file is, when its address doesn't tell.</summary>
public enum ImportAnswer
{
    /// <summary>The user's bouncer, so the network goes through it from then on.</summary>
    Bouncer,

    /// <summary>One of the network's own servers.</summary>
    Server,

    /// <summary>It is added as a network of its own.</summary>
    Apart,

    /// <summary>It isn't imported.</summary>
    Without,
}

/// <summary>Something to ask the user before a network is imported.</summary>
/// <param name="Host">The server that it is about.</param>
/// <param name="Question">What to ask, in whole sentences.</param>
/// <param name="Answers">What can be said to it.</param>
public sealed record ImportDoubt(ImportedNetwork Network, string Host, string Question, IReadOnlyList<ImportAnswer> Answers)
{
    /// <summary>Remembers what the user said. There can be another question after it.</summary>
    public void Answer(ImportAnswer answer) => Network.Answers[Host] = answer;

    /// <summary>An answer in words, for a button.</summary>
    public static string Say(ImportAnswer answer) => answer switch
    {
        ImportAnswer.Bouncer => "It's my bouncer",
        ImportAnswer.Server => "It's one of its servers",
        ImportAnswer.Apart => "Keep it apart",
        _ => "Leave it out",
    };
}

/// <summary>
/// Servers whose address has nothing in common with the network that they are listed under. It can be
/// the user's bouncer, or someone's trap in a file from elsewhere, and only the user knows.
/// </summary>
public static partial class Importing
{
    /// <summary>What to ask about a network before it is imported, or null when nothing is left to ask.</summary>
    public static ImportDoubt? Doubt(ChatApp app, ImportedNetwork network)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(network);
        var its = Settle(app, network);
        var (config, plan) = (its.Config, PlanFor(app, its));
        if (config.Bouncer != BouncerKind.None)
        {
            return plan.Holds is { Config.Bouncer: BouncerKind.None } encrypted && !network.Answers.ContainsKey(config.Host)
                ? new(network, config.Host, $"{config} in the file goes through a bouncer at {config.Host}, without encryption. Your {encrypted.Title} is encrypted. Should it go through that bouncer?",
                    [ImportAnswer.Bouncer, ImportAnswer.Apart])
                : null;
        }

        if (plan is { Target: { } target, IsFresh: false })
        {
            return config.Servers.FirstOrDefault(s => !network.Answers.ContainsKey(s.Host) && !IsRelated(target.Config, s.Host)) is { } foreign
                ? Ask(foreign, target, $"The file has {foreign.Host} as a server of {target.Title}, but the address isn't like its own.", ImportAnswer.Without) : null;
        }

        // The same name at another address. Without an answer there would be two of them.
        if (plan.Target is null && config.Name.Length > 0 && !network.Answers.ContainsKey(config.Host)
            && app.Networks.FirstOrDefault(n => !IsFresh(n) && n.Config.Bouncer == BouncerKind.None && CommonNetworks.IsNetwork(n.Config, config.Name, null) && !IsRelated(n.Config, config.Host)) is { } named)
        {
            return Ask(config.Servers[0], named, $"{config} in the file is at {config.Host}, which isn't like the address of your {named.Title}.", ImportAnswer.Apart);
        }

        return null;

        ImportDoubt? Ask(ServerEntry server, ChatNetwork to, string what, ImportAnswer last)
        {
            var isPlain = to.Config.UseTls && !server.IsEncrypted(config.UseTls);
            List<ImportAnswer> answers = [last];
            if (!isPlain)
            {
                answers.Insert(0, ImportAnswer.Server);
            }

            if (LoginAt(its, server) is not null)
            {
                answers.Insert(0, ImportAnswer.Bouncer);
            }

            // With nothing to choose there is nothing to ask.
            return answers.Count == 1 ? null
                : new(network, server.Host, $"{what}{(isPlain && !IsLocal(server.Host) ? " It has no encryption." : "")} What is it?", answers);
        }
    }

    /// <summary>The network as the user's answers make it. The one that was read stays as it is.</summary>
    private static ImportedNetwork Settle(ChatApp app, ImportedNetwork network)
    {
        var answers = new Dictionary<string, ImportAnswer>(network.Answers, StringComparer.OrdinalIgnoreCase);
        foreach (var server in network.Config.Bouncer == BouncerKind.None ? network.Config.Servers : [])
        {
            // One that is the user's bouncer already, or looks like it, needs no question.
            if (LooksLikeBouncer(network, server) || app.Networks.Any(n => n.Config.Bouncer != BouncerKind.None && n.Config.Host.Equals(server.Host, StringComparison.OrdinalIgnoreCase)))
            {
                answers.TryAdd(server.Host, ImportAnswer.Bouncer);
            }
        }

        if (answers.Count == 0)
        {
            return KindKnownHere(app, network, network);
        }

        var settled = network.Copy();
        var config = settled.Config;
        settled.OwnHosts.UnionWith(answers.Where(a => a.Value == ImportAnswer.Server).Select(a => a.Key));
        if (config.Servers.FirstOrDefault(s => answers.GetValueOrDefault(s.Host, ImportAnswer.Without) == ImportAnswer.Bouncer) is { } bouncer)
        {
            settled.IsMeantAsBouncer = network.Answers.GetValueOrDefault(bouncer.Host, ImportAnswer.Without) == ImportAnswer.Bouncer;
            if (config.Bouncer == BouncerKind.None)
            {
                GoThrough(settled, bouncer);
            }

            return KindKnownHere(app, network, settled);
        }

        if (config.Servers.Any(s => !answers.TryGetValue(s.Host, out var answer) || answer != ImportAnswer.Without))
        {
            Keep(settled, s => !answers.TryGetValue(s.Host, out var answer) || answer != ImportAnswer.Without);
        }

        return settled;
    }

    /// <summary>A name with a network can mean either kind. Use what is already known at that address.</summary>
    private static ImportedNetwork KindKnownHere(ChatApp app, ImportedNetwork original, ImportedNetwork settled)
    {
        var its = settled.Config;
        if (!original.GuessesBouncer || its.Bouncer != BouncerKind.Znc
            || !app.Networks.Any(n => n.Config.Bouncer == BouncerKind.Soju && n.Config.BouncerUser == its.BouncerUser
                && n.Config.Port == its.Port && n.Config.Host.Equals(its.Host, StringComparison.OrdinalIgnoreCase)))
        {
            return settled;
        }

        if (settled == original)
        {
            settled = original.Copy();
        }

        settled.Config.Bouncer = BouncerKind.Soju;
        foreach (var name in new[] { original.Config.Account, original.Config.UserName })
        {
            if (WithNetwork().Match(name) is { Success: true } login && login.Groups["user"].Value == its.BouncerUser
                && login.Groups["network"].Value == its.BouncerNetwork && name.IndexOf('@') is >= 0 and var at)
            {
                settled.Config.Device = name[(at + 1)..].Split('/')[0];
                break;
            }
        }

        return settled;
    }

    /// <summary>Sets a network up to go through one of its servers, when there is a login for that. All others are ways around it.</summary>
    private static void GoThrough(ImportedNetwork network, ServerEntry server)
    {
        if (LoginAt(network, server) is not { } login)
        {
            return;
        }

        var config = network.Config;
        Keep(network, s => s == server);
        network.Secrets.Remove(Core.Secrets.Server(config.Id));
        network.Secrets.Remove(Core.Secrets.Account(config.Id));
        (config.Bouncer, config.BouncerUser, config.BouncerNetwork, config.Device) = (login.Kind, login.User, login.Network, login.Device);
        (config.Login, config.Account) = (LoginKind.None, "");
        (network.LogsInWithCertificate, network.LacksPassword) = (false, false);
        network.Secrets[Core.Secrets.Bouncer(config.Id)] = login.Password;
    }

    /// <summary>
    /// Whether people log in to a server of a network as they do to a bouncer, with a name and a password, though it isn't the
    /// network's own. That says enough for a well-known network, and when several networks of the file go there.
    /// </summary>
    private static bool LooksLikeBouncer(ImportedNetwork network, ServerEntry server) =>
        !CommonNetworks.IsCommonHost(server.Host) && HasBouncerLogin(network, server) && (network.SharedHosts.Contains(server.Host) || CommonNetworks.IsCommonName(network.Config.Name));

    private static bool HasBouncerLogin(ImportedNetwork network, ServerEntry server) =>
        network.Secrets.GetValueOrDefault(NetworkEdits.PasswordName(network.Config, server)) is { Length: > 0 } password
            && (InPassword().IsMatch(password) || WithNetwork().IsMatch(network.Config.UserName));

    /// <summary>What the networks of a file say about each other: several that go to one server that isn't their own most likely go to a bouncer.</summary>
    private static IReadOnlyList<ImportedNetwork> Together(IReadOnlyList<ImportedNetwork> all)
    {
        static string Bare(string text) => string.Concat(text.Where(char.IsLetterOrDigit)).ToUpperInvariant();
        static bool IsOther(string name, string host) => name.Length > 0 && !CommonNetworks.IsCommonHost(host) && !Bare(host).Contains(Bare(name), StringComparison.Ordinal);

        // People can have two accounts on one server, called home and work, so one of the names has to say more.
        var shared = all.SelectMany(n => n.Config.Servers.Where(s => IsOther(n.Config.Name, s.Host)).Select(s => (Network: n, s.Host, Port: s.PortIn(n.Config.UseTls))))
            .GroupBy(s => $"{s.Host} {s.Port}", StringComparer.OrdinalIgnoreCase)
            .Where(g => g.DistinctBy(s => s.Network.Config.Name, StringComparer.OrdinalIgnoreCase).Skip(1).Any() && g.Any(s => CommonNetworks.IsCommonName(s.Network.Config.Name)))
            .Select(g => g.First().Host).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var answers = new Dictionary<string, ImportAnswer>(StringComparer.OrdinalIgnoreCase);
        foreach (var network in all)
        {
            (network.Answers, network.SharedHosts) = (answers, shared);
            if (network.Config is { Bouncer: BouncerKind.None, Servers: [var only] } && LooksLikeBouncer(network, only))
            {
                GoThrough(network, only);
            }
        }

        return all;
    }

    /// <summary>Leaves only some of the servers, each with its own password.</summary>
    private static void Keep(ImportedNetwork network, Func<ServerEntry, bool> stays)
    {
        var config = network.Config;
        var all = config.Servers.Select(s => (Server: s, Password: network.Secrets.GetValueOrDefault(NetworkEdits.PasswordName(config, s)) ?? "")).ToList();
        if (all.TrueForAll(s => stays(s.Server)))
        {
            return;
        }

        all.ForEach(s => network.Secrets.Remove(NetworkEdits.PasswordName(config, s.Server)));
        all.RemoveAll(s => !stays(s.Server));
        var (first, wasEncrypted) = (all[0].Server, config.UseTls);
        (config.Host, config.Port, config.UseTls, config.ServerOptions) = (first.Host, first.PortIn(wasEncrypted), first.IsEncrypted(wasEncrypted), first.Options);
        config.OtherServers = [.. all.Skip(1).Select(s => (s.Server with { Port = s.Server.PortIn(wasEncrypted), UsesTls = s.Server.IsEncrypted(wasEncrypted) }).ToString())];
        foreach (var (server, password) in all.Where(s => s.Password.Length > 0))
        {
            network.Secrets[NetworkEdits.PasswordName(config, server with { Port = server.PortIn(wasEncrypted) })] = password;
        }
    }

    /// <summary>How one would log in to a server if it were a bouncer, or null when nothing is known for that.</summary>
    private static (BouncerKind Kind, string User, string Device, string Network, string Password)? LoginAt(ImportedNetwork network, ServerEntry server)
    {
        var config = network.Config;
        if (network.Secrets.GetValueOrDefault(NetworkEdits.PasswordName(config, server)) is { Length: > 0 } password)
        {
            return InPassword().Match(password) is { Success: true } its
                ? (BouncerKind.Znc, its.Groups["user"].Value, its.Groups["device"].Value, its.Groups["network"].Value, its.Groups["password"].Value)
                : WithNetwork().Match(config.UserName) is { Success: true } named ? (BouncerKind.Znc, named.Groups["user"].Value, "", named.Groups["network"].Value, password)
                : (config.UserName.Length > 0 ? config.UserName : config.Nick) is { Length: > 0 } user ? (BouncerKind.Znc, user, "", "", password) : null;
        }

        // With other servers beside it, an account is most likely the one on the network.
        return config.Login == LoginKind.Password && network.Secrets.GetValueOrDefault(Core.Secrets.Account(config.Id)) is { Length: > 0 } secret
            && (config.Servers.Length == 1 || WithNetwork().IsMatch(config.Account))
            ? ForSoju().Match(config.Account) is { Success: true } soju ? (BouncerKind.Soju, soju.Groups["user"].Value, soju.Groups["device"].Value, soju.Groups["network"].Value, secret)
            : WithNetwork().Match(config.Account) is { Success: true } znc ? (BouncerKind.Znc, znc.Groups["user"].Value, "", znc.Groups["network"].Value, secret)
            : config.Account.Length > 0 ? (BouncerKind.Znc, config.Account, "", "", secret) : null
            : null;
    }
}
