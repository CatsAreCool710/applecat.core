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

using AppleCat.Irc.Net;
using AppleCat.Irc.Session;

namespace AppleCat.Core;

public sealed partial class ChatApp
{
    /// <summary>The user sees it: it is open, beside the open one, or has a window of its own.</summary>
    private bool IsOpen(Conversation conversation) => IsAt(conversation) || Splits?.Of(conversation.Buffer) is not null || HasOwnWindow(conversation);

    /// <summary>Finds out again what belongs in the list. A bouncer itself only does while there is a reason to see it.</summary>
    internal void LookAtList()
    {
        LookAtStatus();
        var before = Current?.Buffer;
        LookAtParts();
        foreach (var network in Networks.ToList())
        {
            network.LookAtList(IsOpen);
        }

        if (StatusWindow is { } status)
        {
            // Or it would be a list of nothing.
            status.IsListed = status.Parts.Count > 0 && (!status.IsStatusClosed || IsOpen(status));
        }

        foreach (var window in Windows.Where(w => w.Window!.IsFromTalk).ToList())
        {
            // At the start, its channels aren't there yet.
            window.IsListed = window.Parts.Count > 0 || IsOpen(window);
        }

        var hasSeveral = Networks.Count(n => n.IsListed) > 1;
        foreach (var conversation in Networks.SelectMany(n => n.Conversations).Where(c => c.IsTalk).ToList())
        {
            conversation.LookAtNetworkName(hasSeveral && !conversation.IsPart && !conversation.Network.Server.IsListed);
        }

        if (!_isTakingOut && Current is { } still && still.Buffer != before && Splits?.Here.Shown is var shown && (shown == before || shown == still.Buffer))
        {
            // The user is at the same channel, but what shows it is another buffer now. That one may have the other's split already.
            Splits!.Follow(still.Buffer);
            OnPropertyChanged(nameof(Current));
        }
    }

    /// <summary>
    /// The network to tell a bouncer something through: this one, or else that of the only bouncer
    /// there is, whichever network the user is at. Otherwise it gives what is wrong.
    /// </summary>
    public (ChatNetwork? Network, string? Problem) BouncerFor(ChatNetwork from, BouncerKind kind = BouncerKind.None)
    {
        ArgumentNullException.ThrowIfNull(from);
        bool Fits(ChatNetwork n) => n.Config.Bouncer != BouncerKind.None && (kind == BouncerKind.None || n.Config.Bouncer == kind);
        if (Fits(from) || (kind != BouncerKind.None && from.FoundBouncer == kind))
        {
            return (from, null);
        }

        var all = Networks.Where(Fits).ToList();
        return all.Count == 0 ? (null, "This network doesn't go through a bouncer")
            : all.Any(n => !n.IsOnSameBouncer(all[0])) ? (null, "You have more than one bouncer. Type that in a network of the one that you mean")
            : (all.OrderByDescending(n => n.IsConnected).ThenByDescending(n => n.IsWholeBouncer).First(), null);
    }

    /// <summary>The bouncers there are, each by the entry that is for the bouncer itself, or by one of its networks.</summary>
    public IReadOnlyList<ChatNetwork> Bouncers
    {
        get
        {
            var found = new List<ChatNetwork>();
            foreach (var network in Networks.Where(n => n.Config.Bouncer != BouncerKind.None || n.FoundBouncer != BouncerKind.None)
                .OrderByDescending(n => n.IsWholeBouncer).ThenByDescending(n => n.IsConnected))
            {
                if (!found.Any(n => n.IsOnSameBouncer(network)))
                {
                    found.Add(network);
                }
            }

            return found;
        }
    }

    /// <summary>This network of a bouncer needn't be offered any more: it is here, or the user took it away.</summary>
    internal void KnowBouncerNetwork(string key)
    {
        if (!Settings.BouncerNetworksKnown.Contains(key))
        {
            Settings.BouncerNetworksKnown.Add(key);
            SaveSoon();
        }
    }
}

public sealed partial class ChatNetwork
{
    private bool _cantConnect;
    private long? _offersFrom;
    private (Conversation Where, long At)? _askedIn;
    private readonly Dictionary<string, string> _toldErrors = new(StringComparer.Ordinal);

