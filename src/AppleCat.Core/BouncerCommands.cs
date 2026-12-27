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
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using AppleCat.Irc.Net;
using AppleCat.Irc.Session;

namespace AppleCat.Core;

/// <summary>What to say to soju's own service. Its commands are read like those of a shell, so all that the user typed is quoted.</summary>
public static partial class SojuCommands
{
    public const string Service = "BouncerServ";

    /// <summary>Which messages of a detached channel soju passes on, or that bring it back.</summary>
    public static ImmutableArray<string> Filters { get; } = ["default", "none", "highlight", "message"];

    internal static string Quote(string text) =>
        "\"" + ChatNetwork.OneLine(text).Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    /// <summary>Has soju stay off a network, or go back to it.</summary>
    public static string Enable(string network, bool isOn) => $"network update {Quote(network)} -enabled {Word(isOn)}";

    /// <summary>Marks the user away there while no program is connected to soju.</summary>
    public static string AutoAway(string network, bool isOn) => $"network update {Quote(network)} -auto-away {Word(isOn)}";

    /// <summary>What soju itself sends after connecting to a network. None takes them all away.</summary>
    public static string ConnectCommands(string network, IReadOnlyCollection<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        return $"network update {Quote(network)}{(lines.Count == 0 ? " -connect-command \"\"" : string.Concat(lines.Select(l => " -connect-command " + Quote(l))))}";
    }

    /// <summary>Has soju accept only this certificate from a network's server, whoever signed it and whenever it ends. Empty goes back to the usual check.</summary>
    public static string TrustCertificate(string network, string fingerprint) => $"network update {Quote(network)} -certfp {Quote(fingerprint)}";

    public static string LogIn(string network, string account, string password) => $"sasl set-plain -network {Quote(network)} {Quote(account)} {Quote(password)}";

    public static string LogOut(string network) => $"sasl reset -network {Quote(network)}";

    /// <summary>Has soju make a certificate of its own for a network, and log in with that.</summary>
    public static string MakeCertificate(string network) => $"certfp generate -network {Quote(network)}";

    public static string ShowCertificate(string network) => $"certfp fingerprint -network {Quote(network)}";

    /// <summary>Changes how soju treats a channel. What is null stays as it is. Null when nothing is left.</summary>
    public static string? Channel(string channel, string? relay, string? reattach, string? detach, string? after)
    {
        var changes = string.Concat(new[] { ("relay-detached", relay), ("reattach-on", reattach), ("detach-on", detach), ("detach-after", after) }
            .Where(c => c.Item2 is not null).Select(c => $" -{c.Item1} {c.Item2}"));
        return changes.Length == 0 ? null : $"channel update {Quote(channel)}{changes}";
    }

    /// <summary>What is wrong with a time such as 2h30m, or null.</summary>
    public static string? WhyNotTime(string text) => text == "0" || Time().IsMatch(text) ? null : "Type a time such as 30m or 2h30m, or 0 for never";

    public static string AddUser(string name, string password, bool isAdmin) => $"user create -username {Quote(name)} -password {Quote(password)}{(isAdmin ? " -admin" : "")}";

    public static string EnableUser(string name, bool isOn) => $"user update {Quote(name)} -enabled {Word(isOn)}";

    /// <summary>Deletes a user with all that is kept for them. soju wants this proof that it is no mistake.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5350", Justification = "soju asks for this one, and it protects nothing")]
    public static string RemoveUser(string name) => $"user delete {Quote(name)} {Convert.ToHexStringLower(SHA1.HashData(Encoding.UTF8.GetBytes(name)).AsSpan(0, 3))}";

    public static string Notice(string text) => $"server notice {Quote(text)}";

    private static string Word(bool isOn) => isOn ? "true" : "false";

    [GeneratedRegex(@"^(?:\d+(?:\.\d+)?(?:h|ms|m|s))+$", RegexOptions.CultureInvariant)]
    private static partial Regex Time();
}

/// <summary>What bouncers say that needs care.</summary>
internal static partial class BouncerText
{
    /// <summary>ZNC repeats a server's password when one is added or taken away. Nobody needs to see or log it.</summary>
    public static string WithoutPassword(string sender, string text) =>
        sender.Equals("*controlpanel", StringComparison.OrdinalIgnoreCase) ? ServerChanged().Replace(text, "$1(password)$2") : text;

    [GeneratedRegex(@"^((?:Added|Deleted) IRC Server \S+ \+?\d+ )\S+( (?:to|from) network .*)$", RegexOptions.CultureInvariant)]
    private static partial Regex ServerChanged();
}

