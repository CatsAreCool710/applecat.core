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

/// <summary>A network on the bouncer as someone wants it. What is null is up to the bouncer, or stays as it is. Nothing at all takes a value away.</summary>
public sealed record BouncerDraft
{
    internal static ImmutableDictionary<string, bool> Options { get; } = new Dictionary<string, bool>
    {
        ["name"] = true,
        ["address"] = true,
        ["port"] = true,
        ["tls"] = false,
        ["notls"] = false,
        ["nick"] = true,
        ["alternate_nick"] = true,
        ["user"] = true,
        ["realname"] = true,
        ["password"] = true,
    }.ToImmutableDictionary();

    /// <summary>Those for a new one, which can come to AppleCat too.</summary>
    internal static ImmutableDictionary<string, bool> NewOptions { get; } = Options.Add("import", false).Remove("address");

    public string? Name { get; init; }

    public string? Address { get; init; }

    public int? Port { get; init; }

    public bool? UsesTls { get; init; }

    public string? Nick { get; init; }

    /// <summary>The nick for when that one is taken. Only ZNC has this.</summary>
    public string? OtherNick { get; init; }

    public string? UserName { get; init; }

    public string? RealName { get; init; }

    /// <summary>The server's password.</summary>
    public string? Password { get; init; }

    /// <summary>Reads what was typed after add or modify. What is left is the name of the network to change.</summary>
    internal static (BouncerDraft Draft, string Left, bool IsWanted, string? Problem) Read(string text, bool isNew)
    {
        var typed = CommandOptions.Read(text, isNew ? NewOptions : Options);
        var problem = typed.Problem;
        string? Given(string option) => typed.Has(option) ? typed[option].Trim() : null;
        var (name, words) = isNew ? NetworkDraft.NameFirst(typed.Words) : ("", typed.Has("address") ? [.. CommandOptions.SplitWords(typed["address"]).Select(w => w.Text)] : []);
        TypedServer? server = null;
        if (words.Count > 0 || isNew || typed.Has("address"))
        {
            (server, var wrong) = TypedServer.Read(words);
            problem ??= wrong;
        }

        if (typed.Has("port"))
        {
            if (TypedServer.ReadPort(typed["port"]) is { } port)
            {
                server = (server ?? new TypedServer("")) with { Port = port.Number, UsesTls = port.IsEncrypted ? true : server?.UsesTls };
            }
            else
            {
                problem ??= "The port has to be a number up to 65535";
            }
        }

        server = typed.Has("tls") || typed.Has("notls") ? (server ?? new TypedServer("")) with { UsesTls = typed.Has("tls") } : server;
        if (server is { Host.Length: > 0, IsUsuallyPlain: true })
        {
            problem ??= $"Port {server.Port} is for connections without encryption. To use it that way, add -notls";
        }

        var draft = new BouncerDraft
        {
            Name = Given("name") ?? (name.Length > 0 ? name : null),
            Address = server is { Host.Length: > 0 } ? server.Host : null,
            Port = server?.Port,
            UsesTls = server?.UsesTls,
            Nick = Given("nick"),
            OtherNick = Given("alternate_nick"),
            UserName = Given("user"),
            RealName = Given("realname"),
            Password = typed.Has("password") ? typed["password"] : server?.Password is { } password ? password == "-" ? "" : password : null,
        };
        return (draft, isNew ? "" : string.Join(' ', typed.Words), typed.Has("import"), problem);
    }

    /// <summary>Whether what was typed has a password in it. When it can't be read, it counts as one.</summary>
    internal static bool HasSecret(string text, bool isNew) => Read(text, isNew) is { Draft.Password.Length: > 0 } or { Problem: not null };

