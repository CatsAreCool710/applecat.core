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

/// <summary>What can be said about a network or one of its servers.</summary>
public enum NetworkField
{
    Name,

    /// <summary>The server's address. A port, encryption, a password and a channel can come with it.</summary>
    Address,
    Port,
    Encryption,
    ServerPassword,
    Nick,
    OtherNicks,
    UserName,
    RealName,
    LocalAddress,
    AddressKind,
    UserModes,

    /// <summary>How to log in: none, or one of <see cref="NetworkDraft.LoginMethods"/>.</summary>
    Login,
    Account,
    Password,
    CertificateFile,
    CertificatePassword,
    TrustedCertificates,

    /// <summary>What to do after connecting, with ; between commands.</summary>
    Commands,
    Channels,
    ConnectAtStart,
    SendDelay,
    SendAtOnce,

    /// <summary>The address of a proxy that only this network uses.</summary>
    ProxyAddress,
    ProxyPort,

    /// <summary>socks5 or http.</summary>
    ProxyKind,
    ProxyUser,
    ProxyPassword,

    /// <summary>The bouncer it goes through: soju, znc or none.</summary>
    Bouncer,
    BouncerUser,
    BouncerPassword,

    /// <summary>The network's name on the bouncer.</summary>
    BouncerNetwork,

    /// <summary>This computer's name for the bouncer.</summary>
    Device,

    /// <summary>The color of its mark in lists, or none.</summary>
    Color,
}

/// <summary>What came of <see cref="NetworkDraft.Apply"/>.</summary>
/// <param name="Network">The network that was added or changed, or null when it couldn't be.</param>
/// <param name="Text">What to tell the user.</param>
public sealed record DraftResult(ChatNetwork? Network, string Text)
{
    /// <summary>It is connected, and only uses the changes after connecting again.</summary>
    public bool NeedsConnecting { get; init; }
}

/// <summary>
/// A network or server that is being added or changed, by /network or
/// /server. Nothing changes before <see cref="Apply"/>.
/// </summary>
public sealed class NetworkDraft
{
    private static readonly ImmutableDictionary<string, bool> Shared = new Dictionary<string, bool>
    {
        ["host"] = true,
        ["cmdspeed"] = true,
        ["cmdmax"] = true,
        ["auto"] = false,
        ["noauto"] = false,
        ["noproxy"] = false,
    }.ToImmutableDictionary();

    internal static ImmutableDictionary<string, bool> NetworkOptions { get; } = Shared.AddRange(new Dictionary<string, bool>
    {
        ["nick"] = true,
        ["alternate_nick"] = true,
        ["user"] = true,
        ["realname"] = true,
        ["usermode"] = true,
        ["autosendcmd"] = true,
        ["querychans"] = true,
        ["whois"] = true,
        ["msgs"] = true,
        ["kicks"] = true,
        ["modes"] = true,
        ["sasl_mechanism"] = true,
        ["sasl_username"] = true,
        ["sasl_password"] = true,
        ["notls"] = false,
        ["tls"] = false,
        ["proxy_address"] = true,
        ["proxy_port"] = true,
        ["proxy_kind"] = true,
        ["proxy_user"] = true,
        ["proxy_password"] = true,
        ["bouncer"] = true,
        ["bouncer_user"] = true,
        ["bouncer_password"] = true,
        ["bouncer_network"] = true,
        ["device"] = true,
        ["color"] = true,
    });

    internal static ImmutableDictionary<string, bool> ServerOptions { get; } = Shared.AddRange(new Dictionary<string, bool>
    {
        ["4"] = false,
        ["6"] = false,
        ["tls"] = false,
        ["notls"] = false,
        ["tls_verify"] = false,
        ["notls_verify"] = false,
        ["tls_cert"] = true,
        ["tls_pkey"] = true,
        ["tls_pass"] = true,
        ["tls_pinned_cert"] = true,
        ["network"] = true,
        ["port"] = true,
        ["password"] = true,
        ["first"] = false,
    });

    /// <summary>The options for a proxy and a bouncer, with what each sets. Those that others depend on come first.</summary>
    private static readonly (string Option, NetworkField Field)[] Ways =
    [
        ("proxy_address", NetworkField.ProxyAddress), ("proxy_port", NetworkField.ProxyPort), ("proxy_kind", NetworkField.ProxyKind),
        ("proxy_user", NetworkField.ProxyUser), ("proxy_password", NetworkField.ProxyPassword),
        ("bouncer", NetworkField.Bouncer), ("bouncer_user", NetworkField.BouncerUser), ("bouncer_password", NetworkField.BouncerPassword),
        ("bouncer_network", NetworkField.BouncerNetwork), ("device", NetworkField.Device),
    ];