    /// <summary>It is connected without the bouncer that it goes through now.</summary>
    internal bool IsMovingToBouncer { get; set; }

    /// <summary>The network has a place in the list of conversations now.</summary>
    public bool IsListed => IsShown && !_isHiddenBouncer;

    /// <summary>It is a bouncer that there is no reason to see now.</summary>
    private bool _isHiddenBouncer;

    /// <summary>Why the last connection ended or couldn't be made, or null when nothing was wrong.</summary>
    public string? LastProblem { get; private set; }

    /// <summary>
    /// soju connected us to none of its networks. It refuses all that only a network can answer, and
    /// each refusal would be a message that the user can do nothing about.
    /// </summary>
    internal bool HasNoNetwork => (Config.Bouncer == BouncerKind.Soju || FoundBouncer == BouncerKind.Soju) && !Rules.Tokens.ContainsKey("BOUNCER_NETID");

    private IEnumerable<string> FriendsToWatch => IsWholeBouncer ? [] : Config.Friends;

    /// <summary>Whether another entry is for the same user of the same bouncer. Two can run on one computer, each at a port of its own.</summary>
    public bool IsOnSameBouncer(ChatNetwork other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return other == this || (Config.Bouncer != BouncerKind.None && Config.Bouncer == other.Config.Bouncer
            && Config.Host.Equals(other.Config.Host, StringComparison.OrdinalIgnoreCase) && Config.Port == other.Config.Port && Config.BouncerUser == other.Config.BouncerUser);
    }

    /// <summary>How the network is, and why when it isn't connected. That includes the bouncer's own connection to it.</summary>
    public string StateText
    {
        get
        {
            var state = Wording.State(State).ToLowerInvariant();
            return !IsConnected ? state + (LastProblem is { } why ? $" ({why})" : "")
                : OnBouncer is { State: not ("" or "connected") } its ? $"{state} to {BouncerName}, which is {its.State}{(its.Error is { } error ? $" ({error})" : "")}"
                : state;
        }
    }

    /// <summary>What the bouncer says of this network, when it is one of the bouncer's.</summary>
    private BouncerNetwork? OnBouncer => IsWholeBouncer || Config.Bouncer == BouncerKind.None ? null : BouncerNetworks.Values.FirstOrDefault(IsOurs);

    private bool IsOurs(BouncerNetwork network) => Config.BouncerNetworkId.Length > 0 ? network.Id == Config.BouncerNetworkId
        : network.Name.Equals(Config.BouncerNetwork, StringComparison.OrdinalIgnoreCase);

    /// <summary>A chat with the bouncer's own service, such as *status.</summary>
    private bool IsWithBouncer(Conversation conversation) => conversation.Kind == ConversationKind.Chat
        && (Config.Bouncer == BouncerKind.Znc ? conversation.Name.StartsWith('*')
            : Config.Bouncer == BouncerKind.Soju && conversation.Name.Equals(SojuCommands.Service, StringComparison.OrdinalIgnoreCase));

    internal void LookAtList(Func<Conversation, bool> isOpen)
    {
        var wasListed = IsListed;
        var shows = Preferences.ShowsBouncers;

        // While it is all there is, or can't connect, the user needs it. So they do while they are at it.
        var hidesAll = !shows && IsWholeBouncer && !_cantConnect && App.Networks.Any(n => n.IsShown && !n.IsWholeBouncer)
            && !Conversations.Any(c => isOpen(c) || (c.IsTalk && !IsWithBouncer(c)));
        _isHiddenBouncer = hidesAll;
        foreach (var conversation in Conversations.ToList())
        {
            conversation.IsListed = !conversation.IsPart && !hidesAll && (shows || IsWholeBouncer || !IsWithBouncer(conversation) || isOpen(conversation))
                && (conversation != Server || !Server.IsStatusClosed || isOpen(Server));
        }

        if (wasListed != IsListed)
        {
            OnPropertyChanged(nameof(IsListed));
        }
    }

    partial void OnIsShownChanged(bool value)
    {
        OnPropertyChanged(nameof(IsListed));
        App.LookAtList();
    }

