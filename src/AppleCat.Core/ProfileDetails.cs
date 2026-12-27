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
using AppleCat.Irc.Session;

namespace AppleCat.Core;

/// <summary>Something that people can say about themselves on servers that keep it, such as their pronouns.</summary>
/// <param name="Name">What it is called in commands.</param>
/// <param name="Title">What it is called for reading.</param>
/// <param name="Key">What servers call it.</param>
public sealed record ProfileDetail(string Name, string Title, string Key)
{
    public static ImmutableArray<ProfileDetail> All { get; } =
    [
        new("name", "Display name", "display-name"),
        new("pronouns", "Pronouns", "pronouns"),
        new("status", "Status", "status"),
        new("bio", "About", "bio"),
        new("homepage", "Homepage", "homepage"),
        new("color", "Nick color", "color"),
        new("avatar", "Picture", "avatar"),
    ];

    /// <summary>What is wrong with a value, or null.</summary>
    public string? WhyNot(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var text = value.Trim();
        return text.Length == 0 ? null
            : text.Length > 300 ? "It can have 300 characters at most"
            : Name == "color" && (text.TrimStart('#') is not { Length: 6 } color || !color.All(char.IsAsciiHexDigit)) ? "A color is six characters, such as 33AA55"
            : Name is "homepage" or "avatar" && !(Uri.TryCreate(text, UriKind.Absolute, out var link) && link.Scheme is "http" or "https") ? "That has to be a web address"
            : null;
    }
}

/// <summary>What people say about themselves on this network, and what the user does.</summary>
public sealed class ProfileDetails(ChatNetwork network)
{
    private const int MostPeople = 2000;
    private readonly Dictionary<string, Dictionary<string, string>> _known = new(StringComparer.Ordinal);

    /// <summary>Whether this server keeps such things.</summary>
    public bool IsOffered => network.IsConnected && network.HasCapability("draft/metadata-2");

    /// <summary>What someone says about themselves, as far as the server told.</summary>
    public IReadOnlyList<(ProfileDetail Detail, string Value)> Of(string nick)
    {
        var known = _known.GetValueOrDefault(network.Key(nick));
        return known is null ? [] : [.. ProfileDetail.All.Where(d => known.ContainsKey(d.Key)).Select(d => (d, known[d.Key]))];
    }

    /// <summary>The user's own value for one of them, or empty.</summary>
    public string Own(ProfileDetail detail)
    {
        ArgumentNullException.ThrowIfNull(detail);
        return _known.GetValueOrDefault(network.Key(network.Nick))?.GetValueOrDefault(detail.Key) ?? "";
    }

    /// <summary>Changes one of the user's own, or takes it away when empty.</summary>
    public Task<bool> SetAsync(ProfileDetail detail, string value)
    {
        ArgumentNullException.ThrowIfNull(detail);
        ArgumentNullException.ThrowIfNull(value);
        var text = ChatNetwork.OneLine(value).Trim();
        return network.SendAsync(irc => irc.SetMetadataAsync("*", detail.Key, text.Length == 0 ? null : text));
    }

    internal void Handle(MetadataEvent e)
    {
        if (network.Rules.IsChannel(e.Target) || !ProfileDetail.All.Any(d => d.Key == e.Key))
        {
            return;
        }

        var who = network.Key(e.Target == "*" ? network.Nick : e.Target);
        var value = Irc.Text.FormattedText.Strip(ChatNetwork.OneLine(e.Value ?? "")).Trim();
        if (value.Length == 0)
        {
            if (_known.TryGetValue(who, out var had))
            {
                had.Remove(e.Key);
            }

            return;
        }

        if (!_known.TryGetValue(who, out var known))
        {
            if (_known.Count >= MostPeople)
            {
                return;
            }

            _known[who] = known = new(StringComparer.Ordinal);
        }

        known[e.Key] = value.Length > 300 ? value[..300] : value;
    }

    internal void Renamed(string old, string nick)
    {
        if (_known.Remove(network.Key(old), out var known))
        {
            _known[network.Key(nick)] = known;
        }
    }

    internal void Left(string nick) => _known.Remove(network.Key(nick));

    internal void Reset() => _known.Clear();
}