    /// <summary>What is wrong with it for a kind of bouncer, or null.</summary>
    internal string? WhyNot(bool isZnc, bool isNew)
    {
        static bool HasSpace(string? text) => text?.Any(char.IsWhiteSpace) == true;
        return isNew && Address is null ? "Type the server's address, such as irc.example.org"
            : HasSpace(Address) ? "An address has no spaces"
            : HasSpace(Nick) || HasSpace(OtherNick) ? "A nick has no spaces"
            : HasSpace(UserName) ? "The user name has no spaces"
            : !isZnc ? OtherNick is not null ? "soju has no alternate nick for a network" : null
            : HasSpace(Password) ? "ZNC takes no password with spaces"
            : isNew ? Name is null ? "ZNC needs a name for the network. -name takes it"
                : Name.Length == 0 || !Name.All(n => char.IsAsciiLetterOrDigit(n) || n is '-' or '_') ? "ZNC's names for networks have only letters, numbers, - and _" : null
            : Name is not null ? "ZNC can't give a network another name"
            : Address is null && (Port is not null || UsesTls is not null || Password is not null) ? "On ZNC, a port, encryption and a password belong to a server. Type its address after -address"
            : null;
    }

    /// <summary>The same as soju has it.</summary>
    internal Dictionary<string, string> ForSoju() => new (string Name, string? Value)[]
        {
            ("name", Name), ("host", Address), ("port", Port?.ToString(CultureInfo.InvariantCulture)), ("tls", UsesTls switch { true => "1", false => "0", _ => null }),
            ("nickname", Nick), ("username", UserName), ("realname", RealName), ("pass", Password),
        }.Where(v => v.Value is not null).ToDictionary(v => v.Name, v => v.Value!, StringComparer.Ordinal);

    /// <summary>What to tell ZNC's module for that, one line for each.</summary>
    internal IEnumerable<string> ForZnc(string network)
    {
        if (Address is not null)
        {
            var server = new TypedServer(Address, Port, UsesTls);
            yield return $"AddServer $me {network} {Address} {(UsesTls == false ? "" : "+")}{server.UsedPort.ToString(CultureInfo.InvariantCulture)}{(string.IsNullOrEmpty(Password) ? "" : " " + Password)}";
        }

        foreach (var (what, value) in new[] { ("Nick", Nick), ("AltNick", OtherNick), ("Ident", UserName), ("RealName", RealName) })
        {
            if (value is not null)
            {
                yield return $"SetNetwork {what} $me {network} {value}";
            }
        }
    }
}

/// <summary>The networks and users of a bouncer: listing, adding, changing and removing them.</summary>
public static partial class Commands
{
    private const string NoBouncer = "This network doesn't go through a bouncer";

    private static readonly ImmutableDictionary<string, bool> SureOption = ImmutableDictionary<string, bool>.Empty.Add("yes", false);

    private static readonly ImmutableDictionary<string, bool> BouncerUserOptions = SureOption.Add("admin", false);

    /// <summary>Those of /bouncer channel modify. ZNC has only the last.</summary>
    internal static ImmutableDictionary<string, bool> BouncerChannelOptions { get; } = new Dictionary<string, bool>
    {
        ["relay"] = true,
        ["reattach"] = true,
        ["detach"] = true,
        ["after"] = true,
        ["buffer"] = true,
    }.ToImmutableDictionary();

    /// <summary>Those that take one of soju's filters.</summary>
    private static readonly string[] _filtered = ["relay", "reattach", "detach"];

    /// <summary>Adds a network to the bouncer, and to AppleCat too when that is wanted. Tells the user what came of it.</summary>
    public static Task<bool> AddToBouncerAsync(ChatApp app, ChatNetwork bouncer, BouncerDraft draft, bool isWantedHere) =>
        OnBouncerAsync(app, bouncer, c => AddToBouncer(c, draft, isWantedHere));

    /// <summary>Changes a network of the bouncer, and tells the user what came of it.</summary>
    public static Task<bool> ChangeOnBouncerAsync(ChatApp app, ChatNetwork bouncer, string name, BouncerDraft changes) =>
        OnBouncerAsync(app, bouncer, c => ChangeOnBouncer(c, name, changes));

    /// <summary>Removes a network from the bouncer for good. Whoever calls this has asked.</summary>
    public static Task<bool> RemoveFromBouncerAsync(ChatApp app, ChatNetwork bouncer, string name) =>
        OnBouncerAsync(app, bouncer, c => RemoveFromBouncer(c, name, isSure: true));

    /// <summary>Adds a user to the bouncer.</summary>
    public static Task<bool> AddBouncerUserAsync(ChatApp app, ChatNetwork bouncer, string name, string password, bool isAdmin) =>
        OnBouncerAsync(app, bouncer, c => AddBouncerUser(c, name, password, isAdmin));