/// <summary>The commands for looking after soju and ZNC, and for the user's own certificate.</summary>
public static partial class Commands
{
    /// <summary>What /bouncer does besides listing, adding, changing and removing networks.</summary>
    private static readonly ImmutableArray<string> _bouncerWork =
        ["use", "on", "off", "import", "login", "logout", "certificate", "trust", "commands", "away", "channel", "users", "user", "notice", "status"];

    private static async Task<bool> WorkOnBouncer(CommandCall c, string what)
    {
        var (_, rest) = CommandCall.Split(c.Rest);
        var kind = c.Network.Config.Bouncer;
        if (what == "use")
        {
            return c.Network.UseBouncer() is { } wrong ? await Problem(c, wrong)
                : await c.Network.ListBouncerNetworksAsync(isAsked: true) && await Answer(c, $"Set up as {c.Network.BouncerName}. {c.Network.BouncerSummary()}");
        }

        if (kind == BouncerKind.None)
        {
            return await Problem(c, "This network doesn't go through a bouncer");
        }

        var isZnc = kind == BouncerKind.Znc;
        var words = CommandCall.Words(rest);
        switch (what)
        {
            case "status":
                return await Tell(c, isZnc ? "ListNetworks" : "network status");
            case "certificate":
                return await PinCertificate(c, words);
            case "users":
                return isZnc ? await ToPanel(c, "ListUsers") : await Tell(c, "user status");
            case "user":
                return await User(c, words, isZnc);
            case "notice":
                return rest.Length == 0 ? await Usage(c, "bouncer") : await Tell(c, isZnc ? "Broadcast " + rest : SojuCommands.Notice(rest));
            case "channel":
                return await BouncerChannel(c, rest, isZnc);
        }

        if (!await c.Network.ListBouncerNetworksAsync(isAsked: true))
        {
            return false;
        }

        if (what == "import")
        {
            var wanted = c.Network.BouncerNetworks.Values.Where(n => rest.Equals("all", StringComparison.OrdinalIgnoreCase) || n.Name.Equals(rest, StringComparison.OrdinalIgnoreCase)).ToList();
            var added = wanted.Where(n => NetworkEdits.FindBouncerNetwork(c.App, c.Network, n) is null).Select(n => c.App.AddBouncerNetwork(c.Network, n)).ToList();
            foreach (var network in added)
            {
                await network.ConnectAsync();
            }

            return rest.Length == 0 ? await Usage(c, "bouncer")
                : added.Count > 0 ? await Answer(c, $"Added {string.Join(", ", added.Select(n => n.Title))}")
                : await Problem(c, wanted.Count > 0 ? "Already in your networks" : $"The bouncer has no network {rest}");
        }

        // A name can have spaces, so the longest that fits is meant.
        if (c.Network.BouncerNetworks.Values.Where(n => (rest + " ").StartsWith(n.Name + " ", StringComparison.OrdinalIgnoreCase)).MaxBy(n => n.Name.Length) is not { } found)
        {
            return rest.Length == 0 ? await Usage(c, "bouncer") : await Problem(c, $"The bouncer has no network {rest}");
        }

        var name = found.Name;
        var left = rest.Length > name.Length ? rest[name.Length..].Trim() : "";
        switch (what)
        {
            case "on" or "off" when left.Length == 0:
                return isZnc ? await ToPanel(c, $"{(what == "on" ? "Reconnect" : "Disconnect")} $me {name}") : await Tell(c, SojuCommands.Enable(name, what == "on"));
            case "login" when CommandCall.Split(left) is { First.Length: > 0, After.Length: > 0 } login:
                return !isZnc ? await Tell(c, SojuCommands.LogIn(name, login.First, login.After))
                    : await OnZnc(c, name, async n => await n.SendAsync("ZNC", "*status", "LoadMod --type=network sasl") && await n.SendAsync("ZNC", "*sasl", $"Set {login.First} {login.After}"));
            case "logout" when left.Length == 0:
                return !isZnc ? await Tell(c, SojuCommands.LogOut(name)) : await OnZnc(c, name, n => n.SendAsync("ZNC", "*status", "UnloadMod --type=network sasl"));
            case "trust" when left.Length > 0:
                var isNone = left.Equals("none", StringComparison.OrdinalIgnoreCase);
                if (OwnCertificate.ReadFingerprint(left) is var fingerprint && fingerprint is null && !isNone)
                {
                    return await Problem(c, OwnCertificate.NoFingerprint);
                }

                if (!isZnc)
                {
                    return await Tell(c, SojuCommands.TrustCertificate(name, fingerprint ?? ""));
                }

                // ZNC only knows the shorter kind, with colons, and has a list of them.
                return fingerprint is not { Length: 64 } ? await Problem(c, isNone ? "On ZNC, take a fingerprint away with /znc DelTrustedServerFingerprint" : "ZNC needs a SHA-256 fingerprint, which has 64 digits")
                    : await OnZnc(c, name, n => n.SendAsync("ZNC", "*status", "AddTrustedServerFingerprint " + string.Join(':', fingerprint.Chunk(2).Select(p => new string(p)))));
            case "commands":
                var lines = left.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(l => l.TrimStart('/')).ToList();
                return !isZnc ? await Tell(c, SojuCommands.ConnectCommands(name, lines)) : await OnZnc(c, name, async n =>
                {
                    var works = await n.SendAsync("ZNC", "*status", "LoadMod --type=network perform") && await n.SendAsync("ZNC", "*perform", "Clear");
                    foreach (var line in lines)
                    {
                        works = works && await n.SendAsync("ZNC", "*perform", "Add " + line);
                    }

                    return works;
                });
            case "away" when !isZnc && left.ToUpperInvariant() is "ON" or "OFF":
                return await Tell(c, SojuCommands.AutoAway(name, left.Equals("on", StringComparison.OrdinalIgnoreCase)));
            default:
                return await Usage(c, "bouncer");
        }
    }