    /// <summary>The user asked the bouncer something in a conversation of another network, so the answers go there.</summary>
    internal void AskedIn(Conversation where) => _askedIn = where.Network == this ? null : (where, App.Clock.GetTimestamp());

    /// <summary>
    /// The open conversation if it is on this network, and the network itself if not. What a bouncer that
    /// isn't in the list says would be seen by nobody there, so it goes to the open one too.
    /// </summary>
    private Conversation Here() =>
        _askedIn is { } asked && App.Clock.GetElapsedTime(asked.At) < TimeSpan.FromMinutes(1) && App.Conversations.Contains(asked.Where.Buffer) ? asked.Where
        : App.Current is { } current && (current.Network == this || !Server.Buffer.IsListed) ? current : Server;

    /// <summary>Tells something about the bouncer where the user sees it.</summary>
    private void TellOfBouncer(string text, bool isProblem = false)
    {
        var (kind, level) = isProblem ? (LineKind.Error, Levels.ClientError) : (LineKind.Info, Levels.ClientNotice);
        if (Server.Buffer.IsListed || App.Current is not { } open)
        {
            Tell(null, kind, level, text, isSaid: true);
        }
        else
        {
            TellIn(open, null, kind, level, text, null, isSaid: true);
        }
    }

    /// <summary>The bouncer told how one of its networks is. Each network says that of itself, and the bouncer that of the others.</summary>
    private void TellState(BouncerNetwork network, string text, IrcEvent about)
    {
        var isBound = Config.Bouncer != BouncerKind.None && !IsWholeBouncer;
        var entry = IsWholeBouncer ? NetworkEdits.FindBouncerNetwork(App, this, network) : null;
        if ((isBound && !IsOurs(network)) || entry is { IsConnected: true })
        {
            return;
        }

        var isNew = network.Error is { } error && (!_toldErrors.TryGetValue(network.Id, out var before) || before != error);
        if (network.Error is { } now)
        {
            _toldErrors[network.Id] = now;
        }
        else if (network.State == "connected")
        {
            _toldErrors.Remove(network.Id);
        }

        if (entry is null && isNew && !IsListed)
        {
            TellOfBouncer(text, isProblem: true);
            return;
        }

        (entry ?? this).Tell(null, isNew ? LineKind.Error : LineKind.Info, isNew ? Levels.ClientError : Levels.Crap, text, about);
    }

    /// <summary>The other entries still point at the old address. Move those, and remember what the bouncer already offered.</summary>
    internal void MoveBouncer(NetworkConfig to)
    {
        var address = !Config.Host.Equals(to.Host, StringComparison.OrdinalIgnoreCase);
        var port = Config.Port != to.Port;
        if ((!address && !port) || Config.Bouncer == BouncerKind.None || Config.Bouncer != to.Bouncer || Config.BouncerUser != to.BouncerUser)
        {
            return;
        }

        var others = App.Networks.Where(n => n != this && IsOnSameBouncer(n)).ToList();
        var from = KeyOf("");
        var into = $"{Options.NameOf(to.Bouncer)}|{to.Host}|{to.Port}|{to.BouncerUser}|".ToLowerInvariant();
        var legacy = $"{Options.NameOf(Config.Bouncer)}|{Config.Host}|{Config.BouncerUser}|".ToLowerInvariant();
        var known = App.Settings.BouncerNetworksKnown;
        foreach (var key in known.ToList())
        {
            var id = key.StartsWith(from, StringComparison.Ordinal) ? key[from.Length..]
                : key.StartsWith(legacy, StringComparison.Ordinal) && IsKnownOnBouncer(key[legacy.Length..]) ? key[legacy.Length..] : null;
            if (id is not null)
            {
                known.Remove(key);
                App.KnowBouncerNetwork(into + id);
            }
        }

        foreach (var other in others)
        {
            var copy = other.Config.Copy();
            (copy.Host, copy.Port) = (to.Host, to.Port);
            App.ChangeNetwork(other, copy);
        }

        if (others.Count > 0)
        {
            var what = address && port ? "address and port" : address ? "address" : "port";
            App.Reply(Here(), $"The other {Wording.Count(others.Count, "network", "networks")} of this bouncer {(others.Count == 1 ? "has" : "have")} the new {what} too");
        }
    }