    /// <summary>What <see cref="NetworkField.Login"/> takes, besides none.</summary>
    public static IReadOnlyList<string> LoginMethods { get; } = ["password", "PLAIN", "SCRAM-SHA-256", "SCRAM-SHA-512", "EXTERNAL", "ECDSA-NIST256P-CHALLENGE", "NickServ"];

    private static readonly string[] Unneeded = ["querychans", "whois", "msgs", "kicks", "modes"];

    private readonly ChatApp _app;
    private readonly HashSet<NetworkField> _given = [];
    private readonly Dictionary<string, string> _secrets = [];
    private readonly List<string> _notes = [];

    /// <summary>The network as it will be, without what is changed about the server.</summary>
    private readonly NetworkConfig _config;

    /// <summary>The server that is being changed, in the network's list of them, or null for a new one.</summary>
    private readonly int? _at;
    private TypedServer? _server;
    private AddressKind? _kind;
    private string? _localAddress;

    private NetworkDraft(ChatApp app, bool isServer, ChatNetwork? target, int? at)
    {
        (_app, IsServer, Network, _at) = (app, isServer, target, at);
        _config = target?.Config.Copy() ?? new NetworkConfig { Host = "", Nick = app.UsualNick, ConnectAtStart = false };
        _config.Usual = app.Preferences;
    }

    /// <summary>It is about a server, as with /server add, and not the network as a whole.</summary>
    public bool IsServer { get; }

    /// <summary>The server goes before the others of its network, and is tried first.</summary>
    public bool IsFirst { get; private init; }

    /// <summary>What is wrong with what was typed, or null.</summary>
    public string? Problem { get; private set; }

    /// <summary>The network that is changed, or null for a new one.</summary>
    public ChatNetwork? Network { get; }

    /// <summary>The place of the server that is changed among those of its network, or null for a new one.</summary>
    internal int? At => _at;

    /// <summary>Something was said about a server that is known already, besides where it is.</summary>
    internal bool ChangesKnown { get; private set; }

    /// <summary>The name of the network, or nothing when it has none yet.</summary>
    public string Name => _config.Name;

    /// <summary>The server as far as it is known, with the usual port and encryption where nobody said otherwise. Null without one.</summary>
    public TypedServer? Server => _server;

    /// <summary>The settings as they would be. For a program that shows them in a window; what is changed in them counts for <see cref="Apply"/>.</summary>
    public NetworkConfig Config => _config;

