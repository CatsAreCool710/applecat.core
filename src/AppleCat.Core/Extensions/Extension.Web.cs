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

namespace AppleCat.Core.Extensions;

public sealed partial class Extension
{
    internal const int LongestAnswer = 10 * 1024 * 1024;

    private static readonly Lazy<HttpClient> _web = new(() => ClientOf(new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false, AutomaticDecompression = System.Net.DecompressionMethods.All }));

    private readonly List<SiteKey> _keys = [];

    /// <summary>The keys that the user gives it for sites.</summary>
    public IReadOnlyList<SiteKey> Keys => _keys;

    /// <summary>
    /// Adds a key of the user's own for a site. It is a secret setting, and the command that it names
    /// gets the words signin and signout.
    /// </summary>
    public SiteKey AddKey(ExtensionKey key)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(key.Service);
        if (key.Page is { } page && page is not { IsAbsoluteUri: true, Scheme: "https" })
        {
            throw new ArgumentException($"{page} isn't an https address");
        }

        var label = $"{key.Service} {key.What}" + (key.IsOptional ? ", if you have one" : "");
        var made = new SiteKey(this, key, new(key.Name, label) { Kind = ExtensionSettingKind.Secret });
        _keys.RemoveAll(k => k.About.Name == key.Name);
        _keys.Add(made);
        return made;
    }

    internal SiteKey? KeyOf(string command) => _keys.Find(k => k.About.Command.Equals(command, StringComparison.OrdinalIgnoreCase));

    private Func<CommandCall, Task<bool>> WithSpace(Func<CommandCall, Task<bool>> run) => c => run(new CommandCall(c.App, c.Conversation, c.Rest) { Space = VariableSpace, Listed = c.Listed });

    /// <summary>What a command does, and before it what every one with a key does the same way.</summary>
    private Func<CommandCall, Task<bool>> WithKey(string command, Func<CommandCall, Task<bool>> run) => c =>
    {
        var (word, rest) = CommandCall.Split(c.Rest);
        return !SiteKey.IsWord(word) || KeyOf(command) is not { } key ? run(c)
            : word.Equals("signin", StringComparison.OrdinalIgnoreCase) ? key.SignInAsync(rest.Trim()) : Task.FromResult(key.SignOut());
    };

    private Func<Conversation, IReadOnlyList<string>, IEnumerable<string>?> WithKey(string command, Func<Conversation, IReadOnlyList<string>, IEnumerable<string>?>? complete) => (where, words) =>
        words.Count > 1 && SiteKey.IsWord(words[1]) && KeyOf(command) is not null ? []
            : words.Count == 1 && KeyOf(command) is not null ? [.. complete?.Invoke(where, words) ?? [], "signin", "signout"] : complete?.Invoke(where, words);

    /// <summary>
    /// The proxy that an extension's requests go through: that of the open conversation's network, or of any
    /// that is connected. Someone who hides their address there doesn't want an extension to show it.
    /// </summary>
    internal ProxySettings? Proxy => App.Current?.Network.Proxy ?? App.Networks.Where(n => n.IsConnected).Select(n => n.Proxy).FirstOrDefault(p => p is not null) ?? App.Proxy;

    /// <summary>The address of this computer that they leave from, chosen in the same way, when there is no proxy.</summary>
    internal System.Net.IPAddress? LocalAddress => App.Current?.Network.LocalAddress ?? App.Networks.Where(n => n.IsConnected).Select(n => n.LocalAddress).FirstOrDefault(a => a is not null);

    internal static SocketsHttpHandler LeavingFrom(System.Net.IPAddress from, System.Net.DecompressionMethods packed = System.Net.DecompressionMethods.None) => new()
    {
        UseCookies = false,
        UseProxy = false,
        AllowAutoRedirect = false,
        AutomaticDecompression = packed,
        ConnectCallback = async (to, stop) => await Irc.Net.LocalConnection.OpenAsync(to.DnsEndPoint.Host, to.DnsEndPoint.Port, from, stop),
    };

    /// <summary>
    /// Asks a site something, through the user's proxy if there is one. It isn't sent on to another
    /// address, as whoever is there would get a key too: that answer is a 3xx one. An answer has ten
    /// megabytes at most and comes within thirty seconds.
    /// </summary>
    public async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.RequestUri is not { IsAbsoluteUri: true, Scheme: "https" or "http" } address)
        {
            throw new ArgumentException($"{request.RequestUri} isn't a web address");
        }

        using var own = App.WebHandler is { } pretended ? ClientOf(pretended, isOurs: false)
            : !address.IsLoopback && Proxy is { } proxy
                ? ClientOf(new SocketsHttpHandler { Proxy = LinkPreviews.Through(proxy), UseCookies = false, AllowAutoRedirect = false, AutomaticDecompression = System.Net.DecompressionMethods.All })
            : !address.IsLoopback && LocalAddress is { } from ? ClientOf(LeavingFrom(from, System.Net.DecompressionMethods.All)) : null;
        return await (own ?? _web.Value).SendAsync(request, cancellation);
    }

    internal static HttpClient ClientOf(HttpMessageHandler handler, bool isOurs = true)
    {
        var web = new HttpClient(handler, isOurs) { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = LongestAnswer };
        web.DefaultRequestHeaders.UserAgent.ParseAdd($"AppleCat/{ChatApp.Version}");
        return web;
    }
}
