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

using AppleCat.Irc.Text;

namespace AppleCat.Core;

/// <summary>
/// The pictures that people and networks have chosen for themselves. They are on sites of their
/// choice, which see who asks, so nothing is asked for until the user turns this on.
/// </summary>
public sealed class Avatars(ChatApp app)
{
    private const int Most = 300;
    private const int Biggest = 1024 * 1024;
    private const string Size = "{size}";

    /// <summary>What came from an address, or nothing when there is no picture there or it is still on its way.</summary>
    private readonly Dictionary<string, ReadOnlyMemory<byte>> _known = new(StringComparer.Ordinal);
    private readonly Queue<string> _order = [];

    /// <summary>One more came for this network.</summary>
    public event Action<ChatNetwork>? Came;

    /// <summary>Someone's picture, or nothing. The first time, it is asked for, and <see cref="Came"/> tells when it is there.</summary>
    public ReadOnlyMemory<byte> Of(ChatNetwork network, string nick)
    {
        ArgumentNullException.ThrowIfNull(network);
        return !network.Preferences.ShowsAvatars ? default
            : Get(network, network.Profiles.Of(nick).FirstOrDefault(p => p.Detail.Name == "avatar").Value);
    }

    /// <summary>The picture of a network, or nothing.</summary>
    public ReadOnlyMemory<byte> OfNetwork(ChatNetwork network)
    {
        ArgumentNullException.ThrowIfNull(network);
        return network.Preferences.ShowsNetworkIcons ? Get(network, network.Rules.NetworkIcon) : default;
    }

    private ReadOnlyMemory<byte> Get(ChatNetwork network, string? address)
    {
        // Some sites have a picture in several sizes, and leave a place for the one that is wanted.
        if (address is null || !Uri.TryCreate(address.Replace(Size, "64", StringComparison.Ordinal), UriKind.Absolute, out var place) || app.WarningAbout(place.AbsoluteUri) is not null)
        {
            return default;
        }

        if (_known.TryGetValue(place.AbsoluteUri, out var known))
        {
            return known;
        }

        _known[place.AbsoluteUri] = default;
        _order.Enqueue(place.AbsoluteUri);
        if (_order.Count > Most)
        {
            _known.Remove(_order.Dequeue());
        }

        _ = LoadAsync(network, place);
        return default;
    }

    private async Task LoadAsync(ChatNetwork network, Uri place)
    {
        var picture = await app.LinkPreviews.GetAsync(place, network.Proxy, network.LocalAddress);
        if (!picture.IsEmpty && picture.Length <= Biggest && _known.ContainsKey(place.AbsoluteUri))
        {
            _known[place.AbsoluteUri] = picture;
            Came?.Invoke(network);
        }
    }
}