    /// <summary>Modules of ZNC's networks only listen on that network.</summary>
    private static async Task<bool> OnZnc(CommandCall c, string name, Func<ChatNetwork, Task<bool>> work) =>
        c.Network.Config.BouncerNetwork.Equals(name, StringComparison.OrdinalIgnoreCase) ? await work(c.Network)
        : c.App.Networks.FirstOrDefault(n => n is { IsConnected: true, Config.Bouncer: BouncerKind.Znc } && n.Config.Host == c.Network.Config.Host
            && n.Config.BouncerNetwork.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } its ? await work(its)
        : await Problem(c, $"ZNC only does that on {name} itself. Type /bouncer import {name} first");

    private static Task<bool> Tell(CommandCall c, string command) => c.Network.TellBouncerAsync(command);

    private static Task<bool> ToPanel(CommandCall c, string command) => c.Network.SendAsync("ZNC", "*controlpanel", command);

    private static async Task<bool> User(CommandCall c, string[] words, bool isZnc) => words switch
    {
        ["add", var name, var password] => isZnc ? await ToPanel(c, $"AddUser {name} {password}") : await Tell(c, SojuCommands.AddUser(name, password, isAdmin: false)),
        ["add", var name, var password, "admin"] => !isZnc ? await Tell(c, SojuCommands.AddUser(name, password, isAdmin: true))
            : await ToPanel(c, $"AddUser {name} {password}") && await ToPanel(c, $"Set Admin {name} true"),
        ["remove", var name] => isZnc ? await ToPanel(c, $"DelUser {name}") : await Tell(c, SojuCommands.RemoveUser(name)),
        ["on" or "off", var name] => isZnc ? await Problem(c, "ZNC can't turn a user off") : await Tell(c, SojuCommands.EnableUser(name, words[0] == "on")),
        _ => await Usage(c, "bouncer"),
    };

    private static async Task<bool> BouncerChannel(CommandCall c, string rest, bool isZnc)
    {
        var (changes, left) = Values(rest);
        var channel = left.Length > 0 ? left : c.Conversation.Kind == ConversationKind.Channel ? c.Conversation.Name : "";
        if (channel.Length > 0 && c.Network.WhyNotOnBouncer(channel) is { } unclear)
        {
            return await Problem(c, unclear);
        }

        if (channel.Length == 0 || changes.Count == 0 || changes.Keys.Except(["relay", "reattach", "detach", "after", "buffer"]).Any())
        {
            return await Usage(c, "bouncer");
        }

        if (isZnc)
        {
            return changes.TryGetValue("buffer", out var size) && changes.Count == 1 && size.Length > 0 && size.All(char.IsAsciiDigit)
                ? await Tell(c, $"SetBuffer {channel} {size}") : await Problem(c, "ZNC has buffer=LINES for a channel");
        }

        var filter = changes.Where(v => v.Key is "relay" or "reattach" or "detach").FirstOrDefault(v => !SojuCommands.Filters.Contains(v.Value));
        return filter.Key is not null ? await Problem(c, $"{filter.Key} is one of {string.Join(", ", SojuCommands.Filters)}")
            : changes.TryGetValue("after", out var after) && SojuCommands.WhyNotTime(after) is { } wrong ? await Problem(c, wrong)
            : SojuCommands.Channel(channel, changes.GetValueOrDefault("relay"), changes.GetValueOrDefault("reattach"), changes.GetValueOrDefault("detach"), after) is { } command
                ? await Tell(c, command) : await Problem(c, "soju keeps everything, so it has no buffer to set");
    }