    private string KeyOf(string id) => $"{Options.NameOf(Config.Bouncer)}|{Config.Host}|{Config.Port}|{Config.BouncerUser}|{id}".ToLowerInvariant();

    /// <summary>Earlier the port wasn't kept with it. What was known then still is, unless there are two bouncers that it could be of.</summary>
    private bool IsKnownOnBouncer(string id) => App.Settings.BouncerNetworksKnown.Contains(KeyOf(id))
        || (App.Settings.BouncerNetworksKnown.Contains($"{Options.NameOf(Config.Bouncer)}|{Config.Host}|{Config.BouncerUser}|{id}".ToLowerInvariant())
            && !App.Networks.Any(n => n.Config.Bouncer == Config.Bouncer && n.Config.BouncerUser == Config.BouncerUser && n.Config.Port != Config.Port
                && n.Config.Host.Equals(Config.Host, StringComparison.OrdinalIgnoreCase)));

    /// <summary>This network of the bouncer is here, or was taken away, so nobody needs to be told of it.</summary>
    internal void KnowOnBouncer(string id, string name)
    {
        if (Config.Bouncer != BouncerKind.None && (id.Length > 0 || name.Length > 0))
        {
            App.KnowBouncerNetwork(KeyOf(Config.Bouncer == BouncerKind.Znc || id.Length == 0 ? name : id));
        }
    }

    /// <summary>They come one by one, so this waits until all of them have.</summary>
    private void OfferSoon() => _offersFrom = App.Clock.GetTimestamp();

    private void OfferIfDue()
    {
        if (_offersFrom is { } since && IsConnected && App.Clock.GetElapsedTime(since) >= TimeSpan.FromSeconds(3))
        {
            OfferNetworks();
        }
    }

    /// <summary>Tells once of networks that were added to the bouncer elsewhere, or adds them here if the user wants that.</summary>
    private void OfferNetworks()
    {
        _offersFrom = null;
        if (Config.Bouncer == BouncerKind.None || App.Networks.FirstOrDefault(n => n.IsOnSameBouncer(this) && n.IsWholeBouncer)
            is { } whole && whole != this && whole.IsConnected)
        {
            return;
        }

        var found = new List<BouncerNetwork>();
        foreach (var network in BouncerNetworks.Values.OrderBy(n => n.Name, StringComparer.CurrentCultureIgnoreCase).ToList())
        {
            var isKnown = IsKnownOnBouncer(network.Id);
            KnowOnBouncer(network.Id, network.Name);
            if (!isKnown && NetworkEdits.FindBouncerNetwork(App, this, network) is null)
            {
                found.Add(network);
            }
        }

        if (found.Count == 0)
        {
            return;
        }

        // One that is connected without the bouncer isn't taken off the network unasked.
        var direct = !App.Preferences.AddsBouncerNetworks ? [] : found.Where(n => NetworkEdits.FindDirect(App, n) is { } its && its.State != ConnectionState.Disconnected).ToList();
        foreach (var network in direct)
        {
            found.Remove(network);
            TellOfBouncer($"{NetworkEdits.FindDirect(App, network)!.Title} is connected without {BouncerName}, which has it too. To go through {BouncerName}, {App.BouncerPlace}type /bouncer import {network.Name}");
        }

        if (found.Count == 0)
        {
            return;
        }

        var names = Wording.Names([.. found.Select(n => n.Name)]);
        if (!App.Preferences.AddsBouncerNetworks)
        {
            TellOfBouncer($"{BouncerName} has {Wording.Count(found.Count, "network that isn't", "networks that aren't")} in AppleCat yet: {names}. To add {(found.Count == 1 ? "it" : "them")}, "
                + $"{App.BouncerPlace}type /bouncer import {(found.Count == 1 ? found[0].Name : "all")}");
            return;
        }

        foreach (var added in found.Select(n => App.AddBouncerNetwork(this, n)).ToList())
        {
            _ = NetworkEdits.ConnectBouncerNetworkAsync(added);
        }

        TellOfBouncer($"Added from {BouncerName}: {names}");
    }
}
