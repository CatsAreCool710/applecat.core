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
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using AppleCat.Irc;
using AppleCat.Irc.Net;

namespace AppleCat.Core;

/// <summary>What is behind a link.</summary>
/// <param name="Title">What the page calls itself, or empty.</param>
/// <param name="Site">Its site, or empty.</param>
/// <param name="Picture">Where its picture is, which is the link itself when that goes to a picture. It can be of a kind that isn't shown.</param>
/// <param name="PictureText">What the page says is in the picture, or empty.</param>
public sealed record LinkPreview(string Target, string Title, string Site = "", Uri? Picture = null, string PictureText = "")
{
    /// <summary>The picture as a file, if it was wanted, is one of <see cref="LinkPreviews.IsUsualPicture"/> and isn't let go of yet.</summary>
    public ReadOnlyMemory<byte> Image { get; init; }

    /// <summary>"Title: How to feed cats", with the site when the title doesn't have it.</summary>
    public string Spoken
    {
        get
        {
            var site = Site.Length > 0 && !Title.Contains(Site, StringComparison.CurrentCultureIgnoreCase) ? $", {Site}" : "";
            var picture = Title.Length == 0 || !Image.IsEmpty ? PictureText.Length > 0 ? $"picture: {PictureText}" : Picture is null ? "" : "picture" : "";
            return string.Join(", ", new[] { Title.Length > 0 ? $"title: {Title}{site}" : "", picture }.Where(p => p.Length > 0));
        }
    }
}

/// <summary>A picture to show in a window, with what is in it for those who don't see it.</summary>
/// <param name="Link">The page it belongs to, or null.</param>
public sealed record ShownPicture(string Title, string Text, ReadOnlyMemory<byte> Image, string? Link = null);

/// <summary>
/// Asks sites for the titles and pictures of links. A site sees who asks, so this only happens when
/// the user wants it, through the network's proxy if there is one, and never for encrypted messages.
/// Addresses in the user's own network are left alone, so that nobody can send a link to have a device there asked.
/// </summary>
public sealed class LinkPreviews(ChatApp app)
{
    private const int LongestPage = 512 * 1024;
    private const int BiggestPicture = 5 * 1024 * 1024;
    private const int MostPictures = 40;