    /// <summary>Logging in to the bouncer with this computer's certificate.</summary>
    private static async Task<bool> PinCertificate(CommandCall c, string[] words)
    {
        var isZnc = c.Network.Config.Bouncer == BouncerKind.Znc;
        switch (words)
        {
            case [] or ["list"] when isZnc:
                return await c.Network.SendAsync("ZNC", "*certauth", "List");
            case ["add"] when isZnc:
                return await c.Network.SendAsync("ZNC", "*certauth", "Add");
            case ["remove", var number] when isZnc:
                return await c.Network.SendAsync("ZNC", "*certauth", "Del " + number);
            case [] or ["list"]:
                ImmutableArray<PinnedCertificate> all = [];
                if (!await c.Network.SendAsync(async irc => all = await irc.ListPinnedCertificatesAsync()))
                {
                    return false;
                }

                foreach (var one in all)
                {
                    Show(c, $"{one.Name ?? "No name"}: {one.Fingerprint}{(one.LastUsedAt is { } at ? $", last used {at.ToLocalTime():g}" : "")}{(one.Address is { } from ? " from " + from : "")}");
                }

                return await Answer(c, $"{Wording.Count(all.Length, "certificate", "certificates")} listed");
            case ["add", .. var name]:
                return await c.Network.SendAsync(irc => irc.PinCertificateAsync(name.Length > 0 ? string.Join(' ', name) : "AppleCat"))
                    && await Answer(c, "soju takes your certificate from now on. To log in with it, type /network set bouncer_certificate on");
            case ["remove", var fingerprint]:
                return await c.Network.SendAsync(irc => irc.UnpinCertificateAsync(fingerprint)) && await Answer(c, "Certificate removed");
            default:
                return await Usage(c, "bouncer");
        }
    }

    /// <summary>Trusts the server's certificate: the one that was refused, or the one with a fingerprint.</summary>
    private static async Task<bool> TrustCertificate(CommandCall c, string text)
    {
        var network = c.Network;
        if (text.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            network.Config.AcceptedCertificates = [];
            c.App.SaveSoon();
            return await Answer(c, $"{network.Title} needs a valid certificate again");
        }

        if ((text.Length > 0 ? OwnCertificate.ReadFingerprint(text) : network.RefusedCertificate) is not { } fingerprint)
        {
            return await Problem(c, text.Length > 0 ? OwnCertificate.NoFingerprint : "No certificate was refused here. To trust one, type its fingerprint after /certificate trust");
        }

        if (network.State != ConnectionState.Disconnected)
        {
            network.Config.AcceptedCertificates = [fingerprint];
            c.App.SaveSoon();
            return await Answer(c, "Trusted from the next connection on");
        }

        await network.AcceptCertificateAsync(fingerprint);
        return true;
    }

    private static async Task<bool> Certificate(CommandCall c)
    {
        var network = c.Network;
        var (first, after) = CommandCall.Split(c.Rest);
        if (first.Equals("trust", StringComparison.OrdinalIgnoreCase))
        {
            return await TrustCertificate(c, after.Trim());
        }

        switch (c.Rest.Trim().ToUpperInvariant())
        {
            case "":
                try
                {
                    if (network.CertificatePath is not { } file || !File.Exists(file))
                    {
                        return await Problem(c, "This network has no certificate. Type /certificate make");
                    }

                    using var certificate = OwnCertificate.Load(file, c.App.Secrets.Find(Secrets.Certificate(network.Config.Id)));
                    var (sha256, sha512) = OwnCertificate.FingerprintsOf(certificate);
                    Show(c, $"Certificate file: {file}, until {certificate.NotAfter:d}");
                    Show(c, "SHA-256 fingerprint: " + sha256);
                    Show(c, "SHA-512 fingerprint: " + sha512);
                    if (OwnCertificate.PublicKeyOf(certificate) is { } key)
                    {
                        Show(c, "Public key, for logging in by key: " + key);
                    }

                    return await Answer(c, $"This certificate is good until {certificate.NotAfter:D}. Its file, fingerprints and key are in the messages");
                }
                catch (Exception e) when (e is CryptographicException or IOException or UnauthorizedAccessException)
                {
                    return await Problem(c, "The certificate can't be read: " + e.Message);
                }

            case "MAKE":
                return network.MakeCertificate() is { } problem ? await Problem(c, problem)
                    : await Answer(c, network.IsConnected ? "Certificate made. Connect again to use it, and then type /certificate add" : "Certificate made. After connecting, type /certificate add");
            case "ADD" when network.Config.Bouncer != BouncerKind.None:
                return await PinCertificate(c, ["add"]);
            case "ADD":
                // NickServ takes the one that this connection was made with.
                return await network.SayToAsync(network.NickServTarget, "CERT ADD", MessageKind.Message, null);
            default:
                return await Usage(c, "certificate");
        }
    }
}

