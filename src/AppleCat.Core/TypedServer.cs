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
using System.Net;
using System.Net.Sockets;
using System.Text;
using AppleCat.Irc.Net;
using AppleCat.Irc.Protocol;

namespace AppleCat.Core;

/// <summary>
/// A server as someone typed it, in any of the usual ways: an address with a port after a space, a
/// colon or a slash, with + before the port for encryption, or an irc: link. What wasn't typed is null.
/// </summary>
/// <param name="Port">The port, or null when none was typed.</param>
/// <param name="UsesTls">Whether to encrypt the connection, or null when nothing was said about it.</param>
/// <param name="Password">The server's password. "-" stands for taking it away.</param>
public sealed record TypedServer(string Host, int? Port = null, bool? UsesTls = null, string? Password = null)
{
    public string? Channel { get; init; }

    public string? ChannelKey { get; init; }

    /// <summary>A port that servers have for connections without encryption, though nobody said so.</summary>
    public bool IsUsuallyPlain => UsesTls is null && Port is >= 6660 and <= 6669;

    /// <summary>The port to connect to.</summary>
    public int UsedPort => Port ?? (UsesTls == false ? 6667 : 6697);

    /// <summary>
    /// Reads an address, a port and a password, as far as they are there. Without a server, the
    /// problem says what is wrong.
    /// </summary>
    public static (TypedServer? Server, string? Problem) Read(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Read([.. CommandOptions.SplitWords(text).Select(w => w.Text)]);
    }

    internal static (TypedServer? Server, string? Problem) Read(IReadOnlyList<string> words)
    {
        if (words.Count == 0)
        {
            return (null, "Type the server's address, such as irc.example.org");
        }

        var server = ReadAddress(words[0]);
        if (server is null)
        {
            return (null, $"{words[0]} isn't an address");
        }

        var at = 1;
        if (server.Port is null && words.Count > 1)
        {
            if (ReadPort(words[1]) is not { } port)
            {
                return (null, "The port has to be a number up to 65535. A password comes after it");
            }

            server = server with { Port = port.Number, UsesTls = port.IsEncrypted ? true : server.UsesTls };
            at = 2;
        }

        return words.Count > at + 1 ? (null, $"There is something left after the password: {string.Join(' ', words.Skip(at + 1))}")
            : (words.Count > at ? server with { Password = words[at] } : server, null);
    }

    /// <summary>A port, with + before it when it is encrypted, or null when it is none.</summary>
    public static (int Number, bool IsEncrypted)? ReadPort(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var digits = text.StartsWith('+') ? text[1..] : text;
        return int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is > 0 and < 65536 ? (port, text[0] == '+') : null;
    }

    /// <summary>It can hardly be anything but an address, such as the name of a network.</summary>
    internal static bool LooksLikeOne(string text) =>
        text.Contains('.', StringComparison.Ordinal) || text.Contains(':', StringComparison.Ordinal) || text.Contains('/', StringComparison.Ordinal) || text.Equals("localhost", StringComparison.OrdinalIgnoreCase);

    private static TypedServer? ReadAddress(string text)
    {
        if (text.Contains("://", StringComparison.Ordinal))
        {
            return IrcLink.Parse(text) is not { } link ? null : ReadLink(text, link);
        }

        // [2001:db8::1]:6697, or without the port.
        if (text.StartsWith('['))
        {
            var end = text.IndexOf(']', StringComparison.Ordinal);
            return end < 0 || !IsIPv6(text[1..end]) ? null : end == text.Length - 1 ? new TypedServer(text[1..end])
                : text[end + 1] is ':' or '/' ? With(text[1..end], text[(end + 2)..]) : null;
        }

        if (IsIPv6(text))
        {
            return new TypedServer(text);
        }

        var cut = text.IndexOfAny([':', '/']);
        return cut < 0 ? With(text, null) : With(text[..cut], text[(cut + 1)..]);
    }

    private static TypedServer? With(string host, string? port) =>
        Uri.CheckHostName(host) == UriHostNameType.Unknown ? null
        : string.IsNullOrEmpty(port) ? new TypedServer(host)
        : ReadPort(port) is { } its ? new TypedServer(host, its.Number, its.IsEncrypted ? true : null) : null;