    private static Task<bool> OnBouncerAsync(ChatApp app, ChatNetwork bouncer, Func<CommandCall, Task<bool>> run)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(bouncer);
        return app.AsUserAsync(() => app.DoAsync(new CommandCall(app, bouncer.Server, ""), run));
    }

    /// <summary>Whether a password is among what was typed after /bouncer.</summary>
    private static bool HasBouncerSecret(string typed)
    {
        var (verb, rest) = CommandCall.Split(typed);
        return verb.ToUpperInvariant() is "LOGIN" or "USER" or "COMMANDS"
            || (verb.ToUpperInvariant() is "ADD" or "MODIFY" && rest.Length > 0 && BouncerDraft.HasSecret(rest, verb.Equals("add", StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>Says something to a bouncer's own service, from whichever network the user is at.</summary>
    private static Task<bool> ToBouncer(CommandCall c, BouncerKind kind, string service)
    {
        var (bouncer, wrong) = c.App.BouncerFor(c.Network, kind);
        return bouncer is null ? Problem(c, wrong!) : c.Through(bouncer).Network.SayToAsync(service, c.Rest, MessageKind.Message, null);
    }

    private static async Task<bool> Bouncer(CommandCall c)
    {
        var (what, rest) = CommandCall.Split(c.Rest);
        what = what.ToLowerInvariant();
        if (what != "use")
        {
            var (bouncer, wrong) = c.App.BouncerFor(c.Network);
            if (bouncer is null)
            {
                return await Problem(c, wrong!);
            }

            c = c.Through(bouncer);
        }

        switch (what)
        {
            case "" or "list":
                return await ListBouncerNetworks(c);
            case "add" or "modify" when rest.Length > 0:
                var (draft, name, isWanted, problem) = BouncerDraft.Read(rest, what == "add");
                return problem is not null ? await Problem(c, problem) : what == "add" ? await AddToBouncer(c, draft, isWanted)
                    : name.Length == 0 ? await Problem(c, "Type the name of the network to change, after the options") : await ChangeOnBouncer(c, name, draft);
            case "remove" when rest.Length > 0:
                var typed = CommandOptions.Read(rest, SureOption);
                return typed.Problem is { } mistake ? await Problem(c, mistake) : await RemoveFromBouncer(c, string.Join(' ', typed.Words), typed.Has("yes"));
            default:
                return _bouncerWork.Contains(what) ? await WorkOnBouncer(c, what) : await Usage(c, "bouncer");
        }
    }

    private static async Task<bool> ListBouncerNetworks(CommandCall c)
    {
        if (c.Network.Config.Bouncer != BouncerKind.None && !await c.Network.ListBouncerNetworksAsync(isAsked: true))
        {
            return false;
        }

        var networks = c.Network.BouncerNetworks.Values;
        foreach (var network in networks.OrderBy(n => n.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            Show(c, $"{network.Name}: {network.State}{(network.Error is { } error ? ", " + error : "")}");
        }

        return await Answer(c, networks.Count == 0 ? "No networks from a bouncer here" : Listed(c, Wording.Count(networks.Count, "network", "networks")));
    }

    private static BouncerNetwork? OnBouncer(CommandCall c, string name) => c.Network.BouncerNetworks.Values.FirstOrDefault(n => n.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static async Task<bool> AddToBouncer(CommandCall c, BouncerDraft draft, bool isWantedHere)
    {
        var bouncer = c.Network;
        var isZnc = bouncer.Config.Bouncer == BouncerKind.Znc;
        if ((bouncer.Config.Bouncer == BouncerKind.None ? NoBouncer : draft.WhyNot(isZnc, isNew: true)) is { } wrong)
        {
            return await Problem(c, wrong);
        }

        if (!await bouncer.ListBouncerNetworksAsync(isAsked: true))
        {
            return false;
        }

        // ZNC adds a network by its name, and one of its modules knows the rest.
        var added = "";
        var called = draft.Name is { Length: > 0 } name ? name : draft.Address!;
        if (!(isZnc ? await Tell(c, "AddNetwork " + called) && await ToPanel(c, draft.ForZnc(called)) : await bouncer.SendAsync(async irc => added = await irc.AddBouncerNetworkAsync(draft.ForSoju()))))
        {
            return false;
        }

        if (!isWantedHere)
        {
            return isZnc || await Answer(c, $"Added {called}");
        }

        // What came of it on ZNC shows in its list.
        if (isZnc && (!await bouncer.ListBouncerNetworksAsync(isAsked: true) || OnBouncer(c, called) is null))
        {
            return false;
        }

        var made = (isZnc ? OnBouncer(c, called) : bouncer.BouncerNetworks.Values.FirstOrDefault(n => n.Id == added))
            ?? new BouncerNetwork(added, ImmutableSortedDictionary<string, string>.Empty.Add("name", called));
        var here = c.App.AddBouncerNetwork(bouncer, made);
        await NetworkEdits.ConnectBouncerNetworkAsync(here);
        return await Answer(c, $"Added {here.Title} to {bouncer.BouncerName} and to AppleCat");
    }

    private static async Task<bool> ChangeOnBouncer(CommandCall c, string name, BouncerDraft changes)
    {
        var bouncer = c.Network;
        var isZnc = bouncer.Config.Bouncer == BouncerKind.Znc;
        if ((bouncer.Config.Bouncer == BouncerKind.None ? NoBouncer : changes == new BouncerDraft() ? "Say what to change, such as -nick ann" : changes.WhyNot(isZnc, isNew: false)) is { } wrong)
        {
            return await Problem(c, wrong);
        }

        if (!await bouncer.ListBouncerNetworksAsync(isAsked: true))
        {
            return false;
        }

        // What came of it, ZNC says itself.
        return OnBouncer(c, name) is not { } found ? await Problem(c, $"The bouncer has no network {name}")
            : isZnc ? await ToPanel(c, changes.ForZnc(found.Name))
            : await bouncer.SendAsync(irc => irc.ChangeBouncerNetworkAsync(found.Id, changes.ForSoju())) && await Answer(c, $"Changed {found.Name}");
    }

    private static async Task<bool> RemoveFromBouncer(CommandCall c, string name, bool isSure)
    {
        if (c.Network.Config.Bouncer == BouncerKind.None)
        {
            return await Problem(c, NoBouncer);
        }

        if (name.Length == 0)
        {
            return await Usage(c, "bouncer");
        }

        var network = c.Network;
        var config = network.Config;
        var number = network.ConnectionNumber;
        bool IsSame() => network.Config == config && network.ConnectionNumber == number && network.IsConnected && c.App.Networks.Contains(network);
        bool Named(BouncerNetwork n) => n.Name.Equals(name, StringComparison.OrdinalIgnoreCase);
        var previous = network.BouncerNetworks.Values.Where(Named).ToList();
        if (!await network.ListBouncerNetworksAsync(isAsked: true))
        {
            return false;
        }

        var listed = network.BouncerNetworks.Values.Where(Named).ToList();
        if (listed.Count == 0)
        {
            return await Problem(c, $"The bouncer has no network {name}");
        }

        var found = listed[0];
        if (!IsSame() || listed.Count != 1 || previous.Count > 1 || previous is [var old] && old.Id != found.Id)
        {
            return await Problem(c, $"Check the list of networks before removing {name}");
        }

        if (!isSure)
        {
            return await Answer(c, $"What {c.Network.BouncerName} saved for {found.Name} may be deleted too. To remove it for good, type /bouncer remove -yes {CommandOptions.Quoted(found.Name)}");
        }

        if (config.Bouncer == BouncerKind.Znc)
        {
            if (!await Tell(c, "DelNetwork " + found.Name))
            {
                return false;
            }

            if (!IsSame() || !await network.ListZncNetworksAsync(isAsked: false, afterRemoval: true)
                || network.BouncerNetworks.ContainsKey(found.Id) || network.BouncerNetworks.Values.Any(Named))
            {
                return await Problem(c, $"Couldn't confirm that ZNC removed {found.Name}");
            }
        }
        else if (!await network.SendAsync(irc => irc.RemoveBouncerNetworkAsync(found.Id)))
        {
            return false;
        }

        return IsSame() ? await Answer(c, $"Removed {found.Name}") : await Problem(c, $"Couldn't confirm that {found.Name} was removed");
    }

    private static async Task<bool> ToPanel(CommandCall c, IEnumerable<string> lines)
    {
        foreach (var line in lines)
        {
            if (!await ToPanel(c, line))
            {
                return false;
            }
        }

        return true;
    }

    private static async Task<bool> AddBouncerUser(CommandCall c, string name, string password, bool isAdmin) =>
        c.Network.Config.Bouncer == BouncerKind.None ? await Problem(c, NoBouncer)
        : c.Network.Config.Bouncer == BouncerKind.Soju ? await Tell(c, SojuCommands.AddUser(name, password, isAdmin))
        : await ToPanel(c, $"AddUser {name} {password}") && (!isAdmin || await ToPanel(c, $"Set Admin {name} true"));

    private static async Task<bool> BouncerUser(CommandCall c, string text, bool isZnc)
    {
        var (what, rest) = CommandCall.Split(text);
        var typed = CommandOptions.Read(rest, BouncerUserOptions);
        if (typed.Problem is { } wrong)
        {
            return await Problem(c, wrong);
        }

        switch (what.ToLowerInvariant(), typed.Words)
        {
            case ("" or "list", []):
                return isZnc ? await ToPanel(c, "ListUsers") : await Tell(c, "user status");
            case ("add", [var name, var password]):
                return await AddBouncerUser(c, name, password, typed.Has("admin"));
            case ("remove", [var name]) when !typed.Has("yes"):
                return await Answer(c, $"The networks and settings that {name} has on the bouncer are deleted too, and that can't be undone. To do it, type /bouncer user remove -yes {name}");
            case ("remove", [var name]):
                return isZnc ? await ToPanel(c, "DelUser " + name) : await Tell(c, SojuCommands.RemoveUser(name));
            case ("on" or "off", [var name]):
                return isZnc ? await Problem(c, "ZNC can't turn a user off") : await Tell(c, SojuCommands.EnableUser(name, what.Equals("on", StringComparison.OrdinalIgnoreCase)));
            default:
                return await Usage(c, "bouncer");
        }
    }

    private static async Task<bool> BouncerChannel(CommandCall c, string text, bool isZnc)
    {
        var (what, rest) = CommandCall.Split(text);
        if (what.Equals("list", StringComparison.OrdinalIgnoreCase) && rest.Length == 0)
        {
            return await Tell(c, isZnc ? "ListChans" : "channel status");
        }

        var typed = CommandOptions.Read(rest, BouncerChannelOptions);
        if (typed.Problem is { } wrong)
        {
            return await Problem(c, wrong);
        }

        var channel = typed.Words.Count == 1 ? typed.Words[0] : typed.Words.Count == 0 && c.Conversation.Kind == ConversationKind.Channel ? c.Conversation.Name : "";
        if (!what.Equals("modify", StringComparison.OrdinalIgnoreCase) || channel.Length == 0 || typed.Given.Count == 0)
        {
            return await Usage(c, "bouncer");
        }

        if (c.Network.WhyNotOnBouncer(channel) is { } unclear)
        {
            return await Problem(c, unclear);
        }

        if (isZnc)
        {
            return typed is { Given.Count: 1 } && typed.Has("buffer") && typed["buffer"] is { Length: > 0 } size && size.All(char.IsAsciiDigit)
                ? await Tell(c, $"SetBuffer {channel} {size}") : await Problem(c, "For a channel, ZNC only has -buffer and how many lines to keep");
        }

        string? Given(string option) => typed.Has(option) ? typed[option].ToLowerInvariant() : null;
        return typed.Has("buffer") ? await Problem(c, "soju keeps everything, so it has no buffer to set")
            : _filtered.FirstOrDefault(f => Given(f) is { } filter && !SojuCommands.Filters.Contains(filter)) is { } unknown
                ? await Problem(c, $"-{unknown} takes one of {string.Join(", ", SojuCommands.Filters)}")
            : Given("after") is { } after && SojuCommands.WhyNotTime(after) is { } noTime ? await Problem(c, noTime)
            : await Tell(c, SojuCommands.Channel(channel, Given("relay"), Given("reattach"), Given("detach"), Given("after"))!);
    }
}