public sealed partial class ChatNetwork
{
    /// <summary>The certificate's file. Those that AppleCat made move with its folder.</summary>
    public string? CertificatePath => Config.CertificateFile.Length == 0 ? null : Path.Combine(App.DataFolder, Config.CertificateFile);

    /// <summary>Whom to tell a password on this network.</summary>
    internal string NickServTarget => NickServName;

    /// <summary>A list of the bouncer's networks came or changed.</summary>
    public event Action? BouncerChanged;

    internal void ToldOfBouncer() => BouncerChanged?.Invoke();

    /// <summary>This connection is to the bouncer itself, and to none of its networks.</summary>
    public bool IsWholeBouncer => Config.Bouncer != BouncerKind.None && Config.BouncerNetwork.Length == 0 && Config.BouncerNetworkId.Length == 0;

    /// <summary>What is wrong with a channel's name for the bouncer, or null. Without a network of its own, soju needs to know which.</summary>
    public string? WhyNotOnBouncer(string channel)
    {
        ArgumentNullException.ThrowIfNull(channel);
        return Config.Bouncer == BouncerKind.Soju && IsWholeBouncer && !channel.Contains('/', StringComparison.Ordinal)
            ? $"Type the network too, such as {channel}/{BouncerNetworks.Values.Select(n => n.Name).Order(StringComparer.CurrentCultureIgnoreCase).FirstOrDefault() ?? "libera"}" : null;
    }

    /// <summary>
    /// Sets a network that turned out to be a bouncer up as one. What it logs in with now is the
    /// bouncer's login, so the connection can stay. Gives what is wrong, or null.
    /// </summary>
    public string? UseBouncer()
    {
        if (Config.Bouncer != BouncerKind.None)
        {
            return $"This network is set up as {BouncerName} already";
        }

        if (FoundBouncer == BouncerKind.None)
        {
            return IsConnected ? "This server isn't a bouncer that AppleCat knows" : "Not connected";
        }

        // Written as user/network@device with one of them, and user@device/network:password with the other.
        var (login, password) = Config.Login is LoginKind.Password or LoginKind.Certificate
            ? (Config.Account, App.Secrets.Find(Core.Secrets.Account(Config.Id))) : ("", null);
        if (login.Length == 0 && App.Secrets.Find(Core.Secrets.Server(Config.Id)) is { } whole)
        {
            var at = whole.IndexOf(':', StringComparison.Ordinal);
            (login, password) = at > 0 ? (whole[..at], whole[(at + 1)..]) : (Config.UserName, whole);
        }

        var parts = BouncerUser().Match(login);
        var usesCertificate = Config.Login == LoginKind.Certificate;
        if (!parts.Success || (string.IsNullOrEmpty(password) && !usesCertificate))
        {
            return $"AppleCat can't tell your login on {NameOf(FoundBouncer)}. Choose {NameOf(FoundBouncer)} and fill it in on the Bouncer tab of the network's settings";
        }

        var changed = Config.Copy();
        changed.Bouncer = FoundBouncer;
        changed.BouncerUser = parts.Groups["user"].Value;
        changed.BouncerNetwork = parts.Groups["network"].Value;
        changed.Device = parts.Groups["device"].Success ? parts.Groups["device"].Value : Config.Device;
        changed.UsesBouncerCertificate = usesCertificate;
        (changed.Login, changed.Account) = (LoginKind.None, "");
        App.Secrets.Keep(Core.Secrets.Bouncer(Config.Id), password);
        App.Secrets.Keep(Core.Secrets.Account(Config.Id), null);
        App.Secrets.Keep(Core.Secrets.Server(Config.Id), null);
        App.ChangeNetwork(this, changed);
        return null;
    }