    private static TypedServer ReadLink(string text, IrcLink link)
    {
        // The link has the usual port when it names none, and it matters here which of both it is.
        var place = text[(text.IndexOf("://", StringComparison.Ordinal) + 3)..].Split('/', '#', '?')[0];
        var hasPort = place.LastIndexOf(':') > place.LastIndexOf(']');
        var host = link.Host.Trim('[', ']');
        return new TypedServer(host, hasPort ? link.Port : null, text.StartsWith("ircs", StringComparison.OrdinalIgnoreCase) ? true : hasPort && !link.UseTls ? false : null)
        {
            Channel = link.Channel,
            ChannelKey = link.Key,
        };
    }

    private static bool IsIPv6(string text) => IPAddress.TryParse(text, out var address) && address.AddressFamily == AddressFamily.InterNetworkV6;
}

/// <summary>One of the servers of a network, as its settings have it: as text, such as "irc2.example.org +6697 -4".</summary>
/// <param name="Port">The port, or null for the usual one.</param>
public sealed record ServerEntry(string Host, int? Port = null)
{
    private static readonly ImmutableDictionary<string, bool> Known = new Dictionary<string, bool>
    {
        ["4"] = false,
        ["6"] = false,
        ["tls"] = false,
        ["notls"] = false,
        ["host"] = true,
    }.ToImmutableDictionary();

    /// <summary>Whether it is encrypted, or null for as the first server is.</summary>
    public bool? UsesTls { get; init; }

    /// <summary>Which kind of address to connect to, or null for that of the network.</summary>
    public AddressKind? AddressKind { get; init; }

    /// <summary>Which address of this computer to connect from, or nothing for that of the network.</summary>
    public string LocalAddress { get; init; } = "";

    /// <summary>Whether it is encrypted, in a network whose first server is or isn't.</summary>
    public bool IsEncrypted(bool isFirstEncrypted) => UsesTls ?? isFirstEncrypted;

    public int PortIn(bool isFirstEncrypted) => Port ?? (IsEncrypted(isFirstEncrypted) ? 6697 : 6667);

    /// <summary>Reads what <see cref="ToString"/> writes, and what people type. Null when it isn't one. A password has no place in it.</summary>
    public static ServerEntry? Read(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var typed = CommandOptions.Read(text, Known);
        return typed.Problem is null && TypedServer.Read(typed.Words) is { Server: { Password: null, Channel: null } server } && !(typed.Has("host") && !IPAddress.TryParse(typed["host"], out _))
            ? new ServerEntry(server.Host, server.Port)
            {
                UsesTls = typed.Has("notls") ? false : typed.Has("tls") ? true : server.UsesTls,
                AddressKind = typed.Has("4") ? Irc.Net.AddressKind.IPv4 : typed.Has("6") ? Irc.Net.AddressKind.IPv6 : null,
                LocalAddress = typed["host"],
            }
            : null;
    }

    /// <summary>What goes after the address and the port.</summary>
    internal string Options => string.Concat(
        AddressKind switch { Irc.Net.AddressKind.IPv4 => " -4", Irc.Net.AddressKind.IPv6 => " -6", _ => "" }, LocalAddress.Length > 0 ? " -host " + LocalAddress : "").TrimStart();

    /// <summary>It is the same server as the other, whatever else is set.</summary>
    internal bool IsAt(string host, int? port, bool isFirstEncrypted) => Host.Equals(host, StringComparison.OrdinalIgnoreCase) && (port is null || port == PortIn(isFirstEncrypted));

    /// <summary>How it is called in a list, such as irc.example.org 6697.</summary>
    internal string Describe(bool isFirstEncrypted) => string.Create(CultureInfo.InvariantCulture,
        $"{Host} {PortIn(isFirstEncrypted)}{(IsEncrypted(isFirstEncrypted) ? "" : ", without encryption")}{AddressKind switch { Irc.Net.AddressKind.IPv4 => ", only IPv4", Irc.Net.AddressKind.IPv6 => ", only IPv6", _ => "" }}{(LocalAddress.Length > 0 ? $", from {LocalAddress}" : "")}");

    public override string ToString()
    {
        var text = new StringBuilder(Host);
        if (Port is not null || UsesTls == true)
        {
            text.Append(CultureInfo.InvariantCulture, $" {(UsesTls == true ? "+" : "")}{PortIn(true)}");
        }

        return text.Append(UsesTls == false ? " -notls" : "").Append(Options.Length > 0 ? " " + Options : "").ToString();
    }
}