    /// <summary>Reads what was typed after /network add or /server add, or after modify when something there is changed.</summary>
    public static NetworkDraft Read(ChatApp app, string text, bool isServer, bool isChange = false)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(text);
        var typed = CommandOptions.Read(text, isServer ? ServerOptions : NetworkOptions, ("auto", "noauto"));
        return isServer ? ReadServer(app, typed, isChange) : ReadNetwork(app, typed, isChange);
    }

    /// <summary>Whether something typed after add or modify has a password in it.</summary>
    internal static bool HasSecret(string text, bool isServer)
    {
        var typed = CommandOptions.Read(text, isServer ? ServerOptions : NetworkOptions);
        var words = isServer ? NameFirst(typed.Words).Server : Parts(typed.Words).Server;
        return typed["sasl_password"].Length > 0 || typed["tls_pass"].Length > 0 || typed["proxy_password"].Length > 0 || typed["bouncer_password"].Length > 0 || typed["password"].Length > 0
            || (typed["autosendcmd"] is { Length: > 0 } commands && ReadCommands(commands).Any(Core.Commands.HasSecret))
            || (words.Count > 1 && TypedServer.Read(words) is not { Server.Password: null or "-" });
    }

    private static NetworkDraft ReadNetwork(ChatApp app, CommandOptions typed, bool isChange)
    {
        var (name, server) = Parts(app, typed.Words);
        var known = Named(app, name);

        // What is said about a server without naming one is about the first.
        var draft = new NetworkDraft(app, isServer: false, known, known?.Config.Servers.IsEmpty == false ? 0 : null) { Problem = typed.Problem };
        if (name.Length > 0 && known is null)
        {
            draft.Try(NetworkField.Name, name);
        }
        else if (known is not null)
        {
            draft._given.Add(NetworkField.Name);
        }

        if (isChange && known is null)
        {
            draft.Problem ??= name.Length == 0 ? "Type the name of the network to change" : $"There is no network {name}. /network add adds one";
        }

        if (known is not null && server.Count > 0)
        {
            draft.Problem ??= $"There is a network {known.Title} already. /server add -network {CommandOptions.Quoted(known.Title)} adds another server to it";
        }
        else if (known is not null && !isChange && typed.Given.Count == 0)
        {
            draft.Problem ??= $"There is a network {known.Title} already. /network modify changes it";
        }

        if (isChange && typed.Given.Count == 0)
        {
            draft.Problem ??= "Say what to change, such as -nick ann";
        }

        if (server.Count > 0)
        {
            draft.TakeServer(server);
        }

        draft.TakeEncryption(typed);
        draft.Try(typed, "nick", NetworkField.Nick);
        draft.Try(typed, "alternate_nick", NetworkField.OtherNicks);
        draft.Try(typed, "user", NetworkField.UserName);
        draft.Try(typed, "realname", NetworkField.RealName);
        draft.Try(typed, "usermode", NetworkField.UserModes);
        draft.Try(typed, "autosendcmd", NetworkField.Commands);
        draft.Try(typed, "sasl_username", NetworkField.Account);
        draft.Try(typed, "sasl_password", NetworkField.Password);
        draft.Try(typed, "sasl_mechanism", NetworkField.Login);
        draft.Try(typed, "color", NetworkField.Color);
        foreach (var (option, field) in Ways)
        {
            draft.Try(typed, option, field);
        }

        draft.TakeShared(typed);
        var unneeded = Unneeded.Where(typed.Has).Select(o => "-" + o).ToList();
        if (unneeded.Count > 0)
        {
            draft._notes.Add($"{string.Join(" and ", unneeded)} {(unneeded.Count == 1 ? "isn't" : "aren't")} needed. AppleCat goes by what the server says it takes");
        }

        return draft;
    }

    private static NetworkDraft ReadServer(ChatApp app, CommandOptions typed, bool isChange)
    {
        var (first, words) = NameFirst(typed.Words);
        var (server, problem) = words.Count == 0 ? (null, null) : TypedServer.Read(words);
        var wanted = typed.Has("network") ? typed["network"].Trim() : first;
        var network = Named(app, wanted);
        var port = TypedServer.ReadPort(typed["port"]);
        problem ??= typed.Problem ?? (typed.Has("port") && port is null ? "The port has to be a number up to 65535" : null);
        if (server is not null && port is { } its)
        {
            server = server with { Port = its.Number, UsesTls = its.IsEncrypted ? true : server.UsesTls };
        }

        if (server is not null && typed.Has("password"))
        {
            server = server with { Password = typed["password"].Length == 0 ? "-" : typed["password"] };
        }

        // One that is there already is changed, by its port too where a network has several at one address.
        var places = server is null ? []
            : app.Networks.Where(n => wanted.Length == 0 || n == network).SelectMany(n => n.Config.Servers.Select((s, i) => (Network: n, At: i, IsSame: s.IsAt(server.Host, server.Port, n.Config.UseTls), Is: s)))
                .Where(p => p.Is.IsAt(server.Host, null, true)).ToList();
        var found = places.Where(p => p.IsSame).ToList();
        if (isChange && found.Count == 0 && places.Count == 1)
        {
            found = places;
        }

        if (isChange && server is not null && found.Count != 1)
        {
            problem ??= found.Count == 0 && places.Count == 0 ? $"There is no server {server.Host}. /server add adds it"
                : found.Count == 0 ? $"Which one: {string.Join(", ", places.Select(p => $"{p.Is.Host} {p.Is.PortIn(p.Network.Config.UseTls)}"))}?"
                : $"Say which network, with -network: {string.Join(", ", found.Select(p => p.Network.Title))}";
        }

        (ChatNetwork Network, int At)? place = found.Count == 0 ? null : (found[0].Network, found[0].At);
        var draft = new NetworkDraft(app, isServer: true, place?.Network ?? network, place?.At) { IsFirst = typed.Has("first"), Problem = problem };
        if (wanted.Length > 0 && network is null)
        {
            draft.Try(NetworkField.Name, wanted);
        }
        else if (draft.Network is not null)
        {
            draft._given.Add(NetworkField.Name);
        }

        if (server is not null)
        {
            draft.TakeServer(server);
        }
        else if (typed.Words.Count == 0)
        {
            draft.Problem ??= "Type the server's address, such as irc.example.org";
        }

        draft.TakeEncryption(typed);
        if (typed.Has("4") || typed.Has("6"))
        {
            draft.Try(NetworkField.AddressKind, typed.Has("4") ? "IPv4" : "IPv6");
        }

        draft.Try(typed, "tls_cert", NetworkField.CertificateFile);
        draft.Try(typed, "tls_pass", NetworkField.CertificatePassword);
        draft.Try(typed, "tls_pinned_cert", NetworkField.TrustedCertificates);
        draft.TakeShared(typed);
        draft.ChangesKnown = place is not null && (server?.Password is not null || typed.Given.Count > (typed.Has("network") ? 1 : 0));
        if (isChange && !draft.ChangesKnown && found.Exists(p => p.IsSame) && server?.UsesTls is null)
        {
            draft.Problem ??= "Say what to change, such as -first";
        }

        if (typed.Has("notls_verify"))
        {
            draft.Problem ??= "AppleCat always checks a server's certificate. /certificate trust, after it was refused, trusts one all the same";
        }

        if (typed.Has("tls_pkey"))
        {
            draft.Problem ??= "The key has to be in the same file as the certificate, for -tls_cert: a .pem file with both, or a .pfx file";
        }

        return draft;
    }

    private static ChatNetwork? Named(ChatApp app, string name) => name.Length == 0 ? null : app.Networks.FirstOrDefault(n => n.Title.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Also a network's name before the address of its server, without -network.</summary>
    internal static (string Name, List<string> Server) NameFirst(List<string> words)
    {
        var at = words.Count > 1 && !TypedServer.LooksLikeOne(words[0]) && TypedServer.ReadPort(words[1]) is null ? words.FindIndex(1, TypedServer.LooksLikeOne) : -1;
        return at > 0 ? (string.Join(' ', words.Take(at)), words[at..]) : ("", words);
    }

    /// <summary>A name that a network has already is that, even when it looks like an address.</summary>
    private static (string Name, List<string> Server) Parts(ChatApp app, List<string> words)
    {
        for (var count = words.Count; count > 0; count--)
        {
            if (Named(app, string.Join(' ', words.Take(count))) is { } known)
            {
                return (known.Title, words[count..]);
            }
        }

        return Parts(words);
    }

    /// <summary>The name of a network, which can have spaces, and after it an address with what goes with that.</summary>
    private static (string Name, List<string> Server) Parts(List<string> words)
    {
        // Only an address: the network is called the same.
        if (words is [var only] && (only.Contains("://", StringComparison.Ordinal) || only.Count(c => c == '.') > 1 || (TypedServer.LooksLikeOne(only) && TypedServer.Read(words).Server?.Port is not null)))
        {
            return (TypedServer.Read(words).Server?.Host ?? only, words);
        }

        var at = words.FindIndex(Math.Min(1, words.Count), TypedServer.LooksLikeOne);

        // An address without a dot, where a port comes after it.
        at = at > 0 ? at : words.Count > 2 && TypedServer.ReadPort(words[^1]) is not null ? words.Count - 2 : -1;
        return at > 0 ? (string.Join(' ', words.Take(at)), words[at..]) : (string.Join(' ', words), []);
    }

    private void TakeServer(List<string> words)
    {
        var (server, problem) = TypedServer.Read(words);
        Problem ??= problem;
        if (server is not null)
        {
            TakeServer(server);
        }
    }

    /// <summary>The channel that came with the address of the server.</summary>
    private ChannelConfig? _ofLink;

    /// <summary>The user only goes to that channel now, and doesn't write down a network with it.</summary>
    internal void JoinsForNow() => _ = _ofLink?.Keeping = ChannelKeeping.ForNow;

    private void TakeServer(TypedServer server)
    {
        var before = _server;
        _server = server with
        {
            // What was said before stays unless something else is said now.
            Port = server.Port ?? before?.Port,
            UsesTls = server.UsesTls ?? before?.UsesTls,
            Password = server.Password ?? before?.Password,
        };
        _given.Add(NetworkField.Address);
        if (_server.Port is not null)
        {
            _given.Add(NetworkField.Port);
        }

        if (_server.UsesTls is not null || _server.Port == 6697)
        {
            _given.Add(NetworkField.Encryption);
        }

        if (_server.Password is not null)
        {
            _given.Add(NetworkField.ServerPassword);
        }

        if (server.Channel is { } channel && !_config.Channels.Exists(c => c.Name.Equals(channel, StringComparison.OrdinalIgnoreCase)))
        {
            _config.Channels.Add(_ofLink = new ChannelConfig { Name = channel, HasKey = server.ChannelKey is not null, Keeping = ChannelKeeping.Chosen });
            if (server.ChannelKey is { } key)
            {
                _secrets[Secrets.ChannelKey(_config.Id, channel)] = key;
            }

            _given.Add(NetworkField.Channels);
        }
    }

    private void TakeEncryption(CommandOptions typed)
    {
        if (typed.Has("tls") || typed.Has("notls"))
        {
            Try(NetworkField.Encryption, typed.Has("tls") ? "on" : "off");
        }
    }

    private void TakeShared(CommandOptions typed)
    {
        Try(typed, "host", NetworkField.LocalAddress);
        Try(typed, "cmdspeed", NetworkField.SendDelay);
        Try(typed, "cmdmax", NetworkField.SendAtOnce);
        if (typed.Has("auto") || typed.Has("noauto"))
        {
            Try(NetworkField.ConnectAtStart, typed.Has("auto") ? "on" : "off");
        }

        if (typed.Has("noproxy"))
        {
            _config.ProxyUse = ProxyUse.Off;
        }
    }

    private void Try(CommandOptions typed, string option, NetworkField field)
    {
        if (typed.Has(option))
        {
            Try(field, typed[option]);
        }
    }

    private void Try(NetworkField field, string value) => Problem ??= Set(field, value);

    /// <summary>Takes an answer, as a person types it. Gives what is wrong with it, or null.</summary>
    private string? Set(NetworkField field, string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        value = field is NetworkField.Password or NetworkField.ServerPassword or NetworkField.CertificatePassword or NetworkField.ProxyPassword or NetworkField.BouncerPassword ? value : value.Trim();
        var problem = Take(field, value);
        if (problem is null)
        {
            _given.Add(field);
        }

        return problem;
    }

    private string? Take(NetworkField field, string value)
    {
        const string YesOrNo = "Type yes or no";
        switch (field)
        {
            case NetworkField.Name:
                if (value.Length == 0)
                {
                    return "Type a name";
                }

                if (Named(_app, value) is { } other && other != Network)
                {
                    return $"There is a network {other.Title} already";
                }

                _config.Name = value;
                return null;
            case NetworkField.Address:
                var (server, problem) = TypedServer.Read(value);
                if (server is not null)
                {
                    TakeServer(server);
                }

                return problem;
            case NetworkField.Port:
                if (TypedServer.ReadPort(value) is not { } port)
                {
                    return "The port has to be a number up to 65535";
                }

                TakeServer(Known() with { Port = port.Number, UsesTls = port.IsEncrypted ? true : null });
                return null;
            case NetworkField.Encryption:
                if (IsYes(value) is not { } isEncrypted)
                {
                    return YesOrNo;
                }

                TakeServer(Known() with { UsesTls = isEncrypted });
                return null;
            case NetworkField.ServerPassword:
                if (value.Any(char.IsWhiteSpace))
                {
                    return "The server's password has no spaces";
                }

                TakeServer(Known() with { Password = value.Length == 0 ? "-" : value });
                return null;
            case NetworkField.AddressKind:
                AddressKind? kind = value.ToUpperInvariant() switch { "4" or "IPV4" => AddressKind.IPv4, "6" or "IPV6" => AddressKind.IPv6, "ANY" or "" => AddressKind.Any, _ => null };
                _kind = kind ?? _kind;
                return kind is null ? "Type ipv4, ipv6 or any" : null;
            case NetworkField.LocalAddress when IsServer:
                if (value.Length > 0 && !System.Net.IPAddress.TryParse(value, out _))
                {
                    return "Type one of this computer's addresses, such as 192.168.1.20";
                }

                _localAddress = value;
                return null;
            case NetworkField.Nick:
                if (value.Length == 0 || value.Any(char.IsWhiteSpace))
                {
                    return "Type a nick, without spaces";
                }

                _config.Nick = value;
                return null;
            case NetworkField.OtherNicks:
                _config.OtherNicks = [.. value.Split((char[])[' ', ','], StringSplitOptions.RemoveEmptyEntries)];
                return null;
            case NetworkField.UserName:
                if (value.Any(char.IsWhiteSpace))
                {
                    return "The user name has no spaces";
                }

                _config.UserName = value;
                return null;
            case NetworkField.RealName:
                _config.RealName = value;
                return null;
            case NetworkField.Login:
                return SetLogin(value);
            case NetworkField.Account:
                if (value.Any(char.IsWhiteSpace))
                {
                    return "The account's name has no spaces";
                }

                _config.Account = value;
                _config.Login = _config.Login == LoginKind.None && value.Length > 0 ? LoginKind.Password : _config.Login;
                return null;
            case NetworkField.Password:
                _secrets[Secrets.Account(_config.Id)] = value;
                _config.Login = _config.Login == LoginKind.None && value.Length > 0 ? LoginKind.Password : _config.Login;
                return null;
            case NetworkField.CertificateFile:
                var file = value.Trim('"');
                if (file.Length > 0 && !File.Exists(Path.Combine(_app.DataFolder, Uploads.PathOf(file))))
                {
                    return "There is no such certificate file";
                }

                _config.CertificateFile = file.Length > 0 ? Uploads.PathOf(file) : "";
                return null;
            case NetworkField.CertificatePassword:
                _secrets[Secrets.Certificate(_config.Id)] = value;
                return null;
            case NetworkField.TrustedCertificates:
                if (OwnCertificate.ReadFingerprints(value) is not { } fingerprints)
                {
                    return OwnCertificate.NoFingerprint;
                }

                _config.AcceptedCertificates = IsServer ? [.. _config.AcceptedCertificates.Union(fingerprints)] : fingerprints;
                return null;
            case NetworkField.Commands:
                _config.CommandsOnConnect = ReadCommands(value);
                return null;
            case NetworkField.Channels:
                var names = value.Split((char[])[' ', ','], StringSplitOptions.RemoveEmptyEntries).Select(n => n[0] is '#' or '&' or '+' or '!' ? n : "#" + n).Distinct(StringComparer.OrdinalIgnoreCase);
                _config.Channels = [.. names.Select(n => _config.Channels.Find(c => c.Name.Equals(n, StringComparison.OrdinalIgnoreCase)) ?? new ChannelConfig { Name = n, Keeping = ChannelKeeping.Chosen })];
                return null;
            case NetworkField.ConnectAtStart:
                if (IsYes(value) is not { } connects)
                {
                    return YesOrNo;
                }

                _config.ConnectAtStart = connects;
                return null;
            case NetworkField.ProxyPassword:
                _secrets[Secrets.Proxy(_config.Id)] = value;
                return UseProxy(value);
            case NetworkField.ProxyAddress or NetworkField.ProxyUser when value.Any(char.IsWhiteSpace):
                return field == NetworkField.ProxyAddress ? "An address has no spaces" : "The user name on the proxy has no spaces";
            case NetworkField.ProxyAddress or NetworkField.ProxyPort or NetworkField.ProxyKind or NetworkField.ProxyUser:
                return Write(field switch
                {
                    NetworkField.ProxyAddress => "proxy_address",
                    NetworkField.ProxyPort => "proxy_port",
                    NetworkField.ProxyKind => "proxy_kind",
                    _ => "proxy_user",
                }, value) ?? UseProxy(value);
            case NetworkField.BouncerPassword:
                _secrets[Secrets.Bouncer(_config.Id)] = value;
                return null;
            case NetworkField.Color:
                return Write("color", value);
            case NetworkField.BouncerUser or NetworkField.Device when value.Any(char.IsWhiteSpace):
                return field == NetworkField.Device ? "This computer's name for a bouncer has no spaces" : "The user name on the bouncer has no spaces";
            case NetworkField.Bouncer or NetworkField.BouncerUser or NetworkField.BouncerNetwork or NetworkField.Device:
                return Write(field switch
                {
                    NetworkField.Bouncer => "bouncer",
                    NetworkField.BouncerUser => "bouncer_user",
                    NetworkField.BouncerNetwork => "bouncer_network",
                    _ => "device",
                }, field == NetworkField.Bouncer && value.Length == 0 ? "none" : value);
            default:
                var name = field switch
                {
                    NetworkField.UserModes => "user_modes",
                    NetworkField.LocalAddress => "local_address",
                    NetworkField.SendDelay => "send_delay",
                    _ => "send_at_once",
                };
                return Write(name, value.Length == 0 && name != "user_modes" ? "default" : value);
        }
    }

    /// <summary>Changes it as /network set does.</summary>
    private string? Write(string option, string value) => Options.Network.First(o => o.Name == option).Write(_config, value);

    /// <summary>Who says something about a proxy wants the network to go through that one.</summary>
    private string? UseProxy(string value)
    {
        _config.ProxyUse = value.Length > 0 ? ProxyUse.On : _config.ProxyUse;
        return null;
    }

    /// <summary>What is missing for the proxy or the bouncer that was just set, or null.</summary>
    private string? WhyNotWay()
    {
        bool IsSaid(params NetworkField[] fields) => fields.Any(_given.Contains);
        string? Secret(string name) => _secrets.GetValueOrDefault(name) ?? _app.Secrets.Find(name);
        return _config is { ProxyUse: ProxyUse.On, ProxyHost: "" } && IsSaid(NetworkField.ProxyAddress, NetworkField.ProxyPort, NetworkField.ProxyKind, NetworkField.ProxyUser, NetworkField.ProxyPassword)
                ? "The proxy's address is missing. -proxy_address takes it"
            : !IsSaid(NetworkField.Bouncer, NetworkField.BouncerUser, NetworkField.BouncerPassword, NetworkField.BouncerNetwork) ? null
            : _config.Bouncer == BouncerKind.None ? _given.Contains(NetworkField.Bouncer) ? null : "Say which bouncer it is, with -bouncer soju or -bouncer znc"
            : _config.BouncerUser.Length == 0 ? "Your user name on the bouncer is missing. -bouncer_user takes it"
            : !_config.UsesBouncerCertificate && Secret(Secrets.Bouncer(_config.Id)) is not { Length: > 0 } ? "Your password on the bouncer is missing. -bouncer_password takes it"
            : null;
    }

    /// <summary>The server that the other answers are about.</summary>
    private TypedServer Known() => _server ?? (_at is { } at && _config.Servers[at] is var its
        ? new TypedServer(its.Host, its.PortIn(_config.UseTls), its.IsEncrypted(_config.UseTls)) : new TypedServer(""));

    private string? SetLogin(string method)
    {
        (LoginKind, SaslMethod)? its = method.ToUpperInvariant() switch
        {
            "" or "NONE" => (LoginKind.None, SaslMethod.Automatic),
            "PASSWORD" => (LoginKind.Password, SaslMethod.Automatic),
            "PLAIN" => (LoginKind.Password, SaslMethod.Plain),
            "SCRAM-SHA-256" => (LoginKind.Password, SaslMethod.ScramSha256),
            "SCRAM-SHA-512" => (LoginKind.Password, SaslMethod.ScramSha512),
            "EXTERNAL" => (LoginKind.Certificate, SaslMethod.Automatic),
            "ECDSA-NIST256P-CHALLENGE" => (LoginKind.Key, SaslMethod.Automatic),
            "NICKSERV" => (LoginKind.NickServ, SaslMethod.Automatic),
            _ => null,
        };
        if (its is not { } login)
        {
            return $"There is no login {method}, only none, {string.Join(", ", LoginMethods)}";
        }

        (_config.Login, _config.SaslMethod) = login;
        return null;
    }

    private static bool? IsYes(string text) => text.ToUpperInvariant() switch
    {
        "YES" or "Y" or "ON" or "TLS" or "SSL" => true,
        "NO" or "N" or "OFF" => false,
        _ => null,
    };

    /// <summary>The same as one text. A ; within a command is written twice there, as in an alias.</summary>
    public static string JoinCommands(IEnumerable<string> commands)
    {
        ArgumentNullException.ThrowIfNull(commands);
        return string.Join("; ", commands.Select(c => c.Replace(";", ";;", StringComparison.Ordinal)));
    }

    /// <summary>
    /// Commands with ; between them, as people have them for other programs: a slash is not needed,
    /// and a wait of more than 300 is in milliseconds. A ^ in front stays, as it hides what comes of a command.
    /// A ; within a command is written as \; or twice.
    /// </summary>
    public static List<string> ReadCommands(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        List<string> commands = [];
        foreach (var part in text.Replace("\\;", "\u0001", StringComparison.Ordinal).Replace(";;", "\u0001", StringComparison.Ordinal).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var typed = part.Replace('\u0001', ';').TrimStart('/');
            var command = typed.TrimStart('^', '/');
            if (command.Length == 0)
            {
                continue;
            }

            var (name, rest) = CommandCall.Split(command);
            commands.Add(name.Equals("wait", StringComparison.OrdinalIgnoreCase) && ReadWait(rest) is { } seconds
                ? string.Create(CultureInfo.InvariantCulture, $"/wait {seconds}") : (typed.StartsWith('^') ? "/^" : "/") + command);
        }

        return commands;
    }

    private const double LongestWait = 300;

    /// <summary>
    /// How many seconds a wait is, or null when it isn't a number. The longest is 300, so more than
    /// that is in milliseconds, as other programs have it. What comes of it stays the same when it
    /// is read again.
    /// </summary>
    internal static double? ReadWait(string text) =>
        double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var time) ? time > LongestWait ? Math.Min(time / 1000, LongestWait) : time : null;

    /// <summary>Adds or changes the network, with its passwords. It isn't connected to by that.</summary>
    public DraftResult Apply()
    {
        if (Problem is not null)
        {
            return new(null, Problem);
        }

        if (_config.Name.Length == 0 && _server is { Host.Length: > 0 })
        {
            var isTaken = Named(_app, _server.Host) is not null;
            if (Take(NetworkField.Name, isTaken ? string.Create(CultureInfo.InvariantCulture, $"{_server.Host} {_server.UsedPort}") : _server.Host) is { } taken)
            {
                return new(null, taken);
            }
        }

        if (_config.Name.Length == 0)
        {
            return new(null, "The network needs a name");
        }

        if (IsServer && _at is null && _server is not { Host.Length: > 0 })
        {
            return new(null, "Type the server's address, such as irc.example.org");
        }

        if (_server is { IsUsuallyPlain: true, Port: { } plain })
        {
            return new(null, $"Port {plain} is for connections without encryption. To use it that way, add -notls");
        }

        var (place, wrong) = PlaceServer();
        if (wrong is not null)
        {
            return new(null, wrong);
        }

        if (WhyNotWay() is { } missing)
        {
            return new(null, missing);
        }

        var hasPassword = (_secrets.GetValueOrDefault(Secrets.Account(_config.Id)) ?? _app.Secrets.Find(Secrets.Account(_config.Id))) is { Length: > 0 };
        if (_config.Bouncer == BouncerKind.None && _config.Login is LoginKind.Password or LoginKind.NickServ && !hasPassword)
        {
            return new(null, "The password of the account is missing. -sasl_password takes it");
        }

        if (_config.Host.Length > 0 && NetworkEdits.WhyNot(_config, hasPassword, _app.DataFolder) is { } problem)
        {
            return new(null, problem.Text);
        }

        var quoted = CommandOptions.Quoted(_config.Name);
        var notes = string.Concat(_notes.Select(n => ". " + n));
        if (Network is { } network)
        {
            var needsConnecting = NetworkEdits.Change(network, _config, _secrets, _config.AcceptedCertificates);
            return new(network, $"{place ?? $"Changed {network.Title}"}{(needsConnecting ? ". It counts from the next connection on. /reconnect connects again" : "")}{notes}") { NeedsConnecting = needsConnecting };
        }

        var made = NetworkEdits.Add(_app, _config, _secrets);
        return new(made, $"Added {made.Title}. {(_config.Host.Length == 0 ? $"/server add -network {quoted} ADDRESS adds a server to it" : $"/network connect {quoted} connects to it")}{notes}");
    }

    /// <summary>Puts the server where it belongs in the settings. Gives what to say about it, or what is wrong.</summary>
    private (string? Said, string? Problem) PlaceServer()
    {
        if (_server is null && (_at is null || !IsServer))
        {
            return (null, null);
        }

        var typed = Known();
        if (typed.Host.Length == 0)
        {
            return (null, $"{(_config.Name.Length > 0 ? _config.Name : "The network")} has no server that this could be for. Give its address too, or add it with /server add");
        }

        var isFirstEncrypted = _config.UseTls;
        List<(ServerEntry Server, string Password)> all = [.. _config.Servers.Select(s => (s, _app.Secrets.Find(NetworkEdits.PasswordName(_config, s)) ?? ""))];
        var old = _at is { } at ? all[at] : default;

        // What nobody said anything about stays, unless it is another server now.
        if (old.Server is { } was && was.Host.Equals(typed.Host, StringComparison.OrdinalIgnoreCase))
        {
            var (port, isEncrypted) = (was.PortIn(isFirstEncrypted), was.IsEncrypted(isFirstEncrypted));
            typed = typed with
            {
                Port = typed.Port ?? (typed.UsesTls is null || typed.UsesTls == isEncrypted ? port : null),
                UsesTls = typed.UsesTls ?? (typed.Port is null || typed.Port == port ? isEncrypted : null),
            };
        }

        var usesTls = typed.UsesTls ?? true;
        if (!usesTls && _config.Bouncer != BouncerKind.None && isFirstEncrypted && all.Count > 0)
        {
            return (null, "Your password for the bouncer would go to this server without encryption");
        }

        var server = new ServerEntry(typed.Host, typed.Port ?? (usesTls ? 6697 : 6667))
        {
            UsesTls = usesTls,
            AddressKind = _kind is { } kind ? kind == AddressKind.Any ? null : kind : old.Server?.AddressKind,
            LocalAddress = _localAddress ?? old.Server?.LocalAddress ?? "",
        };
        var password = typed.Password is { } its ? its == "-" ? "" : its : old.Password ?? "";
        if (_at is { } index)
        {
            all.RemoveAt(index);
        }

        all.Insert(IsFirst ? 0 : _at ?? all.Count, (server, password));
        NetworkEdits.PlaceServers(_config, all, _secrets);
        var isFirst = IsFirst && all.Count > 1 ? ". It is tried first" : "";
        return (_at is not null ? $"Changed {server.Describe(usesTls)}, in {_config.Name}{isFirst}"
            : isFirst.Length > 0 ? $"Added {server.Describe(usesTls)} to {_config.Name}{isFirst}"
            : all.Count == 1 ? $"Added {server.Describe(usesTls)} to {_config.Name}"
            : $"Added {server.Describe(usesTls)} to {_config.Name}, as server {all.Count} of it", null);
    }
}