    [GeneratedRegex(@"^(?<user>[^/@\s]+)(?:/(?<network>[^@\s]+)|@(?<device>[^/\s]+)){0,2}$")]
    private static partial Regex BouncerUser();

    /// <summary>What the bouncer has, and how to get it here.</summary>
    public string BouncerSummary()
    {
        var missing = BouncerNetworks.Values.Where(n => NetworkEdits.FindBouncerNetwork(App, this, n) is null).Select(n => n.Name).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        return BouncerNetworks.Count == 0 ? $"{BouncerName} has no networks yet. To add one, {App.BouncerPlace}type /bouncer add host=irc.libera.chat name=libera import=yes"
            : missing.Count == 0 ? $"All of {BouncerName}'s networks are in AppleCat"
            : $"{BouncerName} has {Wording.Count(missing.Count, "network that isn't", "networks that aren't")} in AppleCat yet: {Wording.Names(missing)}. To add {(missing.Count == 1 ? "it" : "them")}, "
                + $"{App.BouncerPlace}type /bouncer import all";
    }

    /// <summary>On the bouncer itself there is nothing to talk in, so it says what is next.</summary>
    private async Task TellOfBouncerNetworksAsync()
    {
        if (!IsWholeBouncer)
        {
            // soju tells of its networks by itself.
            if (Config.Bouncer == BouncerKind.Znc)
            {
                await ListZncNetworksAsync(isAsked: false);
            }

            return;
        }

        if (await ListBouncerNetworksAsync(isAsked: false) && (BouncerNetworks.Count == 0 || BouncerNetworks.Values.Any(n => NetworkEdits.FindBouncerNetwork(App, this, n) is null)))
        {
            Tell(null, LineKind.Info, Levels.ClientNotice, BouncerSummary(), isSaid: true);
        }
    }

    /// <summary>Makes a certificate for this network, unless it has one. Gives what went wrong, or null.</summary>
    public string? MakeCertificate()
    {
        if (CertificatePath is { } old && File.Exists(old))
        {
            return "This network has a certificate already";
        }

        string name, password;
        try
        {
            (name, password) = OwnCertificate.MakeFor(App, Config);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
        {
            return "The certificate can't be saved: " + e.Message;
        }

        App.Secrets.Keep(Core.Secrets.Certificate(Config.Id), password);
        var changed = Config.Copy();
        changed.CertificateFile = name;
        App.ChangeNetwork(this, changed);
        return null;
    }

    /// <summary>Tells soju's or ZNC's own service something, and has the list of networks follow.</summary>
    public async Task<bool> TellBouncerAsync(string command)
    {
        ArgumentException.ThrowIfNullOrEmpty(command);
        if (Config.Bouncer == BouncerKind.None)
        {
            App.Announcer.Answer("This network doesn't go through a bouncer");
            return false;
        }

        var isDone = Config.Bouncer == BouncerKind.Znc ? await SendAsync("ZNC", "*status", command) : await SendAsync("PRIVMSG", SojuCommands.Service, command);
        if (isDone && command.StartsWith("network ", StringComparison.Ordinal))
        {
            await ListBouncerNetworksAsync(isAsked: false);
        }

        return isDone;
    }

    /// <summary>Finds out which networks the bouncer has, and which of them it was told to stay off.</summary>
    public async Task<bool> ListBouncerNetworksAsync(bool isAsked)
    {
        if (Config.Bouncer != BouncerKind.Soju)
        {
            return await ListZncNetworksAsync(isAsked);
        }

        if (_irc is not { } irc || !IsConnected)
        {
            if (isAsked)
            {
                App.Announcer.Answer("Not connected");
            }

            return false;
        }

        try
        {
            foreach (var told in await irc.ListSojuStatusAsync())
            {
                // They come by their names here, and by their identifiers elsewhere.
                if (BouncerNetworks.Values.FirstOrDefault(n => n.Name.Equals(told.Name, StringComparison.OrdinalIgnoreCase)) is { } known)
                {
                    BouncerNetworks[known.Id] = known with { Attributes = known.Attributes.SetItem("state", told.State) };
                }
            }

            BouncerChanged?.Invoke();
        }
        catch (Exception e) when (e is RequestFailedException or InvalidOperationException)
        {
            // An older soju, which doesn't tell. The list itself is there.
        }

        return true;
    }
}