    /// <summary>Whoever sends a message with a hundred links shouldn't have a hundred sites asked.</summary>
    private const int MostInOne = 4;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);

    /// <summary>What isn't on the internet.</summary>
    private static readonly IPNetwork[] Inside =
    [
        .. new[]
        {
            "0.0.0.0/8", "10.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8", "169.254.0.0/16", "172.16.0.0/12", "192.0.0.0/24", "192.168.0.0/16", "198.18.0.0/15", "224.0.0.0/3",
            "::/127", "64:ff9b::/96", "64:ff9b:1::/48", "2001::/32", "2002::/16", "fc00::/7", "fe80::/10", "fec0::/10", "ff00::/8",
        }.Select(n => IPNetwork.Parse(n)),
    ];

    /// <summary>Endings of names that only mean something in someone's own network.</summary>
    private static readonly string[] InsideNames =
        [".local", ".localhost", ".localdomain", ".lan", ".home", ".internal", ".intranet", ".corp", ".private", ".home.arpa", ".test", ".box", ".router", ".ip"];

    private static readonly SemaphoreSlim AtOnce = new(3);
    private readonly Dictionary<string, LinkPreview?> _known = [];

    /// <summary>Those that couldn't be reached. That is no news about the page, so they are asked again some time.</summary>
    private readonly Dictionary<string, long> _failedAt = [];
    private static readonly TimeSpan TryAgainAfter = TimeSpan.FromMinutes(5);
    private readonly Queue<ChatLine> _withPicture = [];

    /// <summary>For tests, which have a site of their own.</summary>
    internal HttpMessageHandler? Handler { get; init; }

    /// <summary>The first link of a message to a page or picture, or null.</summary>
    public static string? LinkIn(ChatLine line) => LinksIn(line).FirstOrDefault();

    private static IEnumerable<string> LinksIn(ChatLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return !line.IsChat || line.IsDeleted ? []
            : Links.Find(line.PlainText, Irc.Protocol.ServerRules.Default).Where(l => !l.IsChannel).Select(l => l.Target).Where(t => PlaceOf(t) is not null).Distinct();
    }

    /// <summary>
    /// Whether a file is one of the usual pictures on the web: PNG, JPEG, GIF or WebP. The system may read many
    /// more, down to ones that nobody uses any longer, and a file from a stranger shouldn't get that far. All that
    /// comes from here is one. Programs ask this for files of others that came another way.
    /// </summary>
    public static bool IsUsualPicture(ReadOnlySpan<byte> file) =>
        file.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]) || file.StartsWith("GIF87a"u8) || file.StartsWith("GIF89a"u8)
        || file.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF])
        || (file.Length >= 12 && file.StartsWith("RIFF"u8) && file[8..12].SequenceEqual("WEBP"u8));

    public static bool IsPublic(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        var plain = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        return !Array.Exists(Inside, n => n.BaseAddress.AddressFamily == plain.AddressFamily && n.Contains(plain));
    }

    /// <summary>
    /// Whether the name or address of a site can be one of the internet, going by how it is written:
    /// not one such as printer, printer.lan or 192.168.1.1. Names are looked up nowhere for this.
    /// </summary>
    /// <param name="host">With or without a dot at its end, which is the same name.</param>
    public static bool IsPublicName(string host)
    {
        ArgumentNullException.ThrowIfNull(host);
        var name = host.TrimEnd('.');
        return IPAddress.TryParse(name, out var address) ? IsPublic(address)
            : name.Contains('.', StringComparison.Ordinal) && !Array.Exists(InsideNames, n => name.EndsWith(n, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Whether an address is close to this computer by those of its own network cards. At home, devices
    /// have addresses of the internet too with IPv6. What the router is called outside can't be known here.
    /// </summary>
    internal static bool IsNear(IPAddress address, IEnumerable<(IPAddress Address, int Length)> own)
    {
        var plain = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        return own.Any(o => o.Address.AddressFamily == plain.AddressFamily && o.Length >= (plain.AddressFamily == AddressFamily.InterNetworkV6 ? 32 : 8) && Within(plain, o.Address, o.Length));
    }

    private static bool Within(IPAddress address, IPAddress own, int length)
    {
        var (one, other) = (address.GetAddressBytes(), own.GetAddressBytes());

        // A card that has only its own address there still is in a home of /64.
        length = Math.Min(length, one.Length == 16 ? 64 : 32);
        return one.AsSpan(0, length / 8).SequenceEqual(other.AsSpan(0, length / 8)) && (length % 8 == 0 || ((one[length / 8] ^ other[length / 8]) >> (8 - (length % 8))) == 0);
    }

    private static List<(IPAddress Address, int Length)> OwnAddresses()
    {
        try
        {
            return [.. NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(a => (a.Address, a.PrefixLength))];
        }
        catch (Exception e) when (e is NetworkInformationException or PlatformNotSupportedException)
        {
            return [];
        }
    }

    /// <summary>A new message came. Looks its link up when that is wanted for the network.</summary>
    internal void Arrived(Conversation where, ChatLine line)
    {
        if (line is not { IsSecret: false, IsHistory: false, Preview: null })
        {
            return;
        }

        try
        {
            var (hasTitles, hasPictures) = (where.Network.Preferences.ShowsLinkTitles, where.ShowsPictures);

            // The title of a fake site would only make it look right.
            var links = hasTitles || hasPictures ? LinksIn(line).Take(hasPictures ? MostInOne : 1).Where(l => app.WarningAbout(l) is null).ToList() : [];
            if (links.Count > 0)
            {
                _ = ShowAsync(where, line, links, hasTitles, hasPictures);
            }
        }
#pragma warning disable CA1031 // The message itself counts, sounds and is read whatever its link is.
        catch (Exception e) when (e is not OutOfMemoryException)
#pragma warning restore CA1031
        {
            ErrorLog.Write(e);
        }
    }

    /// <summary>Looks up the link of a message for the user and shows what it is with it. Gives what to tell.</summary>
    public async Task<string> AskAsync(Conversation where, ChatLine line)
    {
        ArgumentNullException.ThrowIfNull(where);
        ArgumentNullException.ThrowIfNull(line);
        if (LinkIn(line) is not { } target)
        {
            return "There is no link to a page in this message";
        }

        var found = await LookAsync(target, where.Network.Proxy, isWithPicture: true, isAsked: true, from: where.Network.LocalAddress);
        if (found is null)
        {
            return $"No title found for {target}";
        }

        Keep(line, found);
        return Wording.Capital(found.Spoken);
    }

    private readonly Dictionary<string, LinkPreview> _cards = [];

    /// <summary>
    /// What is behind a link that the user points at, with its picture. Nothing for encrypted messages and
    /// links that may be fake, where a title would only make them look right, or when it isn't wanted.
    /// </summary>
    public async Task<LinkPreview?> CardAsync(Conversation where, ChatLine line, string target)
    {
        ArgumentNullException.ThrowIfNull(where);
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(target);
        if (!app.Preferences.ShowsLinkCards || line.IsSecret || line.IsDeleted || app.WarningAbout(target) is not null)
        {
            return null;
        }

        if (_cards.TryGetValue(target, out var known))
        {
            return known;
        }

        if (await LookAsync(target, where.Network.Proxy, isWithPicture: true, from: where.Network.LocalAddress) is not { } found)
        {
            return null;
        }

        // Pictures are large, so only a few stay.
        if (_cards.Count >= 10)
        {
            _cards.Clear();
        }

        return _cards[target] = found;
    }

    /// <summary>The picture that belongs to a message: its own, or that of its link. Null when there is none.</summary>
    public async Task<ShownPicture?> PictureOfAsync(Conversation where, ChatLine line)
    {
        ArgumentNullException.ThrowIfNull(where);
        ArgumentNullException.ThrowIfNull(line);
        if (line.IsDeleted)
        {
            return null;
        }

        var target = LinkIn(line);
        var found = line.Preview is { Image.IsEmpty: false } known ? known : target is null ? null : await LookAsync(target, where.Network.Proxy, isWithPicture: true, from: where.Network.LocalAddress);
        return found is null || found.Image.IsEmpty ? null
            : new(found.Title.Length > 0 ? found.Title : "Picture", found.PictureText, found.Image, target);
    }

    /// <summary>Gets a picture from the web, or nothing when there is none.</summary>
    internal async Task<ReadOnlyMemory<byte>> GetAsync(Uri picture, ProxySettings? proxy, IPAddress? from) =>
        PlaceOf(picture.AbsoluteUri) is null ? default : (await LookAsync(picture.AbsoluteUri, proxy, isWithPicture: true, from: from))?.Image ?? default;

    /// <summary>Takes the pictures away from a line in the list. The link stays.</summary>
    public static void Hide(ChatLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        line.Preview = line.Preview is { Title.Length: > 0 } titled ? titled with { Image = default } : null;
        line.MorePictures = [];
    }

    private async Task ShowAsync(Conversation where, ChatLine line, List<string> links, bool isWithTitle, bool isWithPicture)
    {
        var found = await LookAsync(links[0], where.Network.Proxy, isWithPicture, from: where.Network.LocalAddress);
        if (found is not null && !isWithTitle)
        {
            found = found.Image.IsEmpty ? null : found with { Title = "", Site = "" };
        }

        if (found is not null && !line.IsDeleted)
        {
            Keep(line, found);
            if (!line.IsOwn)
            {
                app.Announcer.Added(where, Wording.Capital(found.Spoken), isPersonal: false);
            }
        }

        foreach (var link in links.Skip(1))
        {
            if (await LookAsync(link, where.Network.Proxy, isWithPicture: true, from: where.Network.LocalAddress) is { Image.IsEmpty: false } more && !line.IsDeleted)
            {
                line.MorePictures = line.MorePictures.Add(more with { Title = "", Site = "" });
                LetGo(line);
            }
        }
    }

    /// <summary>Only the newest pictures are held on to, since they are large.</summary>
    internal void Keep(ChatLine line, LinkPreview found)
    {
        line.Preview = found;
        if (found.Image.IsEmpty)
        {
            return;
        }

        LetGo(line);
    }

    /// <summary>One more picture is held on to for a line, so the oldest goes.</summary>
    private void LetGo(ChatLine line)
    {
        _withPicture.Enqueue(line);
        if (_withPicture.Count > MostPictures && _withPicture.Dequeue() is var first && !_withPicture.Contains(first))
        {
            first.Preview = first.Preview is { } old ? old with { Image = default } : null;
            first.MorePictures = [];
        }
    }

    /// <summary>What a link goes to, or null when it can't be told.</summary>
    internal async Task<LinkPreview?> LookAsync(string target, ProxySettings? proxy, bool isWithPicture, bool isAsked = false, IPAddress? from = null)
    {
        if (PlaceOf(target) is not { } place)
        {
            return null;
        }

        // Many people can send the same link at once.
        var triesAgain = _failedAt.TryGetValue(target, out var failed) && (isAsked || app.Clock.GetElapsedTime(failed) > TryAgainAfter);
        if (!triesAgain && _known.TryGetValue(target, out var known) && (known is null || !isWithPicture || known.Picture is null))
        {
            return known;
        }

        await AtOnce.WaitAsync();
        try
        {
            using var stop = new CancellationTokenSource(Limit, app.Clock);
            using var handler = Handler is null ? HandlerFor(proxy, from) : null;
            using var web = Download.Client(Handler ?? handler);
            web.Timeout = Timeout.InfiniteTimeSpan;
            var found = await PageAsync(web, target, place, proxy, stop.Token);
            if (found?.Picture is { } picture && isWithPicture && found.Image.IsEmpty)
            {
                found = found with { Image = await PictureAsync(web, picture, proxy, stop.Token) };
            }

            Remember(target, found is { Spoken.Length: > 0 } ? found with { Image = default } : null);
            return found is { Spoken.Length: > 0 } ? found : null;
        }
        catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException or OperationCanceledException or SocketException or DomException
            or InvalidOperationException or NotSupportedException or ArgumentException or UriFormatException)
        {
            Remember(target, null);
            _failedAt[target] = app.Clock.GetTimestamp();
            return null;
        }
        finally
        {
            AtOnce.Release();
        }
    }

    private void Remember(string target, LinkPreview? found)
    {
        if (_known.Count >= 500)
        {
            _known.Clear();
            _failedAt.Clear();
        }

        _known[target] = found;
        _failedAt.Remove(target);
    }

    private static Uri? PlaceOf(string target) =>
        Uri.TryCreate(target, UriKind.Absolute, out var place) && (place.Scheme == Uri.UriSchemeHttps || place.Scheme == Uri.UriSchemeHttp) && place.UserInfo.Length == 0
        && (place.HostNameType == UriHostNameType.IPv6 || (place.HostNameType is UriHostNameType.Dns or UriHostNameType.IPv4 && NameOf(place) is { } name && name.Contains('.', StringComparison.Ordinal)))
            ? place : null;

    /// <summary>The name of a site as it is looked up, without a dot at its end, or null when no site can have it.</summary>
    private static string? NameOf(Uri place)
    {
        try
        {
            return place.IdnHost.TrimEnd('.');
        }
        catch (Exception e) when (e is UriFormatException or ArgumentException)
        {
            return null;
        }
    }

    private static async Task<LinkPreview?> PageAsync(HttpClient web, string target, Uri place, ProxySettings? proxy, CancellationToken stop)
    {
        using var answer = await GetAsync(web, place, proxy, "text/html, image/*;q=0.9, */*;q=0.1", stop);
        if (answer is not null && (int)answer.StatusCode is 408 or 425 or 429 or >= 500)
        {
            // A busy page can be tried again, just like a failed connection.
            answer.EnsureSuccessStatusCode();
        }

        if (answer is not { IsSuccessStatusCode: true, Content.Headers.ContentType: { MediaType: { } type } kind })
        {
            return null;
        }

        var at = answer.RequestMessage?.RequestUri ?? place;
        if (type.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            return new(target, "", Picture: at) { Image = await ReadPictureAsync(answer, stop) };
        }

        if (!type.Equals("text/html", StringComparison.OrdinalIgnoreCase) && !type.Equals("application/xhtml+xml", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var page = (await ReadAsync(answer, LongestPage, mayCut: true, stop)).ToArray();

        // A small page can be made so that all of it takes many seconds and very much memory. What is
        // wanted is in its head, so nothing after that is read, and nobody waits for it.
        var head = await Task.Run(() => HeadOf(page, kind.CharSet), stop);
        string Meta(params string[] names) => Clean(names.Select(n => head?.QuerySelector($"meta[property='{n}'], meta[name='{n}']")?.GetAttribute("content")).FirstOrDefault(c => !string.IsNullOrWhiteSpace(c)));
        var title = Meta("og:title", "twitter:title") is { Length: > 0 } own ? own : Clean(head?.QuerySelector("title")?.TextContent);
        var picture = Meta("og:image:secure_url", "og:image", "twitter:image") is { Length: > 0 } image && Uri.TryCreate(at, image, out var found) ? PlaceOf(found.AbsoluteUri) : null;
        return new(target, title, Meta("og:site_name"), picture, picture is null ? "" : Meta("og:image:alt", "twitter:image:alt"));
    }

    /// <param name="page">The page, or its beginning.</param>
    /// <param name="letters">What the site says that its letters are in. When it doesn't, the page itself tells.</param>
    private static AngleSharp.Html.Dom.IHtmlHeadElement? HeadOf(byte[] page, string? letters)
    {
        var parser = new HtmlParser();
        // A mark in the page itself takes precedence over the header.
        foreach (var encoding in new[] { Encoding.UTF8, Encoding.Unicode, Encoding.BigEndianUnicode })
        {
            if (page.AsSpan().StartsWith(encoding.Preamble))
            {
                return parser.ParseHead(encoding.GetString(page.AsSpan(encoding.Preamble.Length)));
            }
        }

        try
        {
            if (letters is { Length: > 0 })
            {
                return parser.ParseHead(Encoding.GetEncoding(letters.Trim('"', '\'')).GetString(page));
            }
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException)
        {
            // There are no such letters, or none that are safe to read, such as UTF-7.
        }

        using var stream = new MemoryStream(page);
        return parser.ParseHead(stream);
    }

    private static async Task<ReadOnlyMemory<byte>> PictureAsync(HttpClient web, Uri place, ProxySettings? proxy, CancellationToken stop)
    {
        using var answer = await GetAsync(web, place, proxy, "image/*", stop);
        return answer is { IsSuccessStatusCode: true, Content.Headers.ContentType.MediaType: { } type } && type.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
            ? await ReadPictureAsync(answer, stop) : default;
    }

    /// <summary>What a site says it is counts for nothing, and only the file does.</summary>
    private static async Task<ReadOnlyMemory<byte>> ReadPictureAsync(HttpResponseMessage answer, CancellationToken stop) =>
        await ReadAsync(answer, BiggestPicture, mayCut: false, stop) is var picture && IsUsualPicture(picture.Span) ? picture : default;

    /// <summary>Goes where a site sends it, looking each time whether that is still on the internet.</summary>
    private static async Task<HttpResponseMessage?> GetAsync(HttpClient web, Uri place, ProxySettings? proxy, string takes, CancellationToken stop)
    {
        for (var hops = 0; hops < 6; hops++)
        {
            // The proxy looks names up itself, so only what is plain to see can be left out here. Without one,
            // the address that a name leads to is looked at before anything goes there.
            var name = NameOf(place) ?? "";
            if (proxy is not null || IPAddress.TryParse(name, out _) ? !IsPublicName(name) : name.Length == 0)
            {
                return null;
            }

            using var ask = new HttpRequestMessage(HttpMethod.Get, place);
            foreach (var type in takes.Split(", "))
            {
                ask.Headers.Accept.Add(MediaTypeWithQualityHeaderValue.Parse(type));
            }

            var answer = await web.SendAsync(ask, HttpCompletionOption.ResponseHeadersRead, stop);
            if ((int)answer.StatusCode is not (301 or 302 or 303 or 307 or 308) || answer.Headers.Location is not { } to)
            {
                return answer;
            }

            answer.Dispose();
            if (!Uri.TryCreate(place, to, out var next) || PlaceOf(next.AbsoluteUri) is not { } there)
            {
                return null;
            }

            place = there;
        }

        return null;
    }

    /// <summary>Up to so many bytes. A page can be cut, since its title is at the top, and a picture can't.</summary>
    private static async Task<ReadOnlyMemory<byte>> ReadAsync(HttpResponseMessage answer, int most, bool mayCut, CancellationToken stop)
    {
        if (!mayCut && answer.Content.Headers.ContentLength > most)
        {
            return default;
        }

        await using var from = await answer.Content.ReadAsStreamAsync(stop);
        using var all = new MemoryStream();
        var part = new byte[32 * 1024];
        while (await from.ReadAsync(part, stop) is > 0 and var read)
        {
            if (all.Length + read > most)
            {
                return mayCut ? all.ToArray() : default(ReadOnlyMemory<byte>);
            }

            all.Write(part, 0, read);
        }

        return all.ToArray();
    }

    /// <summary>One line without signs that could change how it reads, and not a whole article.</summary>
    private static string Clean(string? text) => Wording.Shorten(string.Join(' ', new string([.. (text ?? "")
        .Where(c => !char.IsControl(c) || char.IsWhiteSpace(c)).Where(c => c is not ((>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069')))])
        .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)), 200);

    /// <summary>A network's proxy, for the web.</summary>
    internal static WebProxy Through(ProxySettings proxy) => new(new UriBuilder(proxy.Kind == ProxyKind.Http ? "http" : "socks5", proxy.Host, proxy.Port).Uri)
    {
        Credentials = proxy.UserName is null ? null : new NetworkCredential(proxy.UserName, proxy.Password),
    };

    private static SocketsHttpHandler HandlerFor(ProxySettings? proxy, IPAddress? from)
    {
        var handler = new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = proxy is not null, ConnectTimeout = TimeSpan.FromSeconds(8), AutomaticDecompression = DecompressionMethods.All };
        if (proxy is not null)
        {
            handler.Proxy = Through(proxy);
            return handler;
        }

        // The address that is looked at has to be the one that is gone to, or a name could change in between.
        handler.ConnectCallback = async (to, stop) =>
        {
            var addresses = (await Dns.GetHostAddressesAsync(to.DnsEndPoint.Host, stop)).Where(IsPublic).ToArray();
            if (addresses.Length > 0 && OwnAddresses() is { Count: > 0 } own)
            {
                addresses = [.. addresses.Where(a => !IsNear(a, own))];
            }

            if (addresses.Length == 0)
            {
                throw new HttpRequestException("The address isn't on the internet.");
            }

            // Who chose the address of a VPN doesn't want a page to see another one.
            if (from is not null && (addresses = [.. addresses.Where(a => a.AddressFamily == from.AddressFamily)]).Length == 0)
            {
                throw new HttpRequestException("The address can't be reached from the local address in the settings.");
            }

            var socket = from is null ? new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true } : new Socket(from.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                if (from is not null)
                {
                    socket.Bind(new IPEndPoint(from, 0));
                }

                await socket.ConnectAsync(addresses, to.DnsEndPoint.Port, stop);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        };
        return handler;
    }
}
